using System.Threading;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MiyaIsland.Services;

// Only the stable Pocket asset published by this repository. Never take a URL from a
// release body, a user-supplied mirror, the transfer server or a workflow artifact.
internal sealed class PocketRelease
{
    private const string Repo = "Miyayanyan/MiyaIsland";
    internal const string Latest = "https://api.github.com/repos/" + Repo + "/releases/latest";
    internal const int MaxBytes = 32 * 1024 * 1024;
    internal Version Version { get; }
    internal string Url { get; }
    internal int Size { get; }
    private readonly string _digest;

    private PocketRelease(Version version, string name, int size, string digest)
    {
        Version = version;
        Size = size;
        _digest = digest;
        Url = $"https://github.com/{Repo}/releases/download/v{version}/{name}";
    }

    internal static PocketRelease? Parse(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
            !System.Version.TryParse(tag.Substring(1), out var version) || "v" + version != tag)
            throw new InvalidDataException(L10n.T("无法识别正式版版本号", "Unrecognized release version."));
        if (version <= current) return null;
        var name = $"MiyaIsland-{version}-Pocket.zip";
        foreach (var file in release.GetProperty("assets").EnumerateArray())
        {
            if (file.GetProperty("name").GetString() != name || file.GetProperty("state").GetString() != "uploaded") continue;
            int size = file.GetProperty("size").GetInt32();
            if (size < 1 || size > MaxBytes) throw new InvalidDataException(L10n.T("更新包大小异常", "Unexpected update package size."));
            if (!file.TryGetProperty("digest", out var field) || field.GetString() is not string digest ||
                !Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException(L10n.T("发布包缺少 GitHub 校验值，请稍后再试", "Release checksum missing on GitHub. Try again later."));
            return new PocketRelease(version, name, size, digest.Substring(7));
        }
        throw new InvalidDataException(L10n.T("新版便携包尚未就绪", "Portable update package is not ready yet."));
    }

    internal void Verify(byte[] zip)
    {
        using var hash = SHA256.Create();
        if (zip.Length != Size || !string.Equals(BitConverter.ToString(hash.ComputeHash(zip)).Replace("-", ""),
            _digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L10n.T("下载校验失败，请重试", "Download checksum verification failed. Retry."));
    }

    internal const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";

    internal readonly record struct DownloadProgress(long Received, long Total, double BytesPerSecond, int Attempt, bool Resuming);

    private static bool IsTrustedHost(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "api.github.com" or "github.com" or "release-assets.githubusercontent.com"
            or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    private static void ConfigureTransport()
    {
#if NETFRAMEWORK
        try
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            System.Net.ServicePointManager.Expect100Continue = false;
            if (System.Net.ServicePointManager.DefaultConnectionLimit < 8)
                System.Net.ServicePointManager.DefaultConnectionLimit = 8;
        }
        catch { }
#endif
    }

    internal static Task<byte[]> ReadAsync(
        string url,
        int limit,
        CancellationToken cancel,
        Action<DownloadProgress>? onProgress = null,
        bool allowResume = false)
    {
        ConfigureTransport();
        return ReadCoreAsync(
            () => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = allowResume
                    ? System.Net.DecompressionMethods.None
                    : System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            },
            url,
            limit,
            cancel,
            onProgress,
            allowResume,
            idleTimeout: TimeSpan.FromSeconds(25),
            maxAttempts: allowResume ? 4 : 2,
            validateHost: IsTrustedHost);
    }

    internal static async Task<byte[]> ReadCoreAsync(
        Func<HttpMessageHandler> handlerFactory,
        string url,
        int limit,
        CancellationToken cancel,
        Action<DownloadProgress>? onProgress,
        bool allowResume,
        TimeSpan idleTimeout,
        int maxAttempts,
        Func<Uri, bool> validateHost)
    {
        using var memory = new MemoryStream(allowResume ? Math.Min(limit, 4 * 1024 * 1024) : 16 * 1024);
        var buffer = new byte[16 * 1024];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastReportedBytes = 0;
        long lastReportMs = -1000;
        double smoothedBps = 0;
        Exception? lastFailure = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            if (attempt > 1)
            {
                onProgress?.Invoke(new DownloadProgress(memory.Length, limit, 0, attempt, Resuming: memory.Length > 0));
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancel).ConfigureAwait(false);
            }

