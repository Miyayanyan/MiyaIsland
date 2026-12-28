using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiyaMotion;

// Exercise the same WPF IsPressed property used by mouse capture and Space.
public sealed class GlassButton : Button
{
    internal void SimulatePressure(bool pressed) => IsPressed = pressed;
}

public partial class Stage
{
    static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static void Check(bool condition, string problem)
    {
        if (!condition) throw new InvalidOperationException(problem);
    }

    static void SaveFrame(BitmapSource snapshot, string name)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(snapshot));
        using var file = File.Create(name);
        png.Save(file);
    }

    void CaptureStage(string name)
    {
        UpdateLayout();
        var shot = new RenderTargetBitmap((int)Viewport.ActualWidth, (int)Viewport.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        shot.Render(Viewport);
        SaveFrame(shot, name);
    }

    // Opt-in Windows check. No system input, playback or preference changes.
    async void Smoke()
    {
        try
        {
            Reduce.IsChecked = false;
            Select(Edition.Two);
            Viewport.MaxHeight = 900;
            Viewport.MaxWidth = 1100;
            UpdateLayout();
            Click(Island);
            Click(Tap);
            await Task.Delay(950);
            Check(opening && Transport.IsEnabled && body.X == 1 && Kinetic, "Expansion did not settle");
            CaptureStage("stage.png");
            Select(Edition.Original);
            UpdateLayout();
            Click(Island);
            Click(Bell);
            Switch.IsChecked = true;
            Menu.IsDropDownOpen = true;
            await Task.Delay(200);
            Menu.IsDropDownOpen = false;
            var one = await Stress(Edition.One);
            var two = await Stress(Edition.Two);
            CheckScrub();
            CheckSettings();
            CheckStaticModes();
            CaptureComparison();
            File.WriteAllText("smoke.txt", $"PASS  Windows WPF tier {RenderCapability.Tier >> 16}, " +
                $"40 interruptions per mode. {Environment.NewLine}{one}{Environment.NewLine}{two}{Environment.NewLine}" +
                "Motion callbacks only, excludes layout, GPU and presentation. " +
                "60 track samples in 12 reversing batches, 4 parameter controls, A/B state, spring return, popup, reduced and quiet paths checked. " +
                (shader == null ? "Glass fallback." : "Liquid Glass shader loaded."));
        }
        catch (Exception ex)
        {
            File.WriteAllText("smoke.txt", ex.ToString());
            Environment.ExitCode = 1;
        }
        finally { Close(); }
    }

    async Task<string> Stress(Edition test)
    {
        Select(test);
        UpdateLayout();
        int startTaps = taps;
        var tab = segmentGlass.Art;
        Menu.IsDropDownOpen = true;
        await Task.Delay(170);
        Check(items.Count == 4, "Popup did not realize all rows");
        Menu.SelectedIndex = 2;
        Menu.IsDropDownOpen = false;
        Tap.SimulatePressure(true);
        await Task.Delay(320);
        var root = Part<Grid>(Tap, "Root");
        var layer = Part<Border>(Tap, "BackgroundLayer");
        var surface = root.Children.OfType<LiquidSurface>().SingleOrDefault();
        Check(Kinetic ? surface != null && surface.Shape.Top > .5 :
            ((ScaleTransform)layer.RenderTransform).ScaleY < .99, "Press did not compress");
        Tap.SimulatePressure(false);
        var sliderThumb = Part<Thumb>(Volume, "SliderThumb");
        sliderThumb.RaiseEvent(new DragStartedEventArgs(0, 0));
        await Task.Delay(140);
        var knob = Part<Grid>(sliderThumb, "Knob");
        Check(Kinetic ? volumeGlass.Art!.Shape.Right > 14 :
            ((ScaleTransform)knob.RenderTransform).ScaleX > 1, "Thumb did not react");
        sliderThumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        frames.ResetCounters();
        for (int i = 0; i < 40; i++)
        {
            Tap.SimulatePressure(i % 2 == 0);
            Click(Island);
            Click(Bell);
            Click(Fold);
            Click(Tap);
            Click((ButtonBase)Segments.Children[i % 3]);
            Switch.IsChecked = !Switch.IsChecked;
            double next = (i % 2 == 0 ? 90 : 10) + i % 7;
            Volume.Value = next;
            Check(Volume.Value == next, "Slider lost input");
            Check(ReferenceEquals(tab, segmentGlass.Art), "Selection surface was replaced");
            await Task.Delay(42);
        }
        await Task.Delay(1500);
        int n = frames.Samples;
        Check(n > 0 && !frames.Running && taps == startTaps + 40 && !Transport.IsEnabled &&
              body.X == 0 && listVisible && segment.X == 0 && segment.V == 0,
              $"{test} state mismatch, frames={n}, running={frames.Running}, clicks={taps}");
        Check(Kinetic ? surface!.Shape.Top == 0 && tab!.Shape.Right == 78 :
            ((ScaleTransform)layer.RenderTransform).ScaleY == 1, "Incomplete return to rest");
        await Task.Delay(400);
        Check(frames.Samples == n, "Unexpected idle updates");
        frames.Timing!.Sort();
        double p95 = frames.Timing[(int)Math.Ceiling(n * .95) - 1];
        return $"Motion 0{(int)test}: {n} updates, mean {frames.SumMs / n:F4} ms, p95 {p95:F4} ms, " +
            $"peak {frames.PeakMs:F4} ms, idle 400 ms 0 updates.";
    }

    void CheckScrub()
    {
        var track = Part<Track>(Volume, "PART_Track");
        var knob = volumeGlass.Art!;
        double width = track.ActualWidth, thumb = track.Thumb.ActualWidth;
        double initial = Volume.Value;
        track.Thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
        for (int i = 0; i < 12; i++)
        {
            // Five positions before the next arrange. Alternate direction.
            for (int j = 1; j <= 5; j++)
            {
                double fraction = i % 2 == 0 ? j * .19 : 1 - j * .19;
                SeekVolume(track, thumb / 2 + fraction * (width - thumb));
                Check(Math.Abs(Volume.Value - 100 * fraction) < .0001, "Coalesced input lost");
            }
            frames.Update(1d / 60);
            UpdateLayout();
            double actual = knob.TranslatePoint(new Point(7,7), track).X;
            double expected = thumb / 2 + Volume.Value / 100 * (width - thumb);
            Check(Math.Abs(actual - expected) < .65 && ReferenceEquals(knob, volumeGlass.Art),
                $"Volume knob lost its anchor {actual:F2} / {expected:F2}");
        }
        track.Thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        Volume.Value = initial;
    }

    void CheckSettings()
    {
        Check(DetailControls.IsVisible && !BasicControls.IsVisible, "Default parameter tab");
        var controls = DetailControls.Children.OfType<Grid>()
            .Select(g => g.Children.OfType<Slider>().Single()).ToArray();
        foreach (var slider in controls) slider.Value = 0;
        Check(tune.Dynamic == 0 && tune.Sensitivity == 0 && tune.Inertia == 0 && tune.Coupling == 0,
            "Motion controls disconnected");
        Click(Reset);
        Check(tune.Dynamic == 1 && tune.Sensitivity == 1 && tune.Inertia == 1 && tune.Coupling == 1,
            "Reset did not restore defaults");
        double volume = Volume.Value;
        for (int i = 0; i < 4; ++i)
        {
            Select(Edition.One);
            Check(SegmentWell.Children.OfType<LiquidSurface>().Count() == 0, "Extra layer in Motion 01");
            Select(Edition.Two);
            Check(SegmentWell.Children.OfType<LiquidSurface>().Count() == 1 && Volume.Value == volume, "Mode switch");
        }
        UpdateLayout();
    }

    void CheckStaticModes()
    {
        Reduce.IsChecked = true;
        Select(Edition.Two);
        Click(Island);
        Check(body.X == 1 && !frames.Running, "Reduce motion");
        Reduce.IsChecked = false;
        Quiet.IsChecked = true;
        Select(Edition.Two);
        Click(Island);
        Check(body.X == 0 && !frames.Running, "Quiet mode");
        Quiet.IsChecked = false;
        Select(Edition.Two);
    }
}
