using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using MiyaIsland.Controls;
using MiyaIsland.Services;
using MiyaIsland.Transfer;

namespace MiyaIsland;

// VPS 中转设置页：地址 + 令牌，单独加密存在本机（VpsSettingsService），
// 不进 appearance.json，更不进仓库。服务器的 CPU/内存/硬盘也看这里——
// 互传页只管设备和文件，机器状态是设置的事。
public partial class SettingsWindow
{
    private Ellipse? _vpsDot;
    private IslandText? _vpsHost, _vpsSub, _vpsCpuText, _vpsMemText, _vpsDiskText;
    private ProgressBar? _vpsCpuBar, _vpsMemBar, _vpsDiskBar;
    private bool _vpsStatusHooked;

    private void BuildVpsSettings(StackPanel panel)
    {
        var service = new VpsSettingsService();
        var settings = service.Load();
        BuildVpsStatus(panel);
        var result = Label("", "Brush.Ink2");
        result.FontSize = 12;
        result.Margin = new Thickness(0, 4, 0, 6);
        result.Visibility = Visibility.Collapsed;

        void Save()
        {
            try { service.Save(settings); }
            catch (Exception ex) { result.Visibility = Visibility.Visible; result.Text = L10n.T("保存失败：", "Save failed: ") + ex.Message; }
        }

        var setup = Section(L10n.T("连接设置", "Connection"));
        const string install =
            "curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/main/server/install.sh | sudo bash";
        var command = new TextBox { Text = install, IsReadOnly = true, Width = L10n.IsEnglish ? 156 : 172,
            VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
        var copy = ActionButton(L10n.T("复制命令", "Copy Command"), () => { });
        if (L10n.IsEnglish) copy.Margin = new Thickness(6, 6, 0, 0);
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(install); copy.Content = L10n.T("已复制", "Copied"); }
            catch (Exception) { copy.Content = L10n.T("重试复制", "Retry"); }
        };
        var installRow = new StackPanel { Orientation = Orientation.Horizontal };
        installRow.Children.Add(command);
        installRow.Children.Add(copy);
        Row(setup, L10n.T("安装服务", "Install Server"), installRow, L10n.T("在 VPS 运行，获取地址和令牌", "Run on your VPS to get the server URL and token"));

        var address = new TextBox { Text = settings.Address, MaxLength = 200, Width = 240,
            VerticalAlignment = VerticalAlignment.Center };
        Controls.Placeholder.SetText(address, "http://1.2.3.4:8765");
        address.TextChanged += (_, _) => { settings.Address = address.Text; Save(); };
        Row(setup, L10n.T("服务器地址", "Server URL"), address, L10n.T("包含协议和端口", "Include scheme and port"));

