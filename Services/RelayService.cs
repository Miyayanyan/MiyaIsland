using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using MiyaIsland.Transfer;

namespace MiyaIsland.Services;

// 互传的后台大脑：配了 VPS 就开机自动连、断了自动重连，
// 不用谁去点「连接」。面板只读这里的状态来画。
// 手机发给电脑的文件（direction=pc）也在这里自动收下：用户选的是
// 设备，不是通道——没人该去抄提取码收自己手机发来的文件。
//
// 安全口径（有意为之）：
// - 剪贴板只走加密通道：用户填的 https，或 TOFU 钉住指纹的自签 https。
//   只有 http 时剪贴板同步直接不跑——复制的东西里有密码，不能明文上路。
// - 状态/文件可以回落 http（和改造前一样），但证书指纹变了绝不悄悄接受：
//   剪贴板停、面板亮警告，要重新信任得用户去设置里明确点。
public enum RelayState { NotConfigured, Connecting, Connected, Offline }

public sealed class RelayService
{
    public static RelayService Shared { get; } = new();

    public RelayState State { get; private set; } = RelayState.NotConfigured;
    public bool Secure { get; private set; }
    public bool FingerprintChanged { get; private set; }
    public bool TlsUnavailable { get; private set; }
    public bool ClipboardEnabled { get; private set; } = true;
    public bool ServerSupportsSync { get; private set; }
    public VpsStatus? Status { get; private set; }
    public VpsClient? Client { get; private set; }
    public List<VpsDevice> Devices { get; private set; } = [];
    public string? Error { get; private set; }
    public DateTimeOffset? LastClipboardAt { get; private set; }
    public bool LastClipboardFromPhone { get; private set; }
    public string? ClipboardError { get; private set; }
    public DateTimeOffset? LastClipboardCheck { get; private set; }
    public string Origin { get; } = Environment.MachineName;
    // 正在自动接收的那个文件的提取码（没在收就是 null），互传页拿它画「正在接收」。
    public string? ReceivingCode { get; private set; }
    public event Action? Changed;
    // 一轮自动接收收完了（参数是给小岛收起态的一句话，多个文件合并成一条）。
    // 在 UI 线程上发；MainWindow 接到就走和别的提醒一样的 ShowCompact。
    public event Action<string>? FilesReceived;

    // 接收文件夹的唯一出处：局域网扫码直传、VPS 手动下载、自动接收全落这里，
    // 用户不用记文件是哪条路来的。放在 Services 层，面板（Controls）反过来
    // 引用它，不让后台服务去依赖某个面板类。
    internal static string Inbox => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads", "MiyaIsland");

    private Dispatcher? _ui;
    private CancellationTokenSource? _stop;
    private DispatcherTimer? _clipboardWatch;
    private uint _clipboardSequence;
    private string _lastHash = "";
    private long _clipboardSeq;
    private bool _clipboardBaselined;
    private string? _pendingText;
    private string _pendingHash = "";
    private int _clipboardEpoch;
    private DateTimeOffset _pendingAt;
    private HttpClient? _pinnedHttp;
    private string _pinnedFor = "";
    // 自动接收的账本（只在内存里）：_receivedCodes 是这个进程里绝不再下载的
    // （已落盘的 + 服务器说已经没了的），_unackedCodes 是落了盘但送达确认
    // 没发成的，下轮只补确认、不重下。两个集合只有自动接收任务自己碰，
    // 而它同一时刻最多跑一个（_pulling 守门），所以不用上锁。
    private readonly HashSet<string> _receivedCodes = [];
    private readonly HashSet<string> _unackedCodes = [];
    private int _pulling;

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    public void Start(Dispatcher ui)
    {
        if (_stop != null) return;
        _ui = ui;
        _stop = new CancellationTokenSource();
        // 开机前剪贴板里已有的东西不上传：先记下序号，只认之后的变化。
        _clipboardSequence = GetClipboardSequenceNumber();
        // 不挂 AddClipboardFormatListener 的隐藏窗口：每秒看一次序号，
        // 没变就连剪贴板都不碰，变了才读。简单、不抢、不打扰别的软件。
        _clipboardWatch = new DispatcherTimer(DispatcherPriority.Normal, ui)
            { Interval = TimeSpan.FromSeconds(1) };
        _clipboardWatch.Tick += (_, _) => WatchClipboard();
        _clipboardWatch.Start();
        _ = Task.Run(() => RunAsync(_stop.Token));
    }

