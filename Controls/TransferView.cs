using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiyaIsland.Transfer;
using QRCoder;

using MiyaIsland.Services;

namespace MiyaIsland.Controls;

public sealed partial class TransferView : Grid
{
    // 接收文件夹在 RelayService 那边定义（自动接收也要用），这里只转发，
    // 局域网、手动下载、自动接收永远是同一个文件夹。
    internal static string Inbox => RelayService.Inbox;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private NearbySession? _session;
    private bool _starting, _closed;
    private string _draft = "", _message = "";
    private IslandText? _status, _check;
    private int _generation;
    private readonly StackPanel _body = new();
    private readonly ScrollViewer _scroll;
    private Window Owner => Window.GetWindow(this)!;
    private bool _showHelp;
    private bool _networkOpen;
    private bool _picking;
    public bool HoldOpen => _starting || _session != null || _networkOpen || _picking || _vpsBusy;
    public event Action<bool>? SessionChanged;

    public TransferView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        _scroll = new ScrollViewer
        {
            Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        SetRow(_scroll, 1);
        Children.Add(_scroll);
    }

    public void Visit()
    {
        // 统一互传页每次进来都重建，读后台 RelayService 的最新状态。
        if (!_showLocal) { BuildTransfer(); return; }
        if (_session == null || _status == null) BuildTransfer();
        else UpdateTransfer();
    }

    public void ApplyLanguage()
    {
        if (!_closed && IsVisible && !_vpsBusy && !_starting) BuildTransfer();
    }

    private IslandText Label(string text, string ink = "Brush.Ink", double size = 14) =>
        ThemeService.Dynamic(new IslandText { Text = text, TextWrapping = TextWrapping.Wrap,
            FontSize = size, VerticalAlignment = VerticalAlignment.Center }, Control.ForegroundProperty, ink);

    private Button ActionButton(string text, Action action, string key = "Button.Glass")
    {
        var button = new Button { Style = (Style)FindResource(key), Content = text,
            Height = 30, Padding = new Thickness(10,0,10,0) };
        button.Click += (_,_) => action();
        return button;
    }
    private static IconView Symbol(string name, double size = 16)
    {
        var icon = new IconView { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(IconView.DataProperty, "Icon." + name);
        return icon;
    }

    // Inherit the template's ink, including the dark foreground of the pastel primary button.
    private static StackPanel Caption(string symbol, string text, double size = 13)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Symbol(symbol));
        row.Children.Add(new IslandText { Text = text, FontSize = size,
            Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private Button CommandButton(string icon, string text, Action action, string style = "Button.Glass")
    {
        var button = ActionButton(text, action, style);
        button.Content = Caption(icon, text, style == "Button.Primary" ? 14 : 13);
        button.Padding = new Thickness(9, 0, 9, 0);
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        if (style == "Button.Primary")
            button.SetResourceReference(Control.BackgroundProperty, "Brush.TransferSend");
        return button;
    }

    private Button InboxButton() => CommandButton("Folder", L10n.T("接收文件夹", "Received Files"), () => OpenDirectory(Inbox));

    private static DockPanel WithTrailing(UIElement main, FrameworkElement end, double gap = 8)
    {
        var row = new DockPanel();
        end.Margin = new Thickness(gap, 0, 0, 0);
        DockPanel.SetDock(end, Dock.Right);
        row.Children.Add(end);
        row.Children.Add(main);
        return row;
    }

    private static Border Badge(string icon)
    {
        var symbol = Symbol(icon, 26);
        symbol.SetResourceReference(IconView.ForegroundProperty, "Brush.MediaPlayInk");
        var badge = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(14),
            Child = symbol, Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(105, 255, 255, 255)) };
        badge.SetResourceReference(Border.BackgroundProperty, "Brush.TransferBadge");
        return badge;
    }

    private StackPanel? _items;
    private bool _connected;
    private int _shownRevision = -1;

