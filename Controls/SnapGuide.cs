using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiyaIsland.Controls;

/// <summary>拖动对齐时显示的细参考线：一个不抢焦点、不挡鼠标的透明置顶小窗口。</summary>
public sealed class SnapGuide : Window
{
    public SnapGuide(Window owner)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false; Focusable = false;
        var line = new Border { Opacity = .85 };
        line.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
        Content = line;
    }

    private Rect _lastRect = Rect.Empty;

    public void ShowAt(Rect rect)
    {
        var normalized = new Rect(rect.Left, rect.Top, Math.Max(1, rect.Width), Math.Max(1, rect.Height));
        if (IsVisible && _lastRect == normalized) return;
        _lastRect = normalized;
        Left = normalized.Left; Top = normalized.Top; Width = normalized.Width; Height = normalized.Height;
        if (!IsVisible) Show();
    }
}
