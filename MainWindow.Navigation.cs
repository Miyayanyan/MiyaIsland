using System.Windows;
using MiyaIsland.Services;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MiyaIsland;

public partial class MainWindow
{
    private MiyaMotion.Host? _navMotion;
    private Action<int>? _navSelect;
    private int _selectedTab;
    private void UpdateNavigation(UIElement panel)
    {
        int previous = _selectedTab;
        var panels = new UIElement[] { MusicPanel, ReminderPanel, TransferPanel };
        _selectedTab = Array.IndexOf(panels, panel);
        var icons=new[]{NavMusicIcon,NavTasksIcon,NavTransferIcon};
        var keys=new[]{"Music","Tasks","Transfer"};
        for (var i = 0; i < icons.Length; i++)
        {
            icons[i].Filled = i == _selectedTab;
            icons[i].Data = (Geometry)FindResource("Icon." + keys[i] + (i == _selectedTab ? "Filled" : ""));
        }
        var width = (NavTrack.ActualWidth > 0 ? NavTrack.ActualWidth : 140) / panels.Length;
        NavLens.Width = width;
        double targetX = _selectedTab * width;
        bool still = _appearance.ReduceMotion || _appearance.QuietMode;
        if (!still && _appearance.SlidingTabSpringEnabled)
        {
            if (_navMotion == null)
            {
                _navMotion = new MiyaMotion.Host();
                _navSelect = _navMotion.Navigation(NavTrack,NavLens,previous);
            }
            _navSelect!(_selectedTab);
        }
        else
        {
            _navMotion?.Dispose();
            _navMotion = null;
            _navSelect = null;
            Motion.Move(NavLensPosition, TranslateTransform.XProperty, targetX, still ? 0 : 220);
        }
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
