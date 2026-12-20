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
        var result = Label("", "Brush.Ink2");
        result.FontSize = 12;
        result.Margin = new Thickness(0, 4, 0, 6);

        void Save()
        {
            try { service.Save(settings); }
            catch (Exception ex) { result.Text = "保存失败：" + ex.Message; }
        }

        const string install =
            "curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash";
        var command = new TextBox { Text = install, IsReadOnly = true, Width = 172,
            VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
        var copy = ActionButton("复制命令", () => { });
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(install); copy.Content = "已复制"; }
            catch (Exception) { copy.Content = "重试复制"; }
        };
        var installRow = new StackPanel { Orientation = Orientation.Horizontal };
        installRow.Children.Add(command);
        installRow.Children.Add(copy);
        Row(panel, "安装服务", installRow, "在 VPS 上粘贴运行这一行，装完会打印地址和令牌");

        var address = new TextBox { Text = settings.Address, MaxLength = 200, Width = 240,
            VerticalAlignment = VerticalAlignment.Center };
        Controls.Placeholder.SetText(address, "http://1.2.3.4:8765");
        address.TextChanged += (_, _) => { settings.Address = address.Text; Save(); };
        Row(panel, "服务器地址", address, "安装完中转服务后打印的那个地址，带端口");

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
        Row(panel, "令牌", token, "安装命令最后打印的那串，只加密存在这台电脑上");

        var test = ActionButton("测试连接", () => { }, "Button.Primary");
        async Task Test()
        {
            var normalized = VpsText.NormalizeBase(settings.Address);
            if (normalized == null)
            {
                result.Text = "地址看着不太对，应该像 http://1.2.3.4:8765 这样。";
                return;
            }
            if (settings.Token.Trim().Length == 0)
            {
                result.Text = "还差令牌：安装命令最后打印的那串，粘贴进来。";
                return;
            }
            test.IsEnabled = false;
            result.Text = "正在敲门…";
            try
            {
                var status = await new VpsClient(normalized, settings.Token.Trim()).StatusAsync();
                var host = string.IsNullOrWhiteSpace(status.Hostname) ? "服务器" : status.Hostname;
                result.Text = $"通了！{host} 在线，{VpsText.FormatUptime(status.UptimeSeconds)}，" +
                    $"内存 {VpsText.FormatBytes(status.MemUsedBytes)} / {VpsText.FormatBytes(status.MemTotalBytes)}。" +
                    "之后开机自动连，去小岛的互传就能用了。";
            }
            catch (VpsException ex) { result.Text = ex.Message; }
            catch (Exception) { result.Text = "连不上服务器，检查地址、端口和服务有没有在跑。"; }
            finally { test.IsEnabled = true; }
        }
        test.Click += (_, _) => _ = Test();
        Row(panel, "连接", test, "只问一次服务器状态，不会传任何文件");
        panel.Children.Add(result);
        if (settings.PinnedFingerprint.Length > 0)
        {
            var forget = ActionButton("重新信任证书", () =>
            {
                service.ForgetPin();
                settings = service.Load();
                result.Text = "忘掉旧证书了，下次连接会记住服务器现在的证书。";
            });
            Row(panel, "加密证书", forget, "只有你重装过服务器、互传提示证书变了时才点");
        }
        BuildVpsStatus(panel);
        panel.Children.Add(Hint("配好后开机自动连接、断了自动重连。剪贴板同步只走加密通道（服务器的 https 端口，第一次见到证书就记住指纹，变了会暂停并警告）；只有 http 时剪贴板不跑，文件和状态照常。手机发给电脑的文件会自动收进接收文件夹；中转文件最多 200 MB，24 小时后自动消失，知道分享链接/提取码的人就能下载，别发到公开的地方。"));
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
        var card = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        _vpsDot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center };
        _vpsDot.SetResourceReference(Shape.FillProperty, "Brush.Ink3");
        head.Children.Add(_vpsDot);
        _vpsSub = VpsLabel("", "Brush.Ink2", 11);
        DockPanel.SetDock(_vpsSub, Dock.Right);
        head.Children.Add(_vpsSub);
        _vpsHost = VpsLabel("正在连接…", "Brush.Ink", 15);
        _vpsHost.TextWrapping = TextWrapping.NoWrap;
        _vpsHost.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(_vpsHost);
        card.Children.Add(head);
        (_vpsCpuBar, _vpsCpuText) = AddVpsBar(card, "CPU");
        (_vpsMemBar, _vpsMemText) = AddVpsBar(card, "内存");
        (_vpsDiskBar, _vpsDiskText) = AddVpsBar(card, "硬盘");
        var plate = ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 12, 9), Margin = new Thickness(0, 8, 0, 4),
            Child = card }, Border.BackgroundProperty, "Brush.Control");
        plate.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        plate.BorderThickness = new Thickness(1);
        panel.Children.Add(plate);
        RenderVpsStatus();
    }

    private (ProgressBar, IslandText) AddVpsBar(StackPanel card, string name)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 0), Height = 18 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        row.Children.Add(VpsLabel(name, "Brush.Ink2", 12));
        var bar = new ProgressBar { Height = 5, Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
        System.Windows.Automation.AutomationProperties.SetName(bar, name + "占用");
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
                RelayState.NotConfigured => "还没连接 VPS",
                RelayState.Offline => "服务器没回应",
                _ => "正在连接…"
            };
            if (_vpsSub != null) _vpsSub.Text = "";
            SetVpsBar(_vpsCpuBar, _vpsCpuText, 0, "—");
            SetVpsBar(_vpsMemBar, _vpsMemText, 0, "—");
            SetVpsBar(_vpsDiskBar, _vpsDiskText, 0, "—");
            return;
        }
        _vpsHost.Text = string.IsNullOrWhiteSpace(status.Hostname) ? "VPS" : status.Hostname!;
        if (_vpsSub != null)
            _vpsSub.Text = relay.State == RelayState.Offline ? "刚断开 · 上次的数据"
                : VpsText.FormatUptime(status.UptimeSeconds) + $" · 负载 {status.Load1:0.00}";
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
