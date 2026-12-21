using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MiyaIsland.Services;

namespace MiyaIsland.Core.Tests;

public sealed class PocketUpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("Pocket 更新 ").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly Version Current = new(1, 1, 0);
    private static string Release(string tag = "v1.2.0", bool draft = false, bool prerelease = false,
        string? digest = null, string name = "MiyaIsland-1.2.0-Pocket.zip") => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft, prerelease,
        assets = new[] { new { name, state = "uploaded", size = 3, browser_download_url = "https://example.invalid/",
            digest = digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })) } }
    });

    [Fact]
    public void OnlyNewerStablePocketFromTheOriginalRepo()
    {
        Assert.Null(PocketRelease.Parse(Release(draft: true), Current));
        Assert.Null(PocketRelease.Parse(Release(prerelease: true), Current));
        Assert.Null(PocketRelease.Parse(Release("v1.1.0"), Current));
        Assert.Null(PocketRelease.Parse(Release("v0.9.9"), Current));
        Assert.Throws<InvalidDataException>(() => PocketRelease.Parse(Release("v1.2.0-rc"), Current));
        Assert.Throws<InvalidDataException>(() => PocketRelease.Parse(Release(name: "MiyaIsland.zip"), Current));
        Assert.Throws<InvalidDataException>(() => PocketRelease.Parse(Release(digest: ""), Current));
        var next = PocketRelease.Parse(Release(), Current)!;
        Assert.Equal("https://github.com/Miyayanyan/MiyaIsland/releases/download/v1.2.0/MiyaIsland-1.2.0-Pocket.zip", next.Url);
        next.Verify([1, 2, 3]);
        Assert.Throws<InvalidDataException>(() => next.Verify([1, 2]));
        Assert.Throws<InvalidDataException>(() => next.Verify([3, 2, 1]));
    }

    private static byte[] Archive(string? extra = null)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            foreach (var name in new[] { "MiyaIsland.exe", "MiyaIsland.exe.config", "lib/System.Text.Json.dll",
                         "lib/QRCoder.dll", "lib/EmbedIO.dll", "lib/Swan.Lite.dll", "lib/NAudio.Wasapi.dll",
                         "Notices/LICENSE", "先看这里.txt", extra })
            {
                if (name == null) continue;
                using var writer = new StreamWriter(zip.CreateEntry("MiyaIsland/" + name).Open());
                writer.Write("new");
            }
        }
        return memory.ToArray();
    }

    [Fact]
    public void RequireCompatibleRestartHandshakeBeforeLaunchingAnything()
    {
        Assert.Throws<InvalidDataException>(() => PocketFiles.CheckProtocol(Archive()));
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("MiyaIsland/Notices/PocketUpdate.txt").Open());
            writer.Write("miya-pocket-v1\n");
        }
        PocketFiles.CheckProtocol(memory.ToArray());
    }

    [Theory]
    [InlineData("../MiyaIsland.exe")]
    [InlineData("lib/../../foo.dll")]
    [InlineData("lib/qrcoder.dll")]
    [InlineData("lib/other.exe")]
    [InlineData("vps.json")]
    [InlineData(@"lib\x.dll")]
    [InlineData("MiyaIsland.exe:stream")]
    public void RejectUntrustedArchiveEntries(string extra)
    {
        Assert.Throws<InvalidDataException>(() => PocketFiles.Extract(Archive(extra), Path.Combine(_dir, "stage")));
        Assert.False(File.Exists(Path.Combine(_dir, "MiyaIsland.exe")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PortableInstallPreservesOtherFilesAndRollsBackOnFailedLaunch(bool fail)
    {
        var stage = Path.Combine(_dir, "stage");
        var backup = Directory.CreateDirectory(Path.Combine(_dir, "old")).FullName;
        var root = Directory.CreateDirectory(Path.Combine(_dir, "app")).FullName;
        var app = Path.Combine(root, "MiyaIsland.exe");
        var config = Path.Combine(root, "vps.json");
        var dll = Path.Combine(root, "lib/QRCoder.dll");
        File.WriteAllText(config, "untouched");
        File.WriteAllText(app, "old");
        PocketFiles.Extract(Archive(), stage);
        void Run() => PocketFiles.Install(stage, root, backup, () =>
        {
            Assert.Equal("new", File.ReadAllText(app));
            Assert.Equal("new", File.ReadAllText(dll));
            if (fail) throw new IOException("early exit");
        });
        if (fail) Assert.Throws<IOException>(Run);
        else Run();
        Assert.Equal("untouched", File.ReadAllText(config));
        Assert.Equal(fail ? "old" : "new", File.ReadAllText(app));
        Assert.Equal(!fail, File.Exists(dll));
    }
}
