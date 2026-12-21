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
    internal string Status { get; private set; } = "仅接收 GitHub 正式版";
    internal bool Busy { get; private set; }
    internal bool Ready => _release != null && _zip != null;
    internal bool Installing { get; private set; }
    internal string ButtonText => Installing ? "准备重启…" : Busy ? "取消" : Ready ? "重启更新" : "检查更新";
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

    private void Report(string text)
    {
        Status = text;
        Changed?.Invoke();
    }

    internal async Task ActAsync(App app)
    {
        if (Installing || app.PreparingRemoval) return;
        if (Busy) { _cancel?.Cancel(); return; }
        if (_release == null || _zip == null) { await CheckAsync(false); return; }
        if (app.TransferInUse) { Report("新版已就绪，请结束互传后再更新"); return; }

        Busy = Installing = true;
        Report($"正在准备 v{_release.Version}，小岛将自动重启…");
        try
        {
            await PocketInstaller.BeginAsync(_release, _zip, () => app.TransferInUse || app.IsExiting);
        }
        catch (Exception ex)
        {
            Busy = Installing = false;
            if (ex is InvalidDataException) { _release = null; _zip = null; }
            Report(ex is InvalidDataException ? ex.Message : ex is UnauthorizedAccessException ?
                "没有写入权限，请把小岛放到可写文件夹" : "暂时无法更新，请检查互传、文件夹权限和磁盘空间");
            return;
        }
        app.SaveSettings();
        app.ExitApplication();
    }

    private async Task CheckAsync(bool automatic = true)
    {
        if (Busy || Ready) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _cancel = cancel;
        _automatic = automatic;
        Busy = true;
        Report("正在检查 GitHub 正式版…");
        try
        {
            var bytes = await PocketRelease.ReadAsync(PocketRelease.Latest, 1024 * 1024, cancel.Token);
            var next = PocketRelease.Parse(Encoding.UTF8.GetString(bytes), Current);
            if (next == null) { Status = $"已是最新版本 · {DateTime.Now:HH:mm} 检查"; return; }
            Report($"正在下载 v{next.Version} · {next.Size / 1048576.0:0.0} MB");
            var zip = await PocketRelease.ReadAsync(next.Url, next.Size, cancel.Token);
            await Task.Run(() =>
            {
                next.Verify(zip);
                PocketFiles.CheckProtocol(zip);
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            _release = next;
            _zip = zip;
            Status = $"v{next.Version} 已校验 · 重启后生效";
        }
        catch (OperationCanceledException) { Status = "已取消或连接超时，可重新检查"; }
        catch (InvalidDataException ex) { Status = ex.Message; }
        catch (HttpRequestException) { Status = "无法获取正式版，请检查 GitHub 连接或稍后重试"; }
        catch (Exception) { Status = "暂时无法检查更新，当前版本可继续使用"; }
        finally
        {
            _cancel = null;
            Busy = _automatic = false;
            Changed?.Invoke();
        }
        if (automatic && Ready) Available?.Invoke(_release!.Version);
    }
}
