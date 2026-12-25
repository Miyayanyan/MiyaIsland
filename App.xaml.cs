using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Application = System.Windows.Application;

namespace MiyaIsland;

public partial class App : Application
{
    private readonly AppearanceSettingsService _settings = new();
    private AppearanceSettings _appearance = new();
    private MusicSession? _music;
    private MainWindow? _island;
    private SettingsWindow? _settingsWindow;
    private FloatingLyricsWindow? _lyrics;
    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    internal bool PreparingRemoval { get; set; }
    internal bool TransferInUse => _island?.TransferBusy == true || RelayService.Shared.ReceivingCode != null;
    internal bool IsMediaPlaying => _music?.State.IsPlaying == true;
    public bool IsExiting { get; private set; }
    public void ExitApplication() { IsExiting = true; Shutdown(); }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == PocketInstaller.Apply)
        {
            PocketInstaller.RunWorker(e.Args);
            Shutdown();
            return;
        }
        MiyaIsland.Controls.InputModality.Initialize();
        _appearance = _settings.Load();
        L10n.Apply(_appearance.EffectiveLanguage);
        ThemeService.Apply(_appearance);
        var autostart = e.Args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        _music = new MusicSession();
        _island = new MainWindow(_music, _appearance);
        MainWindow = _island;
        CreateTray();
        if (_appearance.ShouldShowIslandOnStartup(autostart)) _island.Show();
        if (_appearance.ShowLyrics) SetLyricsVisible(true);
        _island.BeginStartupGreeting();
        RelayService.Shared.Start(Dispatcher); // 配了 VPS 就自动连，不用打开互传页
        UpdateService.Shared.Available += AnnounceUpdate;
        UpdateService.Shared.Schedule(_appearance.AutoUpdate);
        if (PocketInstaller.Confirm(e.Args) && !_appearance.QuietMode)
            NotifyUpdate(L10n.T($"已更新到 v{UpdateService.Current}", $"Updated to v{UpdateService.Current}"));
        await _music.StartAsync();
    }

    public void SaveSettings() { try { _settings.Save(_appearance); } catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); } }
    public void SetIslandVisible(bool visible)
    {
        if (_island is null) return;
        if (visible) { _island.Show(); _island.Activate(); } else _island.Hide();
    }
    public void SetLyricsVisible(bool visible)
    {
        if (_music is null) return;
        if (visible && _lyrics is null)
        {
            _lyrics = new FloatingLyricsWindow(_appearance.FloatingLyricsLeft, _appearance.FloatingLyricsTop, _appearance.FloatingLyricsLocked, _music, _appearance.FloatingLyricsMonitor, _appearance);
            _lyrics.PreferencesChanged += () => { ApplySharedSettings(); _settingsWindow?.Refresh(); };
            _lyrics.HideRequested += () => SetLyricsVisible(false);
            _lyrics.PositionChangedByUser += (left, top) => { _appearance.FloatingLyricsLeft = left; _appearance.FloatingLyricsTop = top; _appearance.FloatingLyricsMonitor = WindowPosition.Screen(_lyrics).DeviceName; SaveSettings(); };
            _lyrics.LockChangedByUser += locked => { _appearance.FloatingLyricsLocked = locked; SaveSettings(); };
            UpdateLyricsFont(UiFonts.Resolve(_appearance.FontFamily));
            _lyrics.ApplyPreferences();
        }
        _appearance.ShowLyrics = visible;
        if (visible) _lyrics!.Show(); else _lyrics?.Hide();
        _island?.UpdateLyricsVisibility();
        _settingsWindow?.SyncLyricsVisibility();
        SaveSettings();
    }
    public void UpdateLyricsFont(System.Windows.Media.FontFamily font) => _lyrics?.SetLyricFont(font);

    public void ShowTransfer()
    {
        SetIslandVisible(true);
        _island?.OpenTransfer();
    }
    public void ShowSettings()
    {
        if (_settingsWindow is null)
        { _settingsWindow = new SettingsWindow(_appearance, ApplySharedSettings); _settingsWindow.Closed += (_, _) => _settingsWindow = null; }
        _settingsWindow.Show(); _settingsWindow.Activate();
    }
    public void ShowSettingsPage(int page) { ShowSettings(); _settingsWindow?.ShowPage(page); }
    public void ApplySharedSettings() { L10n.Apply(_appearance.EffectiveLanguage); ThemeService.Apply(_appearance); _island?.RefreshAppearance(); ApplyLyricsSettings(); _settingsWindow?.ApplyCapturePreference(); SaveSettings(); }
    public void SettingsChangedFromIsland() { _settingsWindow?.Refresh(); _settingsWindow?.ApplyCapturePreference(); ApplyLyricsSettings(); }
    public void BackgroundBlurFailed()
    {
        _appearance.BackgroundBlur=false;ApplySharedSettings();_island?.NotifyBackdropFailure();
        Dispatcher.BeginInvoke(new Action(()=>_settingsWindow?.Refresh()));
    }
    public GreetingContext CreateGreetingContext() => _island?.GreetingContext() ?? new GreetingContext();
    public void PreviewGreetingCard()=>_island?.PreviewGreetingCard();
    public void CenterIsland() => _island?.CenterAtTop();
    partial void ApplyLyricsSettings();

    private void AnnounceUpdate(Version version)
    {
        if (!_appearance.QuietMode) NotifyUpdate(L10n.T($"v{version} 已就绪。点击打开设置，重启更新。", $"v{version} is ready. Click to open Settings and restart to update."));
    }

    private void NotifyUpdate(string message)
    {
        try { _tray?.ShowBalloonTip(6000, "Miya Island", message, System.Windows.Forms.ToolTipIcon.Info); }
        catch (Exception) { /* Windows may suppress notifications. */ }
    }

    private void CreateTray()
    {
        // Render WPF artwork, then clone the icon before releasing the native bitmap handle.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle((Brush)FindResource("Brush.IslandBase"), new Pen((Brush)FindResource("Brush.Ink2"), 1), new Rect(1,7,30,18),9,9);
            dc.DrawEllipse((Brush)FindResource("Brush.Accent"),null,new Point(11,16),4,4);
        }
        var bitmap = new RenderTargetBitmap(32,32,96,96,PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); stream.Position = 0;
        using var drawing = new System.Drawing.Bitmap(stream);
        var handle = drawing.GetHicon();
        try { using var temporary = System.Drawing.Icon.FromHandle(handle); _trayIcon = (System.Drawing.Icon)temporary.Clone(); }
        finally { DestroyIcon(handle); }
        _tray = new System.Windows.Forms.NotifyIcon { Icon = _trayIcon, Text = "Miya Island", Visible = true };
        _tray.ContextMenuStrip = CreateTrayMenu();
        _tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(() => ShowSettingsPage(5));
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => SetIslandVisible(true));
    }
    private System.Windows.Forms.ContextMenuStrip CreateTrayMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var island = menu.Items.Add(""); island.Click += (_, _) => Dispatcher.Invoke(() => SetIslandVisible(_island?.IsVisible != true));
        var lyrics = menu.Items.Add(""); lyrics.Click += (_, _) => Dispatcher.Invoke(() => SetLyricsVisible(!_appearance.ShowLyrics));
        var screenshot = menu.Items.Add(""); screenshot.Click += async (_, _) => await _island!.TakeScreenshotAsync();
        var quiet=new System.Windows.Forms.ToolStripMenuItem("");menu.Items.Add(quiet);quiet.Click+=(_,_)=>Dispatcher.Invoke(()=>{_appearance.QuietMode=!_appearance.QuietMode;ApplySharedSettings();_settingsWindow?.Refresh();});
        var blur=new System.Windows.Forms.ToolStripMenuItem("") {CheckOnClick=false};menu.Items.Add(blur);
        blur.Click+=(_,_)=>Dispatcher.Invoke(()=>{_appearance.BackgroundBlur=!_appearance.BackgroundBlur;ApplySharedSettings();_settingsWindow?.Refresh();});
        var hide=new System.Windows.Forms.ToolStripMenuItem("") {CheckOnClick=false};menu.Items.Add(hide);
        hide.Click+=(_,_)=>Dispatcher.Invoke(()=>{_appearance.SetHiddenFromCapture(!_appearance.IsHiddenFromCapture());ApplySharedSettings();_settingsWindow?.Refresh();});
        var transfer = menu.Items.Add(""); transfer.Click += (_, _) => Dispatcher.Invoke(ShowTransfer);
        var update = menu.Items.Add("");
        update.Click += (_, _) => Dispatcher.Invoke(() => ShowSettingsPage(5));
        var settings = menu.Items.Add(""); settings.Click += (_, _) => Dispatcher.Invoke(ShowSettings);
        var center = menu.Items.Add(""); center.Click += (_, _) => Dispatcher.Invoke(() => _island?.CenterAtTop());
        var exit = menu.Items.Add(""); exit.Click += (_, _) => Dispatcher.Invoke(ExitApplication);
        menu.Opening += (_, _) =>
        {
            island.Text = _island?.IsVisible == true ? L10n.T("隐藏灵动岛", "Hide Island") : L10n.T("显示灵动岛", "Show Island");
            lyrics.Text = _appearance.ShowLyrics ? L10n.T("隐藏悬浮歌词", "Hide Floating Lyrics") : L10n.T("显示悬浮歌词", "Show Floating Lyrics");
            screenshot.Text = L10n.T("截图", "Screenshot");
            quiet.Text = L10n.T("安静模式", "Quiet Mode");
            quiet.Checked = _appearance.QuietMode;
            blur.Text = L10n.T("背景模糊", "Background Blur");
            blur.Checked = _appearance.BackgroundBlur;
            blur.Enabled = BackdropCapture.IsSupported;
            blur.ToolTipText = BackdropCapture.IsSupported
                ? L10n.T("持续刷新玻璃背景，减少动效可降低刷新频率", "Continuously refreshes backdrop glass; Reduce Motion lowers refresh rate")
                : L10n.T("需要 Windows 10 2004 或更新版本", "Requires Windows 10 2004 or later");
            hide.Text = L10n.T("截图/录屏时隐藏小岛", "Hide from Screenshots & Recording");
            hide.Checked = _appearance.IsHiddenFromCapture();
            hide.Enabled = BackdropCapture.IsSupported;
            transfer.Text = L10n.T("手机互传", "Phone Transfer");
            update.Text = UpdateService.Shared.Ready ? L10n.T("新版已就绪 · 重启更新…", "Update Ready · Restart…") : L10n.T("软件更新", "Software Update");
            settings.Text = L10n.T("设置", "Settings");
            center.Text = L10n.T("重新居中", "Center at Top");
            exit.Text = L10n.T("退出", "Quit");
        };
        return menu;
    }
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        UpdateService.Shared.Available -= AnnounceUpdate;
        UpdateService.Shared.Stop();
        RelayService.Shared.Stop();
        _music?.Dispose();
        _settingsWindow?.Close(); _island?.Close(); _lyrics?.Close();
        AudioVisualizerService.Shared.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.ContextMenuStrip?.Dispose(); _tray.Dispose(); }
        _trayIcon?.Dispose();
        base.OnExit(e);
    }
}
