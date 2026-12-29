using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    private void BuildGlass(StackPanel panel)
    {
        var color = GlassPalette.Resolve(_settings);
        var swatch = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
            Width = 20, Height = 20, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Margin = new Thickness(0,6,8,0)
        };
        swatch.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        Slider? opacitySlider = null;
        bool syncingGlass = false;
        void SyncGlassControls()
        {
            var resolved = GlassPalette.Resolve(_settings);
            swatch.Background = new SolidColorBrush(Color.FromRgb(resolved.R, resolved.G, resolved.B));
            if (opacitySlider is not null)
            {
                syncingGlass = true;
                try { opacitySlider.Value = Math.Round(resolved.Opacity * 100); }
                finally { syncingGlass = false; }
            }
            ThemeService.Apply(_settings);
        }
        Row(panel, L10n.T("预设", "Preset"), ThemeService.PresetPicker(_settings, () => { SyncGlassControls(); Changed(); }));
        var actions = new StackPanel { Orientation=Orientation.Horizontal };
        actions.Children.Add(swatch);
        actions.Children.Add(ActionButton(L10n.T("自选颜色…", "Custom Color…"), () =>
        {
            var cur = GlassPalette.Resolve(_settings);
            using var picker = new System.Windows.Forms.ColorDialog
            {
                FullOpen=true, Color=System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B)
            };
            if (picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK) return;
            _settings.CustomTint=$"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
            SyncGlassControls();
            Changed();
        }));
        actions.Children.Add(ActionButton(L10n.T("还原预设", "Reset Preset"), () =>
        {
            _settings.CustomTint=null;_settings.GlassOpacity=null;
            SyncGlassControls();
            Changed();
        }, "Button.Ghost"));
        Row(panel, L10n.T("底色", "Tint"), actions);
        opacitySlider = Percent(panel, L10n.T("底色浓度", "Tint Opacity"), 10, 95, color.Opacity*100, v =>
        {
            if (syncingGlass) return;
            _settings.GlassOpacity = v;
        });
    }
}
