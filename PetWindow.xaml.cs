using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland;

public partial class PetWindow : Window
{
    private readonly PetState _state;
    private readonly PetStateService _stateService;
    private readonly Random _random = new();
    private readonly DispatcherTimer _roamTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _lifeTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _bubbleTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private bool _isPlaying;
    private bool _sleeping;
    private DateTime _lastManualMove = DateTime.MinValue;

    public event Action? StateChanged;

    public PetWindow(PetState state, PetStateService stateService)
    {
        InitializeComponent();
        _state = state;
        _stateService = stateService;
        _roamTimer.Tick += (_, _) => Roam();
        _lifeTimer.Tick += (_, _) => UpdateLife();
        _bubbleTimer.Tick += (_, _) => HideBubble();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var area = SystemParameters.WorkArea;
        if (_state.Left is double left && _state.Top is double top &&
            left < area.Right - 60 && left + Width > area.Left + 60 &&
            top < area.Bottom - 60 && top + Height > area.Top + 60)
        {
            Left = left;
            Top = top;
        }
        else
        {
            Left = area.Right - Width - 34;
            Top = area.Bottom - Height - 20;
        }

        _state.IsVisible = true;
        SaveState();
        StartIdleAnimation();
        ShowBubble(GetGreeting());
        _roamTimer.Start();
        _lifeTimer.Start();
    }

    public void SetMusicPlaying(bool isPlaying)
    {
        if (_isPlaying == isPlaying) return;
        _isPlaying = isPlaying;
        if (isPlaying)
        {
            WakeUp();
            StartDanceAnimation();
            ShowBubble("听见音乐啦，一起跳舞吧 ♪");
        }
        else
        {
            StopCharacterAnimations();
            StartIdleAnimation();
        }
    }

    public void RecallToIsland(double islandLeft, double islandTop, double islandWidth)
    {
        WakeUp();
        BeginAnimation(LeftProperty, null);
        BeginAnimation(TopProperty, null);
        var targetLeft = islandLeft + (islandWidth - Width) / 2;
        var targetTop = Math.Max(SystemParameters.WorkArea.Top + 48, islandTop + 48);
        AnimateWindowTo(targetLeft, targetTop, 420);
        ShowBubble("你叫我回来啦？");
    }

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        BeginAnimation(LeftProperty, null);
        BeginAnimation(TopProperty, null);
        var startLeft = Left;
        var startTop = Top;
        try { DragMove(); } catch { }

