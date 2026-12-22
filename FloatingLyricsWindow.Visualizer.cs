using System.Windows;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland;

public partial class FloatingLyricsWindow
{
    private void InitializeVisualizer()
    {
        IsVisibleChanged += (_, _) => UpdateVisualizer();
    }

    internal void UpdateVisualizer()
    {
        if (LyricsVisualizer is null || _preferences is null) return;
        var glass = GlassPalette.Resolve(_preferences);
        var options = _preferences.VisualizerOptionsFor(VisualizerSurface.FloatingLyrics);
        bool active = IsVisible;
        LyricsVisualizer.Visibility = active && options.Enabled && options.Theme != VisualizerTheme.Off
            ? Visibility.Visible : Visibility.Collapsed;
        LyricsVisualizer.Configure(options, glass, active);
    }

    private void StopVisualizer()
    {
        if (LyricsVisualizer is null) return;
        var off = new VisualizerRenderOptions(false, VisualizerTheme.Off, VisualizerColorMode.Theme, "#FF8B7CFF", 1, 1, 0, 0.72, 0);
        LyricsVisualizer.Configure(off, ThemeService.Current, false);
    }
}
