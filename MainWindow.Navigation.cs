using System.Windows;
using MiyaIsland.Services;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MiyaIsland;

public partial class MainWindow
{
    private int _selectedTab;
    private void UpdateNavigation(UIElement panel)
    {
        var panels = new UIElement[] { MusicPanel, ReminderPanel, TransferPanel };
        _selectedTab = Array.IndexOf(panels, panel);
        var icons=new[]{NavMusicIcon,NavTasksIcon,NavTransferIcon};
        var keys=new[]{"Music","Tasks","Transfer"};
        for (var i = 0; i < icons.Length; i++)
        {
            icons[i].Filled = i == _selectedTab;
            icons[i].Data = (Geometry)FindResource("Icon." + keys[i] + (i == _selectedTab ? "Filled" : ""));
        }
        var width = (NavTrack.ActualWidth > 0 ? NavTrack.ActualWidth : ExpandedContent.Width - 86) / panels.Length;
        NavLens.Width = width;
        Motion.Move(NavLensPosition, TranslateTransform.XProperty, _selectedTab * width,
            _appearance.ReduceMotion ? 0 : 220);
    }

    private void NavTrack_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        var panels = new UIElement[] { MusicPanel, ReminderPanel, TransferPanel };
        var buttons = new[] { NavMusic, NavTasks, NavTransfer };
        var index = (_selectedTab + (e.Key == Key.Right ? 1 : panels.Length - 1)) % panels.Length;
        ShowPanel(panels[index]); buttons[index].Focus(); e.Handled = true;
    }
}