    public void Stop()
    {
        _clipboardWatch?.Stop();
        _stop?.Cancel();
        _stop = null;
    }

    public void SetClipboardEnabled(bool enabled)
    {
        var service = new VpsSettingsService();
        var settings = service.Load();
        settings.ClipboardSync = enabled;
        try { service.Save(settings); } catch (Exception) { /* 盘写不了就先记在内存里 */ }
        ApplyClipboardEnabled(enabled);
        Notify();
    }

    // 开关的唯一入口：关掉时把还没发出去的那一段当场扔掉并换一代号，
    // 正在路上/刚醒来的同步回合看到代号变了就停手——重新打开后
    // 绝不补传关掉前或关着时复制的内容。打开时对齐剪贴板序号同理。
    private void ApplyClipboardEnabled(bool enabled)
    {
        if (ClipboardEnabled == enabled) return;
        ClipboardEnabled = enabled;
        _pendingText = null;
        _pendingHash = "";
        _clipboardEpoch++;
        _clipboardSequence = GetClipboardSequenceNumber();
    }

    private void Notify() => _ui?.BeginInvoke(new Action(() => Changed?.Invoke()));

    private void WatchClipboard()
    {
        var sequence = GetClipboardSequenceNumber();
        if (sequence == _clipboardSequence) return;
        if (!ClipboardEnabled) { _clipboardSequence = sequence; return; }
        string text;
        try
        {
            // 密码管理器标记了「别监视」的内容，碰都不碰。
            var formats = Clipboard.GetDataObject()?.GetFormats() ?? [];
            if (formats.Contains("ExcludeClipboardContentFromMonitorProcessing"))
            { _clipboardSequence = sequence; return; }
            if (!Clipboard.ContainsText()) { _clipboardSequence = sequence; return; }
            text = Clipboard.GetText();
        }
        catch (Exception) { return; } // 被别的软件占着：序号先不推进，下一秒重试，别把这次复制丢了
        _clipboardSequence = sequence;
        if (string.IsNullOrEmpty(text) || text.Length > VpsText.MaxClipboardChars) return;
        var hash = VpsText.ClipboardHash(text);
        if (hash == _lastHash) return; // 自己刚贴进去的 / 刚发过的，别绕圈
        _pendingText = text;
        _pendingHash = hash;
        _pendingAt = DateTimeOffset.Now;
    }

    private static string Signature(VpsSettings s) =>
        s.Address.Trim() + "\n" + s.Token.Trim() + "\n" + s.PinnedFingerprint + "\n" + s.PinnedFor;

    private async Task RunAsync(CancellationToken stop)
    {
        var backoff = 2;
        while (!stop.IsCancellationRequested)
        {
            var settings = new VpsSettingsService().Load();
            ApplyClipboardEnabled(settings.ClipboardSync);
            var address = VpsText.NormalizeBase(settings.Address);
            if (!settings.Configured || address == null)
            {
                State = RelayState.NotConfigured;
                Client = null; Status = null; Secure = false; Devices = [];
                Notify();
                if (!await WaitAsync(8, stop)) return;
                continue;
            }
            try
            {
                State = RelayState.Connecting;
                Notify();
                await SessionAsync(settings, address, stop).ConfigureAwait(false);
                backoff = 2; // 设置变了正常退出，马上按新设置连
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                State = RelayState.Offline;
                Error = ex is VpsException ? ex.Message : L10n.T("连不上服务器，正在自动重连。", "Server unreachable. Reconnecting…");
                Notify();
                if (!await WaitAsync(backoff, stop)) return;
                backoff = Math.Min(30, backoff * 2);
            }
        }
    }

