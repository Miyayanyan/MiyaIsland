using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace MiyaIsland.Transfer;

// VPS 中转客户端：只说 server/ 里那套固定协议，不依赖 WPF，
// 这样 Core 测试（net10）和小岛本体（net48）能共用同一份代码。
// 令牌只进 Authorization 头，绝不进 URL、日志或错误信息。

public sealed class VpsException : Exception
{
    // 服务器回的 HTTP 状态码（网络层失败时没有）。自动接收要靠它
    // 分清「文件已经没了（404，别再重试）」和「这轮没下成（下轮再来）」。
    public int? StatusCode { get; }

    public VpsException(string message, int? statusCode = null) : base(message) =>
        StatusCode = statusCode;
}

public sealed class VpsStatus
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("hostname")] public string? Hostname { get; set; }
    [JsonPropertyName("uptime_s")] public double UptimeSeconds { get; set; }
    [JsonPropertyName("cpu_percent")] public double CpuPercent { get; set; }
    [JsonPropertyName("mem_total_bytes")] public long MemTotalBytes { get; set; }
    [JsonPropertyName("mem_used_bytes")] public long MemUsedBytes { get; set; }
    [JsonPropertyName("disk_total_bytes")] public long DiskTotalBytes { get; set; }
    [JsonPropertyName("disk_used_bytes")] public long DiskUsedBytes { get; set; }
    [JsonPropertyName("load1")] public double Load1 { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
}

public sealed class VpsFile
{
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("expires_unix")] public long ExpiresUnix { get; set; }
    // 发给谁的："pc" = 手机发给电脑（小岛自动接收），"phone" = 小岛发给手机。
    // 老服务器 / 没带方向上传的文件是 null（字段缺失和 JSON null 都落到这里），
    // 这种一律不自动动它——分不清是谁的，就留给用户手动处理。
    [JsonPropertyName("direction")] public string? Direction { get; set; }
}

public sealed class VpsInfo
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("tls_port")] public int? TlsPort { get; set; }
    [JsonPropertyName("tls_fingerprint")] public string? TlsFingerprint { get; set; }
}

public sealed class VpsClipboard
{
    public long Seq { get; set; }
    public bool Unchanged { get; set; }
    public string? Text { get; set; }
    public string? Origin { get; set; }
    public string? Hash { get; set; }
    public long Ts { get; set; }
}

public sealed class VpsDevice
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Online { get; set; } = true;
}

public static class VpsText
{
    public const long MaxUploadBytes = 200L * 1024 * 1024;

    // 用户手填的地址 -> 规范的基地址（无末尾斜杠），填错返回 null。
    // 没写协议就按 http 猜；路径保留（反代挂在子路径下时要用），
    // 查询串和锚点不是地址的一部分，直接拒绝，免得拼出怪 URL。
    public static string? NormalizeBase(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0 || text.IndexOf(' ') >= 0) return null;
        if (text.IndexOf("://", StringComparison.Ordinal) < 0) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (uri.Host.Length == 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        if (uri.UserInfo.Length > 0) return null;
        return text.TrimEnd('/');
    }

