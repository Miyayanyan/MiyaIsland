using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using EmbedIO;
using EmbedIO.Actions;
using System.Net.Sockets;
using System.Text.Json;

namespace MiyaIsland.Transfer;

internal sealed record Parcel(string Id, string? Name, long Size, string? Text, bool FromPhone);

internal enum LocalCheck { Checking, Passed, NoReply, UnexpectedReply }

// Only explicitly offered files get a capability URL. Local paths never enter the JSON.
internal sealed class NearbySession : IAsyncDisposable
{
    public const long MaxFile = 512L * 1024 * 1024;
    public const int MaxText = 10000;
    private const long MaxIncoming = 2L * 1024 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly List<Parcel> _history = [];
    private readonly Dictionary<string, FileInfo> _downloads = [];
    private readonly string _pair = Secret(), _access = Secret();
    private readonly string _folder;
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeProvider _clock;
    private long _received;
    private bool _busy;
    private readonly string _health = Secret();
    private volatile bool _paired, _pageOpened;
    public bool PageOpened => _pageOpened;
    private volatile LocalCheck _check;
    public LocalCheck Check => _check;
    public bool Listening => !Expired && _running is { IsCompleted: false } &&
        _server.State == WebServerState.Listening;
    private int _closed;
    private int _revision;
    public int Revision => Volatile.Read(ref _revision);
    public bool Paired => _paired;
    public bool Busy { get { lock (_gate) return _busy; } }
    public Parcel[] History { get { lock (_gate) return _history.ToArray(); } }
    public DateTimeOffset Until { get; }
    public bool Expired => _stop.IsCancellationRequested || _clock.GetUtcNow() >= Until;
    public string Address { get; private set; } = "";
    public string Link => Address + "/#" + _pair;

    private readonly WebServer _server;
    private readonly string _html;
    private Task? _running;
    private readonly SemaphoreSlim _requests = new(16);

    private static string Secret()
    {
        var key = new byte[32];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(key);
        return BitConverter.ToString(key).Replace("-", "");
    }