    private void OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(Owner, ex.Message, L10n.T("打开文件夹", "Open Folder")); }
    }

    private void Copy(string text, Button button)
    {
        try { Clipboard.SetText(text); button.Content = L10n.T("已复制", "Copied"); }
        catch (Exception) { button.Content = L10n.T("重试复制", "Retry"); }
    }

    private static Image Qr(string link, double size = 147)
    {
        using var data = QRCodeGenerator.GenerateQrCode(link, QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        using var bytes = new MemoryStream(code.GetGraphic(8));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = bytes;
        bitmap.EndInit();
        bitmap.Freeze();
        var image = new Image { Width = size, Height = size, Source = bitmap, Margin = new Thickness(0, 1, 14, 0) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        return image;
    }

    private LocalNetwork? _binding;
    private bool _watching;
    private readonly DispatcherTimer _networkDelay = new() { Interval = TimeSpan.FromMilliseconds(650) };

    private void WatchNetwork()
    {
        if (_watching) return;
        try
        {
            NetworkChange.NetworkAddressChanged += AddressChanged;
            _networkDelay.Tick += RefreshNetwork;
            _watching = true;
        }
        catch (NetworkInformationException) { /* Refresh manually or when starting. */ }
    }

    private void AddressChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            _networkDelay.Stop();
            _networkDelay.Start();
        });
    }

    private void RefreshNetwork(object? sender, EventArgs e)
    {
        _networkDelay.Stop();
        if (_closed || _starting) return;
        if (_session != null && _binding != null)
        {
            if (!StillAvailable(_binding))
                _ = StopTransfer(L10n.T("网络已切换，请重新开启并扫码。", "Network changed. Restart and scan again."));
        }
        else if (IsVisible && _showLocal) BuildTransfer();
    }

    private static bool StillAvailable(LocalNetwork chosen)
    {
        try { return LocalNetwork.Scan().Any(chosen.SameBinding); }
        catch (NetworkInformationException) { return false; }
    }

    private void BuildNetworkChoice()
    {
        WatchNetwork();
        LocalNetwork[] networks = [];
        try { networks = LocalNetwork.Scan(); }
        catch (NetworkInformationException) { _message = L10n.T("暂时无法读取网络，请刷新。", "Unable to read networks. Refresh to try again."); }
        var automatic = LocalNetwork.Automatic(networks);
        var info = new DockPanel { Margin = new Thickness(0, 4, 0, 10) };
        info.Children.Add(Badge("Wifi"));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Label(L10n.T("连接同一个 Wi-Fi", "Use the Same Wi-Fi"), size: 15));
        words.Children.Add(Label(L10n.T("用手机相机扫码，直传照片、文件和文字", "Scan with your phone camera to transfer files and text"), "Brush.Ink2", 12));
        info.Children.Add(words);
        _body.Children.Add(info);
        var net = new DockPanel();
        var refresh = CommandButton("Refresh", L10n.T("刷新", "Refresh"), () => { _message = ""; BuildTransfer(); });
        refresh.Margin = new Thickness(8, 0, 0, 0);
        refresh.IsEnabled = !_starting;
        DockPanel.SetDock(refresh, Dock.Right);
        net.Children.Add(refresh);
        var list = new ComboBox
        {
            Height = 30, ItemsSource = networks.Select(n => n.Label).ToArray(), SelectedIndex = automatic == null ? -1 : 0,
            IsEnabled = !_starting && networks.Length > 0, VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(list, L10n.T("互传网络", "Network"));
        list.DropDownOpened += (_,_) => _networkOpen = true;
        list.DropDownClosed += (_,_) => _networkOpen = false;
        var start = CommandButton("Qr", _starting ? L10n.T("正在启动…", "Starting…") : L10n.T("生成二维码  ·  15 分钟", "Show QR · 15 min"), () =>
        {
            if (list.SelectedIndex >= 0) _ = StartTransfer(networks[list.SelectedIndex]);
        }, "Button.Primary");
        start.IsEnabled = !_starting && automatic != null;
        start.Height = 38;
        start.Margin = new Thickness(0, 10, 0, 6);
        list.SelectionChanged += (_,_) => start.IsEnabled = !_starting && list.SelectedIndex >= 0;
        if (networks.Length == 0)
            net.Children.Add(Label(L10n.T("请连接家庭 Wi-Fi 后刷新", "Connect to Wi-Fi, then refresh"), "Brush.Ink2"));
        else
        {
            net.Children.Add(list);
            if (automatic == null) _body.Children.Add(Label(L10n.T("请选择家庭网络", "Select a private network"), "Brush.Lyric", 12));
        }
        _body.Children.Add(net);
        if (_message.Length > 0) _body.Children.Add(Label(_message, "Brush.Lyric", 13));
        if (networks.Length != 0) _body.Children.Add(start);
        var privacy = Label(L10n.T("仅限一台手机 · 局域网明文传输，请勿在公共网络使用", "Single phone · Unencrypted local transfer over HTTP. Avoid public Wi-Fi."), "Brush.Ink2", 12);
        privacy.TextAlignment = TextAlignment.Center;
        privacy.Margin = new Thickness(0, 2, 0, 0);
        _body.Children.Add(privacy);
        if (_message.Length > 0 && list.SelectedIndex >= 0) AddHelp(networks[list.SelectedIndex]);
    }

    private void BuildTransfer()
    {
        if (_closed) return;
        while (Children.Count > 1) Children.RemoveAt(1);
        _body.Children.Clear();
        _networkOpen = false;
        _scroll.ScrollToTop();
        _items = null;
        _status = _check = null;
        _shownRevision = -1;
        _connected = _session?.Paired == true;
        if (!_showLocal) { BuildUnified(); return; }
        _vpsTimer.Stop();
        var back = CommandButton("Back", L10n.T("扫码直传", "QR Transfer"), () => { _showLocal = false; BuildTransfer(); }, "Button.Ghost");
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.Padding = new Thickness(0, 0, 6, 0);
        back.ToolTip = L10n.T("返回互传", "Back");
        System.Windows.Automation.AutomationProperties.SetName(back, L10n.T("返回互传", "Back"));
        if (_session is not { } session)
        {
            _body.Children.Add(WithTrailing(back, InboxButton()));
            BuildNetworkChoice();
            return;
        }

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        back.Content = Symbol("Back", 19);
        back.Width = 28;
        back.Padding = new Thickness(0);
        top.Children.Add(back);
        var stop = ActionButton(L10n.T("结束互传", "End Session"), () => _ = StopTransfer(L10n.T("已结束互传。", "Session ended.")));
        DockPanel.SetDock(stop, Dock.Right);
        top.Children.Add(stop);
        _status = Label("", "Brush.Ink", 13);
        top.Children.Add(_status);
        Children.Add(top);
        if (!_connected)
        {
            var row = new DockPanel();
            row.Children.Add(Qr(session.Link, 138));
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(Label(L10n.T("用手机相机扫码", "Scan with Phone Camera"), "Brush.Ink", 15));
            var address = Label(session.Address, "Brush.Ink2", 12);
            address.Margin = new Thickness(0,4,0,4);
            right.Children.Add(address);
            _check = Label("", "Brush.Ink2", 12);
            right.Children.Add(_check);
            var copy = ActionButton(L10n.T("复制配对链接", "Copy Link"), () => { });
            copy.Margin = new Thickness(0,7,0,4);
            copy.Click += (_, _) => Copy(session.Link, copy);
            right.Children.Add(copy);
            right.Children.Add(Label(L10n.T("二维码和链接请勿转发", "Do not share this QR code or link"), "Brush.Ink3", 12));
            row.Children.Add(right);
            _body.Children.Add(row);
            AddHelp(_binding!);
        }
        else
        {
            var sendFile = CommandButton("Send", L10n.T("发送照片或文件", "Send Files"), () => OfferFiles(session), "Button.Primary");
            var folder = InboxButton();
            folder.Height = sendFile.Height = 38;
            folder.Width = L10n.IsEnglish ? 140 : 124;
            _body.Children.Add(WithTrailing(sendFile, folder));
            var sendRow = new DockPanel { Margin = new Thickness(0,7,0,6) };
            var input = new TextBox { MaxLength = NearbySession.MaxText, Text = _draft, Height = 42, AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8,4,8,4), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Center };
            Placeholder.SetText(input, L10n.T("输入或粘贴文字", "Enter Text"));
            var send = ActionButton(L10n.T("发送", "Send"), () =>
            {
                try { session.OfferText(input.Text); input.Clear(); UpdateTransfer(); }
                catch (Exception ex) { MessageBox.Show(Owner, ex.Message, L10n.T("发送文字", "Send Text")); }
            });
            send.Margin = new Thickness(6,0,0,0);
            send.IsEnabled = !string.IsNullOrWhiteSpace(_draft);
            input.TextChanged += (_, _) => { _draft = input.Text; send.IsEnabled = !string.IsNullOrWhiteSpace(_draft); };
            DockPanel.SetDock(send, Dock.Right);
            sendRow.Children.Add(send);
            sendRow.Children.Add(input);
            _body.Children.Add(sendRow);
            _body.Children.Add(Label(L10n.T("本次收发   ·   单个文件最多 512 MB", "History · Up to 512 MB per file"), "Brush.Ink2", 12));
            _items = new StackPanel { Margin = new Thickness(0,4,5,0) };
            _body.Children.Add(_items);
        }
        UpdateTransfer();
    }

    private void AddHelp(LocalNetwork network)
    {
        var generation = _generation;
        var diagnostics = new StackPanel { Margin = new Thickness(0,6,6,0) };
        var more = new Expander { Header = L10n.T("连不上？查看网络诊断", "Can't connect? Network Diagnostics"), Content = diagnostics,
            Margin = new Thickness(0,4,0,0) };
        more.SetResourceReference(Control.ForegroundProperty, "Brush.Ink");
        var result = Label("", "Brush.Ink2", 13);
        diagnostics.Children.Add(result);
        var buttons = new WrapPanel { Margin = new Thickness(0,6,0,6) };
        var check = ActionButton(L10n.T("重新检查", "Recheck"), () => { });
        async Task Diagnose()
        {
            if (!check.IsEnabled) return;
            check.IsEnabled = false;
            result.Text = L10n.T("正在检查网络权限…", "Checking network permissions…");
            var details = await Task.Run(() => TransferDiagnostics.Inspect(network));
            if (!_closed && generation == _generation) result.Text = details;
            check.IsEnabled = true;
        }
        check.Click += (_,_) => _ = Diagnose();
        buttons.Children.Add(check);
        buttons.Children.Add(ActionButton(L10n.T("查看防火墙", "Firewall"), OpenFirewall));
        var path = ActionButton(L10n.T("复制程序路径", "Copy App Path"), () => { });
        path.Click += (_,_) => Copy(TransferDiagnostics.Executable, path);
        buttons.Children.Add(path);
        diagnostics.Children.Add(buttons);
        diagnostics.Children.Add(Label(L10n.T("同一 Wi-Fi 仍转圈时，检查电脑 VPN 是否允许访问本地网络。仅在可信家庭网络核对当前程序的专用网络权限。请勿关闭防火墙或开启代理共享。", "If it keeps loading on the same Wi-Fi, allow local network access in your VPN and check Private network firewall rules. Do not disable the firewall or enable proxy sharing."), "Brush.Ink2", 12));
        more.Expanded += (_,_) =>
        {
            _showHelp = true;
            _ = Diagnose();
            Dispatcher.InvokeAsync(() => { if (more.IsExpanded) _scroll.ScrollToEnd(); },
                DispatcherPriority.Loaded);
        };
        more.Collapsed += (_,_) => { _showHelp = false; _scroll.ScrollToTop(); };
        _body.Children.Add(more);
        if (_showHelp) more.IsExpanded = true;
    }

    private void OpenFirewall()
    {
        try
        {
            var panel = Path.Combine(Environment.SystemDirectory, "control.exe");
            Process.Start(new ProcessStartInfo(panel, "/name Microsoft.WindowsFirewall /page pageConfigureApps") { UseShellExecute = true });
        }
        catch (Exception) { MessageBox.Show(Owner, L10n.T("请在 Windows 安全中心打开“防火墙和网络保护”，选择“允许应用通过防火墙”。", "Open Windows Security → Firewall & network protection → Allow an app through firewall."), L10n.T("网络权限", "Network Permissions")); }
    }

    private void OfferFiles(NearbySession session)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = L10n.T("选择发给手机的照片或文件", "Choose Files to Send") };
        _picking = true;
        try { if (picker.ShowDialog(Owner) != true || _session != session) return; }
        finally { _picking = false; }
        var failed = new List<string>();
        foreach (var file in picker.FileNames)
        {
            try { session.OfferFile(file); }
            catch (Exception ex) { failed.Add(Path.GetFileName(file) + " · " + ex.Message); }
        }
        UpdateTransfer();
        if (failed.Count > 0) MessageBox.Show(Owner, string.Join("\n", failed.Take(6)), L10n.T($"未发送 {failed.Count} 个文件", failed.Count == 1 ? "1 file not sent" : $"{failed.Count} files not sent"));
    }

    private void TickTransfer(object? sender, EventArgs e) => UpdateTransfer();

    private void UpdateTransfer()
    {
        if (_session is not { } session) return;
        if (session.Expired) { _ = StopTransfer(L10n.T("本次互传已到期，请重新扫码。", "Session expired. Scan again to reconnect.")); return; }
        if (!session.Listening) { _ = StopTransfer(L10n.T("服务已停止，请重新开启。", "Server stopped. Start a new session.")); return; }
        // 统一页上局域网会话在后台跑：配对状态变了才重画（发送路径会跟着变），
        // 正在传 VPS 文件时不打断。
        if (!_showLocal)
        {
            if (session.Paired != _connected && !_vpsBusy && IsVisible) BuildTransfer();
            return;
        }
        if (session.Paired != _connected) { BuildTransfer(); return; }
        var left = session.Until - DateTimeOffset.UtcNow;
        if (_status != null)
            _status.Text = (session.Busy ? L10n.T("正在接收", "Receiving") : _connected ? L10n.T("已配对", "Paired") : session.PageOpened ? L10n.T("已收到访问 · 等待配对", "Opened · Waiting to Pair") : L10n.T("等待扫码", "Waiting for Scan")) + $@"    ·    {left:mm\:ss}";
        if (_check != null)
            _check.Text = session.PageOpened ? L10n.T("请用相机扫完整二维码", "Scan the full QR code with your camera") : session.Check switch
            {
                LocalCheck.Passed => L10n.T("电脑自检通过", "Check Passed"),
                LocalCheck.Checking => L10n.T("互传已开启", "Transfer Ready"),
                LocalCheck.NoReply => L10n.T("本机回连未成功，仍可扫码", "Local check failed · Scanning may still work"),
                _ => L10n.T("本机响应异常，仍可扫码", "Unexpected local response · Scanning may still work")
            };
        if (_items == null) return;
        var revision = session.Revision;
        if (_shownRevision == revision) return;
        _shownRevision = revision;
        var history = session.History;
        _items.Children.Clear();
        if (history.Length == 0) _items.Children.Add(Label(L10n.T("收到的文件和文字会出现在这里。", "Received files and text appear here."), "Brush.Ink2"));
        foreach (var item in Enumerable.Reverse(history))
        {
            var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            var action = ActionButton(item.FromPhone ? L10n.T("复制", "Copy") : L10n.T("撤下", "Remove"), () => { });
            DockPanel.SetDock(action, Dock.Right);
            if (item.FromPhone && item.Text != null) action.Click += (_, _) => Copy(item.Text, action);
            else if (!item.FromPhone) action.Click += (_, _) => { session.Withdraw(item.Id); UpdateTransfer(); };
            else action.Visibility = Visibility.Collapsed;
            row.Children.Add(action);
            var words = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            words.Children.Add(Label(item.FromPhone ? L10n.T("来自手机", "From Phone") : L10n.T("已共享给手机", "Shared with Phone"), "Brush.Ink2"));
            // Only shape a compact preview. Clipboard actions keep the original text.
            var preview = item.Text ?? item.Name!;
            if (preview.Length > 120)
            {
                int limit = char.IsHighSurrogate(preview[119]) ? 119 : 120;
                preview = preview.Substring(0, limit) + "…";
            }
            var content = Label(preview.Replace('\r',' ').Replace('\n',' '));
            content.MaxHeight = 64;
            content.ClipToBounds = true;
            content.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(content);
            row.Children.Add(words);
            _items.Children.Add(row);
        }
    }

    private async Task StartTransfer(LocalNetwork chosen)
    {
        if (_starting || _session != null) return;
        _starting = true;
        _showHelp = false;
        var generation = ++_generation;
        _message = "";
        BuildTransfer();
        try
        {
            if (!StillAvailable(chosen)) { _message = L10n.T("网络已变化，请重新开启。", "Network changed. Start again."); return; }
            var session = await NearbySession.StartAsync(chosen.Address, Inbox);
            if (_closed || generation != _generation)
            {
                await session.DisposeAsync();
                return;
            }
            if (!StillAvailable(chosen) || !session.Listening)
            {
                _message = session.Listening ? L10n.T("网络已变化，请重新开启。", "Network changed. Start again.") : L10n.T("服务未能保持监听，请刷新后重试。", "Server stopped listening. Refresh and retry.");
                await session.DisposeAsync();
                return;
            }
            _binding = chosen;
            _session = session;
            _ticker.Tick += TickTransfer;
            _ticker.Start();
            SessionChanged?.Invoke(true);
        }
        catch (System.Net.Sockets.SocketException ex) { _message = L10n.T($"此地址无法监听（{ex.ErrorCode}），请刷新或更换网络。", $"Cannot listen on this address ({ex.ErrorCode}). Refresh or choose another network."); }
        catch (Exception ex) { _message = L10n.T("互传未启动。", "Transfer failed to start. ") + ex.Message; }
        finally
        {
            _starting = false;
            if (!_closed && IsVisible) BuildTransfer();
        }
    }

    public void EndOnHide()
    {
        if (_session != null || _starting) _ = StopTransfer("");
    }

    public void CloseTransfer()
    {
        _closed = true;
        if (_watching) NetworkChange.NetworkAddressChanged -= AddressChanged;
        _networkDelay.Stop();
        _networkDelay.Tick -= RefreshNetwork;
        _vpsTimer.Stop();
        _vpsCancel?.Cancel();
        _ = StopTransfer("");
    }

    private async Task StopTransfer(string message)
    {
        _generation++;
        _networkOpen = false;
        _showHelp = false;
        _ticker.Stop();
        _ticker.Tick -= TickTransfer;
        var previous = _session;
        _session = null;
        _binding = null;
        _draft = "";
        _message = message;
        _body.Children.Clear();
        while (Children.Count > 1) Children.RemoveAt(1);
        _items = null;
        _status = _check = null;
        SessionChanged?.Invoke(false);
        if (!_closed && IsVisible) BuildTransfer();
        if (previous != null)
        {
            try { await previous.DisposeAsync(); }
            catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        }
    }
}