    // 提取码，或者直接粘贴的下载链接（.../d/提取码）都能认；认不出返回 null。
    public static string? ExtractCode(string? input)
    {
        var text = (input ?? "").Trim();
        var marker = text.LastIndexOf("/d/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0) text = text.Substring(marker + 3);
        text = text.Trim().Trim('/');
        var cut = text.IndexOfAny(new[] { '?', '#', '/' });
        if (cut >= 0) text = text.Substring(0, cut);
        if (text.Length < 4 || text.Length > 32) return null;
        foreach (var c in text)
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') return null;
        return text;
    }

    public static double Percent(long used, long total) =>
        total <= 0 ? 0 : Math.Max(0, Math.Min(100, used * 100.0 / total));

    public static double ClampPercent(double value) =>
        double.IsNaN(value) ? 0 : Math.Max(0, Math.Min(100, value));

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0
            ? bytes.ToString(CultureInfo.InvariantCulture) + " B"
            : value.ToString(value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00",
                CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public static string FormatUptime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        if (span.TotalDays >= 1) return Services.L10n.T($"已运行 {(int)span.TotalDays} 天 {span.Hours} 小时", $"Up {(int)span.TotalDays}d {span.Hours}h");
        if (span.TotalHours >= 1) return Services.L10n.T($"已运行 {(int)span.TotalHours} 小时 {span.Minutes} 分", $"Up {(int)span.TotalHours}h {span.Minutes}m");
        return Services.L10n.T($"已运行 {Math.Max(0, span.Minutes)} 分钟", $"Up {Math.Max(0, span.Minutes)}m");
    }

    public static string FormatExpiry(long expiresUnix, DateTimeOffset now)
    {
        if (expiresUnix <= 0) return "";
        var left = DateTimeOffset.FromUnixTimeSeconds(expiresUnix) - now;
        if (left <= TimeSpan.Zero) return Services.L10n.T("已过期", "Expired");
        if (left.TotalHours >= 1) return Services.L10n.T($"剩 {(int)left.TotalHours} 小时", $"{(int)left.TotalHours}h left");
        return Services.L10n.T($"剩 {Math.Max(1, (int)left.TotalMinutes)} 分钟", $"{Math.Max(1, (int)left.TotalMinutes)}m left");
    }

    // 服务器给的文件名不能直接落盘：去掉路径和非法字符，空了就用兜底名。
    public static string SafeFileName(string? name, string fallback)
    {
        var text = (name ?? "").Trim().Trim('"');
        text = text.Replace('\\', '/');
        var slash = text.LastIndexOf('/');
        if (slash >= 0) text = text.Substring(slash + 1);
        foreach (var bad in Path.GetInvalidFileNameChars()) text = text.Replace(bad, '_');
        text = text.Trim().Trim('.');
        if (text.Length > 120)
        {
            var extension = Path.GetExtension(text);
            if (extension.Length > 16) extension = "";
            text = text.Substring(0, 120 - extension.Length) + extension;
        }
        return text.Length == 0 ? fallback : text;
    }

    public const int MaxClipboardChars = 32768;

    // 剪贴板去重指纹：正文的 SHA256（小写十六进制），和服务器算的同一套。
    public static string ClipboardHash(string text)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    public static string Hex(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    // 证书指纹统一成小写无分隔的十六进制；不是 SHA256 形状就当没有。
    public static string? NormalizeFingerprint(string? input)
    {
        var text = (input ?? "").Trim().ToLowerInvariant()
            .Replace(":", "").Replace(" ", "").Replace("-", "");
        if (text.Length != 64) return null;
        foreach (var c in text)
            if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return null;
        return text;
    }

    public static string CertificateFingerprint(X509Certificate2 certificate)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(certificate.GetRawCertData()));
    }

    // http 基地址 + 服务器报的 TLS 端口 -> 直连 https 基地址。
    // 挂在反代子路径下、或本来就是 https 时不猜，返回 null。
    public static string? TlsBase(string normalizedBase, int? tlsPort)
    {
        if (tlsPort is not { } port || port <= 0 || port > 65535) return null;
        if (!Uri.TryCreate(normalizedBase, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp) return null;
        if (uri.AbsolutePath.Trim('/').Length > 0) return null;
        var host = uri.Host.Contains(":") && !uri.Host.StartsWith("[") ? "[" + uri.Host + "]" : uri.Host;
        return $"https://{host}:{port}";
    }

    public static bool IsHttps(string normalizedBase) =>
        normalizedBase.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    // 同名不覆盖：名字 (1).ext、名字 (2).ext……
    public static string UniquePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            path = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(path)) return path;
        }
    }
}

public sealed class VpsClient
{
    // 一个进程共用一个 HttpClient：每 5 秒轮询一次，新建连接会把端口耗光。
    // 总超时关掉，改由每个请求自己的 CancellationToken 管（状态 3 秒，传文件放宽）。
    private static readonly HttpClient Shared = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string _base;
    private readonly string _publicBase;
    private readonly string _token;
    private readonly HttpClient _http;

