using System.Globalization;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

public static class TaskPresentation
{
    public static bool IsCompleted(TaskItem task, DateTime now) => task.Done ||
        (task.LastCompletedFor is { } at && at.Date == now.Date);

    public static string Label(TaskItem task, DateTime now)
    {
        if (task.Remind is not { } rule) return string.Empty;
        if (rule.Repeat == RepeatKind.Daily) return L10n.T($"每天 {rule.Time}", $"Daily {rule.Time}");
        if (rule.Repeat == RepeatKind.Weekly && rule.Weekdays.Count > 0)
        {
            string[] names = L10n.IsEnglish
                ? ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"]
                : ["日", "一", "二", "三", "四", "五", "六"];
            return string.Join(" ", rule.Weekdays.OrderBy(d => ((int)d + 6) % 7).Select(d => names[(int)d])) + " " + rule.Time;
        }
        if (!DateTime.TryParseExact(rule.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return rule.Time;
        var day = date.Date == now.Date ? L10n.T("今天", "Today") : date.Date == now.Date.AddDays(-1) ? L10n.T("昨天", "Yesterday") : date.ToString("MM-dd");
        var overdue = DateTime.TryParseExact($"{rule.Date} {rule.Time}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) && due < now && !IsCompleted(task, now);
        return (overdue ? L10n.T("已过期 · ", "Overdue · ") : "") + day + " " + rule.Time;
    }

    public static bool TryCreateReminder(string date, string time, RepeatKind repeat, IEnumerable<DayOfWeek> weekdays,
        out TaskReminder? reminder, out string error)
    {
        reminder = null;
        error = string.Empty;
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            error = L10n.T("日期请用 yyyy-MM-dd", "Use yyyy-MM-dd for date");
        else if (!DateTime.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            error = L10n.T("时间请用 HH:mm", "Use HH:mm for time");
        var days = weekdays.Distinct().ToList();
        if (error.Length == 0 && repeat == RepeatKind.Weekly && days.Count == 0) error = L10n.T("请选择至少一个星期", "Select at least one weekday");
        if (error.Length > 0) return false;
        reminder = new TaskReminder { Date = date, Time = time, Repeat = repeat, Weekdays = days };
        return true;
    }
}
