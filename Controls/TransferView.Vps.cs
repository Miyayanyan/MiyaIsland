using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MiyaIsland.Services;
using MiyaIsland.Transfer;
using Path = System.IO.Path; // Shapes 里也有一个 Path

namespace MiyaIsland.Controls;

// 互传面板的 VPS 页：上面看服务器状态，下面中转文件。
// 局域网互传原样保留在另一个分段里；这里所有网络都是异步的，
// 状态只在这一页真的露在屏幕上时每 5 秒拉一次，收起/切页就安静。
public sealed partial class TransferView
{
    private bool _vpsMode, _vpsBusy, _vpsPolling, _vpsListed, _vpsTimerHooked;
    private readonly DispatcherTimer _vpsTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private CancellationTokenSource? _vpsCancel;
    private VpsClient? _vps;
    private VpsStatus? _vpsStatus;
    private string? _vpsError;
    private string _vpsNote = "";
    private VpsFile? _vpsLast;
    private List<VpsFile> _vpsList = [];

    private Ellipse? _vpsDot;
    private IslandText? _vpsHost, _vpsSub, _vpsNoteText, _cpuText, _memText, _diskText;
    private ProgressBar? _cpuBar, _memBar, _diskBar, _vpsProgress;
    private StackPanel? _vpsFilesPanel, _vpsResultPanel;
    private Button? _vpsUploadButton, _vpsCancelButton;

