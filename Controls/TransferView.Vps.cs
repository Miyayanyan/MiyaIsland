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
    private Border? _presence;
    private CheckBox? _clipSwitch;
    private ProgressBar? _vpsProgress;
    private StackPanel? _vpsFilesPanel, _vpsResultPanel;
    private Button? _vpsUploadButton, _vpsCancelButton;

    private bool LocalPaired => _session is { Paired: true, Expired: false, Listening: true };

    private void OpenLocal()
    {
        _showLocal = true;
        BuildTransfer();
    }

    private void BuildRelayHeader(bool configured)
    {
        var scan = CommandButton("Qr", _session != null ? L10n.T("直传会话", "Direct Session") : L10n.T("扫码直传", "Direct QR"), OpenLocal,
            configured ? "Button.Glass" : "Button.Primary");
        scan.ToolTip = L10n.T("同一 Wi-Fi 下直接收发文件和文字", "Send & receive files or text directly on the same Wi-Fi");
        scan.VerticalAlignment = VerticalAlignment.Center;
        scan.Height = 32;
        var device = new DockPanel();
        device.Children.Add(Badge("Phone"));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _relayHead = Label("", size: 17);
        _relayHead.TextWrapping = TextWrapping.NoWrap;
        _relayHead.TextTrimming = TextTrimming.CharacterEllipsis;
        words.Children.Add(_relayHead);
        var status = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
        _presence = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 6, 0) };
        status.Children.Add(_presence);
        _relayDevices = Label("", "Brush.Ink2", 12);
        status.Children.Add(_relayDevices);
        words.Children.Add(status);
        device.Children.Add(words);
        _body.Children.Add(WithTrailing(device, scan));
    }

    private void BuildClipboard()
    {
        _clipSwitch = new CheckBox
        {
            Style = (Style)FindResource("ToggleSwitch"), Content = Caption("Clipboard", L10n.T("剪贴板同步", "Clipboard Sync")),
            IsChecked = RelayService.Shared.ClipboardEnabled, MinHeight = 34,
            Margin = new Thickness(0, 5, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = L10n.T("同步文字。iPhone 需要打开互传网页操作。", "Syncs text. On iPhone, open the transfer web page.")
        };
        System.Windows.Automation.AutomationProperties.SetName(_clipSwitch, L10n.T("剪贴板同步开关", "Clipboard sync toggle"));
        _clipSwitch.Click += (sender, _) =>
        {
            RelayService.Shared.SetClipboardEnabled(((CheckBox)sender).IsChecked == true);
            RenderRelay();
        };
        _body.Children.Add(_clipSwitch);
        _relayClipboard = Label("", "Brush.Ink2", 12);
        _relayClipboard.Margin = new Thickness(22, 0, 0, 4);
        _body.Children.Add(_relayClipboard);
        _body.Children.Add(ThemeService.Dynamic(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 5) },
            Border.BackgroundProperty, "Brush.Separator"));
    }

    private void RenderRelay()
    {
        if (_relayHead == null || _relayDevices == null || _presence == null) return;
        var relay = RelayService.Shared;
        var online = relay.State == RelayState.Connected;
        var others = relay.Devices
            .Where(d => online && d.Online && !string.Equals(d.Name, relay.Origin, StringComparison.Ordinal))
            .Select(d => d.Name == "phone-web" ? "iPhone" : d.Name).Distinct().ToArray();
        _relayHead.Text = LocalPaired ? L10n.T("已配对的手机", "Paired Phone") : others.Length > 0 ? string.Join(L10n.T("、", ", "), others)
            : _vps == null ? L10n.T("手机互传", "Phone Transfer") : "iPhone";
        _relayDevices.Text = LocalPaired ? L10n.T("局域网直传", "Direct LAN") :
            _vps == null ? L10n.T("同一 Wi-Fi 下扫码连接", "Scan QR on the same Wi-Fi") :
            relay.State == RelayState.Offline ? L10n.T("中转断开，正在重连…", "Relay disconnected, reconnecting…") :
            !online ? L10n.T("正在连接中转服务…", "Connecting to relay…") :
            others.Length > 0 ? L10n.T("在线 · 可发送文件", "Online · Ready to send") :
            !relay.ServerSupportsSync ? L10n.T("中转可用", "Relay ready") : L10n.T("网页未连接 · 可稍后领取", "Phone offline · Can pick up later");
        _presence.SetResourceReference(Border.BackgroundProperty,
            LocalPaired || others.Length > 0 ? "Brush.Success" :
            relay.State == RelayState.Offline ? "Brush.Warning" : "Brush.Ink3");

        if (_relayClipboard == null || _clipSwitch == null) return;
        _clipSwitch.IsChecked = relay.ClipboardEnabled;
        _relayClipboard.Text =
            relay.FingerprintChanged ? L10n.T("服务器证书已变更，请在设置中核实。剪贴板同步已暂停。", "Server certificate changed — verify in Settings. Sync paused.") :
            !relay.ClipboardEnabled ? "" :
            !relay.ServerSupportsSync && online ? L10n.T("更新中转服务后可同步剪贴板", "Update relay server to enable clipboard sync") :
            relay.TlsUnavailable ? L10n.T("加密连接失败，已暂停同步。请检查 8766 端口。", "HTTPS connection failed — check port 8766.") :
            online && !relay.Secure ? L10n.T("当前连接未加密，已暂停同步", "Unencrypted connection — sync paused") :
            online && relay.ClipboardError != null ? L10n.T("同步失败，将自动重试 · ", "Sync failed, retrying · ") + relay.ClipboardError :
            !online && LocalPaired ? L10n.T("等待中转服务连接", "Waiting for relay connection") : "";
        _relayClipboard.Visibility = _relayClipboard.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        _clipSwitch = null;

        var settings = new VpsSettingsService().Load();
        var address = VpsText.NormalizeBase(settings.Address);
        if (!settings.Configured || address == null)
        {
            _vps = null;
            BuildRelayHeader(false);
            RenderRelay();
            var folder = InboxButton();
            folder.Margin = new Thickness(0, 12, 0, 8);
            _body.Children.Add(folder);
            var hint = Label(settings.Configured ? L10n.T("中转地址无效，请在设置中检查。", "Invalid relay URL — check Settings.") :
                L10n.T("想在不同网络间传文件、同步剪贴板？可选配 VPS 中转。", "Want cross-network transfer and clipboard sync? Configure a VPS relay."), "Brush.Ink2", 12);
            hint.Margin = new Thickness(0, 6, 0, 8);
            _body.Children.Add(hint);
            var open = CommandButton("Settings", L10n.T("设置 VPS 中转", "Configure VPS Relay"),
                () => ((App)Application.Current).ShowSettingsPage(7), "Button.Glass");
            open.HorizontalAlignment = HorizontalAlignment.Left;
            _body.Children.Add(open);
            return;
        }
        _vps = RelayService.Shared.Client ?? new VpsClient(address, settings.Token.Trim());

        BuildRelayPanel();
        _vpsTimer.Start();
        _ = PollVpsAsync();
    }

    private void BuildRelayPanel()
    {
        BuildRelayHeader(true);
        var folder = InboxButton();
        folder.Width = 124;
        _vpsUploadButton = CommandButton("Send", L10n.T("发送照片或文件", "Send Photos or Files"), () =>
        {
            // 自动选路，真事真说：手机扫码配对着才有局域网直传，否则 VPS。
            if (_session is { } session && LocalPaired) OfferFiles(session);
            else _ = UploadVpsAsync();
        }, "Button.Primary");
        _vpsUploadButton.ToolTip = LocalPaired ? L10n.T("局域网直传给已配对的手机", "Send directly over LAN to paired phone") : L10n.T("经 VPS 中转发给手机，手机打开页面就能拿", "Send via VPS relay to your phone");
        folder.Height = _vpsUploadButton.Height = 38;
        var actions = WithTrailing(_vpsUploadButton, folder);
        actions.Margin = new Thickness(0, 10, 0, 0);
        _body.Children.Add(actions);

        var progressRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _vpsCancelButton = ActionButton(L10n.T("取消", "Cancel"), () => _vpsCancel?.Cancel(), "Button.Ghost");
        _vpsCancelButton.Height = 24;
        DockPanel.SetDock(_vpsCancelButton, Dock.Right);
        progressRow.Children.Add(_vpsCancelButton);
        _vpsProgress = new ProgressBar { Height = 5, Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(_vpsProgress, L10n.T("传输进度", "Transfer progress"));
        progressRow.Children.Add(_vpsProgress);
        progressRow.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = _vpsProgress });
        _body.Children.Add(progressRow);
        _vpsNoteText = Label("", "Brush.Ink2", 12);
        _vpsNoteText.Margin = new Thickness(0, 4, 0, 0);
        _body.Children.Add(_vpsNoteText);

        _vpsResultPanel = new StackPanel();
        _body.Children.Add(_vpsResultPanel);
        BuildClipboard();

        // —— 分享链接/提取码下载：别人分享来的才用，默认折叠在最下面 ——
        var codeRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed };
        var input = new TextBox { Height = 30, MaxLength = 200 };
        Placeholder.SetText(input, L10n.T("粘贴提取码或下载链接", "Paste pickup code or link"));
        System.Windows.Automation.AutomationProperties.SetName(input, L10n.T("提取码", "Pickup code"));
        var fetch = ActionButton(L10n.T("下载", "Download"), () =>
        {
            var code = VpsText.ExtractCode(input.Text);
            if (code == null) { _vpsNote = L10n.T("这个提取码看着不对，再检查一下。", "That pickup code doesn't look valid."); RenderVpsNote(); return; }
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

        var codeToggle = CommandButton("Key", L10n.T("用提取码下载", "Pickup Code"), () =>
        {
            if (codeRow.Visibility == Visibility.Visible) { codeRow.Visibility = Visibility.Collapsed; return; }
            codeRow.Visibility = Visibility.Visible;
            Dispatcher.InvokeAsync(() =>
            {
                if (!input.IsVisible) return;
                input.Focus();
                input.BringIntoView();
            }, DispatcherPriority.Loaded);
        }, "Button.Ghost");
        codeToggle.Padding = new Thickness(6, 0, 2, 0);
        _body.Children.Add(WithTrailing(Label(L10n.T("中转文件", "Relay Files"), size: 13), codeToggle));
        _body.Children.Add(codeRow);
        _vpsFilesPanel = new StackPanel();
        _body.Children.Add(_vpsFilesPanel);

        RenderRelay();
        RenderVpsNote();
        RenderVpsResult();
        RenderVpsFiles();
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
        catch (Exception) { _vpsError = L10n.T("连不上服务器，稍后再试试。", "Can't reach server — try again later."); }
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
        if (_vpsNoteText != null)
        {
            _vpsNoteText.Text = _vpsNote;
            _vpsNoteText.Visibility = string.IsNullOrEmpty(_vpsNote) ? Visibility.Collapsed : Visibility.Visible;
        }
        if (_vpsProgress != null)
            _vpsProgress.Visibility = _vpsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (_vpsCancelButton != null)
            _vpsCancelButton.Visibility = _vpsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (_vpsUploadButton != null) _vpsUploadButton.IsEnabled = !_vpsBusy;
    }

    // 刚发出去的那份：主角是「手机可领取」，二维码和提取码只是顺手留的
    // 分享后门（手机没开页面、或想发给别人时用），不再摆成必经之路。
    private void RenderVpsResult()
    {
        if (_vpsResultPanel == null) return;
        _vpsResultPanel.Children.Clear();
        if (_vpsLast is not { } file || _vps is not { } client) return;
        var row = new DockPanel();
        row.Children.Add(Qr(client.DownloadUrl(file.Code), 104));
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Label(L10n.T("已上传 · 手机可领取", "Uploaded · Ready for phone"), "Brush.Ink", 15));
        var name = Label($"{file.Name} · {VpsText.FormatBytes(file.Size)}", "Brush.Ink2", 12);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        right.Children.Add(name);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0) };
        var link = ActionButton(L10n.T("复制分享链接", "Copy Share Link"), () => { });
        link.ToolTip = L10n.T("知道链接的人就能下载，24 小时内有效", "Anyone with this link can download within 24h");
        link.Click += (_, _) => Copy(client.DownloadUrl(file.Code), link);
        buttons.Children.Add(link);
        var code = ActionButton(L10n.T("复制提取码", "Copy Code"), () => { }, "Button.Ghost");
        code.Click += (_, _) => Copy(file.Code, code);
        code.Margin = new Thickness(4, 0, 0, 0);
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
        if (_vpsError != null)
        {
            _vpsFilesPanel.Children.Add(Label(L10n.T("文件列表未更新 · ", "List not updated · ") + _vpsError, "Brush.Ink2", 12));
            if (!_vpsListed || _vpsList.Count == 0) return;
        }
        if (!_vpsListed || _vpsList.Count == 0)
        {
            var empty = Caption("Inbox", _vpsListed ? L10n.T("暂无待领取的文件", "No files waiting") : L10n.T("正在查看文件…", "Checking files…"), 12);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Height = 40;
            empty.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Ink3");
            _vpsFilesPanel.Children.Add(empty);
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
                    ? L10n.T("手机发来的 · 正在接收…", "From phone · Receiving…") : L10n.T("手机发来的 · 等待接收（自动）", "From phone · Queued (auto)")
                : item.Direction == "phone" ? L10n.T("手机可领取", "Ready for phone") : L10n.T("中转文件", "Relay file");
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var remove = ActionButton(L10n.T("删除", "Delete"), () => _ = DeleteVpsAsync(item), "Button.Icon");
            remove.Content = Symbol("Trash");
            System.Windows.Automation.AutomationProperties.SetName(remove, L10n.T("删除中转文件 ", "Delete relay file ") + item.Name);
            remove.Padding = new Thickness(0);
            remove.ToolTip = L10n.T("从服务器上删掉", "Delete from server");
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            if (!incoming)
            {
                var share = ActionButton(L10n.T("分享", "Share"), () => { }, "Button.Ghost");
                share.Padding = new Thickness(7, 0, 7, 0);
                share.ToolTip = L10n.T("复制分享链接（知道链接的人就能下载，24 小时内有效）", "Copy share link (valid 24h)");
                share.Click += (_, _) => Copy(client.DownloadUrl(item.Code), share);
                DockPanel.SetDock(share, Dock.Right);
                row.Children.Add(share);
                var download = ActionButton(L10n.T("下载", "Download"), () => _ = DownloadVpsAsync(item.Code, item.Name));
                download.Padding = new Thickness(9, 0, 9, 0);
                DockPanel.SetDock(download, Dock.Right);
                row.Children.Add(download);
            }
            var icon = Symbol("File", 18);
            icon.Margin = new Thickness(0, 0, 8, 0);
            icon.SetResourceReference(IconView.ForegroundProperty, "Brush.Lyric");
            row.Children.Add(icon);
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
        catch (OperationCanceledException) { _vpsNote = L10n.T("已取消。", "Canceled."); }
        catch (Exception ex) { _vpsNote = L10n.T("没成功：", "Failed: ") + ex.Message; }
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
            _vpsNote = L10n.T("还没连上，文件没有发送，也不会自动排队。连上再发，或用扫码直传。", "Not connected — file wasn't sent. Wait for reconnect or use Direct QR.");
            RenderVpsNote();
            return;
        }
        var picker = new Microsoft.Win32.OpenFileDialog { Title = L10n.T("选择上传到 VPS 的文件（最多 200 MB）", "Choose a file to upload to VPS (max 200 MB)") };
        _picking = true;
        try { if (picker.ShowDialog(Owner) != true) return; }
        finally { _picking = false; }
        var path = picker.FileName;
        await RunVpsAsync(L10n.T($"正在上传 {Path.GetFileName(path)}…", $"Uploading {Path.GetFileName(path)}…"), async (client, cancel) =>
        {
            try
            {
                _vpsLast = await client.UploadAsync(path, VpsProgress(), cancel);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _vpsNote = (ex is VpsException ? ex.Message : L10n.T("上传没成功。", "Upload failed.")) +
                    L10n.T(" 文件没发出去，也没有排队，连接恢复后请重新发。", " Please retry once reconnected.");
                return;
            }
            _vpsNote = ""; // The result card shows availability, not a delivery receipt.
            try { await RefreshVpsFilesAsync(client); }
            catch (Exception) { /* 文件已经上去了，列表刷不动不算上传失败 */ }
        });
    }

    private Task DownloadVpsAsync(string code, string? knownName) =>
        RunVpsAsync(L10n.T("正在下载…", "Downloading…"), async (client, cancel) =>
        {
            var saved = await client.DownloadAsync(code, Inbox, knownName, VpsProgress(), cancel);
            _vpsNote = L10n.T($"下好了：下载\\MiyaIsland\\{Path.GetFileName(saved)}", $"Saved: Downloads\\MiyaIsland\\{Path.GetFileName(saved)}");
        });

    private Task DeleteVpsAsync(VpsFile file) =>
        RunVpsAsync(L10n.T("正在删除…", "Deleting…"), async (client, cancel) =>
        {
            await client.DeleteAsync(file.Code, cancel);
            if (_vpsLast?.Code == file.Code) _vpsLast = null;
            _vpsNote = L10n.T("删掉了。", "Deleted.");
            await RefreshVpsFilesAsync(client);
        });
}
