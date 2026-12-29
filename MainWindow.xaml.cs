using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brushes = System.Windows.Media.Brushes;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace MiyaIsland;

public partial class MainWindow : Window
{
    private const double CollapsedWidth = NormalBarWidthPolicy.DefaultWidth;
    private const double CollapsedHeight = 42;
    private const double ExpandedWidth = 430;
    private const double ExpandedHeight = 332;
    private const double ExpandedRadius = 28;
    // 固定画布四周的阴影边距（未缩放的 DIP，固定 478x400 保持 Lucent 光学纹理坐标系稳定）
    private const double CanvasMargin = 24;
    private const double CanvasWidth = 478;
    private const double CanvasHeight = 400;
    private const double ExpandMilliseconds = 340;
    private const double CollapseMilliseconds = 260;
    private const double SilkExpandMilliseconds = 385;
    private const double SilkCollapseMilliseconds = 295;

    public static readonly DependencyProperty MorphProgressProperty = DependencyProperty.Register(
        nameof(MorphProgress), typeof(double), typeof(MainWindow),
        new PropertyMetadata(1.0, (d, _) => ((MainWindow)d).ApplyMorph()));

    private readonly record struct IslandShape(double Width, double Height, double Radius);
    private static readonly IslandShape CollapsedShape = new(CollapsedWidth, CollapsedHeight, CollapsedHeight / 2);
    private static readonly IslandShape ExpandedShape = new(ExpandedWidth, ExpandedHeight, ExpandedRadius);
    private double NormalBarWidth => NormalBarWidthPolicy.Clamp(_appearance?.NormalBarWidth ?? CollapsedWidth);
    private IslandShape NormalBarShape => new(NormalBarWidth, CollapsedHeight, CollapsedHeight / 2);
    private readonly IEasingFunction _expandEase = new SpringEase { DampingRatio = .88, AngularFrequency = 8.4 };
    private readonly IEasingFunction _collapseEase = new SineEase { EasingMode = EasingMode.EaseInOut };
    private IslandShape _shapeFrom = CollapsedShape;
    private IslandShape _shapeTo = CollapsedShape;
    private IslandShape _currentShape = CollapsedShape;
    private bool _morphExpanding;
    private bool _morphUseSilkScroll;
    private double _morphMilliseconds = ExpandMilliseconds;
    private double _contentOpacityFrom;
    private double _appliedScale = 1;

    private readonly MusicSession _music;
    private readonly VolumeService _volume = new();
    private readonly TaskStore _taskStore;
    private readonly List<TaskItem> _tasks = [];
    private readonly ReminderScheduler _scheduler;
    private readonly Queue<(TaskItem Task, DateTime Occurrence)> _reminderQueue = new();
    private (TaskItem Task, DateTime Occurrence)? _activeReminder;
    private bool _reminderWasHidden;
    private static readonly IslandShape RemindShape = new(380, 136, 26);
    private UIElement? _targetContent;
    private readonly Dictionary<UIElement, double> _layerOpacities = [];
    private readonly AppearanceSettingsService _appearanceService;
    private readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool _compact;
    private bool _positionRestored;
    private WindowPosition.SlideHandle? _snapSlide;
    private UIElement[]? _contentLayers;
    private readonly DispatcherTimer _compactTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private IslandShape CompactShape => EffectiveRestStyle == "Orb" ? new(32,32,16) : new(104,30,15);
    private bool _expanded;
    private bool _settingVolume = true;
    private string _currentTrackKey = string.Empty;
    private string _currentTrackTitle = string.Empty;
    private string _currentTrackArtist = string.Empty;
    private AppearanceSettings _appearance;
    private DateTime _notificationUntil;
    private string _floatingCurrentText = "播放音乐后显示歌词";
    private string _floatingNextText = string.Empty;
    private bool _lastMediaPlaying;
    private System.Windows.Media.Imaging.BitmapSource? _musicCover;
    private double _horizontalCenter = double.NaN;

    public MainWindow(MusicSession music, AppearanceSettings appearance, string? dataDirectory = null, bool startTimers = true)
    {
        InitializeComponent();
        _pressClock.Add(AdvanceHeader02);
        IslandHost.LostMouseCapture += (_, _) => ReleaseHeader02();
        SourceInitialized += (_, _) => UpdateBlur();
        _appearanceService = new AppearanceSettingsService(dataDirectory);
        _taskStore = new TaskStore(dataDirectory);
        InitializeAutoCollapse();
        _greetingExpiry.Tick += (_, _) => { _greetingExpiry.Stop(); if (_greetingVisible) Collapse(); };
        _appearance = appearance;
        _music = music;
        _music.StateChanged += RenderMusic;
        TransferSurface.SessionChanged += active =>
        {
            TransferDot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (!active) QueueAutoCollapse();
        };
        // 手机经 VPS 发来的文件后台自动收下后，和别的提醒一样在收起态说一句
        // （局域网直传一直没有单独提醒，文件只进互传页的记录）。不主动弹开小岛。
        if (startTimers) RelayService.Shared.FilesReceived += ShowCompact;
        IsVisibleChanged += (_,_) =>
        {
            if (!IsVisible) { _transferAfterReminder = false; TransferSurface.EndOnHide(); }
            else if (_selectedTab == 2) TransferSurface.Visit();
        };
        ApplyAppearance(resizeWindow: true);
        UpdateIslandLockVisual();

        _tasks.AddRange(_taskStore.Load());
        TaskRetention.Prune(_tasks, DateTime.Now, _appearance.CompletedRetentionDays);
        _scheduler = new ReminderScheduler(_tasks);
        var startup = _scheduler.CatchUpOnStartup(DateTime.Now);
        _taskStore.Save(_tasks);
        TasksPanel.DefaultReminderTime = _appearance.DefaultReminderTime;
        TasksPanel.Attach(_tasks, _scheduler);
        TasksPanel.Changed += () => _taskStore.Save(_tasks);
        if (startup.OverdueCount > 0) ShowCompact(L10n.T($"有 {startup.OverdueCount} 件过期任务", startup.OverdueCount == 1 ? "1 overdue task" : $"{startup.OverdueCount} overdue tasks"));

        _reminderTimer.Tick += (_, _) => CheckReminders();
        if (startTimers) _reminderTimer.Start();
        _compactTimer.Tick += (_, _) => UpdateCompactContent();
        if (startTimers) IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { UpdateCompactContent(); _compactTimer.Start(); }
            else _compactTimer.Stop();
        };
        _compact = !IsTopDocked && EffectiveRestStyle != "Normal";
        InitializeVisualizers(startTimers);
        InitializeMicroInteractions();
        UpdateCompactContent(); UpdateNavigation(MusicPanel);
        SnapIslandShape();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyAppearance(resizeWindow: true);
        if (!_positionRestored) { RestorePosition(); _positionRestored = true; }
        RenderMusic(_music.State);

