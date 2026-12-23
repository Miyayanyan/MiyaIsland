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
        double targetX = _selectedTab * width;
        if (_appearance.ReduceMotion || _appearance.QuietMode)
        {
            Motion.Move(NavLensPosition, TranslateTransform.XProperty, targetX, 0);
            NavLensScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            NavLensScale.ScaleX = 1;
        }
        else if (_appearance.SlidingTabSpringEnabled)
        {
            double currentX = NavLensPosition.X;
            NavLensPosition.BeginAnimation(TranslateTransform.XProperty, null);
            NavLensPosition.X = targetX;
            if (Math.Abs(currentX - targetX) > 1.0)
            {
                var slideAnim = new DoubleAnimation(currentX, targetX, TimeSpan.FromMilliseconds(310))
                {
                    EasingFunction = new Controls.SpringEase { DampingRatio = 0.74, AngularFrequency = 14.5 },
                    FillBehavior = FillBehavior.Stop
                };
                Timeline.SetDesiredFrameRate(slideAnim, 120);
                NavLensPosition.BeginAnimation(TranslateTransform.XProperty, slideAnim);
                var stretch = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
                stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.10, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
                Timeline.SetDesiredFrameRate(stretch, 120);
                NavLensScale.BeginAnimation(ScaleTransform.ScaleXProperty, stretch);
            }
        }
        else
        {
            Motion.Move(NavLensPosition, TranslateTransform.XProperty, targetX, 220);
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
