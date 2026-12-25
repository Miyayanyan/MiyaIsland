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

    private sealed class ScriptedHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class FailingHalfStream(byte[] chunk, bool stallInsteadOfDrop) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => chunk.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_pos < chunk.Length)
            {
                int n = Math.Min(count, chunk.Length - _pos);
                Buffer.BlockCopy(chunk, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
            if (stallInsteadOfDrop)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                return 0;
            }
            throw new IOException("simulated TCP drop");
        }
    }

    [Fact]
    public async Task StreamingDownloadResumesWithHttpRangeAfterDropAndStall()
    {
        var payload = new byte[48 * 1024];
        new Random(42).NextBytes(payload);
        int calls = 0;
        var progressEvents = new List<PocketRelease.DownloadProgress>();

        var result = await PocketRelease.ReadCoreAsync(
            () => new ScriptedHandler((req, _) =>
            {
                int call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    Assert.Null(req.Headers.Range);
                    // First attempt delivers first 16 KB then drops TCP.
                    var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StreamContent(new FailingHalfStream(payload[..16384], stallInsteadOfDrop: false))
                    };
                    resp.Content.Headers.ContentLength = payload.Length;
                    return Task.FromResult(resp);
                }
                if (call == 2)
                {
                    // Second attempt requests Range: bytes=16384-, delivers next 16 KB, then stalls.
                    Assert.Equal(16384, req.Headers.Range?.Ranges.First().From);
                    var resp = new HttpResponseMessage(System.Net.HttpStatusCode.PartialContent)
                    {
                        Content = new StreamContent(new FailingHalfStream(payload[16384..32768], stallInsteadOfDrop: true))
                    };
                    resp.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(16384, payload.Length - 1, payload.Length);
                    resp.Content.Headers.ContentLength = payload.Length - 16384;
                    return Task.FromResult(resp);
                }
                // Third attempt requests Range: bytes=32768- and completes cleanly.
                Assert.Equal(32768, req.Headers.Range?.Ranges.First().From);
                var finalResp = new HttpResponseMessage(System.Net.HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(payload[32768..])
                };
                finalResp.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(32768, payload.Length - 1, payload.Length);
                return Task.FromResult(finalResp);
            }),
            "https://release-assets.githubusercontent.com/test.zip",
            payload.Length,
            CancellationToken.None,
            p => progressEvents.Add(p),
            allowResume: true,
            idleTimeout: TimeSpan.FromMilliseconds(250),
            maxAttempts: 4,
            validateHost: _ => true);

        Assert.Equal(payload, result);
        Assert.Equal(3, calls);
        Assert.Contains(progressEvents, p => p.Resuming);
        Assert.Contains(progressEvents, p => p.Received == payload.Length);
    }

    [Fact]
    public async Task StreamingDownloadRestartsCleanlyIfServerIgnoresRangeAndRejectsUntrustedRedirect()
    {
        var payload = new byte[2048];
        new Random(7).NextBytes(payload);
        int calls = 0;

        var result = await PocketRelease.ReadCoreAsync(
            () => new ScriptedHandler((req, _) =>
            {
                int call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StreamContent(new FailingHalfStream(payload[..512], stallInsteadOfDrop: false))
                    };
                    resp.Content.Headers.ContentLength = payload.Length;
                    return Task.FromResult(resp);
                }
                // Server ignores Range and sends 200 OK with full payload.
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                });
            }),
            "https://release-assets.githubusercontent.com/test.zip",
            payload.Length,
            CancellationToken.None,
            null,
            allowResume: true,
            idleTimeout: TimeSpan.FromSeconds(2),
            maxAttempts: 3,
            validateHost: _ => true);

        Assert.Equal(payload, result);
        Assert.Equal(2, calls);

        await Assert.ThrowsAsync<InvalidDataException>(() => PocketRelease.ReadCoreAsync(
            () => new ScriptedHandler((_, _) =>
            {
                var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://evil.example.com/MiyaIsland.zip");
                return Task.FromResult(redirect);
            }),
            "https://github.com/Miyayanyan/MiyaIsland/releases/download/v1.4.1/MiyaIsland-1.4.1-Pocket.zip",
            1024,
            CancellationToken.None,
            null,
            allowResume: true,
            idleTimeout: TimeSpan.FromSeconds(2),
            maxAttempts: 2,
            validateHost: uri => uri.Host is "github.com" or "release-assets.githubusercontent.com"));
    }
}