            try
            {
                using var handler = handlerFactory();
                using var http = new HttpClient(handler)
                {
                    Timeout = Timeout.InfiniteTimeSpan,
                    MaxResponseContentBufferSize = Math.Max(limit, 64 * 1024)
                };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("MiyaIsland-Pocket/1.4");

                var uri = new Uri(url);
                HttpResponseMessage? response = null;
                try
                {
                    long resumeOffset = allowResume ? memory.Length : 0;
                    for (int hops = 0; hops <= 4; hops++)
                    {
                        if (!validateHost(uri))
                            throw new InvalidDataException(L10n.T("更新来源异常", "Untrusted update source"));

                        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                        if (string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
                        {
                            req.Headers.Accept.ParseAdd("application/vnd.github+json");
                            req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
                        }
                        else if (resumeOffset > 0)
                        {
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(resumeOffset, null);
                        }

                        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        headerCts.CancelAfter(idleTimeout);
                        HttpResponseMessage hopResponse;
                        try
                        {
                            hopResponse = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                        {
                            throw new TimeoutException($"Timed out connecting to {uri.Host}");
                        }

                        if ((int)hopResponse.StatusCode is 301 or 302 or 303 or 307 or 308 && hopResponse.Headers.Location != null)
                        {
                            var nextUri = new Uri(uri, hopResponse.Headers.Location);
                            hopResponse.Dispose();
                            uri = nextUri;
                            continue;
                        }

                        response = hopResponse;
                        break;
                    }

                    if (response == null)
                        throw new InvalidDataException(L10n.T("下载跳转异常", "Too many redirects while downloading update"));

                    if ((int)response.StatusCode == 403 &&
                        string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(L10n.T("GitHub API 请求频率受限，请稍后重试或点击「下载页」手动下载", "GitHub API rate limit reached — retry later or open the release page"));

                    if (resumeOffset > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        // Reset cleanly if range was rejected.
                        memory.SetLength(0);
                        throw new IOException("Range reset required");
                    }

                    response.EnsureSuccessStatusCode();

                    if (resumeOffset > 0)
                    {
                        if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
                        {
                            if (response.Content.Headers.ContentRange?.From != resumeOffset)
                            {
                                memory.SetLength(0);
                                throw new IOException("Mismatched Content-Range offset");
                            }
                        }
                        else
                        {
                            // Server returned full 200 OK instead of 206; restart from byte 0.
                            memory.SetLength(0);
                            lastReportedBytes = 0;
                            resumeOffset = 0;
                        }
                    }

                    long expectedTotal = allowResume
                        ? limit
                        : (response.Content.Headers.ContentLength ?? limit);
                    if (response.Content.Headers.ContentLength is long contentLen && resumeOffset + contentLen > limit)
                        throw new InvalidDataException(L10n.T("更新包大小异常", "Unexpected update package size"));

                    using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    while (true)
                    {
                        using var chunkCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        chunkCts.CancelAfter(idleTimeout);
                        // On .NET Framework 4.8, NetworkStream.ReadAsync may ignore cancellation until closed.
                        using var abortReg = chunkCts.Token.Register(() =>
                        {
                            try { response.Dispose(); } catch { }
                        });

                        int read;
                        try
                        {
                            read = await stream.ReadAsync(buffer, 0, buffer.Length, chunkCts.Token).ConfigureAwait(false);
                        }
                        catch (Exception) when (cancel.IsCancellationRequested)
                        {
                            throw new OperationCanceledException(cancel);
                        }
                        catch (Exception) when (chunkCts.IsCancellationRequested)
                        {
                            throw new TimeoutException($"Download stalled on {uri.Host}");
                        }

                        if (read == 0) break;
                        if (memory.Length + read > limit)
                            throw new InvalidDataException(L10n.T("更新包大小异常", "Unexpected update package size"));

                        memory.Write(buffer, 0, read);

                        long nowMs = sw.ElapsedMilliseconds;
                        if (onProgress != null && (nowMs - lastReportMs >= 200 || memory.Length >= expectedTotal))
                        {
                            double dtSec = Math.Max(0.05, (nowMs - Math.Max(0, lastReportMs)) / 1000.0);
                            double instantBps = Math.Max(0, memory.Length - lastReportedBytes) / dtSec;
                            smoothedBps = smoothedBps <= 0 ? instantBps : smoothedBps * 0.65 + instantBps * 0.35;
                            lastReportedBytes = memory.Length;
                            lastReportMs = nowMs;
                            onProgress(new DownloadProgress(memory.Length, expectedTotal, smoothedBps, attempt, Resuming: false));
                        }
                    }

                    if (allowResume && memory.Length < limit)
                        throw new IOException($"Incomplete stream: {memory.Length}/{limit} bytes");

                    return memory.ToArray();
                }
                finally
                {
                    response?.Dispose();
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or HttpRequestException or ObjectDisposedException)
            {
                lastFailure = ex;
                if (!allowResume) memory.SetLength(0);
                if (attempt == maxAttempts)
                {
                    if (ex is TimeoutException) throw;
                    throw new HttpRequestException(ex.Message, ex);
                }
            }
        }

        throw lastFailure ?? new TimeoutException("Update download failed");
    }
}

internal static class PocketFiles
{
    internal const string Exe = "MiyaIsland.exe";
    internal static bool Allowed(string name) =>
        name is Exe or "MiyaIsland.exe.config" or "先看这里.txt" or "Notices/LICENSE" ||
        Regex.IsMatch(name, @"\A(?:lib/[a-zA-Z0-9_+-][a-zA-Z0-9_.+-]*\.dll|Notices/[a-zA-Z0-9_+-][a-zA-Z0-9_.+-]*\.txt)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static void CheckProtocol(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
        var marker = archive.GetEntry("MiyaIsland/Notices/PocketUpdate.txt");
        const string expected = "miya-pocket-v1\n";
        if (marker != null && marker.Length == expected.Length)
        {
            using var stream = marker.Open();
            if (expected.All(c => stream.ReadByte() == c) && stream.ReadByte() == -1) return;
        }
        throw new InvalidDataException(L10n.T("此版本不支持原地更新，已保留当前版本", "This release does not support in-place updates. Current version kept."));
    }

    internal static void Extract(byte[] zip, string stage)
    {
        const string root = "MiyaIsland/";
        using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 128L * 1024 * 1024;
        var buffer = new byte[81920];
        foreach (var item in archive.Entries)
        {
            if (!item.FullName.StartsWith(root, StringComparison.Ordinal)) throw InvalidPackage();
            var name = item.FullName.Substring(root.Length);
            if (!Allowed(name) || !names.Add(name) || names.Count > 256 || item.Length < 1 || item.Length > remaining)
                throw InvalidPackage();
            var path = Path.Combine(stage, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = item.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                remaining -= count;
                if (remaining < 0) throw InvalidPackage();
                output.Write(buffer, 0, count);
            }
            if (output.Length != item.Length) throw InvalidPackage();
        }
        foreach (var required in new[] { Exe, Exe + ".config", "lib/System.Text.Json.dll", "lib/QRCoder.dll",
            "lib/EmbedIO.dll", "lib/Swan.Lite.dll", "lib/NAudio.Wasapi.dll" })
            if (!names.Contains(required)) throw InvalidPackage();
    }

    private static InvalidDataException InvalidPackage() => new(L10n.T("更新包结构不符合 Pocket 格式", "Update package does not match the portable format."));

    // Only replace shipped files. Never rename/delete the installation directory itself:
    // it may contain unrelated files, and can even be the user's Downloads folder.
    internal static void Install(string stage, string root, string backup, Action start)
    {
        var changes = new Stack<(string Path, string? Saved)>();
        try
        {
            foreach (var relative in Entries(stage).OrderBy(s => s == Exe))
            {
                var target = Path.Combine(root, relative);
                var dir = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(dir);
                RejectLink(dir);
                var temp = Path.Combine(backup, "next");
                File.Copy(Path.Combine(stage, relative), temp);
                string? saved = null;
                if (File.Exists(target))
                {
                    RejectLink(target);
                    saved = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    File.Replace(temp, target, saved);
                }
                else File.Move(temp, target);
                changes.Push((target, saved));
            }
            start();
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var (path, saved) in changes)
            {
                try
                {
                    if (saved == null) File.Delete(path);
                    else if (File.Exists(path)) File.Replace(saved, path, null);
                    else File.Move(saved, path);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 1) throw new AggregateException(L10n.T("无法完全恢复旧版", "Could not fully restore previous version."), errors);
            throw;
        }
    }

    private static IEnumerable<string> Entries(string stage)
    {
        foreach (string folder in new[] { "", "lib", "Notices" })
        {
            var dir = Path.Combine(stage, folder);
            if (!Directory.Exists(dir)) continue;
            RejectLink(dir);
            foreach (string path in Directory.GetFiles(dir))
            {
                RejectLink(path);
                var name = (folder.Length == 0 ? "" : folder + "/") + Path.GetFileName(path);
                if (!Allowed(name)) throw InvalidPackage();
                yield return name;
            }
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(L10n.T("更新路径包含链接，请改用普通文件夹", "Update path contains a symbolic link. Move the app to a regular folder."));
    }
}
