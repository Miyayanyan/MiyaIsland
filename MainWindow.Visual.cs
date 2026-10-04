using System.Windows;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland;

public partial class MainWindow
{
    private readonly AutostartService _autostart = new();
    private bool _startupGreetingShown;
    private void SelectNavigation(UIElement panel)
    {
        MusicNav.IsChecked = panel == MusicPanel;
        ReminderNav.IsChecked = panel == ReminderPanel;
        DownloadNav.IsChecked = panel == DownloadPanel;
        ScreenshotNav.IsChecked = panel == ScreenshotPanel;
        SettingsNav.IsChecked = panel == SettingsPanel || panel == AdvancedSettingsPanel;
    }
    private void UpdateHeaderGreeting()
    {
        if (HeaderGreeting is null) return;
        var hour = DateTime.Now.Hour;
        var greeting = hour < 6 ? "夜深了" : hour < 12 ? "上午好" : hour < 18 ? "下午好" : "晚上好";
        HeaderGreeting.Text = _appearance.StartupGreetingEnabled ? $"{greeting}，{_appearance.Nickname}" : _appearance.Title;
    }
    private void ShowStartupGreeting()
    {
        if (_startupGreetingShown) return;
        _startupGreetingShown = true;
        var summary = _scheduler.GetSummary(DateTime.Now);
        var result = new GreetingService().TryGetStartupGreeting(new GreetingContext
        {
            Enabled = _appearance.StartupGreetingEnabled, LastGreetingAt = _appearance.LastGreetingAt,
            Nickname = _appearance.Nickname,
            Summary = new GreetingSummary { TodayCount = summary.TodayCount, OverdueCount = summary.OverdueCount,
                DoneTodayCount = summary.DoneTodayCount, NextTitle = summary.Next?.Title, NextTime = summary.Next?.Time }
        });
        if (result is null) return;
        ShowCompact(result.Title);
        _appearance.LastGreetingAt = DateTime.Now;
        try { _appearanceService.Save(_appearance); } catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }
    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (!_appearanceReady) return;
        try
        {
            if (AutostartCheck.IsChecked == true)
                _autostart.Enable(Environment.ProcessPath ?? throw new InvalidOperationException("无法找到当前程序路径"));
            else _autostart.Disable();
            AutostartHint.Text = AutostartCheck.IsChecked == true ? "登录 Windows 后启动" : "默认关闭";
        }
        catch (Exception ex)
        {
            _appearanceReady = false;
            try { AutostartCheck.IsChecked = _autostart.IsEnabled(); } catch { AutostartCheck.IsChecked = false; }
            _appearanceReady = true;
            AutostartHint.Text = ex.Message;
        }
    }
    private void HeaderExpand_Click(object sender, RoutedEventArgs e) { if (_expanded) Collapse(); else Expand(); }
    private void FullSettings_Click(object sender, RoutedEventArgs e) => ShowPanel(AdvancedSettingsPanel);
    private void QuickSettings_Click(object sender, RoutedEventArgs e) => ShowPanel(SettingsPanel);
}
