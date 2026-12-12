using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MiyaIsland.Transfer;

namespace MiyaIsland.Core.Tests;

public sealed class NearbyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private static async Task<HttpClient> Connect(NearbySession s)
    {
        var client = new HttpClient { BaseAddress = new Uri(s.Address) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", new Uri(s.Link).Fragment[1..]);
        using var pair = await client.PostAsync("/pair", null);
        pair.EnsureSuccessStatusCode();
        var token = await pair.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/pair", null)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    [Fact]
    public async Task SelfChecksAreIndependentAndDoNotStartPairing()
    {
        await using var first = await NearbySession.StartAsync(IPAddress.Loopback, _root);
        await using var second = await NearbySession.StartAsync(IPAddress.Loopback, _root);
        using var visitor = new HttpClient(new HttpClientHandler { UseProxy = false });
        Assert.NotEqual(first.Address, second.Address);
        Assert.NotEqual(await visitor.GetStringAsync(first.Address + "/health"),
                        await visitor.GetStringAsync(second.Address + "/health"));
        Assert.False(first.PageOpened);
        Assert.False(second.PageOpened);
        Assert.False(first.Paired);
        Assert.False(second.Paired);
        await visitor.GetStringAsync(first.Address + "/");
        Assert.True(first.PageOpened);
        Assert.False(second.PageOpened);
    }

    [Fact]
    public async Task LocalProbeDoesNotBlockPairingEvenWhenItHangsOrFails()
    {
        var pending = new TaskCompletionSource<LocalCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = await NearbySession.StartAsync(IPAddress.Loopback, _root,
            probe: () => pending.Task).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(session.Listening);
        Assert.Equal(LocalCheck.Checking, session.Check);
        Assert.False(session.PageOpened);
        pending.SetException(new IOException("test unreachable local route"));
        for (var i=0; i<100 && session.Check == LocalCheck.Checking; i++) await Task.Delay(10);
        Assert.Equal(LocalCheck.NoReply, session.Check);
        Assert.True(session.Listening);
        using var phone = await Connect(session);
        Assert.True(session.Paired);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/api/list")).StatusCode);
    }

    [Fact]
    public async Task RealProbeConfirmsResponseWithoutConsumingQr()
    {
        await using var session = await NearbySession.StartAsync(IPAddress.Loopback, _root);
        for (var i=0; i<400 && session.Check == LocalCheck.Checking; i++) await Task.Delay(10);
        Assert.Equal(LocalCheck.Passed, session.Check);
        Assert.False(session.Paired);
        Assert.False(session.PageOpened);
    }

    [Fact]
    public async Task RejectUnpairedOrCrossOrigin()
    {
        await using var session = await NearbySession.StartAsync(IPAddress.Loopback, _root);
        using var visitor = new HttpClient { BaseAddress = new Uri(session.Address) };
        Assert.False(session.PageOpened);
        var health = await visitor.GetStringAsync("/health");
        Assert.Equal(64, health.Length);
        Assert.False(session.PageOpened);
        visitor.DefaultRequestHeaders.Authorization = new("Bearer", health);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync("/pair", null)).StatusCode);
        visitor.DefaultRequestHeaders.Authorization = null;
        Assert.Contains("手机互传", await visitor.GetStringAsync("/"));
        Assert.True(session.PageOpened);
        Assert.False(session.Paired);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/list")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync("/api/file", new StringContent("wrong"))).StatusCode);
        Assert.Throws<InvalidOperationException>(() => session.OfferText("not paired"));
        using var phone = await Connect(session);
        phone.DefaultRequestHeaders.Add("Origin", "https://example.org");
        Assert.Equal(HttpStatusCode.Forbidden, (await phone.GetAsync("/api/list")).StatusCode);
        phone.DefaultRequestHeaders.Remove("Origin");
        // The embedded listener can reject the Host before invoking our handler.
        // In that case the peer sees EOF, not an HTTP response.
        using var raw = new System.Net.Sockets.TcpClient();
        await raw.ConnectAsync(IPAddress.Loopback, new Uri(session.Address).Port);
        using var stream = raw.GetStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var request = $"GET /api/list HTTP/1.1\r\nHost: example.org\r\nAuthorization: {phone.DefaultRequestHeaders.Authorization}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(request), timeout.Token);
        var reply = await new StreamReader(stream).ReadToEndAsync(timeout.Token);
        Assert.True(reply.Length == 0 || reply.StartsWith("HTTP/1.1 403 ", StringComparison.Ordinal));
        Assert.DoesNotContain("items", reply);
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/api/list")).StatusCode);
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task TwoWayTextFilesAndRevocation()
    {
        await using var session = await NearbySession.StartAsync(IPAddress.Loopback, _root);
        using var phone = await Connect(session);
        var content = new byte[] { 255, 216, 0, 2, 3, 4 };
        for (int i=0; i<2; i++)
        {
            using var file = new ByteArrayContent(content);
            file.Headers.Add("X-Name", Uri.EscapeDataString("../猫咪.jpg"));
            (await phone.PostAsync("/api/file", file)).EnsureSuccessStatusCode();
        }
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(_root, "猫咪 (1).jpg")));
        Assert.Empty(Directory.GetFiles(_root, "*.partial"));
        (await phone.PostAsync("/api/text", new StringContent("一\n二"))).EnsureSuccessStatusCode();
        Assert.Equal("一\n二", session.History.Last().Text);
        session.OfferText("hello");
        session.OfferFile(Path.Combine(_root, "猫咪.jpg"));
        var json = await phone.GetStringAsync("/api/list");
        Assert.DoesNotContain(_root, json);
        using var parsed = JsonDocument.Parse(json);
        var items = parsed.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("hello", items[0].GetProperty("text").GetString());
        var id = items[1].GetProperty("id").GetString()!;
        var url = "/download/" + id;
        using var result = await phone.GetAsync(url);
        Assert.Equal("attachment", result.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(content, await result.Content.ReadAsByteArrayAsync());
        session.Withdraw(id);
        Assert.Equal(HttpStatusCode.NotFound, (await phone.GetAsync(url)).StatusCode);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task EnforceLimitsAndExpiry()
    {
        var clock = new Clock();
        await using var session = await NearbySession.StartAsync(IPAddress.Loopback, _root, clock);
        using var phone = await Connect(session);
        Assert.Equal(HttpStatusCode.BadRequest, (await phone.PostAsync("/api/text", new StringContent(new string('a',10001)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await phone.PostAsync("/api/file", new StringContent("empty name"))).StatusCode);
        for (int i=0;i<100;i++) session.OfferText("item");
        Assert.Throws<InvalidOperationException>(()=>session.OfferText("101"));
        clock.Now = clock.Now.AddMinutes(16);
        Assert.Equal(HttpStatusCode.Gone, (await phone.GetAsync("/api/list")).StatusCode);
        Assert.True(session.Expired);
    }

    [Theory]
    [InlineData("..\\..\\cat.png","cat.png")]
    [InlineData("C:/test/CON.txt","_CON.txt")]
    [InlineData("照片.jpg.exe","照片.jpg.exe.download")]
    [InlineData("月亮:星星.txt","月亮_星星.txt")]
    [InlineData("company.pdf","company.pdf")]
    [InlineData("desktop.ini","desktop.ini.download")]
    public void SafeFileNames(string original, string safe) => Assert.Equal(safe, NearbySession.SafeName(original));

    [Theory]
    [InlineData("0.0.0.0",false)]
    [InlineData("192.168.1.1",true)]
    [InlineData("172.31.10.8",true)]
    [InlineData("172.32.10.8",false)]
    [InlineData("10.1.1.1",true)]
    [InlineData("::",false)]
    public void PrivateAddresses(string ip,bool ok) => Assert.Equal(ok, NearbySession.IsPrivate(IPAddress.Parse(ip)));
}
