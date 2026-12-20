using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MiyaIsland.Services;
using MiyaIsland.Transfer;
using Path = System.IO.Path;

namespace MiyaIsland.Controls;

// 统一互传页（没有「本地 / VPS」切换了）：后台 RelayService 开机自动连 VPS，
// 这里只画状态。文件自动选路——手机已扫码配对在同一 Wi-Fi 就直传，
// 没配对就走 VPS；扫码页只剩一个小入口，因为配对这件事没法替用户扫。
// 用户选的是设备不是通道：手机发来的后台自动收下，这里只剩「等待接收」
// 一行字；提取码退到分享里。服务器的 CPU/内存/硬盘搬去设置页了，
// 互传页只管设备、连接、剪贴板和文件。
public sealed partial class TransferView
{
    private bool _showLocal, _vpsBusy, _vpsPolling, _vpsListed, _vpsTimerHooked;
    private readonly DispatcherTimer _vpsTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private CancellationTokenSource? _vpsCancel;
    private VpsClient? _vps;
    private string? _vpsError;
    private string _vpsNote = "";
    private VpsFile? _vpsLast;
    private List<VpsFile> _vpsList = [];

    private IslandText? _vpsNoteText;
    private IslandText? _relayHead, _relayDevices, _relayClipboard;
    private ProgressBar? _vpsProgress;
    private StackPanel? _vpsFilesPanel, _vpsResultPanel;
    private Button? _vpsUploadButton, _vpsCancelButton;

