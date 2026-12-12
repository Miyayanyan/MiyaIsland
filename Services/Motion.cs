using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MiyaIsland.Services;

internal static class Motion
{
    internal static double Smooth(double progress)
    {
        var t = DesktopCompat.Clamp(progress, 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static void Move(TranslateTransform transform, DependencyProperty axis, double target, int milliseconds)
    {
        double current = (double)transform.GetValue(axis);
        transform.BeginAnimation(axis, null);
        transform.SetValue(axis, target);
        if (milliseconds <= 0 || Math.Abs(current - target) < .01) return;
        transform.BeginAnimation(axis, new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    internal static void Reveal(UIElement page, bool reduced)
    {
        page.BeginAnimation(UIElement.OpacityProperty, null);
        if (reduced) return;
        page.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(.28, 1, TimeSpan.FromMilliseconds(155))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
    }
}
