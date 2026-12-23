using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace MiyaIsland.Services;

internal static class WindowPosition
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    internal sealed class SlideHandle
    {
        private EventHandler? _handler;
        public bool IsActive => _handler is not null;

        internal void Attach(EventHandler handler)
        {
            _handler = handler;
            CompositionTarget.Rendering += handler;
        }

        public void Stop()
        {
            if (_handler is null) return;
            CompositionTarget.Rendering -= _handler;
            _handler = null;
        }
    }

    public static Forms.Screen Screen(Window window)
    {
        if (PresentationSource.FromVisual(window) is null) return Forms.Screen.PrimaryScreen!;
        var point = window.PointToScreen(new Point(window.ActualWidth / 2, 24));
        return Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X, (int)point.Y));
    }

    public static WorkArea Area(Window window, Forms.Screen screen)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var area = screen.WorkingArea;
        return new(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
    }

    /// <summary>Moves a window in a single atomic Win32 SetWindowPos call instead of separate Left/Top mutations.</summary>
    public static void MoveFast(Window window, double leftDip, double topDip, DpiScale dpi)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int px = (int)Math.Round(leftDip * dpi.DpiScaleX);
            int py = (int)Math.Round(topDip * dpi.DpiScaleY);
            if (SetWindowPos(hwnd, IntPtr.Zero, px, py, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate))
                return;
        }
        window.Left = leftDip;
        window.Top = topDip;
    }

    /// <summary>Slides a window smoothly synced to DWM VSync (60/120/144Hz+) using CompositionTarget.Rendering.</summary>
    public static SlideHandle Slide(Window window, double left, double top, Action<double, double> step, Action done, double durationMs = 175)
    {
        var handle = new SlideHandle();
        var originLeft = window.Left;
        var originTop = window.Top;
        if (Math.Abs(left - originLeft) < 0.5 && Math.Abs(top - originTop) < 0.5)
        {
            step(left, top);
            done();
            return handle;
        }

        var watch = Stopwatch.StartNew();
        TimeSpan? lastRenderingTime = null;
        handle.Attach((_, args) =>
        {
            if (args is RenderingEventArgs ra)
            {
                if (lastRenderingTime == ra.RenderingTime) return;
                lastRenderingTime = ra.RenderingTime;
            }
            var progress = DesktopCompat.Clamp(watch.Elapsed.TotalMilliseconds / durationMs, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            step(originLeft + (left - originLeft) * eased, originTop + (top - originTop) * eased);
            if (progress >= 1)
            {
                handle.Stop();
                done();
            }
        });
        return handle;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
