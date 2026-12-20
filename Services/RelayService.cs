using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using MiyaIsland.Transfer;

namespace MiyaIsland.Services;

// 互传的后台大脑：配了 VPS 就开机自动连、断了自动重连，
// 不用谁去点「连接」。面板只读这里的状态来画。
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
    public event Action? Changed;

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
                Error = ex is VpsException ? ex.Message : "连不上服务器，正在自动重连。";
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
            if (attempted) failures = ok ? 0 : failures + 1;
            if (failures >= 3) throw new VpsException("连不上服务器，正在自动重连。");
            Notify();
            if (!await WaitAsync(2, stop)) return;
            tick++;
            var now = new VpsSettingsService().Load();
            ApplyClipboardEnabled(now.ClipboardSync);
            if (Signature(now) != signature) return; // 地址/令牌/证书信任变了，重连
        }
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
