using System.Windows;
using System.Windows.Media;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland;

public partial class MainWindow
{
    private bool _visualizerRuntimeAllowed = true;

    private void InitializeVisualizers(bool startTimers)
    {
        _visualizerRuntimeAllowed = startTimers;
        IsVisibleChanged += (_, _) => UpdateVisualizers();
        MusicPanelShell.SizeChanged += (_, _) => UpdateMusicPanelVisualizerClip();
    }

    private void UpdateMusicPanelVisualizerClip()
    {
        if (MusicPanelVisualizer is null || MusicPanelShell is null) return;
        double w = Math.Max(0, MusicPanelShell.ActualWidth - 2);
        double h = Math.Max(0, MusicPanelShell.ActualHeight - 2);
        if (w <= 0 || h <= 0) return;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), 17, 17);
        clip.Freeze();
        MusicPanelVisualizer.Clip = clip;
    }

    internal void UpdateVisualizers()
    {
        if (IslandVisualizer is null || MusicPanelVisualizer is null || _appearance is null) return;

        var glass = GlassPalette.Resolve(_appearance);
        bool windowActive = _visualizerRuntimeAllowed && IsVisible && _activeReminder is null && !_greetingVisible;

        bool islandActive = windowActive && !_expanded;
        var islandOptions = _appearance.VisualizerOptionsFor(VisualizerSurface.MainIsland);
        IslandVisualizer.Visibility = islandActive && islandOptions.Enabled && islandOptions.Theme != VisualizerTheme.Off
            ? Visibility.Visible : Visibility.Collapsed;
        IslandVisualizer.Configure(islandOptions, glass, islandActive);

        bool musicPanelActive = windowActive && _expanded && MusicPanel.Visibility == Visibility.Visible;
        var panelOptions = _appearance.VisualizerOptionsFor(VisualizerSurface.MusicPanel);
        MusicPanelVisualizer.Visibility = musicPanelActive && panelOptions.Enabled && panelOptions.Theme != VisualizerTheme.Off
            ? Visibility.Visible : Visibility.Collapsed;
        MusicPanelVisualizer.Configure(panelOptions, glass, musicPanelActive);
        if (musicPanelActive) UpdateMusicPanelVisualizerClip();
    }

    private void StopVisualizers()
    {
        if (IslandVisualizer is null || MusicPanelVisualizer is null) return;
        var off = new VisualizerRenderOptions(false, VisualizerTheme.Off, VisualizerColorMode.Theme, "#FF8B7CFF", 1, 1, 0, 0.72, 0);
        IslandVisualizer.Configure(off, ThemeService.Current, false);
        MusicPanelVisualizer.Configure(off, ThemeService.Current, false);
    }
}
