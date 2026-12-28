using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    partial void BuildGreeting(StackPanel panel)
    {
        if (_settings.QuietMode) { panel.Children.Add(Hint(L10n.T("安静模式已暂停问候，原有设置会保留。", "Greetings are paused in Quiet Mode; your settings are kept."))); return; }
        StackPanel? body = null;
        Toggle(panel, L10n.T("显示问候", "Show Greetings"), _settings.GreetingEnabled, v =>
        {
            _settings.GreetingEnabled = v;
            if (body is not null) SetGroupVisible(body, v);
        }, L10n.T("启动问候最多每 4 小时一次，填写称呼后展开时也会问好", "Shows at most once every 4 hours on startup, and greets you in the header when a nickname is set"));
        body = ConditionalGroup(panel, _settings.GreetingEnabled);
        Text(body, L10n.T("我的称呼", "Nickname"), _settings.Nickname, 12, v => _settings.Nickname = v);
        var editor = new StackPanel();
        var details = new Expander { Header = L10n.T("自定义启动问候", "Custom Startup Greetings"), Content = editor, Margin = new Thickness(0, 8, 0, 4), IsExpanded = _settings.GreetingSource == GreetingSource.CustomOnly };
        details.SetResourceReference(ForegroundProperty, "Brush.Ink2");
        body.Children.Add(details);
        panel = editor;
        Choice(panel, L10n.T("文案来源", "Greeting Source"),
            [L10n.T("内置 + 自定义", "Built-in + Custom"), L10n.T("只用自定义", "Custom Only")],
            _settings.GreetingSource == GreetingSource.CustomOnly ? 1 : 0,
            i => _settings.GreetingSource = i == 1 ? GreetingSource.CustomOnly : GreetingSource.BuiltInAndCustom);
        panel.Children.Add(Hint(L10n.T("还没有自定义问候时会使用内置文案。", "Built-in greetings are used until you add custom ones.")));
        var input = new TextBox { MaxLength = 40, Margin = new Thickness(0, 8, 0, 0) }; panel.Children.Add(input);
        var placeholders = new WrapPanel(); panel.Children.Add(placeholders);
        foreach (var value in new[] { "{name}", "{count}", "{next}", "{nexttime}", "{weekday}" }) placeholders.Children.Add(ActionButton(value, () => { var text = input.Text.Insert(input.CaretIndex, value); if (text.Length <= 40) { var cursor = input.CaretIndex + value.Length; input.Text = text; input.Focus(); input.CaretIndex = cursor; } }, "Button.Ghost"));
        var lines = new StackPanel(); panel.Children.Add(lines);
        void Render() { lines.Children.Clear(); foreach (var value in _settings.CustomGreetings.ToArray()) { var row = new DockPanel(); var remove = ActionButton(L10n.T("删除", "Delete"), () => { _settings.CustomGreetings.Remove(value); Changed(); Render(); }, "Button.Ghost"); DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove); row.Children.Add(Label(value, "Brush.Ink2")); lines.Children.Add(row); } }
        panel.Children.Add(ActionButton(L10n.T("添加问候", "Add Greeting"), () => { var text = input.Text.Trim(); if (text.Length == 0 || _settings.CustomGreetings.Count >= 50) return; _settings.CustomGreetings.Add(text); input.Clear(); Changed(); Render(); })); Render();
        panel.Children.Add(ActionButton(L10n.T("预览问候卡", "Preview Card"), () => ((App)Application.Current).PreviewGreetingCard()));
    }
}
