using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Services;
using MiyaIsland.Transfer;

namespace MiyaIsland;

// VPS 中转设置页：地址 + 令牌，单独加密存在本机（VpsSettingsService），
// 不进 appearance.json，更不进仓库。
public partial class SettingsWindow
{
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
        panel.Children.Add(Hint("配好后开机自动连接、断了自动重连。剪贴板同步只走加密通道（服务器的 https 端口，第一次见到证书就记住指纹，变了会暂停并警告）；只有 http 时剪贴板不跑，文件和状态照常。中转文件最多 200 MB，24 小时后自动消失；知道提取码的人就能下载，别把链接发到公开的地方。"));
    }
}
