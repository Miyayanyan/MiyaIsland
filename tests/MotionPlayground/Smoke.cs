using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiyaMotion;

public partial class Stage
{
    // Opt-in automated test only. Never synthesize desktop input or alter system preferences.
    async void Smoke()
    {
        try
        {
            static void Click(ButtonBase button) =>
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Reduce.IsChecked = false;
            Select(false);
            Viewport.MaxHeight = 900;
            Viewport.MaxWidth = 1100;
            UpdateLayout();
            Click(Island);
            Click(Tap);
            await Task.Delay(950);
            if (!opening || !Transport.IsEnabled || body.X != 1 || !Live)
                throw new InvalidOperationException("Expansion did not settle");
            var snapshot = new RenderTargetBitmap((int)Viewport.ActualWidth, (int)Viewport.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            snapshot.Render(Viewport);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(snapshot));
            using (var stream = File.Create("stage.png")) png.Save(stream);
            Select(true);
            UpdateLayout();
            Click(Island);
            Click(Bell);
            Switch.IsChecked = true;
            Menu.IsDropDownOpen = true;
            await Task.Delay(200);
            Menu.IsDropDownOpen = false;
            Select(false);
            UpdateLayout();
            Menu.IsDropDownOpen = true;
            await Task.Delay(170);
            if (items.Count != 4) throw new InvalidOperationException("Popup did not realize all rows");
            Menu.SelectedIndex = 2;
            Menu.IsDropDownOpen = false;
            frames.ResetCounters();
            for (int i = 0; i < 40; i++)
            {
                Click(Island);
                Click(Bell);
                Click(Fold);
                Click(Tap);
                Click((ButtonBase)Segments.Children[i % 3]);
                Switch.IsChecked = !Switch.IsChecked;
                Volume.Value = (i % 2 == 0 ? 90 : 10) + i % 7;
                if (Volume.Value != (i % 2 == 0 ? 90 : 10) + i % 7)
                    throw new InvalidOperationException("Slider lost input");
                await Task.Delay(42);
            }
            await Task.Delay(1500);
            int n = frames.Samples;
            if (n == 0 || frames.Running || taps != 41 || Transport.IsEnabled || body.X != 0 || !listVisible)
                throw new InvalidOperationException($"State mismatch, frames={n}, running={frames.Running}, clicks={taps}");
            await Task.Delay(400);
            if (frames.Samples != n) throw new InvalidOperationException("Unexpected idle updates");
            Reduce.IsChecked = true;
            Select(false);
            Click(Island);
            if (body.X != 1 || frames.Running) throw new InvalidOperationException("Reduce motion");
            Reduce.IsChecked = false;
            Quiet.IsChecked = true;
            Select(false);
            Click(Island);
            if (body.X != 0 || frames.Running) throw new InvalidOperationException("Quiet mode");
            File.WriteAllText("smoke.txt", $"PASS  WPF tier {RenderCapability.Tier >> 16}, 40 reversals, {n} updates, " +
                $"mean {frames.SumMs / n:F4} ms, peak {frames.PeakMs:F4} ms, idle 400 ms 0 updates. " +
                "UI update callbacks only, excludes layout, GPU and presentation. " + Status.Text);
        }
        catch (Exception ex)
        {
            File.WriteAllText("smoke.txt", ex.ToString());
            Environment.ExitCode = 1;
        }
        finally { Close(); }
    }
}
