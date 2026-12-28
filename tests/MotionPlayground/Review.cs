using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiyaMotion;

public partial class Stage
{
    // Render the actual controls at matched times by advancing their normal
    // motion channels synchronously. Playback and tests share the same state.
    void CaptureComparison()
    {
        int[] ticks = { 0, 5, 9, 16, 25, 64 };
        const int width = 1220, row = 219;
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new Rect(0, 0, width, 60 + ticks.Length * row));
            void Label(string text, double x, double y, double size)
            {
                var value = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    size, Foreground, 1);
                dc.DrawText(value, new Point(x, y));
            }
            Label("Miya Motion  /  01", 90, 17, 20);
            Label("Miya Motion  /  02", 658, 17, 20);
            for (int i = 0; i < ticks.Length; i++)
                Label($"{ticks[i] * 1000d / 120:0} ms", 13, 125 + row * i, 14);
            foreach (var test in new[] { Edition.One, Edition.Two })
            {
                Select(test);
                if (opening) Click(Island);
                Switch.IsChecked = false;
                Volume.Value = 12;
                Click((ButtonBase)Segments.Children[0]);
                for (int i = 0; i < 120; i++) frames.Update(1d / 120);
                Island.SimulatePressure(true);
                for (int i = 0; i < 10; i++) frames.Update(1d / 120);
                Island.SimulatePressure(false);
                Click(Island);
                Switch.IsChecked = true;
                Click((ButtonBase)Segments.Children[2]);
                var thumb = Part<Thumb>(Volume, "SliderThumb");
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
                int tick = 0;
                for (int i = 0; i < ticks.Length; i++)
                {
                    for (; tick < ticks[i]; tick++)
                    {
                        if (tick < 18) Volume.Value = 12 + 4 * (tick + 1);
                        if (tick == 18) thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
                        frames.Update(1d / 120);
                    }
                    UpdateLayout();
                    var sample = new DrawingVisual();
                    using (var draw = sample.RenderOpen())
                    {
                        void Place(FrameworkElement item, Rect crop, Rect target)
                        {
                            crop.Offset((Vector)item.TranslatePoint(new Point(), Viewport));
                            var brush = new VisualBrush(Viewport) { ViewboxUnits = BrushMappingMode.Absolute,
                                Viewbox = crop, Stretch = System.Windows.Media.Stretch.Fill };
                            draw.DrawRectangle(brush, null, target);
                        }
                        draw.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(27,25,36)), null, new Rect(0, 0, 550, 208), 14, 14);
                        Place(Scene, new Rect(13, 5, 550, 156), new Rect(0, 0, 550, 156));
                        Place(SegmentWell, new Rect(0,0,240,34), new Rect(9, 165, 240, 34));
                        Place(Switch, new Rect(Switch.ActualWidth-40, 0, 40, 34), new Rect(254, 165, 40, 34));
                        Place(Volume, new Rect(0,0,Volume.ActualWidth,32), new Rect(301, 166, Volume.ActualWidth, 32));
                    }
                    var pic = new RenderTargetBitmap(550,208,96,96,PixelFormats.Pbgra32);
                    pic.Render(sample);
                    dc.DrawImage(pic, new Rect(test == Edition.One ? 90 : 658, 56 + row * i, 550, 208));
                }
            }
        }
        var result = new RenderTargetBitmap(width, 60 + ticks.Length * row, 96, 96, PixelFormats.Pbgra32);
        result.Render(sheet);
        SaveFrame(result, "comparison.png");
    }
}