    private static async Task<bool> WaitAsync(int seconds, CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), stop).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private async Task SessionAsync(VpsSettings settings, string address, CancellationToken stop)
    {
        var token = settings.Token.Trim();
        var plain = new VpsClient(address, token);
        VpsInfo? info = null;
        try { info = await plain.InfoAsync(stop).ConfigureAwait(false); }
        catch (VpsException) { /* 老服务器没 /api/info：状态和文件照常，同步不跑 */ }
        ServerSupportsSync = info is { Version: >= 2 };
        FingerprintChanged = false;
        TlsUnavailable = false;
        Secure = false;
        var client = plain;

        if (VpsText.IsHttps(address))
        {
            Secure = true; // 用户自己填的 https，走系统证书校验
        }
        else if (info != null && VpsText.TlsBase(address, info.TlsPort) is { } tlsBase &&
                 VpsText.NormalizeFingerprint(info.TlsFingerprint) is { } fingerprint)
        {
            var pinned = settings.PinnedFor == address
                ? VpsText.NormalizeFingerprint(settings.PinnedFingerprint) : null;
            if (pinned != null && pinned != fingerprint)
            {
                FingerprintChanged = true; // 停剪贴板、亮警告；状态/文件仍走 http
            }
            else
            {
                if (pinned == null)
                {
                    // TOFU：第一次见到就记住。先存盘再用，免得崩了又忘。
                    settings.PinnedFingerprint = fingerprint;
                    settings.PinnedFor = address;
                    try { new VpsSettingsService().Save(settings); } catch (Exception) { }
                }
                if (_pinnedHttp == null || _pinnedFor != fingerprint)
                {
                    _pinnedHttp = VpsClient.CreatePinnedHttpClient(fingerprint);
                    _pinnedFor = fingerprint;
                }
                var secure = new VpsClient(tlsBase, token, _pinnedHttp, publicBase: address);
                try
                {
                    Status = await secure.StatusAsync(stop).ConfigureAwait(false);
                    client = secure;
                    Secure = true;
                }
                catch (Exception) when (!stop.IsCancellationRequested)
                {
                    // TLS 端口没通（防火墙等）：状态/文件回落 http，剪贴板不跑。
                    Secure = false;
                    TlsUnavailable = true;
                }
            }
        }

        Client = client;
        Status = await client.StatusAsync(stop).ConfigureAwait(false);
        State = RelayState.Connected;
        Error = null;
        Notify();

        var signature = Signature(settings);
        var tick = 0;
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            // 真机教训：服务器每回都关连接，每次请求都要重新 TLS 握手，
            // 偶尔慢一次/抖一次很正常。以前任一请求失败就把整个会话掐了
            // 重连+退避，用户看到的就是「刚连上又断开」、剪贴板永远轮不到。
            // 现在每件事单独兜底：剪贴板失败只记诊断下轮重试，
            // 连续三轮什么都不通才算真的断线。
            var ok = false;
            var attempted = false;
            if (ServerSupportsSync && tick % 5 == 0)
            {
                attempted = true;
                try
                {
                    await client.HeartbeatAsync(Origin, "windows", stop).ConfigureAwait(false);
                    Devices = await client.DevicesAsync(stop).ConfigureAwait(false);
                    ok = true;
                }
                catch (Exception) when (!stop.IsCancellationRequested) { }
            }
            if (tick > 0 && tick % 3 == 0)
            {
                attempted = true;
                try { Status = await client.StatusAsync(stop).ConfigureAwait(false); ok = true; }
                catch (Exception) when (!stop.IsCancellationRequested) { }
            }
            if (ClipboardEnabled && Secure && ServerSupportsSync)
            {
                attempted = true;
                try
                {
                    await SyncClipboardAsync(client, stop).ConfigureAwait(false);
                    ClipboardError = null;
                    ok = true;
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    ClipboardError = ex is VpsException ? ex.Message : ex.GetType().Name;
                }
            }
            // 自动接收手机发来的文件：每两轮看一次列表（约 4 秒——服务器每回都
            // 关连接，一次请求就是一次 TLS 握手，没必要跟剪贴板一样勤）。
            // 第 0 轮就看，所以开机/重连后挂在中转上的文件会自己排空。
            // 放在后台任务里跑、失败不计入断线账：下个大文件不能把剪贴板
            // 堵住，列表偶尔抖一次也不能把整个会话掐了（同上，真机教训）。
            // 不看 ServerSupportsSync / Secure：老服务器的文件没有方向，
            // 自然一个都不收；文件回落 http 和手动下载是同一个口径。
            if (tick % 2 == 0) StartPull(client, stop);
            if (attempted) failures = ok ? 0 : failures + 1;
            if (failures >= 3) throw new VpsException(L10n.T("连不上服务器，正在自动重连。", "Server unreachable. Reconnecting…"));
            Notify();
            if (!await WaitAsync(2, stop)) return;
            tick++;
            var now = new VpsSettingsService().Load();
            ApplyClipboardEnabled(now.ClipboardSync);
            if (Signature(now) != signature) return; // 地址/令牌/证书信任变了，重连
        }
    }

    private void StartPull(VpsClient client, CancellationToken stop)
    {
        // 同一时刻最多一轮：大文件还在下的时候，后面的轮次直接跳过，
        // 不并发、不排队——收完下一轮自然会把新到的也带上。
        if (Interlocked.CompareExchange(ref _pulling, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try { await PullFilesAsync(client, stop).ConfigureAwait(false); }
            catch (Exception) { /* 列表没拉成/正在退出：这轮作罢，会话和剪贴板不受影响 */ }
            finally { ReceivingCode = null; Interlocked.Exchange(ref _pulling, 0); }
        });
    }

    // 排空一轮中转上发给电脑的文件。红线：只碰 direction 明确是 "pc" 的。
    // "phone" 是小岛自己发给手机的（收回来再删掉，手机就什么都拿不到了），
    // null/其它是老服务器或没带方向的不明文件——都不自动下载、不自动删除。
    private async Task PullFilesAsync(VpsClient client, CancellationToken stop)
    {
        var files = await client.FilesAsync(stop).ConfigureAwait(false);
        var received = new List<string>();
        foreach (var file in files)
        {
            if (file.Direction != "pc" || string.IsNullOrEmpty(file.Code)) continue;
            // 设置变了/重连换了客户端：旧会话的这一轮就此停手，新的会重新看。
            if (stop.IsCancellationRequested || Client != client) break;
            if (_receivedCodes.Contains(file.Code))
            {
                // 已落盘、只差送达确认的：补确认，绝不重下。
                if (_unackedCodes.Contains(file.Code))
                    await AckAsync(client, file.Code, stop).ConfigureAwait(false);
                continue;
            }
            string saved;
            ReceivingCode = file.Code;
            Notify();
            try
            {
                saved = await client.DownloadAsync(file.Code, Inbox, file.Name, cancel: stop)
                    .ConfigureAwait(false);
            }
            catch (VpsException ex) when (ex.StatusCode == 404)
            {
                _receivedCodes.Add(file.Code); // 服务器上已经没了，别每轮再问
                continue;
            }
            catch (Exception) when (!stop.IsCancellationRequested)
            {
                continue; // 这轮没下成（断线/盘满…）：不记账，下轮重试，也不挡后面的
            }
            finally { ReceivingCode = null; Notify(); }
            // 先记账再确认：确认失败也绝不把同一份文件再下一遍。
            _receivedCodes.Add(file.Code);
            _unackedCodes.Add(file.Code);
            received.Add(Path.GetFileName(saved));
            await AckAsync(client, file.Code, stop).ConfigureAwait(false);
        }
        if (received.Count == 0) return;
        // 一轮一条提醒：手机连发五张照片，小岛不该闪五次。
        var words = received.Count == 1
            ? L10n.T($"收到文件 · {received[0]}", $"Received · {received[0]}")
            : L10n.T($"收到 {received.Count} 个文件", $"Received {received.Count} files");
        _ui?.BeginInvoke(new Action(() => FilesReceived?.Invoke(words)));
        Notify();
    }

    private async Task AckAsync(VpsClient client, string code, CancellationToken stop)
    {
        try
        {
            await client.AckDeliveredAsync(code, stop).ConfigureAwait(false);
            _unackedCodes.Remove(code);
        }
        catch (Exception) when (!stop.IsCancellationRequested)
        { /* 留在账上：文件还在列表里的话，下轮只补确认 */ }
    }

    private async Task SyncClipboardAsync(VpsClient client, CancellationToken stop)
    {
        var epoch = _clipboardEpoch;
        bool Current() => ClipboardEnabled && epoch == _clipboardEpoch;
        if (!Current()) return;
        LastClipboardCheck = DateTimeOffset.Now;
        // 不只靠每秒的计时器（UI 忙时可能被饿着）：每轮同步前在 UI 线程
        // 再看一眼剪贴板序号，刚复制的这轮就能发。
        _ui?.Invoke(new Action(WatchClipboard));
        if (!_clipboardBaselined)
        {
            // 第一次对齐序号：服务器上的旧文字不盖用户现在的剪贴板；
            // 但最近 10 分钟内手机刚发来的要收——真机上就是小岛刚启动/
            // 重连时手机发了文字，被「首次对齐」整段吞掉，再也收不到。
            var first = await client.ClipboardAsync(0, stop).ConfigureAwait(false);
            _clipboardBaselined = true;
            var recent = first.Ts > 0 &&
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() - first.Ts < 600;
            if (!recent || string.IsNullOrEmpty(first.Text) ||
                string.Equals(first.Origin, Origin, StringComparison.Ordinal))
            {
                _clipboardSeq = Math.Max(_clipboardSeq, first.Seq);
                if (_pendingText == null) return;
            }
            // recent 的手机文字：序号先不推进，下面正常拉取流程会贴上。
            else _clipboardSeq = Math.Max(0, first.Seq - 1);
        }
        // 断线时复制的只留 10 分钟：几小时后重连不该把早忘了的一段发出去。
        if (_pendingText != null && DateTimeOffset.Now - _pendingAt > TimeSpan.FromMinutes(10))
        { _pendingText = null; _pendingHash = ""; }
        if (Current() && _pendingText is { } text && _pendingHash != _lastHash)
        {
            var hash = _pendingHash;
            var seq = await client.PostClipboardAsync(text, Origin, hash, stop)
                .ConfigureAwait(false);
            if (!Current()) return; // 发送途中被关掉：不再记账、不再拉远端
            _lastHash = hash;
            if (_pendingHash == hash) { _pendingText = null; _pendingHash = ""; }
            if (seq > 0) _clipboardSeq = Math.Max(_clipboardSeq, seq);
            LastClipboardAt = DateTimeOffset.Now;
            LastClipboardFromPhone = false;
        }
        if (!Current()) return;
        var remote = await client.ClipboardAsync(_clipboardSeq, stop).ConfigureAwait(false);
        if (!Current()) return; // 关掉之后到的远端文字也不贴
        if (remote.Unchanged || string.IsNullOrEmpty(remote.Text) ||
            string.Equals(remote.Origin, Origin, StringComparison.Ordinal))
        {
            if (remote.Seq > 0) _clipboardSeq = Math.Max(_clipboardSeq, remote.Seq);
            return;
        }
        var remoteHash = VpsText.NormalizeFingerprint(remote.Hash) ?? VpsText.ClipboardHash(remote.Text!);
        if (remoteHash == _lastHash || remote.Text!.Length > VpsText.MaxClipboardChars)
        {
            if (remote.Seq > 0) _clipboardSeq = Math.Max(_clipboardSeq, remote.Seq);
            return;
        }
        var applied = false;
        _ui?.Invoke(() =>
        {
            if (!Current()) return;
            try
            {
                _lastHash = remoteHash; // 先记账再贴，监视器看到变化也不会回传
                Clipboard.SetText(remote.Text);
                _clipboardSequence = GetClipboardSequenceNumber();
                applied = true;
            }
            catch (Exception) { _lastHash = ""; }
        });
        if (!applied) return; // 被占着：序号不推进，下一轮再贴，别丢
        if (remote.Seq > 0) _clipboardSeq = Math.Max(_clipboardSeq, remote.Seq);
        LastClipboardAt = DateTimeOffset.Now;
        LastClipboardFromPhone = true;
    }
}
