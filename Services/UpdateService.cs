using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace MiyaIsland.Services;

// UI-thread state, shared by the tray and any settings windows. A verified download stays
// in memory only until restart. Never close the app without an explicit restart click.
internal sealed class UpdateService
{
    internal static readonly Version Current = new(typeof(UpdateService).Assembly.GetName().Version!.ToString(3));
    internal static readonly UpdateService Shared = new();
    internal event Action? Changed;
    internal event Action<Version>? Available;
    private Func<string> _status = () => L10n.T("仅接收 GitHub 正式版", "Official GitHub releases only");
    internal string Status => _status();
    internal bool Busy { get; private set; }
    internal bool Ready => _release != null && _zip != null;
    internal bool Installing { get; private set; }
    internal string ButtonText => Installing ? L10n.T("准备重启…", "Restarting…") : Busy ? L10n.T("取消", "Cancel") : Ready ? L10n.T("重启更新", "Restart to Update") : L10n.T("检查更新", "Check Updates");
    private PocketRelease? _release;
    private byte[]? _zip;
    private CancellationTokenSource? _cancel;
    private bool _automatic;
    private readonly DispatcherTimer _timer = new();

    internal UpdateService()
    {
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(12);
            if (!Busy && !Ready) _ = CheckAsync();
        };
    }

    internal void Schedule(bool enabled)
    {
        _timer.Stop();
        if (!enabled || Ready) return;
        _timer.Interval = TimeSpan.FromSeconds(20);
        _timer.Start();
    }

    internal void Disable()
    {
        Schedule(false);
        if (_automatic) _cancel?.Cancel();
    }

    internal void Stop() { _timer.Stop(); _cancel?.Cancel(); }

    private void Report(Func<string> text)
    {
        _status = text;
        Changed?.Invoke();
    }

    private bool _userCanceled;

    internal async Task ActAsync(App app)
    {
        if (Installing || app.PreparingRemoval) return;
        if (Busy) { _userCanceled = true; _cancel?.Cancel(); return; }
        if (_release == null || _zip == null) { await CheckAsync(false); return; }
        if (app.TransferInUse) { Report(() => L10n.T("新版已就绪，请结束互传后再更新", "Update ready — finish active transfer first")); return; }

        Busy = Installing = true;
        var ver = _release.Version;
        Report(() => L10n.T($"正在准备 v{ver}，小岛将自动重启…", $"Preparing v{ver} — Miya Island will restart…"));
        try
        {
            await PocketInstaller.BeginAsync(_release, _zip, () => app.TransferInUse || app.IsExiting);
        }
        catch (Exception ex)
        {
            Busy = Installing = false;
            if (ex is InvalidDataException) { _release = null; _zip = null; }
            Report(ex is InvalidDataException ? () => ex.Message : ex is UnauthorizedAccessException ?
                () => L10n.T("没有写入权限，请把小岛放到可写文件夹", "No write permission — move Miya Island to a writable folder") :
                () => L10n.T("暂时无法更新，请检查互传、文件夹权限和磁盘空间", "Unable to update right now. Check transfers, folder permissions, and disk space."));
            return;
        }
        app.SaveSettings();
        app.ExitApplication();
    }

    private async Task CheckAsync(bool automatic = true)
    {
        if (Busy || Ready) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _cancel = cancel;
        _automatic = automatic;
        _userCanceled = false;
        Busy = true;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        int lastPercent = 0;
        bool downloadingAsset = false;
        Report(() => L10n.T("正在检查 GitHub 正式版…", "Checking GitHub releases…"));
        try
        {
            var bytes = await PocketRelease.ReadAsync(PocketRelease.Latest, 1024 * 1024, cancel.Token);
            var next = PocketRelease.Parse(Encoding.UTF8.GetString(bytes), Current);
            if (next == null) { var time = DateTime.Now.ToString("HH:mm"); _status = () => L10n.T($"已是最新版本 · {time} 检查", $"Up to date · checked {time}"); return; }
            downloadingAsset = true;
            var totalMb = next.Size / 1048576.0;
            Report(() => L10n.T($"正在下载 v{next.Version} · 0.0 / {totalMb:0.0} MB", $"Downloading v{next.Version} · 0.0 / {totalMb:0.0} MB"));
            var zip = await PocketRelease.ReadAsync(next.Url, next.Size, cancel.Token, progress =>
            {
                int pct = progress.Total > 0 ? (int)Math.Min(100, Math.Round(progress.Received * 100.0 / progress.Total)) : 0;
                lastPercent = pct;
                double recvMb = progress.Received / 1048576.0;
                string speed = progress.BytesPerSecond >= 1024 * 1024
                    ? $"{progress.BytesPerSecond / 1048576.0:0.0} MB/s"
                    : progress.BytesPerSecond >= 1024
                        ? $"{progress.BytesPerSecond / 1024.0:0} KB/s"
                        : "";
                void UpdateUi()
                {
                    if (!Busy) return;
                    if (progress.Resuming)
                        Report(() => L10n.T($"网络波动，正在断点续传 v{next.Version} ({pct}%)…", $"Connection paused, resuming v{next.Version} ({pct}%)…"));
                    else if (progress.Attempt > 1 && progress.Received == 0)
                        Report(() => L10n.T($"正在重试下载 v{next.Version}（第 {progress.Attempt} 次）…", $"Retrying v{next.Version} (attempt {progress.Attempt})…"));
                    else
                    {
                        var tail = speed.Length > 0 ? $" · {speed}" : "";
                        Report(() => L10n.T($"正在下载 v{next.Version} · {recvMb:0.0} / {totalMb:0.0} MB ({pct}%){tail}", $"Downloading v{next.Version} · {recvMb:0.0} / {totalMb:0.0} MB ({pct}%){tail}"));
                    }
                }
                if (dispatcher is not null) _ = dispatcher.BeginInvoke(new Action(UpdateUi));
                else UpdateUi();
            }, allowResume: true);
            await Task.Run(() =>
            {
                next.Verify(zip);
                PocketFiles.CheckProtocol(zip);
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            _release = next;
            _zip = zip;
            _status = () => L10n.T($"v{next.Version} 已校验 · 重启后生效", $"v{next.Version} verified · restart to apply");
        }
        catch (OperationCanceledException)
        {
            if (_userCanceled)
                _status = () => L10n.T("已取消检查更新", "Update check canceled");
            else
                _status = () => L10n.T(
                    downloadingAsset && lastPercent > 0 ? $"下载超时（已完成 {lastPercent}%），可重试或点右侧打开下载页" : "连接 GitHub 超时，可重试或点右侧打开下载页",
                    downloadingAsset && lastPercent > 0 ? $"Download timed out ({lastPercent}%) — retry or open release page" : "Timed out connecting to GitHub — retry or open release page");
        }
        catch (TimeoutException)
        {
            _status = () => L10n.T(
                downloadingAsset && lastPercent > 0 ? $"下载长时间无响应（已完成 {lastPercent}%），可重试或点右侧打开下载页" : "连接 GitHub 超时，可重试或点右侧打开下载页",
                downloadingAsset && lastPercent > 0 ? $"Download stalled ({lastPercent}%) — retry or open release page" : "Timed out connecting to GitHub — retry or open release page");
        }
        catch (InvalidDataException ex) { _status = () => ex.Message; }
        catch (HttpRequestException) { _status = () => L10n.T("无法获取正式版，请检查 GitHub 连接或点右侧打开下载页", "Couldn't reach GitHub — check connection or open release page"); }
        catch (Exception) { _status = () => L10n.T("暂时无法检查更新，当前版本可继续使用", "Couldn't check for updates right now"); }
        finally
        {
            _cancel = null;
            Busy = _automatic = _userCanceled = false;
            Changed?.Invoke();
        }
        if (automatic && Ready) Available?.Invoke(_release!.Version);
    }
}
