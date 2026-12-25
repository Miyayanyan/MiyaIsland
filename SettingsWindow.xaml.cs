using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MiyaIsland.Models;
using MiyaIsland.Controls;
using MiyaIsland.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;

namespace MiyaIsland;

public partial class SettingsWindow : Window
{
    private readonly AppearanceSettings _settings;
    private readonly Action _apply;
    // Persist the legacy 16-DIP outer origin so existing settings retain the same visible position.
    private double PositionInset => SettingsSurface.Margin.Left - 16;
    private int _page;
    private bool _loading;
    private readonly Dictionary<int, (Button Button, Border Plate)> _navigation = [];
    private CheckBox? _lyricsVisible;
    private bool _syncLyrics;
    private readonly System.Windows.Threading.DispatcherTimer _changes = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private static (string Group, int Index, string Name, string Icon, string Hint)[] GetPages() =>
    [
        (L10n.T("日常", "General"), 0, L10n.T("小岛与启动", "Island & Startup"), "\uE713", L10n.T("语言、收起样式、大小与启动方式", "Language, collapse style, size, and startup")),
        ("", 3, L10n.T("悬浮歌词", "Floating Lyrics"), "\uE8D6", L10n.T("显示与排版", "Display and layout")),
        ("", 4, L10n.T("任务提醒", "Tasks & Reminders"), "\uE823", L10n.T("提醒时间和已完成任务", "Reminder schedule and completed history")),
        ("", 7, L10n.T("VPS 中转", "VPS Relay"), "\uE774", L10n.T("服务器状态、文件中转与剪贴板同步", "Server status, file relay, and clipboard sync")),
        (L10n.T("个性化", "Personalization"), 1, L10n.T("玻璃与动效", "Glass & Motion"), "\uE790", L10n.T("调节颜色、模糊与折射", "Tint, frost, refraction, and micro-interactions")),
        ("", 8, L10n.T("音乐可视化", "Music Visualizer"), "\uE7F6", L10n.T("实时频谱动效、配色与参数调节", "Live liquid-glass spectrum themes and tuning")),
        ("", 6, L10n.T("文字与问候", "Title & Greetings"), "\uE8BD", L10n.T("待机标题、字体与问候语", "Standby title, font, and greetings")),
        ("", 2, L10n.T("头像与状态灯", "Avatar & Indicator"), "\uE77B", L10n.T("设置头像和指示灯", "Avatar and breathing indicator")),
        (L10n.T("管理", "Manage"), 5, L10n.T("数据与关于", "Data & About"), "\uE8B7", L10n.T("本地文件、版本与恢复选项", "Local files, updates, and reset options"))
    ];

    public SettingsWindow(AppearanceSettings settings, Action apply)
    {
        InitializeComponent();
        _settings = settings;
        _apply = apply;
        L10n.Apply(settings.EffectiveLanguage);
        IslandText.SetMode(this, IslandTextMode.Outline);
        _changes.Tick += (_, _) => { _changes.Stop(); _apply(); };
        SourceInitialized += (_, _) => ApplyCapturePreference();
        RebuildNavigation();
        Closing += (_, _) =>
        {
            TeardownVisualizerPreview();
            _changes.Stop();
            _settings.SettingsLeft = Left + PositionInset;
            _settings.SettingsTop = Top + PositionInset;
            _apply();
        };
        UpdateService.Shared.Changed += RenderUpdate;
        Closed += (_, _) => { TeardownVisualizerPreview(); UpdateService.Shared.Changed -= RenderUpdate; };
        ShowPage(0);
    }

