using System.Windows;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland;

/// <summary>
/// 把任务页的专注计时接上设置和提醒：时长存进 appearance.json，
/// 到点借用现成的问候卡片说一声（不记进问候历史）。安静模式、或者正有任务提醒
/// 占着小岛时就不弹，计时本身照样换到下一段停在任务页里。
/// </summary>
public partial class MainWindow
{
    private bool _focusTimerAttached;

    private void TasksPanel_Loaded(object sender, RoutedEventArgs e)
    {
        if (_focusTimerAttached) return;   // Loaded 可能来不止一次
        _focusTimerAttached = true;
        TasksPanel.FocusMinutesChanged += minutes =>
        {
            _appearance.FocusMinutes = minutes;
            try { _appearanceService.Save(_appearance); } catch { }
        };
        TasksPanel.FocusTimerCompleted += wasFocus =>
        {
            if (_appearance.QuietMode || _activeReminder is not null || _reminderQueue.Count > 0) return;
            if (!IsVisible) ((App)Application.Current).SetIslandVisible(true);
            ShowGreeting(new GreetingResult
            {
                Title = wasFocus ? L10n.T("专注完成，休息一下吧", "Focus complete — time for a break") : L10n.T("休息好了，继续吗", "Break's over — ready to focus?"),
                Subtitle = wasFocus ? L10n.T("休息已经准备好，在任务页点开始", "Your break timer is ready in Tasks") : L10n.T("下一轮专注已经准备好，在任务页点开始", "Your next focus session is ready in Tasks")
            }, record: false);
        };
        TasksPanel.SetFocusMinutes(_appearance.FocusMinutes);
    }
}