        // PasswordBox 没有全局样式，手动贴上和 TextBox 一样的玻璃色。
        var token = new PasswordBox { Password = settings.Token, MaxLength = 200, Width = 240,
            Height = 30, Padding = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1) };
        token.SetResourceReference(Control.ForegroundProperty, "Brush.Ink");
        token.SetResourceReference(Control.BackgroundProperty, "Brush.Control");
        token.SetResourceReference(Control.BorderBrushProperty, "Brush.Separator");
        token.SetResourceReference(PasswordBox.CaretBrushProperty, "Brush.Ink");
        token.PasswordChanged += (_, _) => { settings.Token = token.Password; Save(); };
        Row(setup, L10n.T("令牌", "Token"), token, L10n.T("仅加密保存在本机", "Stored encrypted locally only"));

        var test = ActionButton(L10n.T("测试连接", "Test Connection"), () => { }, "Button.Primary");
        async Task Test()
        {
            result.Visibility = Visibility.Visible;
            var normalized = VpsText.NormalizeBase(settings.Address);
            if (normalized == null)
            {
                result.Text = L10n.T("地址看着不太对，应该像 http://1.2.3.4:8765 这样。", "Invalid URL. Use a format like http://1.2.3.4:8765.");
                return;
            }
            if (settings.Token.Trim().Length == 0)
            {
                result.Text = L10n.T("还差令牌：安装命令最后打印的那串，粘贴进来。", "Token required. Paste the token printed by the install script.");
                return;
            }
            test.IsEnabled = false;
            result.Text = L10n.T("正在敲门…", "Connecting…");
            try
            {
                var status = await new VpsClient(normalized, settings.Token.Trim()).StatusAsync();
                var host = string.IsNullOrWhiteSpace(status.Hostname) ? L10n.T("服务器", "Server") : status.Hostname;
                result.Text = L10n.IsEnglish
                    ? $"Connected to {host} ({VpsText.FormatUptime(status.UptimeSeconds)}) · " +
                      $"RAM {VpsText.FormatBytes(status.MemUsedBytes)} / {VpsText.FormatBytes(status.MemTotalBytes)}. " +
                      "Ready in Transfer."
                    : $"通了！{host} 在线，{VpsText.FormatUptime(status.UptimeSeconds)}，" +
                      $"内存 {VpsText.FormatBytes(status.MemUsedBytes)} / {VpsText.FormatBytes(status.MemTotalBytes)}。" +
                      "之后开机自动连，去小岛的互传就能用了。";
            }
            catch (VpsException ex) { result.Text = ex.Message; }
            catch (Exception) { result.Text = L10n.T("连不上服务器，检查地址、端口和服务有没有在跑。", "Could not reach server. Check the URL, port, and service status."); }
            finally { test.IsEnabled = true; }
        }
        test.Click += (_, _) => _ = Test();
        Row(setup, L10n.T("连接", "Test"), test, L10n.T("只检查状态，不上传文件", "Checks status only, uploads nothing"));
        setup.Children.Add(result);
        if (settings.PinnedFingerprint.Length > 0)
        {
            var forget = ActionButton(L10n.T("重新信任证书", "Reset Certificate Trust"), () =>
            {
                service.ForgetPin();
                result.Visibility = Visibility.Visible;
                settings = service.Load();
                result.Text = L10n.T("忘掉旧证书了，下次连接会记住服务器现在的证书。", "Old certificate trust cleared. The current certificate will be trusted on next connection.");
            });
            Row(setup, L10n.T("加密证书", "TLS Certificate"), forget, L10n.T("仅在确认服务器已更换证书后操作", "Use only if you intentionally replaced the server certificate"));
        }
        var tips = Section(L10n.T("传输说明", "Transfer Notes"));
        tips.Children.Add(Hint(L10n.T("接收  ·  启动后自动连接，断线自动重连。手机发来的文件自动保存到接收文件夹。", "Receive · Connects on startup and reconnects after drops. Files from your phone save to your Received Files folder.")));
        tips.Children.Add(Hint(L10n.T("分享  ·  每个文件最多 200 MB，保留 24 小时。持有链接或提取码的人均可下载，请勿公开。", "Share · Up to 200 MB per file, kept for 24 hours. Anyone with the link or pickup code can download—do not share publicly.")));
        tips.Children.Add(Hint(L10n.T("加密  ·  电脑端剪贴板仅通过 HTTPS 同步。首次连接记录证书指纹，指纹变化时暂停同步并提醒。", "Security · Desktop clipboard sync uses HTTPS only and pins the server certificate. Sync pauses and alerts you if the certificate changes.")));
        tips.Children.Add(Hint(L10n.T("隐私  ·  HTTP 下仍可传文件和查看状态。手机网页若使用 HTTP，内容将明文传输。", "Privacy · File transfer and status still work over HTTP, but traffic on an HTTP phone page is sent unencrypted.")));
    }

    private IslandText VpsLabel(string text, string ink, double size)
    {
        var label = Label(text, ink);
        label.FontSize = size;
        return label;
    }

    // 状态卡只读后台 RelayService 已经在轮询的那份状态，自己不发请求；
    // 后台每轮都会喊 Changed，卡就跟着刷。订阅只挂一次、关窗就摘，
    // 不然静态的 RelayService 会把关掉的设置窗口一直拽在内存里。
    private void BuildVpsStatus(StackPanel panel)
    {
        if (!_vpsStatusHooked)
        {
            _vpsStatusHooked = true;
            RelayService.Shared.Changed += RenderVpsStatus;
            Closed += (_, _) => RelayService.Shared.Changed -= RenderVpsStatus;
        }
        var card = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        _vpsDot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center };
        _vpsDot.SetResourceReference(Shape.FillProperty, "Brush.Ink3");
        head.Children.Add(_vpsDot);
        _vpsSub = VpsLabel("", "Brush.Ink2", 11);
        DockPanel.SetDock(_vpsSub, Dock.Right);
        head.Children.Add(_vpsSub);
        _vpsHost = VpsLabel(L10n.T("正在连接…", "Connecting…"), "Brush.Ink", 15);
        _vpsHost.TextWrapping = TextWrapping.NoWrap;
        _vpsHost.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(_vpsHost);
        card.Children.Add(head);
        (_vpsCpuBar, _vpsCpuText) = AddVpsBar(card, "CPU");
        (_vpsMemBar, _vpsMemText) = AddVpsBar(card, L10n.T("内存", "RAM"));
        (_vpsDiskBar, _vpsDiskText) = AddVpsBar(card, L10n.T("硬盘", "Disk"));
        panel.Children.Add(card);
        RenderVpsStatus();
    }

    private (ProgressBar, IslandText) AddVpsBar(StackPanel card, string name)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 0), Height = 18 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });
        row.Children.Add(VpsLabel(name, "Brush.Ink2", 12));
        var bar = new ProgressBar { Height = 5, Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
        System.Windows.Automation.AutomationProperties.SetName(bar, L10n.T(name + "占用", name + " usage"));
        Grid.SetColumn(bar, 1);
        row.Children.Add(bar);
        var value = VpsLabel("—", "Brush.Ink2", 11);
        value.TextAlignment = TextAlignment.Right;
        value.TextWrapping = TextWrapping.NoWrap;
        Grid.SetColumn(value, 2);
        row.Children.Add(value);
        card.Children.Add(row);
        return (bar, value);
    }

    private void RenderVpsStatus()
    {
        if (_page != 7 || _vpsDot == null || _vpsHost == null) return;
        var relay = RelayService.Shared;
        var status = relay.Status;
        _vpsDot.SetResourceReference(Shape.FillProperty, relay.State switch
        {
            RelayState.Connected => "Brush.Success",
            RelayState.Offline => "Brush.Overdue",
            _ => "Brush.Ink3"
        });
        if (status == null)
        {
            _vpsHost.Text = relay.State switch
            {
                RelayState.NotConfigured => L10n.T("还没连接 VPS", "Not Connected"),
                RelayState.Offline => L10n.T("服务器没回应", "Server Unreachable"),
                _ => L10n.T("正在连接…", "Connecting…")
            };
            if (_vpsSub != null) _vpsSub.Text = "";
            SetVpsBar(_vpsCpuBar, _vpsCpuText, 0, "—");
            SetVpsBar(_vpsMemBar, _vpsMemText, 0, "—");
            SetVpsBar(_vpsDiskBar, _vpsDiskText, 0, "—");
            return;
        }
        _vpsHost.Text = string.IsNullOrWhiteSpace(status.Hostname) ? "VPS" : status.Hostname!;
        if (_vpsSub != null)
            _vpsSub.Text = relay.State == RelayState.Offline
                ? L10n.T("刚断开 · 上次的数据", "Disconnected · Last reading")
                : VpsText.FormatUptime(status.UptimeSeconds) + L10n.T($" · 负载 {status.Load1:0.00}", $" · Load {status.Load1:0.00}");
        SetVpsBar(_vpsCpuBar, _vpsCpuText, VpsText.ClampPercent(status.CpuPercent),
            $"{VpsText.ClampPercent(status.CpuPercent):0}%");
        SetVpsBar(_vpsMemBar, _vpsMemText, VpsText.Percent(status.MemUsedBytes, status.MemTotalBytes),
            $"{VpsText.Percent(status.MemUsedBytes, status.MemTotalBytes):0}%  {VpsText.FormatBytes(status.MemUsedBytes)} / {VpsText.FormatBytes(status.MemTotalBytes)}");
        SetVpsBar(_vpsDiskBar, _vpsDiskText, VpsText.Percent(status.DiskUsedBytes, status.DiskTotalBytes),
            $"{VpsText.Percent(status.DiskUsedBytes, status.DiskTotalBytes):0}%  {VpsText.FormatBytes(status.DiskUsedBytes)} / {VpsText.FormatBytes(status.DiskTotalBytes)}");
    }

    private static void SetVpsBar(ProgressBar? bar, IslandText? text, double percent, string words)
    {
        if (bar != null) bar.Value = percent;
        if (text != null) text.Text = words;
    }
}
