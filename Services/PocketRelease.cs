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
            throw new InvalidDataException("无法识别正式版版本号");
        if (version <= current) return null;
        var name = $"MiyaIsland-{version}-Pocket.zip";
        foreach (var file in release.GetProperty("assets").EnumerateArray())
        {
            if (file.GetProperty("name").GetString() != name || file.GetProperty("state").GetString() != "uploaded") continue;
            int size = file.GetProperty("size").GetInt32();
            if (size < 1 || size > MaxBytes) throw new InvalidDataException("更新包大小异常");
            if (!file.TryGetProperty("digest", out var field) || field.GetString() is not string digest ||
                !Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException("发布包缺少 GitHub 校验值，请稍后再试");
            return new PocketRelease(version, name, size, digest.Substring(7));
        }
        throw new InvalidDataException("新版便携包尚未就绪");
    }

    internal void Verify(byte[] zip)
    {
        using var hash = SHA256.Create();
        if (zip.Length != Size || !string.Equals(BitConverter.ToString(hash.ComputeHash(zip)).Replace("-", ""),
            _digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载校验失败，请重试");
    }

    internal static async Task<byte[]> ReadAsync(string url, int limit, CancellationToken cancel)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { MaxResponseContentBufferSize = limit };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MiyaIsland-Pocket/1.1");
        var uri = new Uri(url);
        for (int hops = 0; hops <= 3; hops++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
                uri.Host is not ("api.github.com" or "github.com" or "release-assets.githubusercontent.com"
                    or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                throw new InvalidDataException("更新来源异常");
            using var response = await http.GetAsync(uri, cancel).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location != null)
            {
                uri = new Uri(uri, response.Headers.Location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        throw new InvalidDataException("下载跳转异常");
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
        throw new InvalidDataException("此版本不支持原地更新，已保留当前版本");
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

    private static InvalidDataException InvalidPackage() => new("更新包结构不符合 Pocket 格式");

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
            if (errors.Count > 1) throw new AggregateException("无法完全恢复旧版", errors);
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
            throw new IOException("更新路径包含链接，请改用普通文件夹");
    }
}
