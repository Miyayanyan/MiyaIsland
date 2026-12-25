using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MiyaIsland.Controls;

/// <summary>
/// 任务页顶上的专注计时（番茄钟）：15/3、25/5、50/10 三档，开始 / 暂停 / 重置，
/// 点“专注”两个字可以手动换到休息。倒计时按结束时刻算，不数 Tick，
/// 所以窗口收起、电脑卡一下都不会走慢；到点只换到下一段并停住，不自己接着跑。
/// 状态只活在内存里（关掉程序就没了），只有选的时长会存进设置。
/// </summary>
public partial class TasksView
{
    private readonly DispatcherTimer _focusTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _focusMinutes = 25;
    private bool _focusBreak;                 // false = 专注，true = 休息
    private bool _focusRunning;
    private TimeSpan _focusRemaining = TimeSpan.FromMinutes(25);
    private DateTime _focusEndsAt;
    private bool _focusTimerWired;

    /// <summary>选了别的时长，调用方存进设置。</summary>
    public event Action<int>? FocusMinutesChanged;
    /// <summary>一段跑完了；参数是刚跑完的那段是不是专注。</summary>
    public event Action<bool>? FocusTimerCompleted;

    private TimeSpan FocusLength => TimeSpan.FromMinutes(
        _focusBreak ? _focusMinutes switch { 15 => 3, 50 => 10, _ => 5 } : _focusMinutes);

    /// <summary>打开时套用存下来的时长。正在跑的话不打扰它。</summary>
    public void SetFocusMinutes(int minutes)
    {
        WireFocusTimer();
        _focusMinutes = minutes is 15 or 50 ? minutes : 25;
        (_focusMinutes == 15 ? Focus15 : _focusMinutes == 50 ? Focus50 : Focus25).IsChecked = true;
        if (!_focusRunning) ResetFocus();
    }

    private void WireFocusTimer()
    {
        if (_focusTimerWired) return;
        _focusTimerWired = true;
        _focusTimer.Tick += (_, _) => TickFocus();
        RenderFocus();
    }

    private void FocusMinutes_Checked(object sender, RoutedEventArgs e)
    {
        // XAML 里 25 默认选中，InitializeComponent 期间就会来一次，那时后面的控件还没建好。
        if (FocusProgress is null || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var minutes)) return;
        WireFocusTimer();
        if (minutes == _focusMinutes) return;
        _focusMinutes = minutes;
        _focusBreak = false;
        ResetFocus();
        FocusMinutesChanged?.Invoke(minutes);
    }

    private void FocusToggle_Click(object sender, RoutedEventArgs e)
    {
        WireFocusTimer();
        if (_focusRunning)
        {
            _focusRemaining = RemainingFocus();
            _focusRunning = false;
            _focusTimer.Stop();
        }
        else
        {
            if (_focusRemaining <= TimeSpan.Zero) _focusRemaining = FocusLength;
            _focusEndsAt = DateTime.UtcNow + _focusRemaining;
            _focusRunning = true;
            _focusTimer.Start();
        }
        RenderFocus();
    }

    private void FocusReset_Click(object sender, RoutedEventArgs e) => ResetFocus();

    private void FocusPhase_Click(object sender, RoutedEventArgs e)
    {
        _focusBreak = !_focusBreak;
        ResetFocus();
    }

    private void ResetFocus()
    {
        _focusRunning = false;
        _focusTimer.Stop();
        _focusRemaining = FocusLength;
        RenderFocus();
    }

    private TimeSpan RemainingFocus() => _focusRunning
        ? TimeSpan.FromTicks(Math.Max(0, (_focusEndsAt - DateTime.UtcNow).Ticks))
        : _focusRemaining;

    private void TickFocus()
    {
        if (RemainingFocus() > TimeSpan.Zero) { RenderFocus(); return; }
        var wasFocus = !_focusBreak;
        _focusBreak = !_focusBreak;
        ResetFocus();                       // 下一段准备好但不自动开始
        FocusTimerCompleted?.Invoke(wasFocus);
    }

    private void RenderFocus()
    {
        if (FocusProgress is null) return;
        var remaining = RemainingFocus();
        // 向上取整到秒：刚开始的那一秒显示 25:00，而不是立刻跳到 24:59。
        var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        FocusTimeText.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        FocusPhaseButton.Content = _focusBreak ? Services.L10n.T("休息", "Break") : Services.L10n.T("专注", "Focus");
        FocusToggleIcon.Data = (Geometry)FindResource(_focusRunning ? "Icon.Pause" : "Icon.Play");
        FocusToggleButton.ToolTip = _focusRunning ? Services.L10n.T("暂停", "Pause") : Services.L10n.T("开始", "Start");
        var length = FocusLength.TotalSeconds;
        FocusProgress.Value = length > 0 ? DesktopCompat.Clamp((1 - remaining.TotalSeconds / length) * 100, 0, 100) : 0;
    }
}
