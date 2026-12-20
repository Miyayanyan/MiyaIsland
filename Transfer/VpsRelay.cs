using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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
    public VpsException(string message) : base(message) { }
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
        if (span.TotalDays >= 1) return $"已运行 {(int)span.TotalDays} 天 {span.Hours} 小时";
        if (span.TotalHours >= 1) return $"已运行 {(int)span.TotalHours} 小时 {span.Minutes} 分";
        return $"已运行 {Math.Max(0, span.Minutes)} 分钟";
    }

    public static string FormatExpiry(long expiresUnix, DateTimeOffset now)
    {
        if (expiresUnix <= 0) return "";
        var left = DateTimeOffset.FromUnixTimeSeconds(expiresUnix) - now;
        if (left <= TimeSpan.Zero) return "已过期";
        if (left.TotalHours >= 1) return $"剩 {(int)left.TotalHours} 小时";
        return $"剩 {Math.Max(1, (int)left.TotalMinutes)} 分钟";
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
    private readonly string _token;

    public VpsClient(string normalizedBase, string token)
    {
        _base = normalizedBase;
        _token = token;
    }

    public string DownloadUrl(string code) => _base + "/d/" + Uri.EscapeDataString(code);

    private HttpRequestMessage Request(HttpMethod method, string path, bool auth = true)
    {
        var request = new HttpRequestMessage(method, _base + path);
        if (auth) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }

    private static async Task<HttpResponseMessage> Send(HttpRequestMessage request,
        TimeSpan timeout, CancellationToken cancel, bool headersOnly = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            return await Shared.SendAsync(request,
                headersOnly ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new VpsException("连不上服务器（等太久没回应）。检查地址、端口和服务器有没有在跑。");
        }
        catch (HttpRequestException)
        {
            throw new VpsException("连不上服务器。检查地址、端口和服务器有没有在跑。");
        }
    }

    private static VpsException Failure(HttpStatusCode status, string? server) => (int)status switch
    {
        401 or 403 => new VpsException("令牌不对。重新复制安装时打印的那串令牌试试。"),
        404 => new VpsException("没找到这个文件，提取码可能写错了，或者已经过期。"),
        413 => new VpsException("文件太大，中转最多收 200 MB。"),
        429 => new VpsException("试错太多次了，服务器先歇一会儿，过几分钟再来。"),
        507 => new VpsException("服务器硬盘空间不够了。"),
        // 其余的服务器自己说得更清楚（{"error": "中文"}），直接用它的话。
        _ => new VpsException(string.IsNullOrWhiteSpace(server)
            ? $"服务器回了 {(int)status}，稍后再试试。" : server!)
    };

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
                ?? throw new VpsException("服务器回的内容看不懂，版本可能对不上。");
        }
        catch (JsonException)
        {
            throw new VpsException("服务器回的内容看不懂，地址可能指到了别的服务。");
        }
    }

    public async Task<VpsStatus> StatusAsync(CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Get, "/api/status");
        using var response = await Send(request, TimeSpan.FromSeconds(3), cancel).ConfigureAwait(false);
        await EnsureOk(response).ConfigureAwait(false);
        return await ReadJson<VpsStatus>(response).ConfigureAwait(false);
    }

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

    public async Task DeleteAsync(string code, CancellationToken cancel = default)
    {
        using var request = Request(HttpMethod.Delete, "/api/files/" + Uri.EscapeDataString(code));
        using var response = await Send(request, TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return; // 已经没了，也算删好
        await EnsureOk(response).ConfigureAwait(false);
    }

    public async Task<VpsFile> UploadAsync(string path, IProgress<double>? progress = null,
        CancellationToken cancel = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new VpsException("这个文件找不到了，可能刚被移动过。");
        if (info.Length > VpsText.MaxUploadBytes)
            throw new VpsException($"文件太大（{VpsText.FormatBytes(info.Length)}），中转最多收 200 MB。");
        using var request = Request(HttpMethod.Post,
            "/api/upload?name=" + Uri.EscapeDataString(info.Name));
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
            throw new VpsException("下载到一半断了，稍后再试试。");
        }
        progress?.Report(100);
        return target;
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