        _settingVolume = true;
        var volume = _volume.GetVolume() * 100;
        VolumeSlider.Value = volume;
        VolumeText.Text = $"{volume:0}%";
        _settingVolume = false;
    }

    public double MorphProgress
    {
        get => (double)GetValue(MorphProgressProperty);
        set => SetValue(MorphProgressProperty, value);
    }

    public void CenterAtTop()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        // 顶部吸附模式时贴齐屏幕顶边（0 DIP），悬浮模式保持 8 DIP 间距。
        Top = area.Top + (IsTopDocked ? 0 : 8) - CanvasMargin * GetScale();
        _horizontalCenter = Left + Width / 2;
        if (_positionRestored) SavePosition();
    }

    private void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_barResizing) return;
        if (CanResizeNormalBar && IsPointerOnBarResizeEdge(e))
        {
            _barEdgeEntered = true;
            return;
        }
        _barEdgeEntered = false;
        if (!_compact || IsTopDocked) Expand();
    }

    private void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        _barEdgeEntered = false;
        if (_barResizing) return;
        QueueAutoCollapse();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_barResizing || FindVisualParent<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject) is not null)
            return;

        if (e.ClickCount == 1)
        {
            if (!_expanded) { BeginUnifiedDrag(e, fromExpanded: false); PressHeader02(); }
            else DragExpandedIsland(e);
        }
    }

    // 展开后，面板里的空白处也能拖动；按钮、输入框、滑块、下拉框、列表项和滚动条照常响应。
    private void ExpandedContent_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_expanded || e.ClickCount != 1 || IsInteractive(e.OriginalSource as DependencyObject)) return;
        DragExpandedIsland(e);
    }

    private void DragExpandedIsland(MouseButtonEventArgs e)
    {
        if (_appearance.IslandLocked || e.LeftButton != MouseButtonState.Pressed) return;
        BeginUnifiedDrag(e, fromExpanded: true);
    }

    private bool IsInteractive(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.PasswordBox or System.Windows.Controls.Slider or System.Windows.Controls.ComboBox
                or System.Windows.Controls.ListBoxItem or System.Windows.Controls.Primitives.ScrollBar
                or System.Windows.Controls.Primitives.Thumb or System.Windows.Documents.Hyperlink)
                return true;
            if (element == LyricWell && _music.CanRetryLyrics) return true; // 没歌词时歌词框可以点击重新查找
            if (element == ExpandedContent) return false;
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private static T? FindVisualParent<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match) return match;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void IslandLock_Click(object sender, RoutedEventArgs e)
    {
        _appearance.IslandLocked = !_appearance.IslandLocked;
        UpdateIslandLockVisual();
        try { _appearanceService.Save(_appearance); ((App)Application.Current).SettingsChangedFromIsland(); } catch { }
        ShowCompact(_appearance.IslandLocked ? L10n.T("灵动岛位置已锁定", "Position Locked") : L10n.T("灵动岛位置已解锁", "Position Unlocked"));
    }

    private void UpdateIslandLockVisual()
    {
        if (IslandLockButton is null) return;
        IslandLockIcon.Data = IconGeometry(_appearance.IslandLocked ? "Icon.Lock" : "Icon.Unlock");
        RestLockIcon.Visibility = !_expanded && _appearance.IslandLocked ? Visibility.Visible : Visibility.Collapsed;
        IslandLockButton.ToolTip = _appearance.IslandLocked ? L10n.T("解锁灵动岛位置", "Unlock Position") : L10n.T("锁定灵动岛位置", "Lock Position");
        UpdateBarResizeHandles();
    }

    private void Expand()
    {
        if (_expanded || _activeReminder is not null || _greetingVisible) return;
        _barEdgeEntered = false;
        _compact = false;
        _expanded = true;
        if (_selectedTab == 2) TransferSurface.Visit();
        BeginHeaderGreeting();
        MorphTo(ExpandedShape, expanding: true);
        UpdateVisualizers();
    }

    private void Collapse()
    {
        if (_activeReminder is not null) return;
        _barEdgeEntered = false;
        StopHeaderGreeting();
        _greetingVisible = false; _greetingExpiry.Stop();
        _expanded = false;
        _compact = !IsTopDocked && EffectiveRestStyle != "Normal";
        MorphTo(RestShapeForCurrentMode(), expanding: false);
        UpdateVisualizers();
    }

    // 窗口大小不变，只让岛变形。一个进度值同时驱动尺寸、圆角、阴影和内容透明度，
    // 打断时从当前形状继续，不会跳。
    private bool _morphing;
    private void MorphTo(IslandShape target, bool expanding)
    {
        if (_appearance.ReduceMotion || _appearance.QuietMode) { SnapIslandShape(); return; }
        if(expanding)FlashDispersion();
        _shapeFrom = _currentShape;
        _shapeTo = target;
        _morphExpanding = expanding;
        _targetContent = _activeReminder is not null ? ReminderContent : _greetingVisible ? GreetingContent : _expanded ? ExpandedContent : null;
        bool fromExpanded = !expanding && _shapeFrom.Height > 120 && _activeReminder is null && !_greetingVisible;
        _morphUseSilkScroll = IsTopDocked && ((expanding && _targetContent == ExpandedContent) || fromExpanded);
        _morphMilliseconds = _morphUseSilkScroll
            ? (expanding ? SilkExpandMilliseconds : SilkCollapseMilliseconds)
            : (target == CompactShape || _shapeFrom == CompactShape ? 300 : expanding ? ExpandMilliseconds : CollapseMilliseconds);
        _layerOpacities[GreetingContent] = GreetingContent.Opacity;
        _layerOpacities[ExpandedContent] = ExpandedContent.Opacity;
        _layerOpacities[ReminderContent] = ReminderContent.Opacity;
        _contentOpacityFrom = _targetContent?.Opacity ?? 0;
        // Start from the currently displayed geometry, including when direction reverses.
        _morphing=true;
        UpdateInteractionPerformancePause();
        if (TryMotion02(target, expanding)) return;
        StopMotion02();
        var morphAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(_morphMilliseconds));
        Timeline.SetDesiredFrameRate(morphAnim, 120);
        BeginAnimation(MorphProgressProperty, morphAnim);
    }

    private void ApplyMorph()
    {
        if (IslandHost is null) return;
        var progress = MorphProgress;
        bool finished = progress >= 1;
        if (finished) _morphing = false;

        if (_morphUseSilkScroll)
        {
            var scroll = TopDockPolicy.EvaluateSilkScroll(progress, _morphExpanding);
            var rest = _morphExpanding ? _shapeFrom : _shapeTo;
            var full = _morphExpanding ? _shapeTo : _shapeFrom;
            double w = Lerp(rest.Width, full.Width, scroll.WidthFactor);
            double h = Math.Max(rest.Height, Lerp(rest.Height, full.Height, scroll.HeightFactor));
            double r = Lerp(rest.Radius, full.Radius, scroll.RadiusFactor);
            SetIslandShape(new IslandShape(w, h, r));

            HeaderContent.Opacity = finished ? (_expanded ? 0 : 1) : scroll.CollapsedOpacity;
            HeaderContent.IsHitTestVisible = !_expanded && _activeReminder is null && !_greetingVisible;
            ScrollEdgeLip.Opacity = finished ? 0 : scroll.LipOpacity;

            ExpandedContentShift.Y = 0;
            bool showExpanded = finished ? (_expanded && _activeReminder is null) : (h > rest.Height + 6);
            ExpandedContent.Opacity = showExpanded ? 1 : 0;
            ExpandedContent.IsHitTestVisible = _targetContent == ExpandedContent && (finished || progress > 0.85);
            GreetingContent.Opacity = 0; GreetingContent.IsHitTestVisible = false;
            ReminderContent.Opacity = 0; ReminderContent.IsHitTestVisible = false;

            if (finished)
            {
                ResetScrollBands();
            }
            else
            {
                ApplyScrollBand(BandTopBar, BandTopBarShift, scroll.Band1Opacity, -3.0);
                ApplyScrollBand(BandMusicHero, BandMusicHeroShift, scroll.Band2Opacity, -4.5);
                ApplyScrollBand(LyricWell, BandMusicLyricsShift, scroll.Band3Opacity, -5.0);
                ApplyScrollBand(BandMusicBottom, BandMusicBottomShift, scroll.Band4Opacity, -3.5);
            }

            if (finished) UpdateInteractionPerformancePause();
            return;
        }

        ScrollEdgeLip.Opacity = 0;
        ResetScrollBands();
        var eased = (_morphMilliseconds == 300 || _morphExpanding ? _expandEase : _collapseEase).Ease(progress);
        SetIslandShape(new IslandShape(
            Lerp(_shapeFrom.Width, _shapeTo.Width, eased),
            Lerp(_shapeFrom.Height, _shapeTo.Height, eased),
            Lerp(_shapeFrom.Radius, _shapeTo.Radius, eased)));

        // Fade in place so text stays on the same raster grid (decoupled rest header never flies).
        var elapsed = progress * _morphMilliseconds;
        double opacity;
        if (_morphExpanding)
        {
            var t = Motion.Smooth((elapsed - 70) / 195);
            opacity = Lerp(_contentOpacityFrom, 1, t);
            ExpandedContentShift.Y = 0;
            if (_targetContent == ExpandedContent)
                HeaderContent.Opacity = 1 - Motion.Smooth(progress / 0.25);
        }
        else
        {
            opacity = Lerp(_contentOpacityFrom, 0, Motion.Smooth(elapsed / 115));
            ExpandedContentShift.Y = 0;
            if (_activeReminder is null && !_greetingVisible)
            {
                double compactness = IsTopDocked ? 0 : DesktopCompat.Clamp((NormalBarWidth - _currentShape.Width) / Math.Max(1, NormalBarWidth - CompactShape.Width), 0, 1);
                HeaderContent.Opacity = Motion.Smooth((progress - 0.58) / 0.42) * (1 - compactness);
            }
        }
        _contentLayers ??= [ExpandedContent, ReminderContent, GreetingContent];
        foreach (var layer in _contentLayers)
        {
            layer.Opacity = layer == _targetContent ? opacity : Lerp(_layerOpacities.GetValueOrDefault(layer), 0, Motion.Smooth(elapsed / 115));
            layer.IsHitTestVisible = layer == _targetContent;
        }
        if (finished) UpdateInteractionPerformancePause();
    }

    private static void ApplyScrollBand(UIElement band, TranslateTransform shift, double opacity, double maxShiftY)
    {
        band.Opacity = opacity;
        shift.Y = (1.0 - opacity) * maxShiftY;
    }

    private void ResetScrollBands()
    {
        BandTopBar.Opacity = 1; BandTopBarShift.Y = 0;
        BandMusicHero.Opacity = 1; BandMusicHeroShift.Y = 0;
        LyricWell.Opacity = 1; BandMusicLyricsShift.Y = 0;
        BandMusicBottom.Opacity = 1; BandMusicBottomShift.Y = 0;
    }

    private void SetIslandShape(IslandShape shape)
    {
        _currentShape = shape;
        bool lucentActive = ClassicFinish.Visibility == Visibility.Collapsed;

        // 阴影和 Classic 磨砂边缘带仅在非 Lucent 模式下可见，避免 Lucent 展开/缩放动画期间无谓更新。
        if (!lucentActive)
        {
            var expandedness = DesktopCompat.Clamp((shape.Height - CollapsedHeight) / (ExpandedHeight - CollapsedHeight), 0, 1);
            IslandShadow.BlurRadius = Lerp(18, 34, expandedness);
            IslandShadow.ShadowDepth = Lerp(4, 10, expandedness);
            IslandShadow.Opacity = ThemeService.Current.Light ? .18 : ThemeService.Current.Clear ? .22 : Lerp(.32,.45,expandedness);

            // GlassPolicy：边缘带 = clamp(0.2h, 6, 22)
            var band = DesktopCompat.Clamp(shape.Height * 0.2, 6, 22);
            GlassEdge.BorderThickness = new Thickness(Math.Max(2, band * 0.3));
            GlassEdgeBlur.Radius = band;
        }
        var restShape = RestShapeForCurrentMode();
        var compactness = IsTopDocked ? 0 : DesktopCompat.Clamp((NormalBarWidth - shape.Width) / Math.Max(1, NormalBarWidth - CompactShape.Width), 0, 1);
        double restIndicatorY = IsTopDocked ? Math.Max(4, (restShape.Height - 9) * 0.5) : 16.5;
        var indicatorX = Lerp(_greetingVisible ? 18 : 14, EffectiveRestStyle == "Orb" ? 11.5 : 11, compactness);
        var indicatorY = Lerp(_greetingVisible ? 31.5 : restIndicatorY, (CompactShape.Height - 9) / 2, compactness);
        StatusIndicator.Margin = new Thickness(indicatorX, indicatorY, 0, 0);
        StatusIndicator.Visibility = !_appearance.AvatarEnabled && !(_compact && EffectiveRestStyle=="Pill" && _lastMediaPlaying) && _activeReminder is null && !_greetingVisible ? Visibility.Visible : Visibility.Hidden;

        // 展开顶栏与收起态头像/呼吸点保持同一垂直中心线，头像右侧预留充足呼吸留白。
        double expandedTop = IsTopDocked ? Math.Max(4, (restShape.Height - 28) * 0.5) : 7;
        ExpandedContent.Margin = new Thickness(0, expandedTop, 0, 0);
        BandLeadColumn.Width = new GridLength(_appearance.AvatarEnabled ? 42 : 26);

        // 收起态顶栏始终锁定在静止态宽高与水平居中，展开/收起时仅淡入淡出，彻底消除文字漂移。
        HeaderContent.Width = restShape.Width;
        HeaderContent.Height = restShape.Height;
        HeaderContent.Margin = new Thickness(0);
        HeaderLeadColumn.Width = new GridLength(_appearance.AvatarEnabled ? 38 : 26);
        if (!_morphing)
            HeaderContent.Opacity = (_expanded || _activeReminder is not null || _greetingVisible) ? 0 : (1 - compactness);
        HeaderContent.IsHitTestVisible = !_expanded && (!_compact || IsTopDocked) && _activeReminder is null && !_greetingVisible;
        HeaderContent.Visibility = _activeReminder is null && !_greetingVisible ? Visibility.Visible : Visibility.Hidden;

        CompactContent.Opacity = EffectiveRestStyle == "Orb" ? 0 : compactness;
        RestLockIcon.Visibility = !_expanded && _appearance.IslandLocked ? Visibility.Visible : Visibility.Collapsed;
        CompactIcon.Visibility = _expanded ? Visibility.Collapsed : CompactIcon.Visibility;
        if (!_morphing)
        {
            UpdateTitleBrush();
            UpdateHeaderText();
        }
        UpdateAvatarGeometry();
        ApplyTopDockVisuals(shape, lucentActive);
        UpdateBarResizeHandles();
        UpdatePillReminderDot();
        UpdateBlur();
    }

    private void SnapIslandShape()
    {
        StopMotion02();
        _morphing=false;
        _morphUseSilkScroll = false;
        BeginAnimation(MorphProgressProperty, null);
        if (!_expanded && _activeReminder is null) _compact = !IsTopDocked && EffectiveRestStyle != "Normal";
        SetIslandShape(_activeReminder is not null ? RemindShape : _greetingVisible ? GreetShape : _expanded ? ExpandedShape : RestShapeForCurrentMode());
        ScrollEdgeLip.Opacity = 0;
        ResetScrollBands();
        ExpandedContent.Opacity = _expanded && _activeReminder is null ? 1 : 0;
        GreetingContent.Opacity = _greetingVisible ? 1 : 0;
        GreetingContent.IsHitTestVisible = _greetingVisible;
        ReminderContent.Opacity = _activeReminder is not null ? 1 : 0;
        ReminderContent.IsHitTestVisible = _activeReminder is not null;
        ExpandedContentShift.Y = 0;
        ExpandedContent.IsHitTestVisible = _expanded;
        UpdateInteractionPerformancePause();
        UpdateBlur();
        UpdateVisualizers();
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;

    private bool _hasRenderedMusicOnce;
    private void RenderMusic(MusicState state)
    {
        bool playingChanged = _lastMediaPlaying != state.IsPlaying;
        if (playingChanged)
        {
            _lastMediaPlaying = state.IsPlaying;
            WakeLucent();
        }
        bool trackChanged = _hasRenderedMusicOnce && !string.Equals(_currentTrackKey, state.TrackKey, StringComparison.Ordinal) && !string.IsNullOrEmpty(state.Title);
        _hasRenderedMusicOnce = true;
        _currentTrackKey = state.TrackKey; _currentTrackTitle = state.Title; _currentTrackArtist = state.Artist;

        bool canMicro = _appearance.CanAnimateMicroInteractions();
        string displayTitle = !state.HasSession ? L10n.T("没有正在播放的音乐", "Not Playing") : state.Title;
        string displayArtist = !state.HasSession ? L10n.T("打开音乐软件后会显示在这里", "Play music in any app to see it here") : state.Artist;
        string displayCurrentLine = state.CurrentLine switch
        {
            "纯音乐，请欣赏 ♪" => L10n.T("纯音乐，请欣赏 ♪", "Instrumental ♪"),
            _ when state.HasLyrics => state.CurrentLine,
            "播放音乐后自动匹配歌词" => L10n.T("播放音乐后自动匹配歌词", "Lyrics appear when music plays"),
            "正在匹配歌词…" => L10n.T("正在匹配歌词…", "Finding Lyrics…"),
            "暂未找到同步歌词" => L10n.T("暂未找到同步歌词", "No Synced Lyrics"),
            "暂时无法载入歌词" => L10n.T("暂时无法载入歌词", "Lyrics Unavailable"),
            _ => state.CurrentLine
        };

        if (trackChanged && canMicro && _expanded)
        {
            MicroInteractions.RevealText(SongTitle, displayTitle, _appearance.EffectiveTextRevealMode, reduced: false);
            MicroInteractions.RevealText(SongArtist, displayArtist, _appearance.EffectiveTextRevealMode, reduced: false);
            MicroInteractions.PulseCover(MusicCover, reduced: false);
        }
        else
        {
            SongTitle.Text = displayTitle;
            SongArtist.Text = displayArtist;
        }

        PlayIcon.Data = IconGeometry(state.IsPlaying ? "Icon.Pause" : "Icon.Play");
        if (playingChanged && canMicro && _expanded)
            MicroInteractions.MorphIcon(PlayIcon, reduced: false);
        if (!ReferenceEquals(_musicCover, state.Cover))
        {
            _musicCover = state.Cover;
            AudioVisualizerService.Shared.UpdateAlbumCover(_musicCover);
            if (_musicCover is null) MusicCover.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.Primary");
            else MusicCover.Background = new ImageBrush(_musicCover) { Stretch = Stretch.UniformToFill };
        }
        PlaybackProgress.Value = state.Duration.TotalSeconds > 0
            ? DesktopCompat.Clamp(state.Position.TotalSeconds / state.Duration.TotalSeconds * 100, 0, 100) : 0;
        PlaybackTimeText.Text = FormatTime(state.Position);
        PlaybackDurationText.Text = FormatTime(state.Duration);
        PreviousLyricText.Text = state.PreviousLine; CurrentLyricText.Text = displayCurrentLine; NextLyricText.Text = state.NextLine;
        // 译文只在有的时候占一行，没有译文的歌布局和原来一模一样。
        TranslationLyricText.Text = _appearance.LyricShowTranslation ? state.CurrentTranslation : "";
        TranslationLyricText.Visibility = TranslationLyricText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var canRetry = _music.CanRetryLyrics;
        if (canRetry) NextLyricText.Text = L10n.T("轻点重试", "Retry");
        LyricWell.Cursor = canRetry ? Cursors.Hand : null;
        LyricWell.ToolTip = canRetry ? L10n.T("重新查找歌词", "Retry") : null;
        _floatingCurrentText = displayCurrentLine; _floatingNextText = state.NextLine;
        if (DateTime.Now >= _notificationUntil)
            SetCompactMusicDisplay(!state.HasSession ? _appearance.Title : state.HasLyrics && displayCurrentLine != "♪" ? displayCurrentLine : $"♫  {state.Title}");
    }

    private void SetCompactMusicDisplay(string musicText)
    {
        _renderingMusic = true;
        try
        {
        if (_appearance.ShowLyrics)
            ShowCompact(_appearance.Title);
        else if (!_expanded)
            ShowCompact(musicText);
        }
        finally { _renderingMusic = false; }
    }

    private void RestoreCompactMusicDisplay()
    {
        if (string.IsNullOrWhiteSpace(_currentTrackKey))
        {
            ShowCompact(_appearance.Title);
            return;
        }

        ShowCompact(_music.State.HasLyrics && !string.IsNullOrWhiteSpace(_floatingCurrentText)
            ? _floatingCurrentText
            : $"♫  {_currentTrackTitle}");
    }

    private Geometry IconGeometry(string key) => (Geometry)FindResource(key);

    // 收起态文字左侧的独立图标位。旧代码在文字前拼 ♫ / ⏰ 字符，
    // 这里把它们换成矢量图标，调用处的文字保持不变。
    private bool _renderingMusic;
    private void ShowCompact(string text)
    {
        if (!_renderingMusic) _notificationUntil = DateTime.Now.AddSeconds(6);
        string? iconKey = null;
        foreach (var (prefix, key) in CompactPrefixes)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;
            iconKey = key;
            text = text[prefix.Length..].TrimStart();
            break;
        }

        _restDisplayText = text; _restIconKey = iconKey; UpdateHeaderText();
    }

    private static readonly (string Prefix, string IconKey)[] CompactPrefixes =
    [
        ("♫", "Icon.Music"),
        ("⏰", "Icon.Bell")
    ];

    private static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private async void Previous_Click(object sender, RoutedEventArgs e) { EmitSparkAt(sender as UIElement, warm: false, count: 7); await _music.PreviousAsync(); }
    private async void Play_Click(object sender, RoutedEventArgs e) { EmitSparkAt(PlayButton, warm: true, count: 10); await _music.TogglePlayAsync(); }
    private async void Next_Click(object sender, RoutedEventArgs e) { EmitSparkAt(sender as UIElement, warm: false, count: 7); await _music.NextAsync(); }

    private async void LyricWell_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_music.CanRetryLyrics) return;
        e.Handled = true;
        await _music.RetryLyricsAsync();
    }

    private async void ImportLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentTrackKey))
        {
            CurrentLyricText.Text = L10n.T("请先播放一首歌再导入歌词", "Play a song before importing lyrics");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = L10n.T("选择同步歌词文件", "Import Lyrics"),
            Filter = L10n.T("LRC 同步歌词 (*.lrc)|*.lrc|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*", "LRC Lyrics (*.lrc)|*.lrc|Text Files (*.txt)|*.txt|All Files (*.*)|*.*")
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            await _music.ImportLyricsAsync(dialog.FileName);
            ShowCompact(L10n.T("歌词导入成功", "Lyrics Imported"));
        }
        catch (Exception ex)
        {
            CurrentLyricText.Text = L10n.T($"导入失败：{ex.Message}", $"Import failed: {ex.Message}");
        }
    }

    private void FloatingLyrics_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).SetLyricsVisible(!_appearance.ShowLyrics);
    public void UpdateLyricsVisibility()
    {
        FloatingLyricsLabel.Text = _appearance.ShowLyrics ? L10n.T("关悬浮", "Hide") : L10n.T("悬浮词", "Lyrics");
        FloatingLyricsButton.SetResourceReference(
            System.Windows.Controls.Control.BackgroundProperty,
            _appearance.ShowLyrics ? "Brush.Lens" : "Brush.Well");
        RenderMusic(_music.State);
    }
    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeText is null) return;
        VolumeText.Text = $"{e.NewValue:0}%";
        if (!_settingVolume) _volume.SetVolume((float)(e.NewValue / 100));
    }

    private void ShowPanel(UIElement panel)
    {
        var changed = panel.Visibility != Visibility.Visible;
        foreach (var tab in new UIElement[] { MusicPanel, ReminderPanel, TransferPanel })
            tab.Visibility = tab == panel ? Visibility.Visible : Visibility.Collapsed;
        if (changed) Motion.Reveal(panel, _appearance.ReduceMotion || _appearance.QuietMode);
        UpdateNavigation(panel);
        if (panel == TransferPanel) TransferSurface.Visit();
        UpdateVisualizers();
    }

    private void MusicTab_Click(object sender, RoutedEventArgs e) { EmitSparkAt(NavMusic, warm: false, count: 6); ShowPanel(MusicPanel); }
    private void ReminderTab_Click(object sender, RoutedEventArgs e) { EmitSparkAt(NavTasks, warm: false, count: 6); TasksPanel.Refresh(); ShowPanel(ReminderPanel); }
    private void TransferTab_Click(object sender, RoutedEventArgs e) { EmitSparkAt(NavTransfer, warm: false, count: 6); ShowPanel(TransferPanel); }
    private bool _transferAfterReminder;
    internal bool TransferBusy => TransferSurface.HoldOpen;
    public void OpenTransfer()
    {
        if (_activeReminder is not null) { _transferAfterReminder = true; return; }
        if (_greetingVisible) { _greetingVisible = false; _greetingExpiry.Stop(); }
        Expand();
        ShowPanel(TransferPanel);
    }
    private void SettingsTab_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ShowSettings();

    public void RefreshAppearance()
    {
        TasksPanel.DefaultReminderTime = _appearance.DefaultReminderTime;
        TasksPanel.AnimateRows = _appearance.CanAnimateMicroInteractions();
        if (TaskRetention.Prune(_tasks, DateTime.Now, _appearance.CompletedRetentionDays) > 0) { _taskStore.Save(_tasks); TasksPanel.Refresh(); }
        var previous = _currentShape;
        ApplyAppearance(resizeWindow: true);
        if (!_expanded && _activeReminder is null && previous != _currentShape)
        { SetIslandShape(previous); Collapse(); }
    }
    private void Island_RightClick(object sender, MouseButtonEventArgs e) { ((App)Application.Current).ShowSettings(); e.Handled = true; }

    private string? _titleBrushKey;
    private void UpdateTitleBrush()
    {
        var custom = !_expanded && _appearance.UseCustomTitleColor;
        var key = custom ? _appearance.TitleColor : _expanded ? "Brush.Ink2" : "Brush.Ink";
        if (_titleBrushKey == key) return;
        _titleBrushKey = key;
        if (custom) CompactText.Foreground = BrushFromHex(key,Colors.White);
        else CompactText.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, key);
    }

    private string? _appliedLanguage;
    private void ApplyLanguage()
    {
        var lang = _appearance.EffectiveLanguage;
        L10n.Apply(lang);
        if (_appliedLanguage == lang) return;
        _appliedLanguage = lang;
        NavMusic.ToolTip = L10n.T("音乐", "Music");
        System.Windows.Automation.AutomationProperties.SetName(NavMusic, L10n.T("音乐", "Music"));
        NavTasks.ToolTip = L10n.T("任务提醒", "Tasks");
        System.Windows.Automation.AutomationProperties.SetName(NavTasks, L10n.T("任务", "Tasks"));
        NavTransfer.ToolTip = L10n.T("手机互传", "Transfer");
        System.Windows.Automation.AutomationProperties.SetName(NavTransfer, L10n.T("手机互传", "Transfer"));
        NavScreenshot.ToolTip = L10n.T("截图   Win + Shift + S", "Screenshot (Win + Shift + S)");
        System.Windows.Automation.AutomationProperties.SetName(NavScreenshot, L10n.T("截图", "Screenshot"));
        NavSettings.ToolTip = L10n.T("打开设置", "Settings");
        System.Windows.Automation.AutomationProperties.SetName(NavSettings, L10n.T("设置", "Settings"));
        HeaderCollapseButton.ToolTip = L10n.T("收起", "Collapse");
        var barResizeTip = L10n.T("拖动调整长度，双击恢复默认", "Drag to resize · Double-click to reset");
        if (BarResizeLeft is not null) BarResizeLeft.ToolTip = barResizeTip;
        if (BarResizeRight is not null) BarResizeRight.ToolTip = barResizeTip;
        UpdateIslandLockVisual();

        PrevButton.ToolTip = L10n.T("上一首", "Previous");
        System.Windows.Automation.AutomationProperties.SetName(PrevButton, L10n.T("上一首", "Previous"));
        PlayButton.ToolTip = L10n.T("播放 / 暂停", "Play / Pause");
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, L10n.T("播放 / 暂停", "Play / Pause"));
        NextButton.ToolTip = L10n.T("下一首", "Next");
        System.Windows.Automation.AutomationProperties.SetName(NextButton, L10n.T("下一首", "Next"));
        System.Windows.Automation.AutomationProperties.SetName(PlaybackProgress, L10n.T("播放进度", "Playback Progress"));
        System.Windows.Automation.AutomationProperties.SetName(VolumeSlider, L10n.T("系统音量", "System Volume"));
        FloatingLyricsButton.ToolTip = L10n.T("开关桌面悬浮歌词", "Toggle Floating Lyrics");
        FloatingLyricsLabel.Text = _appearance.ShowLyrics ? L10n.T("关悬浮", "Hide") : L10n.T("悬浮词", "Lyrics");
        ImportLyricsButton.ToolTip = L10n.T("导入本地 LRC 歌词", "Import LRC");

        ReminderDismissButton.Content = L10n.T("忽略", "Dismiss");
        ReminderSnoozeButton.Content = L10n.T("延后 ▾", "Snooze ▾");
        ReminderCompleteButton.Content = L10n.T("完成", "Done");

        TasksPanel.ApplyLanguage();
        TransferSurface.ApplyLanguage();
        if (_music is not null) RenderMusic(_music.State);
    }

    private void ApplyAppearance(bool resizeWindow)
    {
        IslandText.SetMode(this, IslandTextMode.Outline);
        ApplyLanguage();
        CompactText.FontFamily = UiFonts.Resolve(_appearance.FontFamily);
        ((App)Application.Current).UpdateLyricsFont(CompactText.FontFamily);
        ThemeService.Apply(_appearance);
        UpdateTitleBrush();
        if (_appearance.ShowLyrics || !_music.State.HasSession)
        {
            _restDisplayText = _appearance.Title;
            _restIconKey = null;
            UpdateHeaderText();
        }
        StatusIndicator.Fill = BrushFromHex(_appearance.IndicatorColor, Color.FromRgb(139, 124, 255));
        TasksPanel.AnimateRows = _appearance.CanAnimateMicroInteractions();

        var scale = GetScale();
        IslandScaleTransform.ScaleX = scale;
        IslandScaleTransform.ScaleY = scale;
        StartBreathingAnimation();
        IslandAvatar.Configure(new AvatarService().LoadCurrent(), _appearance, StatusIndicator);
        UpdateAvatarGeometry();
        UpdateVisualizers();
        if (!resizeWindow) return;
        if (IsLoaded && double.IsNaN(_horizontalCenter))
            _horizontalCenter = Left + Width / 2;
        // 缩放变化时，保持岛的顶部和水平中心不动；顶部吸附时始终紧贴屏幕顶边中央。
        var islandTop = Top + CanvasMargin * _appliedScale;
        Width = CanvasWidth * scale;
        Height = CanvasHeight * scale;
        _appliedScale = scale;
        SnapIslandShape();
        if (IsLoaded)
        {
            if (IsTopDocked)
            {
                ApplyTopDockPosition(save: false);
            }
            else
            {
                Left = _horizontalCenter - Width / 2;
                Top = islandTop - CanvasMargin * scale;
            }
        }
    }

    private double GetScale() => DesktopCompat.Clamp(_appearance.ScalePercent, 70, 160) / 100.0;

    private string? _breathingKey;
    private void StartBreathingAnimation()
    {
        // ApplyAppearance runs for many unrelated changes; restarting the
        // clock each time snapped the breathing phase and looked like stutter.
        var key = _appearance.AnimateIndicator() ? _appearance.BreathingSpeed : "";
        if (key == _breathingKey) return;
        _breathingKey = key;
        StatusIndicator.BeginAnimation(OpacityProperty, null);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        StatusIndicator.Opacity = 1;
        IndicatorScaleTransform.ScaleX = 1;
        IndicatorScaleTransform.ScaleY = 1;

        if (!_appearance.AnimateIndicator()) return;

        var seconds = _appearance.BreathingSpeed switch
        {
            "慢速" => 2.4,
            "快速" => 1.0,
            _ => 1.7
        };
        var duration = TimeSpan.FromSeconds(seconds);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var opacityAnimation = new DoubleAnimation(0.42, 1, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        var scaleAnimation = new DoubleAnimation(0.92, 1.18, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        // WPF's animation clock defaults to 60 fps even on faster displays.
        // These are Opacity/RenderTransform only (no layout), so let the
        // breathing follow a 120 Hz screen; on 60 Hz this changes nothing.
        var scaleY = scaleAnimation.Clone();
        foreach (var animation in new[] { opacityAnimation, scaleAnimation, scaleY })
            Timeline.SetDesiredFrameRate(animation, 120);
        StatusIndicator.BeginAnimation(OpacityProperty, opacityAnimation);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }

    private static SolidColorBrush BrushFromHex(string value, Color fallback)
    {
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
        catch
        {
            return new SolidColorBrush(fallback);
        }
    }

    private void CheckReminders()
    {
        var dueNow = _scheduler.GetDue(DateTime.Now);
        foreach (var due in dueNow)
        {
            _scheduler.MarkFired(due.Task, due.Occurrence);
            _reminderQueue.Enqueue(due);
        }
        if (dueNow.Count > 0) _taskStore.Save(_tasks);
        if (IsVisible && _expanded && ReminderPanel.IsVisible && !TasksPanel.IsEditorOpen && !TasksPanel.HasOpenMenu)
            TasksPanel.Refresh();
        ShowNextReminder();
    }

    private void ShowNextReminder()
    {
        if (_activeReminder is not null || _reminderQueue.Count == 0) return;
        while (_reminderQueue.Count > 0)
        {
            var candidate = _reminderQueue.Peek();
            if (_tasks.Contains(candidate.Task) && !candidate.Task.Done &&
                !(candidate.Task.LastCompletedFor is { } completed && completed >= candidate.Occurrence)) break;
            _reminderQueue.Dequeue();
        }
        if (_reminderQueue.Count == 0) return;
        if (!IsVisible) _reminderWasHidden = true;
        _greetingVisible = false; _greetingExpiry.Stop();
        _activeReminder = _reminderQueue.Dequeue();
        ReminderCardTitle.Text = _activeReminder.Value.Task.Title;
        var at = _activeReminder.Value.Occurrence;
        var day = at.Date == DateTime.Today ? L10n.T("今天", "Today") : at.Date == DateTime.Today.AddDays(-1) ? L10n.T("昨天", "Yesterday") : at.ToString("MM-dd");
        var repeat = _activeReminder.Value.Task.Remind?.Repeat;
        ReminderCardTime.Text = $"{day} {at:HH:mm}" + (repeat == RepeatKind.Daily ? L10n.T(" · 每天重复", " · Daily") : repeat == RepeatKind.Weekly ? L10n.T(" · 每周重复", " · Weekly") : "");
        MorphTo(RemindShape, expanding: true);
        UpdateVisualizers();
        if (!IsVisible) ((App)Application.Current).SetIslandVisible(true);
    }

    private void ResolveReminder(string action, DateTime? snooze = null)
    {
        if (_activeReminder is not { } active) return;
        if (action is "Complete" or "已完成") _scheduler.Complete(active.Task, DateTime.Now);
        else if (snooze.HasValue) _scheduler.Snooze(active.Task, snooze.Value);
        else _scheduler.Dismiss(active.Task, active.Occurrence);
        _taskStore.Save(_tasks); TasksPanel.Refresh();
        _activeReminder = null;
        string actionLabel = action switch
        {
            "Complete" or "已完成" => L10n.T("已完成", "Completed"),
            "Snooze" or "已延后" => L10n.T("已延后", "Snoozed"),
            _ => L10n.T("已忽略", "Dismissed")
        };
        ShowCompact(L10n.T($"{actionLabel}：{active.Task.Title}", $"{actionLabel}: {active.Task.Title}"));
        StopHeaderGreeting();
        _expanded = false;
        _compact = !IsTopDocked && EffectiveRestStyle != "Normal";
        MorphTo(RestShapeForCurrentMode(), expanding: false);
        UpdateVisualizers();
        ShowNextReminder();
        if (_activeReminder is null && _transferAfterReminder)
        {
            _reminderWasHidden = _transferAfterReminder = false;
            OpenTransfer();
            return;
        }
        if (_activeReminder is null && _reminderWasHidden)
        { _reminderWasHidden = false; ((App)Application.Current).SetIslandVisible(false); }
    }
    private void CompleteReminder_Click(object sender, RoutedEventArgs e) => ResolveReminder("Complete");
    private void DismissReminder_Click(object sender, RoutedEventArgs e) => ResolveReminder("Dismiss");
    private void SnoozeReminder_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        foreach (var (title, delay) in new[]
                 {
                     (L10n.T("10 分钟", "10 min"), TimeSpan.FromMinutes(10)),
                     (L10n.T("30 分钟", "30 min"), TimeSpan.FromMinutes(30)),
                     (L10n.T("1 小时", "1 hour"), TimeSpan.FromHours(1)),
                     (L10n.T("明天同一时间", "Same Time Tomorrow"), TimeSpan.FromDays(1))
                 })
        {
            var item = new System.Windows.Controls.MenuItem { Header = title };
            item.Click += (_, _) => ResolveReminder("Snooze", DateTime.Now + delay);
            menu.Items.Add(item);
        }
        TrackAutoCollapseMenu(menu);
        menu.PlacementTarget = (UIElement)sender; menu.IsOpen = true;
    }

    public async Task TakeScreenshotAsync()
    {
        if (_activeReminder is null) Collapse();
        await Task.Delay(300);
        try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo("snippingtool.exe", "/clip") { UseShellExecute = true }); }
            catch { ShowCompact(L10n.T("无法打开系统截图工具", "Unable to open Snipping Tool")); }
        }
    }
    private async void Screenshot_Click(object sender, RoutedEventArgs e) => await TakeScreenshotAsync();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (Application.Current is App app && !app.IsExiting) { e.Cancel = true; app.SetIslandVisible(false); }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        StopMotion02();
        _navMotion?.Dispose();
        TransferSurface.CloseTransfer();
        _music.StateChanged -= RenderMusic;
        _reminderTimer.Stop();
        StopLucent();
        StopVisualizers();
        SparkOverlay.Clear();
        CloseTopSnapGuides();
        _volume.Dispose();
        _autoCollapseDelay.Stop();
        _greetingDelay.Stop(); _greetingExpiry.Stop();
        _compactTimer.Stop(); _snapSlide?.Stop();
        StopHeaderGreeting();
        base.OnClosed(e);
    }
}