    public static bool IsPrivate(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [192, 168, _, _] or [172, >=16 and <=31, _, _];

    public static async Task<NearbySession> StartAsync(IPAddress address, string folder, TimeProvider? clock = null,
        Func<Task<LocalCheck>>? probe = null)
    {
        if (!IsPrivate(address) && !address.Equals(IPAddress.Loopback))
            throw new ArgumentException(Services.L10n.T("请选择家庭局域网地址。", "Choose a local network address."));
        var session = new NearbySession(address, folder, clock ?? TimeProvider.System);
        try
        {
            session._running = Task.Run(() => session._server.RunAsync(session._stop.Token));
            for (int i = 0; i < 150; ++i)
            {
                if (session._running.IsCompleted) { await session._running; break; }
                if (session._server.State == WebServerState.Listening)
                {
                    // A phone and a PC calling its own LAN address take different routes.
                    // Do not block a working listener (or display a QR before it is listening).
                    _ = Task.Run(() => session.RunCheckAsync(probe));
                    return session;
                }
                await Task.Delay(25).ConfigureAwait(false);
            }
            throw new IOException(Services.L10n.T("无法连接此网卡，请刷新网络后重试。", "Could not bind to this network adapter. Refresh networks and retry."));
        }
        catch { await session.DisposeAsync(); throw; }
    }

    // Request the selected numeric address directly. No proxy, redirects, cookies or pair secret.
    // This checks only this PC. A remote client still needs a route and inbound permission.
    private async Task RunCheckAsync(Func<Task<LocalCheck>>? probe)
    {
        try { _check = await (probe?.Invoke() ?? VerifyListenerAsync()).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _check = LocalCheck.NoReply;
            System.Diagnostics.Trace.TraceWarning("Local transfer check: " + ex.GetType().Name);
        }
    }

    private async Task<LocalCheck> VerifyListenerAsync()
    {
        var endpoint = new Uri(Address);
        var address = IPAddress.Parse(endpoint.Host);
        using var client = new TcpClient(new IPEndPoint(address, 0));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var registration = timeout.Token.Register(client.Close);
        try
        {
            await client.ConnectAsync(address, endpoint.Port).ConfigureAwait(false);
            using var stream = client.GetStream();
            var request = Encoding.ASCII.GetBytes($"GET /health HTTP/1.1\r\nHost: {endpoint.Authority}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request, 0, request.Length, timeout.Token).ConfigureAwait(false);
            var buffer = new byte[4096];
            int total = 0;
            while (total < buffer.Length)
            {
                int count = await stream.ReadAsync(buffer, total, buffer.Length - total, timeout.Token).ConfigureAwait(false);
                if (count == 0) break;
                total += count;
                var response = Encoding.ASCII.GetString(buffer, 0, total);
                if ((response.StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal) ||
                     response.StartsWith("HTTP/1.0 200 ", StringComparison.Ordinal)) &&
                    response.EndsWith("\r\n\r\n" + _health, StringComparison.Ordinal)) return LocalCheck.Passed;
            }
            return total > 0 ? LocalCheck.UnexpectedReply : LocalCheck.NoReply;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return LocalCheck.NoReply;
        }
    }

    private NearbySession(IPAddress address, string folder, TimeProvider clock)
    {
        _folder = folder;
        _clock = clock;
        Until = clock.GetUtcNow().AddMinutes(15);
        _stop.CancelAfter(TimeSpan.FromMinutes(15));
        var probe = new TcpListener(address, 0);
        try
        {
            probe.Start();
            Address = "http://" + probe.LocalEndpoint;
        }
        finally { probe.Stop(); }
        using var resource = typeof(NearbySession).Assembly.GetManifestResourceStream("MiyaIsland.Phone.html")!;
        using var reader = new StreamReader(resource);
        _html = reader.ReadToEnd();
        // Avoid recording phone download capabilities in process logs.
        Swan.Logging.Logger.NoLogging();
        _server = new WebServer(HttpListenerMode.EmbedIO, Address + "/");
        _server.WithModule(new ActionModule(Handle));
    }

    private async Task Handle(IHttpContext ctx)
    {
        var res = ctx.Response;
        res.KeepAlive = false;
        res.Headers["Cache-Control"] = "no-store";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Content-Security-Policy"] = "default-src 'none'; connect-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
        if (!_requests.Wait(0)) { res.StatusCode = 503; return; }
        try
        {
            var req = ctx.Request;
            if (Expired) { res.StatusCode = 410; return; }
            var origin = req.Headers["Origin"];
            var local = ctx.LocalEndPoint;
            var ip = local.Address.IsIPv4MappedToIPv6 ? local.Address.MapToIPv4() : local.Address;
            if ("http://" + req.Headers["Host"] != Address || $"http://{ip}:{local.Port}" != Address ||
                (origin != null && origin != Address)) { res.StatusCode = 403; return; }
            if (req.Headers["Transfer-Encoding"] != null || req.Headers["Content-Encoding"] != null)
            { res.StatusCode = 400; return; }
            var path = req.Url.AbsolutePath;
            var bearer = req.Headers["Authorization"];
            if (path.StartsWith("/api/", StringComparison.Ordinal) && (!_paired || bearer != "Bearer " + _access))
            { res.StatusCode = 401; return; }
            if (req.HttpMethod == "GET")
            {
                if (path == "/health") await Reply(res, _health);
                else if (path == "/")
                {
                    _pageOpened = true;
                    await Reply(res, _html, "text/html");
                }
                else if (path == "/api/list")
                {
                    var revision = Revision;
                    var same = req.QueryString["since"] == revision.ToString();
                    var items = same ? null : History.Where(p => !p.FromPhone)
                        .Select(p => new { id = p.Id, name = p.Name, size = p.Size, text = p.Text });
                    await Reply(res, JsonSerializer.Serialize(new {
                        remaining = Math.Max(0, (int)(Until - _clock.GetUtcNow()).TotalSeconds), revision, items
                    }), "application/json");
                }
                else if (path.StartsWith("/download/", StringComparison.Ordinal)) await Download(res, path.Substring(10));
                else res.StatusCode = 404;
                return;
            }
            if (req.HttpMethod != "POST") { res.StatusCode = 405; return; }
            switch (path)
            {
                case "/pair":
                    lock (_gate)
                    {
                        if (_paired || bearer != "Bearer " + _pair) { res.StatusCode = 401; return; }
                        _paired = true;
                    }
                    await Reply(res, _access);
                    return;
                case "/api/text":
                    if (req.ContentLength64 is < 1 or > MaxText * 4) { res.StatusCode = 413; return; }
                    using (var buf = new MemoryStream())
                    {
                        await CopyExact(req.InputStream, buf, req.ContentLength64);
                        OfferText(Encoding.UTF8.GetString(buf.ToArray()), true);
                        await Reply(res, "OK");
                    }
                    return;
                case "/api/file":
                    await ReceiveFile(req, res);
                    return;
                default: res.StatusCode = 404; return;
            }
        }
        catch (ArgumentException) { res.StatusCode = 400; }
        catch (InvalidOperationException) { res.StatusCode = 409; }
        catch (OperationCanceledException) { res.StatusCode = 410; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { res.StatusCode = 507; }
        finally { _requests.Release(); }
    }

    private async Task Reply(IHttpResponse res, string text, string type = "text/plain")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        res.ContentType = type + "; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes, 0, bytes.Length, _stop.Token);
    }

    private async Task CopyExact(Stream from, Stream to, long length)
    {
        byte[] bytes = new byte[(int)Math.Min(length, 81920)];
        while (length > 0)
        {
            _stop.Token.ThrowIfCancellationRequested();
            var n = await from.ReadAsync(bytes, 0, (int)Math.Min(bytes.Length, length), _stop.Token);
            if (n == 0) throw new EndOfStreamException();
            await to.WriteAsync(bytes, 0, n, _stop.Token);
            length -= n;
        }
    }

    private async Task Download(IHttpResponse res, string id)
    {
        FileInfo? file;
        lock (_gate) _downloads.TryGetValue(id, out file);
        if (file == null) { res.StatusCode = 404; return; }
        using var source = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if (source.Length != file.Length || File.GetLastWriteTimeUtc(file.FullName) != file.LastWriteTimeUtc)
        { res.StatusCode = 409; return; }
        res.Headers["Content-Disposition"] = "attachment; filename*=UTF-8''" + Uri.EscapeDataString(file.Name);
        res.ContentType = "application/octet-stream";
        res.ContentLength64 = file.Length;
        await CopyExact(source, res.OutputStream, file.Length);
    }

    private void CheckRoom()
    {
        if (Expired || !_paired) throw new InvalidOperationException(Services.L10n.T("请重新扫码连接。", "Scan the QR code again to reconnect."));
        if (_history.Count >= 100) throw new InvalidOperationException(Services.L10n.T("已达到 100 条，请重新连接。", "Reached the 100-item limit. Start a new session."));
    }

    public void OfferText(string text, bool fromPhone = false)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText) throw new ArgumentException(Services.L10n.T("请输入 1 至 10000 个字符。", "Enter between 1 and 10,000 characters."));
        lock (_gate)
        {
            CheckRoom();
            _history.Add(new(Secret(), null, 0, text, fromPhone));
            _revision++;
        }
    }

    public void OfferFile(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > MaxFile) throw new IOException(Services.L10n.T("文件不存在或超过 512 MB。", "File not found or exceeds 512 MB."));
        lock (_gate)
        {
            CheckRoom();
            var id = Secret();
            _downloads.Add(id, file);
            _history.Add(new(id, file.Name, file.Length, null, false));
            _revision++;
        }
    }

    public void Withdraw(string id)
    {
        lock (_gate)
        {
            _downloads.Remove(id);
            _history.RemoveAll(p => !p.FromPhone && p.Id == id);
            _revision++;
        }
    }

    internal static string SafeName(string value)
    {
        var name = value.Replace('\\', '/').Split('/').Last();
        name = new string(name.Select(c => char.IsControl(c) || "<>:\"|?*".Contains(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '_' : c).ToArray()).Trim(' ', '.');
        if (name.Length is 0 or > 160) throw new ArgumentException();
        var stem = name.Split('.')[0].Trim().ToUpperInvariant();
        if (stem is "CON" or "AUX" or "NUL" or "PRN" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3])))
            name = "_" + name;
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".lnk" or ".url" or ".scf" or ".exe" or ".bat" or ".cmd" or ".msi" or ".hta" or ".js"
            or ".vbs" or ".ps1" or ".scr" or ".reg" or ".com" or ".pif" or ".dll" or ".cpl"
            or ".wsf" or ".inf" or ".application" or ".search-ms" or ".library-ms" => name + ".download",
            _ when name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) => name + ".download",
            _ => name
        };
    }

    private async Task ReceiveFile(IHttpRequest req, IHttpResponse res)
    {
        var size = req.ContentLength64;
        if (size is < 0 or > MaxFile) { res.StatusCode = 413; return; }
        var name = SafeName(Uri.UnescapeDataString(req.Headers["X-Name"] ?? ""));
        lock (_gate)
        {
            if (_busy || _history.Count >= 100 || _received + size > MaxIncoming) { res.StatusCode = 409; return; }
            _busy = true;
        }
        var temp = Path.Combine(_folder, "." + Secret() + ".partial");
        var finalName = name;
        try
        {
            Directory.CreateDirectory(_folder);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await CopyExact(req.InputStream, output, size);
            lock (_gate)
            {
                CheckRoom();
                for (int i = 1; ; i++)
                {
                    var dest = Path.Combine(_folder, finalName);
                    try { File.Move(temp, dest); break; }
                    catch (IOException) when (i <= 999 && File.Exists(dest))
                    { finalName = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}"; }
                }
                _received += size;
                _revision++;
                _history.Add(new(Secret(), finalName, size, null, true));
            }
            await Reply(res, finalName);
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            lock (_gate) _busy = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _stop.Cancel();
        try
        {
            if (_running != null) await _running.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally { _server.Dispose(); _stop.Dispose(); }
    }
}