    private UIElement LocalBackRow()
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var back = ActionButton("‹ 互传", () => { _showLocal = false; BuildTransfer(); }, "Button.Ghost");
        back.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(back);
        return row;
    }

    private bool LocalPaired => _session is { Paired: true, Expired: false, Listening: true };

    // 顶部：连接状态 / 两台设备 / 剪贴板。文字由 RenderRelay 刷，不重建。
    private void BuildRelayHeader()
    {
        var head = new DockPanel();
        var local = ActionButton(LocalPaired ? "局域网会话" : "扫码直传",
            () => { _showLocal = true; BuildTransfer(); }, "Button.Ghost");
        local.ToolTip = "同一 Wi-Fi 时手机扫一次码，文件就不绕 VPS 了";
        DockPanel.SetDock(local, Dock.Right);
        head.Children.Add(local);
        _relayHead = Label("互传", "Brush.Ink", 16);
        head.Children.Add(_relayHead);
        _body.Children.Add(head);
        _relayDevices = Label("", "Brush.Ink2", 12);
        _relayDevices.Margin = new Thickness(0, 5, 0, 0);
        _body.Children.Add(_relayDevices);

        var clip = new DockPanel { Margin = new Thickness(0, 7, 0, 9) };
        var toggle = ActionButton(RelayService.Shared.ClipboardEnabled ? "已启用" : "已关闭", () =>
        {
            RelayService.Shared.SetClipboardEnabled(!RelayService.Shared.ClipboardEnabled);
            BuildTransfer();
        }, "Button.Ghost");
        System.Windows.Automation.AutomationProperties.SetName(toggle, "剪贴板同步开关");
        DockPanel.SetDock(toggle, Dock.Right);
        clip.Children.Add(toggle);
        _relayClipboard = Label("", "Brush.Ink2", 12);
        clip.Children.Add(_relayClipboard);
        _body.Children.Add(clip);
        RenderRelay();
    }

    private void RenderRelay()
    {
        if (_relayHead == null) return;
        var relay = RelayService.Shared;
        _relayHead.Text = relay.State switch
        {
            RelayState.Connected => "互传  ·  已连接 · 自动" + (relay.Secure ? " · 加密" : ""),
            RelayState.Connecting => "互传  ·  正在连接…",
            RelayState.Offline => "互传  ·  断开了，自动重连中…",
            _ => "互传"
        };
        var others = relay.Devices
            .Where(d => d.Online && !string.Equals(d.Name, relay.Origin, StringComparison.Ordinal))
            .Select(d => d.Name == "phone-web" ? "iPhone（手机页面）" : d.Name).Distinct().ToArray();
        var phone = LocalPaired ? "iPhone · 已配对（局域网）"
            : others.Length > 0 ? string.Join("、", others) + " · 在线"
            : relay.State == RelayState.Connected ? "iPhone · 未在线（打开手机页面后会出现）"
            : "iPhone · 未在线";
        var path = LocalPaired ? "⇌ 文件走局域网直传，不绕服务器"
            : "⇌ 自动选择局域网 / VPS：没扫码配对时走 VPS";
        if (_relayDevices != null)
            _relayDevices.Text = phone + "\n" + path + "\nMiyaIsland · Windows · 本机";
        if (_relayClipboard == null) return;
        // 只说「一段文字 + 时间」，绝不把剪贴板正文画到面板上。
        var last = relay.LastClipboardAt is { } at
            ? $" · 最近同步 一段文字·{at:HH:mm}（{(relay.LastClipboardFromPhone ? "来自手机" : "已发出去")}）"
            : "";
        _relayClipboard.Text = "剪贴板同步  ·  " + (
            !relay.ClipboardEnabled ? "已关闭" :
            relay.FingerprintChanged ? "⚠ 服务器证书变了，已暂停——确认是你重装的，去设置里重新信任" :
            relay.State == RelayState.NotConfigured ? "配了 VPS 后自动开始" :
            !relay.ServerSupportsSync && relay.State == RelayState.Connected ? "服务器还是旧版，更新中转服务后可用" :
            relay.TlsUnavailable ? "加密通道没通（检查 8766 端口），明文不传剪贴板" :
            relay.State == RelayState.Connected && !relay.Secure ? "当前是 http，明文不传剪贴板" :
            relay.State == RelayState.Connected && relay.ClipboardError != null
                ? "同步出错：" + relay.ClipboardError + "（会自动重试）" :
            relay.State == RelayState.Connected ? "已启用" + last +
                (relay.LastClipboardCheck is { } check ? $" · 上次检查 {check:HH:mm:ss}" : "") :
            "等连接好了自动开始");
    }

    private void BuildUnified()
    {
        _vpsTimer.Stop();
        if (!_vpsTimerHooked)
        {
            _vpsTimerHooked = true;
            _vpsTimer.Tick += (_, _) => { if (VpsOnScreen()) _ = PollVpsAsync(); };
        }
        _relayHead = _relayDevices = _relayClipboard = null;
        _vpsNoteText = null;
        _vpsProgress = null;
        _vpsFilesPanel = _vpsResultPanel = null;
        _vpsUploadButton = _vpsCancelButton = null;
        BuildRelayHeader();

        var settings = new VpsSettingsService().Load();
        var address = VpsText.NormalizeBase(settings.Address);
        if (!settings.Configured || address == null)
        {
            _vps = null;
            _body.Children.Add(Label("还没连接 VPS", "Brush.Ink", 16));
            var hint = Label(settings.Configured
                ? "设置里的服务器地址看着不太对，改成像 http://1.2.3.4:8765 这样再回来。"
                : "在服务器上装好中转服务，把地址和令牌填进设置，之后开机自动连：剪贴板自己同步，文件不用选路。现在也可以先用右上角的扫码直传（同一 Wi-Fi）。",
                "Brush.Ink2", 13);
            hint.Margin = new Thickness(0, 5, 0, 10);
            _body.Children.Add(hint);
            var open = ActionButton("打开 VPS 设置",
                () => ((App)Application.Current).ShowSettingsPage(7), "Button.Primary");
            open.HorizontalAlignment = HorizontalAlignment.Left;
            _body.Children.Add(open);
            return;
        }
        _vps = RelayService.Shared.Client ?? new VpsClient(address, settings.Token.Trim());

        // 服务器状态卡（CPU/内存/硬盘）在设置 · VPS 中转里，不占互传页。

        // —— 发送 / 刷新 ——
        var actions = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var folder = ActionButton("文件夹", () => OpenDirectory(Inbox), "Button.Ghost");
        DockPanel.SetDock(folder, Dock.Right);
        actions.Children.Add(folder);
        var refresh = ActionButton("刷新", () => _ = PollVpsAsync(), "Button.Ghost");
        DockPanel.SetDock(refresh, Dock.Right);
        actions.Children.Add(refresh);
        _vpsUploadButton = ActionButton("发送照片或文件", () =>
        {
            // 自动选路，真事真说：手机扫码配对着才有局域网直传，否则 VPS。
            if (_session is { } session && LocalPaired) OfferFiles(session);
            else _ = UploadVpsAsync();
        }, "Button.Primary");
        _vpsUploadButton.ToolTip = LocalPaired ? "局域网直传给已配对的手机" : "经 VPS 中转发给手机，手机打开页面就能拿";
        _vpsUploadButton.HorizontalAlignment = HorizontalAlignment.Left;
        actions.Children.Add(_vpsUploadButton);
        _body.Children.Add(actions);

        var progressRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _vpsCancelButton = ActionButton("取消", () => _vpsCancel?.Cancel(), "Button.Ghost");
        _vpsCancelButton.Height = 24;
        DockPanel.SetDock(_vpsCancelButton, Dock.Right);
        progressRow.Children.Add(_vpsCancelButton);
        _vpsProgress = new ProgressBar { Height = 5, Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(_vpsProgress, "传输进度");
        progressRow.Children.Add(_vpsProgress);
        _body.Children.Add(progressRow);
        _vpsNoteText = Label("", "Brush.Ink2", 12);
        _vpsNoteText.Margin = new Thickness(0, 4, 0, 0);
        _body.Children.Add(_vpsNoteText);

        _vpsResultPanel = new StackPanel();
        _body.Children.Add(_vpsResultPanel);

        // —— 分享链接/提取码下载（别人分享来的；自己手机发来的不用走这里） ——
        var codeRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var input = new TextBox { Height = 30, MaxLength = 200 };
        Placeholder.SetText(input, "粘贴提取码或下载链接");
        System.Windows.Automation.AutomationProperties.SetName(input, "提取码");
        var fetch = ActionButton("下载", () =>
        {
            var code = VpsText.ExtractCode(input.Text);
            if (code == null) { _vpsNote = "这个提取码看着不对，再检查一下。"; RenderVpsNote(); return; }
            input.Clear();
            _ = DownloadVpsAsync(code, null);
        });
        fetch.Margin = new Thickness(6, 0, 0, 0);
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            fetch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        };
        DockPanel.SetDock(fetch, Dock.Right);
        codeRow.Children.Add(fetch);
        codeRow.Children.Add(input);
        _body.Children.Add(codeRow);

        var caption = Label("文件 · 手机发来的会自动收下   ·   单个最多 200 MB · 24 小时后自动消失", "Brush.Ink2", 12);
        caption.Margin = new Thickness(0, 10, 0, 2);
        _body.Children.Add(caption);
        _vpsFilesPanel = new StackPanel { Margin = new Thickness(0, 0, 4, 4) };
        _body.Children.Add(_vpsFilesPanel);

        RenderRelay();
        RenderVpsNote();
        RenderVpsResult();
        RenderVpsFiles();
        _vpsTimer.Start();
        _ = PollVpsAsync();
    }

    // 展开内容收起时 IsHitTestVisible 会被关掉；顺着祖先查一遍，
    // 保证只有真正在屏幕上时才轮询，不用 MainWindow 额外通知。
    private bool VpsOnScreen()
    {
        if (_closed || _showLocal || !IsVisible) return false;
        DependencyObject? node = this;
        while (node != null)
        {
            if (node is UIElement element && !element.IsHitTestVisible) return false;
            node = VisualTreeHelper.GetParent(node);
        }
        return true;
    }

    // 页面在屏幕上时每 5 秒对一次：连接/剪贴板文字读后台状态，文件列表
    // 重新拉——自动接收收掉的、手机刚发来的，不用等用户点刷新才变。
    // 正在手动传文件时不动列表，免得按钮在手底下换掉。
    private async Task PollVpsAsync()
    {
        if (_vps is not { } client || _vpsPolling) return;
        _vpsPolling = true;
        try
        {
            _vps = RelayService.Shared.Client ?? client;
            client = _vps;
            _vpsError = RelayService.Shared.State == RelayState.Offline
                ? RelayService.Shared.Error : null;
            if (!_vpsBusy) await RefreshVpsFilesAsync(client);
        }
        catch (VpsException ex) { _vpsError = ex.Message; }
        catch (Exception) { _vpsError = "连不上服务器，稍后再试试。"; }
        finally { _vpsPolling = false; }
        if (_closed || _showLocal) return;
        RenderRelay();
        if (!_vpsBusy) RenderVpsFiles();
    }

    private async Task RefreshVpsFilesAsync(VpsClient client)
    {
        _vpsList = await client.FilesAsync();
        _vpsListed = true;
    }

    private void RenderVpsNote()
    {
        if (_vpsNoteText != null) _vpsNoteText.Text = _vpsNote;
        if (_vpsProgress != null)
            _vpsProgress.Visibility = _vpsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (_vpsCancelButton != null)
            _vpsCancelButton.Visibility = _vpsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (_vpsUploadButton != null) _vpsUploadButton.IsEnabled = !_vpsBusy;
    }

    // 刚发出去的那份：主角是「已发给手机」，二维码和提取码只是顺手留的
    // 分享后门（手机没开页面、或想发给别人时用），不再摆成必经之路。
    private void RenderVpsResult()
    {
        if (_vpsResultPanel == null) return;
        _vpsResultPanel.Children.Clear();
        if (_vpsLast is not { } file || _vps is not { } client) return;
        var row = new DockPanel();
        row.Children.Add(Qr(client.DownloadUrl(file.Code), 104));
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Label("已发给手机", "Brush.Ink", 15));
        var name = Label($"{file.Name} · {VpsText.FormatBytes(file.Size)}", "Brush.Ink2", 12);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        right.Children.Add(name);
        right.Children.Add(Label("手机打开页面就能拿；扫码或分享链接也行", "Brush.Ink2", 11));
        right.Children.Add(Label($"提取码 {file.Code}", "Brush.Ink3", 11));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0) };
        var link = ActionButton("复制分享链接", () => { });
        link.ToolTip = "知道链接的人就能下载，24 小时内有效";
        link.Click += (_, _) => Copy(client.DownloadUrl(file.Code), link);
        buttons.Children.Add(link);
        var code = ActionButton("复制提取码", () => { }, "Button.Ghost");
        code.Click += (_, _) => Copy(file.Code, code);
        buttons.Children.Add(code);
        right.Children.Add(buttons);
        row.Children.Add(right);
        var plate = ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10), Margin = new Thickness(0, 8, 0, 0), Child = row },
            Border.BackgroundProperty, "Brush.Control");
        _vpsResultPanel.Children.Add(plate);
    }

    private void RenderVpsFiles()
    {
        if (_vpsFilesPanel == null || _vps is not { } client) return;
        _vpsFilesPanel.Children.Clear();
        if (!_vpsListed)
        {
            _vpsFilesPanel.Children.Add(Label(
                _vpsError ?? "正在看看服务器上有什么…", "Brush.Ink2", 12));
            return;
        }
        if (_vpsList.Count == 0)
        {
            _vpsFilesPanel.Children.Add(Label(
                "还没有文件。手机发来的会自动收进接收文件夹；这里发的会等手机来拿。",
                "Brush.Ink2", 12));
            return;
        }
        foreach (var file in _vpsList)
        {
            var item = file;
            // 说人话的方向：发给电脑的后台正在/等着自动收，不给「下载」按钮
            // 免得和自动接收抢同一份文件；没方向的老文件保持中性，手动处理照旧。
            var incoming = item.Direction == "pc";
            var state = incoming
                ? RelayService.Shared.ReceivingCode == item.Code
                    ? "手机发来的 · 正在接收…" : "手机发来的 · 等待接收（自动）"
                : item.Direction == "phone" ? "已发给手机" : "中转文件";
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var remove = ActionButton("删", () => _ = DeleteVpsAsync(item), "Button.Ghost");
            remove.Padding = new Thickness(7, 0, 7, 0);
            remove.ToolTip = "从服务器上删掉";
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            if (!incoming)
            {
                var share = ActionButton("分享", () => { }, "Button.Ghost");
                share.Padding = new Thickness(7, 0, 7, 0);
                share.ToolTip = "复制分享链接（知道链接的人就能下载，24 小时内有效）";
                share.Click += (_, _) => Copy(client.DownloadUrl(item.Code), share);
                DockPanel.SetDock(share, Dock.Right);
                row.Children.Add(share);
                var download = ActionButton("下载", () => _ = DownloadVpsAsync(item.Code, item.Name));
                download.Padding = new Thickness(9, 0, 9, 0);
                DockPanel.SetDock(download, Dock.Right);
                row.Children.Add(download);
            }
            var words = new StackPanel { Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center };
            var name = Label(item.Name, "Brush.Ink", 13);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(name);
            var expiry = VpsText.FormatExpiry(item.ExpiresUnix, DateTimeOffset.Now);
            words.Children.Add(Label(
                $"{state} · {VpsText.FormatBytes(item.Size)}" +
                (expiry.Length > 0 ? $" · {expiry}" : ""),
                "Brush.Ink3", 11));
            row.Children.Add(words);
            _vpsFilesPanel.Children.Add(row);
        }
    }

    private Progress<double> VpsProgress() => new(value =>
    {
        if (_vpsProgress != null) _vpsProgress.Value = value;
    });

    private async Task RunVpsAsync(string doing, Func<VpsClient, CancellationToken, Task> work)
    {
        if (_vps is not { } client || _vpsBusy) return;
        _vpsBusy = true;
        _vpsNote = doing;
        if (_vpsProgress != null) _vpsProgress.Value = 0;
        RenderVpsNote();
        using var cancel = new CancellationTokenSource();
        _vpsCancel = cancel;
        try { await work(client, cancel.Token); }
        catch (VpsException ex) { _vpsNote = ex.Message; }
        catch (OperationCanceledException) { _vpsNote = "已取消。"; }
        catch (Exception ex) { _vpsNote = "没成功：" + ex.Message; }
        finally
        {
            _vpsBusy = false;
            if (_vpsCancel == cancel) _vpsCancel = null;
        }
        if (_closed) return;
        RenderVpsNote();
        RenderVpsResult();
        RenderVpsFiles();
    }

    private async Task UploadVpsAsync()
    {
        if (_vpsBusy) return;
        if (RelayService.Shared.State != RelayState.Connected)
        {
            // 没有离线队列这回事，就别装作有：不收文件、不排队。
            _vpsNote = "VPS 现在没连上——文件没有发送，也不会自动排队。等上面显示已连接再发，或用扫码直传。";
            RenderVpsNote();
            return;
        }
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "选择上传到 VPS 的文件（最多 200 MB）" };
        _picking = true;
        try { if (picker.ShowDialog(Owner) != true) return; }
        finally { _picking = false; }
        var path = picker.FileName;
        await RunVpsAsync($"正在上传 {Path.GetFileName(path)}…", async (client, cancel) =>
        {
            try
            {
                _vpsLast = await client.UploadAsync(path, VpsProgress(), cancel);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _vpsNote = (ex is VpsException ? ex.Message : "上传没成功。") +
                    " 文件没发出去，也没有排队，连接恢复后请重新发。";
                return;
            }
            _vpsNote = "已发给手机，24 小时内有效。";
            try { await RefreshVpsFilesAsync(client); }
            catch (Exception) { /* 文件已经上去了，列表刷不动不算上传失败 */ }
        });
    }

    private Task DownloadVpsAsync(string code, string? knownName) =>
        RunVpsAsync("正在下载…", async (client, cancel) =>
        {
            var saved = await client.DownloadAsync(code, Inbox, knownName, VpsProgress(), cancel);
            _vpsNote = $"下好了：下载\\MiyaIsland\\{Path.GetFileName(saved)}";
        });

    private Task DeleteVpsAsync(VpsFile file) =>
        RunVpsAsync("正在删除…", async (client, cancel) =>
        {
            await client.DeleteAsync(file.Code, cancel);
            if (_vpsLast?.Code == file.Code) _vpsLast = null;
            _vpsNote = "删掉了。";
            await RefreshVpsFilesAsync(client);
        });
}