    // publicBase 是给手机扫的地址：小岛自己走钉住指纹的自签 https 时，
    // 二维码仍用 http，不然 iPhone 会被自签证书警告拦住。
    public VpsClient(string normalizedBase, string token, HttpClient? http = null,
        string? publicBase = null)
    {
        _base = normalizedBase;
        _token = token;
        _http = http ?? Shared;
        _publicBase = publicBase ?? normalizedBase;
    }

    // 只认这一张证书（TOFU 钉住的指纹）的 HttpClient：自签没关系，
    // 换了证书——哪怕是正经 CA 签的——都拒绝。回调只挂在这个 handler 上，
    // 不动全局 ServicePointManager，别的请求不受影响。
    public static HttpClient CreatePinnedHttpClient(string fingerprint)
    {
        var pinned = VpsText.NormalizeFingerprint(fingerprint)
            ?? throw new VpsException(Services.L10n.T("证书指纹看着不对。", "Invalid certificate fingerprint."));
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate != null &&
                string.Equals(VpsText.CertificateFingerprint(certificate), pinned,
                    StringComparison.Ordinal)
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public string DownloadUrl(string code) => _publicBase + "/d/" + Uri.EscapeDataString(code);

    private HttpRequestMessage Request(HttpMethod method, string path, bool auth = true)
    {
        var request = new HttpRequestMessage(method, _base + path);
        if (auth) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request,
        TimeSpan timeout, CancellationToken cancel, bool headersOnly = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            return await _http.SendAsync(request,
                headersOnly ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new VpsException(Services.L10n.T("连不上服务器（等太久没回应）。检查地址、端口和服务器有没有在跑。", "Server timed out. Check the URL, port, and service status."));
        }
        catch (HttpRequestException)
        {
            throw new VpsException(Services.L10n.T("连不上服务器。检查地址、端口和服务器有没有在跑。", "Could not reach server. Check the URL, port, and service status."));
        }
    }

    private static VpsException Failure(HttpStatusCode status, string? server) =>
        new((int)status switch
        {
            401 or 403 => Services.L10n.T("令牌不对。重新复制安装时打印的那串令牌试试。", "Invalid token. Copy the token printed by the install script again."),
            404 => Services.L10n.T("没找到这个文件，提取码可能写错了，或者已经过期。", "File not found. The pickup code may be wrong or expired."),
            413 => Services.L10n.T("文件太大，中转最多收 200 MB。", "File is too large. Relay limit is 200 MB."),
            429 => Services.L10n.T("试错太多次了，服务器先歇一会儿，过几分钟再来。", "Too many attempts. Try again in a few minutes."),
            507 => Services.L10n.T("服务器硬盘空间不够了。", "Server is out of disk space."),
            // 其余的服务器自己说得更清楚（{"error": "中文"}），直接用它的话。
            _ => string.IsNullOrWhiteSpace(server)
                ? Services.L10n.T($"服务器回了 {(int)status}，稍后再试试。", $"Server returned {(int)status}. Try again later.") : server!
        }, (int)status);

    private static async Task EnsureOk(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        string? server = null;
        try
        {
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (document.RootElement.TryGetProperty("error", out var error))
                server = error.GetString();
        }
        catch (Exception) { /* 不是我们的服务器，或者回的不是 JSON */ }
        throw Failure(response.StatusCode, server);
    }

    private static async Task<T> ReadJson<T>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<T>(json)
                ?? throw new VpsException(Services.L10n.T("服务器回的内容看不懂，版本可能对不上。", "Unexpected server response. Server version may not match."));
        }
        catch (JsonException)
        {
            throw new VpsException(Services.L10n.T("服务器回的内容看不懂，地址可能指到了别的服务。", "Unexpected server response. Check that the URL points to the relay server."));
        }
    }

    public async Task<VpsStatus> StatusAsync(CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, "/api/status");
        using var response = await Send(request, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        return await ReadJson<VpsStatus>(response).ConfigureAwait(false);
    }

    // 只声明要用的 files：新服务器还会带 delivered（送达回执，手机页面在用），
    // 老服务器没有——不声明就两种都照单全收，回执形状以后变了也不会把列表弄挂。
    private sealed class FileList
    {
        [JsonPropertyName("files")] public List<VpsFile>? Files { get; set; }
    }

    public async Task<List<VpsFile>> FilesAsync(CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, "/api/files");
        using var response = await Send(request, TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        return (await ReadJson<FileList>(response).ConfigureAwait(false)).Files ?? new List<VpsFile>();
    }

    // 用户手动删：不留回执。
    public Task DeleteAsync(string code, CancellationToken cancel = default) =>
        DeleteAsync(code, delivered: false, cancel);

    // 自动接收落盘后的确认：服务器删掉暂存、记一张送达回执，
    // 手机那边才知道是「已送达电脑」，不是还挂在中转上。
    public Task AckDeliveredAsync(string code, CancellationToken cancel = default) =>
        DeleteAsync(code, delivered: true, cancel);

    private async Task DeleteAsync(string code, bool delivered, CancellationToken cancel)
    {
        using var request = Request(HttpMethod.Delete,
            "/api/files/" + Uri.EscapeDataString(code) + (delivered ? "?delivered=1" : ""));
        using var response = await Send(request, TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return; // 已经没了，也算删好
        await EnsureOk(response).ConfigureAwait(false);
    }

    public async Task<VpsFile> UploadAsync(string path, IProgress<double>? progress = null,
        CancellationToken cancel = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new VpsException(Services.L10n.T("这个文件找不到了，可能刚被移动过。", "File not found. It may have been moved or deleted."));
        if (info.Length > VpsText.MaxUploadBytes)
            throw new VpsException(Services.L10n.T($"文件太大（{VpsText.FormatBytes(info.Length)}），中转最多收 200 MB。", $"File is too large ({VpsText.FormatBytes(info.Length)}). Relay limit is 200 MB."));
        // to=phone 必须带：小岛发出去的都是给手机的。不带方向服务器只能记成
        // 不明文件，小岛自己的自动接收又（故意）不碰不明文件，手机也认不出。
        using var request = Request(HttpMethod.Post,
            "/api/upload?name=" + Uri.EscapeDataString(info.Name) + "&to=phone");
        request.Content = new ProgressFileContent(path, info.Length, progress);
        // 服务器只要 Content-Length，不认 chunked（会回 411）；100-continue 也不用。
        request.Headers.TransferEncodingChunked = false;
        request.Headers.ExpectContinue = false;
        // 200 MB 在慢网络上要传一会儿；半小时还传不完基本就是断了。
        using var response = await Send(request, TimeSpan.FromMinutes(30), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        progress?.Report(100);
        return await ReadJson<VpsFile>(response).ConfigureAwait(false);
    }

    // 下载到目录里，返回落盘的完整路径。名字优先用服务器给的，
    // 其次用调用方知道的（列表里的），最后才用提取码。
    public async Task<string> DownloadAsync(string code, string directory, string? knownName = null,
        IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, "/d/" + Uri.EscapeDataString(code), auth: false);
        using var response = await Send(request, TimeSpan.FromMinutes(30), cancel, headersOnly: true)
            .ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        var disposition = response.Content.Headers.ContentDisposition;
        var name = VpsText.SafeFileName(disposition?.FileNameStar ?? disposition?.FileName,
            VpsText.SafeFileName(knownName, "MiyaIsland-" + code));
        Directory.CreateDirectory(directory);
        var target = VpsText.UniquePath(directory, name);
        var total = response.Content.Headers.ContentLength ?? 0;
        try
        {
            using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, useAsync: true);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancel)
                       .ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer, 0, read, cancel).ConfigureAwait(false);
                done += read;
                if (total > 0) progress?.Report(VpsText.Percent(done, total));
            }
        }
        catch (Exception ex)
        {
            try { File.Delete(target); } catch (IOException) { }
            if (ex is OperationCanceledException || ex is VpsException) throw;
            throw new VpsException(Services.L10n.T("下载到一半断了，稍后再试试。", "Download interrupted. Try again later."));
        }
        progress?.Report(100);
        return target;
    }

    // —— v2：自动连接 / 设备 / 剪贴板 ——

    // 不带令牌问服务器有没有 TLS、证书指纹是什么。老服务器没有这个接口，
    // 调用方拿 VpsException 当「没 TLS」处理即可。
    public async Task<VpsInfo> InfoAsync(CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, "/api/info", auth: false);
        using var response = await Send(request, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        return await ReadJson<VpsInfo>(response).ConfigureAwait(false);
    }

    private HttpRequestMessage JsonRequest(HttpMethod method, string path, string json)
    {
        var request = Request(method, path);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.ExpectContinue = false;
        return request;
    }

    public async Task HeartbeatAsync(string device, string kind, CancellationToken cancel = default)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, string>
            { ["device"] = device, ["kind"] = kind });
        using var request = JsonRequest(HttpMethod.Post, "/api/heartbeat", json);
        using var response = await Send(request, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
    }

    // 设备列表形状宽容一点：{"devices":[...]} 或裸数组，字段缺了就用兜底。
    public async Task<List<VpsDevice>> DevicesAsync(CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, "/api/devices");
        using var response = await Send(request, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        var devices = new List<VpsDevice>();
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var list = root.ValueKind == JsonValueKind.Array ? root
                : root.TryGetProperty("devices", out var inner) ? inner : default;
            if (list.ValueKind != JsonValueKind.Array) return devices;
            foreach (var item in list.EnumerateArray())
            {
                string? Get(string name) => item.TryGetProperty(name, out var value) &&
                    value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                var name = Get("device") ?? Get("name") ?? "";
                if (name.Length == 0) continue;
                devices.Add(new VpsDevice
                {
                    Name = name, Kind = Get("kind") ?? "",
                    Online = !item.TryGetProperty("online", out var online) ||
                             online.ValueKind != JsonValueKind.False
                });
            }
        }
        catch (JsonException) { /* 看不懂就当没设备，不让连接掉线 */ }
        return devices;
    }

    public async Task<VpsClipboard> ClipboardAsync(long since, CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get,
            "/api/clipboard?since=" + since.ToString(CultureInfo.InvariantCulture));
        using var response = await Send(request, TimeSpan.FromSeconds(10), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        var result = new VpsClipboard { Seq = since, Unchanged = true };
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.TryGetProperty("seq", out var seq) && seq.TryGetInt64(out var seqValue))
                result.Seq = seqValue;
            result.Unchanged = root.TryGetProperty("unchanged", out var unchanged) &&
                               unchanged.ValueKind == JsonValueKind.True;
            string? Get(string name) => root.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            result.Text = Get("text");
            result.Origin = Get("origin");
            result.Hash = Get("hash");
            // 服务器的 ts 是浮点秒（手机发 Date.now()/1000），整数解析会失败。
            if (root.TryGetProperty("ts", out var ts) && ts.ValueKind == JsonValueKind.Number &&
                ts.TryGetDouble(out var tsValue))
                result.Ts = (long)tsValue;
            if (result.Text == null) result.Unchanged = true;
        }
        catch (JsonException)
        {
            throw new VpsException(Services.L10n.T("服务器回的内容看不懂，版本可能对不上。", "Unexpected server response. Server version may not match."));
        }
        return result;
    }

    // 返回服务器给的新序号（没给就 0）。服务器按 hash 去重，重发同一段没事。
    public async Task<long> PostClipboardAsync(string text, string origin, string hash,
        CancellationToken cancel = default)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["text"] = text, ["origin"] = origin, ["hash"] = hash,
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        });
        using var request = JsonRequest(HttpMethod.Post, "/api/clipboard", json);
        using var response = await Send(request, TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            return document.RootElement.TryGetProperty("seq", out var seq) &&
                   seq.TryGetInt64(out var value) ? value : 0;
        }
        catch (Exception) { return 0; }
    }

    // 边读边发、顺手报进度；不把整个文件读进内存。
    // net48 的 HttpClient 只要知道长度就不会先缓冲整个请求体。
    private sealed class ProgressFileContent : HttpContent
    {
        private readonly string _path;
        private readonly long _length;
        private readonly IProgress<double>? _progress;

        public ProgressFileContent(string path, long length, IProgress<double>? progress)
        {
            _path = path;
            _length = length;
            _progress = progress;
            Headers.ContentLength = length;
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 81920, useAsync: true);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await file.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                done += read;
                if (_length > 0) _progress?.Report(VpsText.Percent(done, _length));
            }
        }
    }
}