        var moved = Math.Abs(Left - startLeft) + Math.Abs(Top - startTop) > 5;
        if (moved)
        {
            _lastManualMove = DateTime.UtcNow;
            SavePosition();
        }
        else
        {
            Interact();
        }
    }

    private void Interact()
    {
        WakeUp();
        _state.InteractionCount++;
        _state.Affection = Math.Min(100, _state.Affection + 1);
        _state.Energy = Math.Min(100, _state.Energy + 4);
        _state.LastInteractionUtc = DateTime.UtcNow;
        SaveState();
        ShowBubble(GetInteractionLine());

        PetTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(0, -13, TimeSpan.FromMilliseconds(130))
            {
                AutoReverse = true,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void Roam()
    {
        if (_sleeping || _isPlaying || DateTime.UtcNow - _lastManualMove < TimeSpan.FromSeconds(18)) return;
        var area = SystemParameters.WorkArea;
        var targetLeft = area.Left + _random.NextDouble() * Math.Max(1, area.Width - Width);
        var targetTop = area.Bottom - Height - 8 - _random.NextDouble() * 55;
        PetScale.ScaleX = targetLeft < Left ? -1 : 1;
        AnimateWindowTo(targetLeft, targetTop, 2200 + _random.Next(900));
    }

    private void AnimateWindowTo(double left, double top, int milliseconds)
    {
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var leftAnimation = new DoubleAnimation(Left, left, duration) { EasingFunction = ease };
        var topAnimation = new DoubleAnimation(Top, top, duration) { EasingFunction = ease };
        leftAnimation.Completed += (_, _) =>
        {
            BeginAnimation(LeftProperty, null);
            BeginAnimation(TopProperty, null);
            Left = left;
            Top = top;
            SavePosition();
        };
        BeginAnimation(LeftProperty, leftAnimation);
        BeginAnimation(TopProperty, topAnimation);
    }

    private void UpdateLife()
    {
        if (_isPlaying)
        {
            _state.DanceSeconds += 30;
            _state.Affection = Math.Min(100, _state.Affection + (_state.DanceSeconds % 180 == 0 ? 1 : 0));
        }

        _state.Energy = Math.Max(0, _state.Energy - (_isPlaying ? 2 : 1));
        if (_state.Energy <= 8 && !_isPlaying) GoToSleep();
        SaveState();
    }

    private void GoToSleep()
    {
        if (_sleeping) return;
        _sleeping = true;
        StopCharacterAnimations();
        SleepText.Visibility = Visibility.Visible;
        PetRotate.Angle = -6;
        PetImage.Opacity = 0.82;
        PetScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.96, 1.01, TimeSpan.FromSeconds(1.8))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
    }

    private void WakeUp()
    {
        if (!_sleeping) return;
        _sleeping = false;
        _state.Energy = Math.Max(_state.Energy, 28);
        SleepText.Visibility = Visibility.Collapsed;
        PetRotate.Angle = 0;
        PetImage.Opacity = 1;
        StopCharacterAnimations();
        if (_isPlaying) StartDanceAnimation(); else StartIdleAnimation();
    }

    private void StartIdleAnimation()
    {
        PetTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(0, -4, TimeSpan.FromSeconds(1.9))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
    }

    private void StartDanceAnimation()
    {
        StopCharacterAnimations();
        PetTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(0, -10, TimeSpan.FromMilliseconds(550))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
            });
        PetRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new DoubleAnimation(-2.5, 2.5, TimeSpan.FromMilliseconds(550))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
    }

    private void StopCharacterAnimations()
    {
        PetTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        PetRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
        PetScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        PetTranslate.Y = 0;
        PetRotate.Angle = 0;
        PetScale.ScaleY = 1;
    }

    private string GetGreeting() => _state.Affection switch
    {
        < 5 => "……你是在叫我吗？",
        < 15 => "我回来啦，今天也陪着你。",
        < 30 => "找到你啦！要一起玩吗？",
        _ => "最喜欢你啦，我会一直待在这里。"
    };

    private string GetInteractionLine()
    {
        string[] lines = _state.Personality switch
        {
            "有点害羞" => ["唔……再点一下也可以。", "你好呀，我还在学着认识你。", "皇冠没有歪吧？"],
            "开始亲近" => ["我开始喜欢这里啦。", "你一叫我，我就会回来。", "今天也要开心一点呀。"],
            "活泼黏人" => ["陪我一会儿嘛！", "嘿嘿，被你发现啦。", "放首歌，我们一起跳舞！"],
            _ => ["最最喜欢你啦！", "今天也由我守着 Miya Island。", "不许偷偷把我忘掉哦。"]
        };
        return lines[_random.Next(lines.Length)];
    }

    private void ShowBubble(string text)
    {
        BubbleText.Text = text;
        SpeechBubble.Visibility = Visibility.Visible;
        SpeechBubble.Opacity = 0;
        SpeechBubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        _bubbleTimer.Stop();
        _bubbleTimer.Start();
    }

    private void HideBubble()
    {
        _bubbleTimer.Stop();
        var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
        animation.Completed += (_, _) => SpeechBubble.Visibility = Visibility.Collapsed;
        SpeechBubble.BeginAnimation(OpacityProperty, animation);
    }

    private void SavePosition()
    {
        _state.Left = Left;
        _state.Top = Top;
        SaveState();
    }

    private void SaveState()
    {
        try { _stateService.Save(_state); } catch { }
        StateChanged?.Invoke();
    }

    protected override void OnClosed(EventArgs e)
    {
        _roamTimer.Stop();
        _lifeTimer.Stop();
        _bubbleTimer.Stop();
        _state.IsVisible = false;
        SavePosition();
        base.OnClosed(e);
    }
}