    private void RebuildNavigation()
    {
        Navigation.Children.Clear();
        _navigation.Clear();
        Title = L10n.T("Miya Island 设置", "Miya Island Settings");
        CloseButton.ToolTip = L10n.T("关闭设置", "Close Settings");
        foreach (var item in GetPages())
        {
            if (item.Group.Length > 0)
            {
                var title = Label(item.Group, "Brush.Ink2");
                title.FontSize = 11;
                title.Margin = new Thickness(10, 7, 0, 2);
                Navigation.Children.Add(title);
            }
            var button = ActionButton(item.Name, () => { if (_page != item.Index) ShowPage(item.Index); }, "Button.Ghost");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = item.Icon, FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Width = 25, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new IslandText { Text = item.Name, VerticalAlignment = VerticalAlignment.Center });
            button.Content = line;
            button.Margin = new Thickness(0, 1, 0, 1);
            button.Padding = new Thickness(10, 0, 0, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Height = 34;
            System.Windows.Automation.AutomationProperties.SetName(button, item.Name);
            // Plate and label occupy the same cell, even during DPI and layout changes.
            var plate = ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0,1,0,1), BorderThickness = new Thickness(2,0,0,0), Opacity = 0, IsHitTestVisible = false },
                Border.BackgroundProperty, "Brush.Lens");
            plate.SetResourceReference(Border.BorderBrushProperty, "Brush.Lyric");
            Navigation.Children.Add(new Grid { Children = { plate, button } });
            _navigation[item.Index] = (button, plate);
        }
    }

    public void Refresh()
    {
        L10n.Apply(_settings.EffectiveLanguage);
        RebuildNavigation();
        ShowPage(_page);
    }

    private StackPanel Section(string heading)
    {
        var label = Label(heading, "Brush.Ink2");
        label.Margin = new Thickness(3, 5, 0, 6);
        label.FontSize = 15;
        Page.Children.Add(label);
        var panel = new StackPanel();
        Page.Children.Add(ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(15),
            Padding = new Thickness(14, 5, 14, 9), Margin = new Thickness(0, 0, 0, 10), Child = panel },
            Border.BackgroundProperty, "Brush.Well"));
        return panel;
    }

    public void ShowPage(int index)
    {
        if (!_navigation.ContainsKey(index)) return;
        TeardownVisualizerPreview();
        bool switching = _page != index;
        if (switching) PageScroll.ScrollToTop();
        _loading = true;
        _page = index;
        Page.Children.Clear();
        _lyricsVisible = null;
        IslandText.SetMode(this, IslandTextMode.Outline);
        var current = GetPages().First(p => p.Index == index);
        PageName.Text = current.Name;
        PageHint.Text = current.Hint;
        foreach (var (id, row) in _navigation)
        {
            var selected = id == index;
            row.Button.SetResourceReference(Control.ForegroundProperty, selected ? "Brush.Lyric" : "Brush.Ink2");
            row.Plate.BeginAnimation(OpacityProperty, null);
            row.Plate.Opacity = selected ? 1 : 0;
            if (selected && switching && IsLoaded && !_settings.ReduceMotion) Motion.Reveal(row.Plate, false);
        }
        if (switching && IsLoaded) Motion.Reveal(Page, _settings.ReduceMotion);
        StackPanel panel;
        switch(index)
        {
            case 0:
                panel = Section(L10n.T("语言", "Language"));
                Choice(panel, L10n.T("界面语言", "Display Language"), L10n.LanguageLabels, L10n.LanguageIndex(_settings.EffectiveLanguage), i =>
                {
                    _settings.Language = L10n.LanguageKeys[i];
                    L10n.Apply(_settings.Language);
                    _apply();
                    Dispatcher.InvokeAsync(Refresh);
                });
                panel = Section(L10n.T("收起与位置", "Collapse & Position"));
                Toggle(panel, L10n.T("自动收起", "Auto-Collapse"), _settings.AutoCollapse, v => _settings.AutoCollapse = v,
                    L10n.T("鼠标移开后收起小岛", "Collapse the island when the pointer leaves"));
                Toggle(panel, L10n.T("安静模式", "Quiet Mode"), _settings.QuietMode, v => { _settings.QuietMode = v; Dispatcher.InvokeAsync(Refresh); },
                    L10n.T("收起为小圆，暂停问候、呼吸和玻璃律动", "Shrink into a minimal orb and pause greetings, breathing, and glass motion"));
                if (!_settings.QuietMode)
                {
                    Toggle(panel, L10n.T("顶部居中吸附（刘海模式）", "Top-Center Notch Dock"), _settings.TopEdgeDock, v => { _settings.TopEdgeDock = v; Dispatcher.InvokeAsync(Refresh); },
                        L10n.T("顶边紧贴屏幕最上方并带平滑倒圆角；也可直接拖到顶边吸附或往下拉脱离", "Fuse cleanly to the top-center bezel with concave shoulders; drag to snap or pull down to detach"));
                    if (_settings.TopEdgeDock)
                    {
                        var presets = new StackPanel { Orientation = Orientation.Horizontal };
                        presets.Children.Add(ActionButton(L10n.T("迷你短款", "Compact"), () => { _settings.TopDockWidth = 148; _settings.TopDockHeight = 30; Changed(); Refresh(); }));
                        var stdBtn = ActionButton(L10n.T("标准刘海", "Standard"), () => { _settings.TopDockWidth = 228; _settings.TopDockHeight = 34; Changed(); Refresh(); });
                        stdBtn.Margin = new Thickness(6, 6, 0, 0);
                        presets.Children.Add(stdBtn);
                        var wideBtn = ActionButton(L10n.T("加长流光", "Wide"), () => { _settings.TopDockWidth = 348; _settings.TopDockHeight = 34; Changed(); Refresh(); });
                        wideBtn.Margin = new Thickness(6, 6, 0, 0);
                        presets.Children.Add(wideBtn);
                        Row(panel, L10n.T("刘海长度预设", "Notch Length Preset"), presets,
                            L10n.T("短款只留状态与微光波，加长后自动露出时间", "Compact shows status & bars; Wide reveals the clock automatically"));
                        Pixels(panel, L10n.T("收起宽度", "Collapsed Width"), (int)TopDockPolicy.MinDockWidth, (int)TopDockPolicy.MaxDockWidth, TopDockPolicy.ClampWidth(_settings.TopDockWidth), v => _settings.TopDockWidth = v);
                        Pixels(panel, L10n.T("收起高度", "Collapsed Height"), (int)TopDockPolicy.MinDockHeight, (int)TopDockPolicy.MaxDockHeight, TopDockPolicy.ClampHeight(_settings.TopDockHeight), v => _settings.TopDockHeight = v);
                        Pixels(panel, L10n.T("顶角倒圆角", "Top Shoulder Curve"), (int)TopDockPolicy.MinShoulderRadius, (int)TopDockPolicy.MaxShoulderRadius, TopDockPolicy.ClampShoulder(_settings.TopDockShoulderRadius), v => _settings.TopDockShoulderRadius = v);
                    }
                    else
                    {
                        Choice(panel, L10n.T("收起样式", "Collapsed Style"),
                            [L10n.T("普通条", "Bar"), L10n.T("小胶囊", "Pill"), L10n.T("小圆", "Orb")],
                            _settings.RestStyle switch { "Pill" => 1, "Orb" => 2, _ => 0 },
                            i => _settings.RestStyle = new[] { "Normal", "Pill", "Orb" }[i]);
                    }
                }
                Percent(panel, L10n.T("小岛大小", "Island Scale"), 70, 160, _settings.ScalePercent, v => _settings.ScalePercent = v);
                Row(panel, L10n.T("屏幕位置", "Screen Position"), ActionButton(L10n.T("重新居中", "Center"), () => ((App)Application.Current).CenterIsland()));
                panel = Section(L10n.T("启动", "Startup"));
                BuildAutostart(panel);
                Toggle(panel, L10n.T("启动时显示小岛", "Show Island on Startup"), _settings.ShowIslandOnStartup, v => _settings.ShowIslandOnStartup = v,
                    L10n.T("手动打开且未显示歌词时，仍会显示小岛", "Always shown when launched manually without floating lyrics"));
                break;
            case 1:
                BuildGlass(Section(L10n.T("玻璃颜色", "Glass Tint")));
                BuildBlur(Section(L10n.T("背景与动效", "Backdrop & Motion")));
                BuildMicroInteractions(Section(L10n.T("交互与微动效", "Micro-Interactions")));
                break;
            case 2:
                BuildAvatar(Section(L10n.T("头像", "Avatar")));
                panel = Section(L10n.T("状态灯", "Status Indicator"));
                BuildIndicatorColor(panel);
                if (_settings.AvatarEnabled && !_settings.QuietMode && _settings.RestStyle != "Orb")
                    Choice(panel, L10n.T("头像上的样式", "Avatar Indicator Style"),
                        [L10n.T("光环", "Ring"), L10n.T("角标", "Badge")],
                        _settings.BreathingStyle == "Badge" ? 1 : 0,
                        i => _settings.BreathingStyle = i == 1 ? "Badge" : "Ring");
                if (_settings.QuietMode || _settings.ReduceMotion)
                    panel.Children.Add(Hint(_settings.QuietMode
                        ? L10n.T("安静模式下保持常亮", "Stays steady in Quiet Mode")
                        : L10n.T("减少动态效果时保持常亮", "Stays steady when Reduce Motion is on")));
                else
                {
                    Toggle(panel, L10n.T("呼吸动画", "Breathing Animation"), _settings.BreathingEnabled, v => { _settings.BreathingEnabled = v; Dispatcher.InvokeAsync(Refresh); });
                    if (_settings.BreathingEnabled)
                        Choice(panel, L10n.T("呼吸速度", "Breathing Speed"),
                            [L10n.T("慢速", "Slow"), L10n.T("正常", "Normal"), L10n.T("快速", "Fast")],
                            _settings.BreathingSpeed == "慢速" ? 0 : _settings.BreathingSpeed == "快速" ? 2 : 1,
                            i => _settings.BreathingSpeed = new[] { "慢速", "正常", "快速" }[i]);
                }
                break;
            case 3:
                panel = Section(L10n.T("歌词窗口", "Lyrics Window"));
                _lyricsVisible = Toggle(panel, L10n.T("显示悬浮歌词", "Show Floating Lyrics"), _settings.ShowLyrics, v =>
                {
                    if (!_syncLyrics) ((App)Application.Current).SetLyricsVisible(v);
                }, L10n.T("与小岛音乐页同步，下次启动沿用当前选择", "Synced with the Music tab and remembered on next launch"));
                BuildLyricSettings(Section(L10n.T("排版", "Layout")));
                break;
            case 4:
                panel = Section(L10n.T("提醒与记录", "Reminders & History"));
                var time = new TextBox { Text = _settings.DefaultReminderTime, MaxLength = 5, Width = 90 };
                var warning = Label(L10n.T("请输入有效时间，例如 09:30。已保留上次有效时间。", "Enter a valid time such as 09:30. Previous valid time kept."), "Brush.Ink2");
                warning.Visibility = Visibility.Collapsed;
                time.TextChanged += (_, _) =>
                {
                    var ok = DateTime.TryParseExact(time.Text, "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out _);
                    warning.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
                    if (ok) { _settings.DefaultReminderTime = time.Text; Changed(); }
                };
                Row(panel, L10n.T("默认提醒时间", "Default Reminder Time"), time, L10n.T("24 小时制 · HH:mm", "24-hour format · HH:mm"));
                panel.Children.Add(warning);
                Choice(panel, L10n.T("已完成保留天数", "Keep Completed Tasks"),
                    [L10n.T("7 天", "7 Days"), L10n.T("30 天", "30 Days"), L10n.T("90 天", "90 Days"), L10n.T("永久", "Forever")],
                    _settings.CompletedRetentionDays switch { 7 => 0, 90 => 2, 0 => 3, _ => 1 },
                    i => _settings.CompletedRetentionDays = new[] { 7, 30, 90, 0 }[i]);
                break;
            case 5:
                BuildUpdater(Section($"Miya Island · {UpdateService.Current} Pocket"));
                panel = Section(L10n.T("本机", "Local"));
                Row(panel, L10n.T("本地数据", "Local Data"), ActionButton(L10n.T("打开文件夹", "Open Folder"), () => OpenDirectory(System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiyaIsland"))));
                Row(panel, L10n.T("手机接收文件", "Received Files"), ActionButton(L10n.T("打开文件夹", "Open Folder"), () => OpenDirectory(TransferView.Inbox)));
                Row(panel, L10n.T("应用", "Application"), ActionButton(L10n.T("退出程序", "Quit App"), () => ((App)Application.Current).ExitApplication()));
                panel = Section(L10n.T("重置与卸载", "Reset & Uninstall"));
                Row(panel, L10n.T("恢复所有默认", "Reset All Settings"), ActionButton(L10n.T("重置…", "Reset…"), ResetAll),
                    L10n.T("包括头像、问候与开机自启动", "Includes avatar, greetings, and autostart"));
                Row(panel, L10n.T("卸载此副本", "Uninstall This Copy"), ActionButton(L10n.T("卸载小岛…", "Uninstall…"), UninstallPocket, "Button.Danger"),
                    L10n.T("保留个人设置、任务、VPS 配置和接收文件", "Keeps your settings, tasks, VPS config, and received files"));
                break;
            case 6:
                panel = Section(L10n.T("待机标题", "Standby Title"));
                Text(panel, L10n.T("标题", "Title"), _settings.Title, 80, v => _settings.Title = string.IsNullOrWhiteSpace(v) ? "Miya Island" : v);
                Choice(panel, L10n.T("标题与悬浮歌词字体", "Title & Lyrics Font"), UiFonts.Choices, UiFonts.ChoiceIndex(_settings.FontFamily), i => _settings.FontFamily = UiFonts.Choices[i]);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                actions.Children.Add(ActionButton(L10n.T("选颜色…", "Pick Color…"), () => { PickColor(false); Refresh(); }));
                if (_settings.UseCustomTitleColor)
                    actions.Children.Add(ActionButton(L10n.T("跟随主题", "Follow Theme"), () => { _settings.UseCustomTitleColor = false; Changed(); Refresh(); }, "Button.Ghost"));
                Row(panel, L10n.T("标题颜色", "Title Color"), actions);
                BuildGreeting(Section(L10n.T("问候", "Greetings")));
                break;
            case 7:
                BuildVpsSettings(Section(L10n.T("运行状态", "Server Status")));
                break;
            case 8:
                BuildVisualizerPage();
                break;
        }
        _loading = false;
    }
    private IslandText? _updateStatus;
    private Button? _updateAction;

    private void BuildUpdater(StackPanel panel)
    {
        var updater = UpdateService.Shared;
        _updateAction = ActionButton(updater.ButtonText, () => _ = updater.ActAsync((App)Application.Current), "Button.Primary");
        _updateAction.MinWidth = 96;
        var releasePage = ActionButton(L10n.T("下载页", "Release Page"), () =>
        {
            try { Process.Start(new ProcessStartInfo(PocketRelease.ReleasesPage) { UseShellExecute = true }); }
            catch { }
        }, "Button.Ghost");
        releasePage.Margin = new Thickness(6, 0, 0, 0);
        releasePage.ToolTip = L10n.T("在浏览器打开 GitHub 正式版下载页", "Open GitHub Releases page in browser");
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(_updateAction);
        controls.Children.Add(releasePage);
        Row(panel, L10n.T("软件更新", "Software Update"), controls);
        _updateStatus = Hint("");
        panel.Children.Add(_updateStatus);
        Toggle(panel, L10n.T("自动检查并下载", "Auto Check & Download"), _settings.AutoUpdate, enabled =>
        {
            _settings.AutoUpdate = enabled;
            if (enabled) updater.Schedule(true);
            else updater.Disable();
        }, L10n.T("启动后和每 12 小时检查一次。点「重启更新」才会安装。", "Checks on startup and every 12 hours. Installs only when you click Restart to Update."));
        RenderUpdate();
    }

    private void RenderUpdate()
    {
        if (_page != 5 || _updateAction == null || _updateStatus == null) return;
        var updater = UpdateService.Shared;
        _updateStatus.Text = updater.Status;
        _updateAction.Content = updater.ButtonText;
        _updateAction.IsEnabled = !updater.Installing;
        System.Windows.Automation.AutomationProperties.SetName(_updateAction, updater.ButtonText);
    }

    private Brush Ink(string key)=>(Brush)FindResource(key);
    private IslandText Label(string text, string ink="Brush.Ink") => ThemeService.Dynamic(
        new IslandText { Text=text, FontSize=14, VerticalAlignment=VerticalAlignment.Center, TextWrapping=TextWrapping.Wrap },
        Control.ForegroundProperty, ink);
    private IslandText Hint(string text)
    {
        var hint = Label(text, "Brush.Ink3");
        hint.FontSize = 12;
        hint.Margin = new Thickness(0, 3, 0, 3);
        return hint;
    }
    private void Percent(StackPanel panel, string label, int min, int max, double initial, Action<double> update)
    {
        var value = Label($"{initial:0}%", "Brush.Ink2");
        value.Width = 48;
        value.TextAlignment = TextAlignment.Right;
        var slider = new Slider { Minimum=min, Maximum=max, Value=initial, Width=136, TickFrequency=1, IsSnapToTickEnabled=true };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_,e) => { update(e.NewValue); value.Text=$"{e.NewValue:0}%"; Changed(); };
        Row(panel,label,new StackPanel { Orientation=Orientation.Horizontal, Children={slider,value} });
    }
    private void Pixels(StackPanel panel, string label, int min, int max, double initial, Action<double> update)
    {
        var value = Label($"{initial:0} px", "Brush.Ink2");
        value.Width = 52;
        value.TextAlignment = TextAlignment.Right;
        var slider = new Slider { Minimum=min, Maximum=max, Value=initial, Width=136, TickFrequency=1, IsSnapToTickEnabled=true };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_,e) => { update(e.NewValue); value.Text=$"{e.NewValue:0} px"; Changed(); };
        Row(panel,label,new StackPanel { Orientation=Orientation.Horizontal, Children={slider,value} });
    }
    public void SyncLyricsVisibility()
    {
        if (_lyricsVisible == null || _lyricsVisible.IsChecked == _settings.ShowLyrics) return;
        _syncLyrics = true;
        try { _lyricsVisible.IsChecked = _settings.ShowLyrics; }
        finally { _syncLyrics = false; }
    }
    private void OpenDirectory(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute=true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, L10n.T("打开文件夹", "Open Folder")); }
    }
    private void Row(StackPanel panel,string label,UIElement control,string? hint=null)
    {
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        var grid=new Grid {MinHeight=46};grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var words=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,6,10,6)};words.Children.Add(Label(label));if(hint is not null){words.Children.Add(Hint(hint));}grid.Children.Add(words);
        Grid.SetColumn(control,1);grid.Children.Add(control);panel.Children.Add(ThemeService.Dynamic(new Border {BorderThickness=new Thickness(0,0,0,1),Child=grid},Border.BorderBrushProperty,"Brush.Separator"));
    }
    private CheckBox Toggle(StackPanel panel,string label,bool value,Action<bool> update,string? hint=null)
    {
        var check=new CheckBox {Style=(Style)FindResource("ToggleSwitch"),IsChecked=value,VerticalAlignment=VerticalAlignment.Center};
        check.Checked+=(_,_)=>{update(true);Changed();};check.Unchecked+=(_,_)=>{update(false);Changed();};Row(panel,label,check,hint);return check;
    }
    private void Choice(StackPanel panel,string label,string[] values,int selected,Action<int> update)
    {
        var combo=new ComboBox {ItemsSource=values,SelectedIndex=selected,Width=160,VerticalAlignment=VerticalAlignment.Center};
        combo.SelectionChanged+=(_,_)=>{if(combo.SelectedIndex>=0){update(combo.SelectedIndex);Changed();}};Row(panel,label,combo);
    }
    private void Text(StackPanel panel,string label,string value,int limit,Action<string> update,string? hint=null)
    {
        var input=new TextBox {Text=value,MaxLength=limit,Width=180,VerticalAlignment=VerticalAlignment.Center};input.TextChanged+=(_,_)=>{update(input.Text);Changed();};Row(panel,label,input,hint);
    }
    private Button ActionButton(string label,Action action,string style="Button.Glass")
    {var button=new Button {Content=label,Style=(Style)FindResource(style),Margin=new Thickness(0,6,0,0)};button.Click+=(_,_)=>action();return button;}
    private void Changed()
    {
        if (_loading || _syncLyrics) return;
        if (!_changes.IsEnabled) _changes.Start();
    }
    private async void UninstallPocket()
    {
        var app = (App)Application.Current;
        if (app.PreparingRemoval || app.IsExiting) return;
        if (app.TransferInUse || UpdateService.Shared.Busy)
        {
            MessageBox.Show(this,
                L10n.T("请先结束互传或等待更新任务完成。", "Please finish any active file transfer or update first."),
                L10n.T("暂时无法卸载", "Cannot Uninstall Yet"));
            return;
        }
        var folder = AppDomain.CurrentDomain.BaseDirectory;
        if (MessageBox.Show(this,
            L10n.T(
                "将退出小岛，移除以下目录中与清单一致的程序文件，并取消指向此副本的开机启动项。\n\n" + folder +
                "\n\n个人设置、头像、任务、VPS 配置和收到的文件都会保留。程序文件优先移入回收站，系统不支持时可能永久删除。\n\n确认卸载？",
                "Miya Island will exit, remove the app files in this folder matching its manifest, and disable autostart for this copy.\n\n" + folder +
                "\n\nYour settings, avatar, tasks, VPS config, and received files will be kept. App files are sent to Recycle Bin when supported.\n\nUninstall now?"),
            L10n.T("卸载 Miya Island", "Uninstall Miya Island"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        app.PreparingRemoval = true;
        try
        {
            await PocketUninstall.PrepareAsync(() => app.IsExiting || app.TransferInUse || UpdateService.Shared.Busy);
        }
        catch (Exception)
        {
            app.PreparingRemoval = false;
            if (IsLoaded) MessageBox.Show(this,
                L10n.T("未移除任何文件。请检查便携包是否完整、Windows PowerShell 是否可用，以及互传或更新是否仍在进行。",
                       "No files were removed. Check that the portable package is intact, PowerShell is available, and no transfer or update is running."),
                L10n.T("卸载未启动", "Uninstall Cancelled"));
            return;
        }
        app.SaveSettings();
        app.ExitApplication();
    }

    private void ResetAll()
    {
        if (MessageBox.Show(this,
            L10n.T("恢复默认头像、问候和所有偏好，并关闭开机自启动？任务和收到的文件会保留。",
                   "Reset avatar, greetings, and all preferences to defaults, and disable autostart? Tasks and received files will be kept."),
            L10n.T("恢复默认设置", "Reset Settings"), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try
        {
            new AutostartService().Disable();new AvatarService().ResetToDefault();
            var defaults=new AppearanceSettings();
            foreach(var property in typeof(AppearanceSettings).GetProperties().Where(p => p.CanWrite))property.SetValue(_settings,property.GetValue(defaults));
            L10n.Apply(_settings.EffectiveLanguage);
            var app = (App)Application.Current;
            UpdateService.Shared.Schedule(_settings.AutoUpdate);
            app.SetLyricsVisible(false);
            Changed();app.CenterIsland();Refresh();
        }
        catch(Exception ex){MessageBox.Show(this,L10n.T("恢复默认失败：","Reset failed: ")+ex.Message,L10n.T("设置","Settings"));Refresh();}
    }
    // 呼吸灯颜色：头像的光环和角标绑定在呼吸灯上，会一起变色
    private void BuildIndicatorColor(StackPanel panel)
    {
        var colors=new StackPanel {Orientation=Orientation.Horizontal};
        foreach(var tint in new[]{"#FF8B7CFF","#FFD884C0","#FFFF8FAE","#FFF0B878","#FF4FBF8E","#FF6FB7FF","#FFFFFFFF"})
        {
            var selected=string.Equals(_settings.IndicatorColor,tint,StringComparison.OrdinalIgnoreCase);
            var swatch=new Border {Width=14,Height=14,CornerRadius=new CornerRadius(7),Background=(Brush)new BrushConverter().ConvertFromString(tint)!,BorderThickness=new Thickness(selected?2:1)};
            swatch.SetResourceReference(Border.BorderBrushProperty,selected?"Brush.Ink":"Brush.Separator");
            var button=ActionButton("●",()=>{_settings.IndicatorColor=tint;Changed();Refresh();});button.Content=swatch;button.Padding=new Thickness(0);button.Width=28;button.ToolTip=selected?L10n.T("当前颜色","Current Color"):null;colors.Children.Add(button);
        }
        colors.Children.Add(ActionButton(L10n.T("自定义…","Custom…"),()=>{PickColor(true);Refresh();}));
        Row(panel,L10n.T("颜色","Color"),colors);
    }
    private void PickColor(bool indicator)
    {
        using var picker=new System.Windows.Forms.ColorDialog {FullOpen=true};
        var color=(Color)ColorConverter.ConvertFromString(indicator?_settings.IndicatorColor:_settings.TitleColor);
        picker.Color=System.Drawing.Color.FromArgb(color.A,color.R,color.G,color.B);
        if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
        var result=$"#FF{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";if(indicator)_settings.IndicatorColor=result;else {_settings.TitleColor=result;_settings.UseCustomTitleColor=true;}Changed();
    }
    private void Window_Loaded(object sender,RoutedEventArgs e)
    {
        var area=SystemParameters.WorkArea;
        if (_settings.SettingsLeft is double left && _settings.SettingsTop is double top &&
            System.Windows.Forms.Screen.AllScreens.Any(s => PositionPolicy.CanRestore(left + 16, top + 16,
                Width - 2 * SettingsSurface.Margin.Left, Height - 2 * SettingsSurface.Margin.Top, WindowPosition.Area(this, s))))
        { Left = left - PositionInset; Top = top - PositionInset; }
        else {Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;}
    }
    private void Header_MouseDown(object sender,MouseButtonEventArgs e){if(e.LeftButton==MouseButtonState.Pressed && e.OriginalSource is not Button)DragMove();}
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
    partial void BuildAutostart(StackPanel panel);
    partial void BuildLyricSettings(StackPanel panel);
    partial void BuildBlur(StackPanel panel);
    partial void BuildMicroInteractions(StackPanel panel);
    partial void BuildVisualizerPage();
    partial void TeardownVisualizerPreview();
}