    private UIElement ModeSegment()
    {
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 9) };
        foreach (var (text, vps) in new[] { ("本地互传", false), ("VPS 中转", true) })
        {
            var button = new ToggleButton
            {
                Style = (Style)FindResource("TaskSegment"), Content = text,
                IsChecked = _vpsMode == vps, Height = 28
            };
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            var target = vps;
            button.Click += (_, _) =>
            {
                if (_vpsMode == target) { button.IsChecked = true; return; }
                _vpsMode = target;
                BuildTransfer();
            };
            grid.Children.Add(button);
        }
        return grid;
    }

    private void BuildVps()
    {
        _vpsTimer.Stop();
        if (!_vpsTimerHooked)
        {
            _vpsTimerHooked = true;
            _vpsTimer.Tick += (_, _) => { if (VpsOnScreen()) _ = PollVpsAsync(); };
        }
        _vpsDot = null;
        _vpsHost = _vpsSub = _vpsNoteText = _cpuText = _memText = _diskText = null;
        _cpuBar = _memBar = _diskBar = _vpsProgress = null;
        _vpsFilesPanel = _vpsResultPanel = null;
        _vpsUploadButton = _vpsCancelButton = null;
        _body.Children.Add(ModeSegment());

        var settings = new VpsSettingsService().Load();
        var address = VpsText.NormalizeBase(settings.Address);
        if (!settings.Configured || address == null)
        {
            _vps = null;
            _body.Children.Add(Label("还没连接 VPS", "Brush.Ink", 16));
            var hint = Label(settings.Configured
                ? "设置里的服务器地址看着不太对，改成像 http://1.2.3.4:8765 这样再回来。"
                : "在服务器上装好中转服务，把地址和令牌填进设置，这里就能看服务器状态、隔空传文件——手机和电脑不在同一个 Wi-Fi 也行。",
                "Brush.Ink2", 13);
            hint.Margin = new Thickness(0, 5, 0, 10);
            _body.Children.Add(hint);
            var open = ActionButton("打开 VPS 设置",
                () => ((App)Application.Current).ShowSettingsPage(7), "Button.Primary");
            open.HorizontalAlignment = HorizontalAlignment.Left;
            _body.Children.Add(open);
            return;
        }
        _vps = new VpsClient(address, settings.Token.Trim());

        // —— 服务器状态卡 ——
        var card = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        _vpsDot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center };
        _vpsDot.SetResourceReference(Shape.FillProperty, "Brush.Ink3");
        head.Children.Add(_vpsDot);
        _vpsSub = Label("", "Brush.Ink2", 11);
        DockPanel.SetDock(_vpsSub, Dock.Right);
        head.Children.Add(_vpsSub);
        _vpsHost = Label("正在连接…", "Brush.Ink", 15);
        _vpsHost.TextWrapping = TextWrapping.NoWrap;
        _vpsHost.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(_vpsHost);
        card.Children.Add(head);
        (_cpuBar, _cpuText) = AddVpsBar(card, "CPU");
        (_memBar, _memText) = AddVpsBar(card, "内存");
        (_diskBar, _diskText) = AddVpsBar(card, "硬盘");
        var plate = ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 12, 9), Child = card },
            Border.BackgroundProperty, "Brush.Control");
        plate.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        plate.BorderThickness = new Thickness(1);
        _body.Children.Add(plate);

        // —— 上传 / 刷新 ——
        var actions = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
        var folder = ActionButton("文件夹", () => OpenDirectory(Inbox), "Button.Ghost");
        DockPanel.SetDock(folder, Dock.Right);
        actions.Children.Add(folder);
        var refresh = ActionButton("刷新", () => _ = PollVpsAsync(alsoFiles: true), "Button.Ghost");
        DockPanel.SetDock(refresh, Dock.Right);
        actions.Children.Add(refresh);
        _vpsUploadButton = ActionButton("上传文件到 VPS", () => _ = UploadVpsAsync(), "Button.Primary");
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

        // —— 提取码下载 ——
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

        var caption = Label("中转文件   ·   单个最多 200 MB · 24 小时后自动消失", "Brush.Ink2", 12);
        caption.Margin = new Thickness(0, 10, 0, 2);
        _body.Children.Add(caption);
        _vpsFilesPanel = new StackPanel { Margin = new Thickness(0, 0, 4, 4) };
        _body.Children.Add(_vpsFilesPanel);

        RenderVpsStatus();
        RenderVpsNote();
        RenderVpsResult();
        RenderVpsFiles();
        _vpsTimer.Start();
        _ = PollVpsAsync(alsoFiles: true);
    }

    private (ProgressBar, IslandText) AddVpsBar(StackPanel card, string name)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 0), Height = 18 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        row.Children.Add(Label(name, "Brush.Ink2", 12));
        var bar = new ProgressBar { Height = 5, Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
        System.Windows.Automation.AutomationProperties.SetName(bar, name + "占用");
        Grid.SetColumn(bar, 1);
        row.Children.Add(bar);
        var value = Label("—", "Brush.Ink2", 11);
        value.TextAlignment = TextAlignment.Right;
        value.TextWrapping = TextWrapping.NoWrap;
        Grid.SetColumn(value, 2);
        row.Children.Add(value);
        card.Children.Add(row);
        return (bar, value);
    }

    // 展开内容收起时 IsHitTestVisible 会被关掉；顺着祖先查一遍，
    // 保证只有真正在屏幕上时才轮询，不用 MainWindow 额外通知。
    private bool VpsOnScreen()
    {
        if (_closed || !_vpsMode || !IsVisible) return false;
        DependencyObject? node = this;
        while (node != null)
        {
            if (node is UIElement element && !element.IsHitTestVisible) return false;
            node = VisualTreeHelper.GetParent(node);
        }
        return true;
    }

    private async Task PollVpsAsync(bool alsoFiles = false)
    {
        if (_vps is not { } client || _vpsPolling) return;
        _vpsPolling = true;
        try
        {
            _vpsStatus = await client.StatusAsync();
            _vpsError = null;
            if (alsoFiles) await RefreshVpsFilesAsync(client);
        }
        catch (VpsException ex) { _vpsError = ex.Message; }
        catch (Exception) { _vpsError = "连不上服务器，稍后再试试。"; }
        finally { _vpsPolling = false; }
        if (_closed || !_vpsMode) return;
        RenderVpsStatus();
        if (alsoFiles) RenderVpsFiles();
    }

    private async Task RefreshVpsFilesAsync(VpsClient client)
    {
        _vpsList = await client.FilesAsync();
        _vpsListed = true;
    }

    private void RenderVpsStatus()
    {
        if (_vpsDot == null || _vpsHost == null) return;
        var status = _vpsStatus;
        var online = status != null && _vpsError == null;
        _vpsDot.SetResourceReference(Shape.FillProperty,
            online ? "Brush.Success" : _vpsError == null ? "Brush.Ink3" : "Brush.Overdue");
        if (status == null)
        {
            _vpsHost.Text = _vpsError == null ? "正在连接…" : "服务器没回应";
            if (_vpsSub != null) _vpsSub.Text = "";
            if (_vpsError != null && _vpsNote.Length == 0 && _vpsNoteText != null)
                _vpsNoteText.Text = _vpsError;
            return;
        }
        _vpsHost.Text = string.IsNullOrWhiteSpace(status.Hostname) ? "VPS" : status.Hostname!;
        if (_vpsSub != null)
            _vpsSub.Text = _vpsError != null ? "刚断开 · 上次的数据"
                : VpsText.FormatUptime(status.UptimeSeconds) + $" · 负载 {status.Load1:0.00}";
        SetBar(_cpuBar, _cpuText, VpsText.ClampPercent(status.CpuPercent),
            $"{VpsText.ClampPercent(status.CpuPercent):0}%");
        SetBar(_memBar, _memText, VpsText.Percent(status.MemUsedBytes, status.MemTotalBytes),
            $"{VpsText.Percent(status.MemUsedBytes, status.MemTotalBytes):0}%  {VpsText.FormatBytes(status.MemUsedBytes)} / {VpsText.FormatBytes(status.MemTotalBytes)}");
        SetBar(_diskBar, _diskText, VpsText.Percent(status.DiskUsedBytes, status.DiskTotalBytes),
            $"{VpsText.Percent(status.DiskUsedBytes, status.DiskTotalBytes):0}%  {VpsText.FormatBytes(status.DiskUsedBytes)} / {VpsText.FormatBytes(status.DiskTotalBytes)}");
    }

    private static void SetBar(ProgressBar? bar, IslandText? text, double percent, string words)
    {
        if (bar != null) bar.Value = percent;
        if (text != null) text.Text = words;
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

    private void RenderVpsResult()
    {
        if (_vpsResultPanel == null) return;
        _vpsResultPanel.Children.Clear();
        if (_vpsLast is not { } file || _vps is not { } client) return;
        var row = new DockPanel();
        row.Children.Add(Qr(client.DownloadUrl(file.Code), 104));
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Label("提取码 · 手机扫码也能下", "Brush.Ink2", 11));
        right.Children.Add(Label(file.Code, "Brush.Lyric", 21));
        var name = Label($"{file.Name} · {VpsText.FormatBytes(file.Size)}", "Brush.Ink2", 12);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        right.Children.Add(name);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0) };
        var link = ActionButton("复制链接", () => { }, "Button.Primary");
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
            _vpsFilesPanel.Children.Add(Label("还没有中转文件。上传一个，另一头拿提取码就能下载。",
                "Brush.Ink2", 12));
            return;
        }
        foreach (var file in _vpsList)
        {
            var item = file;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var remove = ActionButton("删", () => _ = DeleteVpsAsync(item), "Button.Ghost");
            remove.Padding = new Thickness(7, 0, 7, 0);
            remove.ToolTip = "从服务器上删掉";
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var link = ActionButton("链接", () => { }, "Button.Ghost");
            link.Padding = new Thickness(7, 0, 7, 0);
            link.Click += (_, _) => Copy(client.DownloadUrl(item.Code), link);
            DockPanel.SetDock(link, Dock.Right);
            row.Children.Add(link);
            var download = ActionButton("下载", () => _ = DownloadVpsAsync(item.Code, item.Name));
            download.Padding = new Thickness(9, 0, 9, 0);
            DockPanel.SetDock(download, Dock.Right);
            row.Children.Add(download);
            var words = new StackPanel { Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center };
            var name = Label(item.Name, "Brush.Ink", 13);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(name);
            words.Children.Add(Label(
                $"{item.Code} · {VpsText.FormatBytes(item.Size)} · {VpsText.FormatExpiry(item.ExpiresUnix, DateTimeOffset.Now)}",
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
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "选择上传到 VPS 的文件（最多 200 MB）" };
        _picking = true;
        try { if (picker.ShowDialog(Owner) != true) return; }
        finally { _picking = false; }
        var path = picker.FileName;
        await RunVpsAsync($"正在上传 {Path.GetFileName(path)}…", async (client, cancel) =>
        {
            _vpsLast = await client.UploadAsync(path, VpsProgress(), cancel);
            _vpsNote = "上传好了，24 小时内有效。";
            await RefreshVpsFilesAsync(client);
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
