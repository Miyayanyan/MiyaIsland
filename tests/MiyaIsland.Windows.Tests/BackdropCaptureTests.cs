using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MiyaIsland.Services;
namespace MiyaIsland.Windows.Tests;
internal static class BackdropCaptureTests
{
    public static void VerifyLifecycle()
    {
        Window? window=null,background=null;
        try
        {
                var area=SystemParameters.WorkArea;
                background=new Window {Width=260,Height=180,Left=area.Left+30,Top=area.Top+30,WindowStyle=WindowStyle.None,ShowInTaskbar=false,Background=Brushes.LimeGreen};background.Show();
                var image=new Image {Width=180,Height=100};window=new Window {Width=180,Height=100,Left=area.Left+60,Top=area.Top+60,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ShowInTaskbar=false,Content=new Grid {Background=Brushes.Red,Children={image}}};
                var failed=false;using var capture=new BackdropCapture(window,image,()=>8,()=>failed=true);window.Show();capture.SetEnabled(true,true);Pump(350);
                if(!capture.Enabled){Assert.True(failed || !BackdropCapture.IsSupported);return;}
                var optics = new LiquidGlassBackdrop((FrameworkElement)window.Content, image, capture);
                var lens = new System.Windows.Rect(0, 0, 180, 100);
                optics.Update(lens, 18, 50, refract: false, pointerEnabled: false);
                Assert.IsType<BlurEffect>(image.Effect);
                optics.Update(lens, 18, 50, refract: true, pointerEnabled: false);
                Assert.IsType<LiquidGlassEffect>(image.Effect);
                optics.Update(lens, 18, 50, refract: false, pointerEnabled: false);
                Assert.IsType<BlurEffect>(image.Effect);
                var hwnd=new WindowInteropHelper(window).Handle;Assert.True(GetWindowDisplayAffinity(hwnd,out var affinity));Assert.Equal(0x11u,affinity);
                capture.CaptureFrame();var bitmap=capture.Bitmap;Assert.NotNull(bitmap);Assert.True(capture.FrameCount>0);capture.CaptureFrame();Assert.Same(bitmap,capture.Bitmap);
                Assert.True(GetWindowRect(hwnd,out var rect));Assert.Equal((rect.Right-rect.Left+1)/2,bitmap.PixelWidth);Assert.Equal((rect.Bottom-rect.Top+1)/2,bitmap.PixelHeight);
                window.Hide();Assert.False(capture.IsRunning);Assert.Null(capture.Bitmap);var frames=capture.FrameCount;Pump(180);Assert.Equal(frames,capture.FrameCount);
                window.Show();Assert.True(capture.IsRunning);
                capture.SetEnabled(true,false);
                Assert.True(GetWindowDisplayAffinity(hwnd,out affinity));Assert.Equal(0u,affinity);
                var before=capture.FrameCount;
                capture.PauseSampling=true;capture.CaptureFrame();Assert.Equal(before,capture.FrameCount);
                capture.PauseSampling=false;Pump(380);
                capture.PauseSampling=true;Pump(100);
                Assert.True(capture.Enabled);Assert.NotNull(capture.Bitmap);Assert.True(capture.IsRunning);
                Assert.True(capture.FrameCount>before);
                Assert.True(GetWindowDisplayAffinity(hwnd,out affinity));Assert.Equal(0u,affinity);
                var cached=capture.FrameCount;
                capture.PauseSampling=false;
                background.Background=Brushes.Blue;
                capture.SetEnabled(true,false);Pump(380);Assert.True(capture.FrameCount>cached);
                capture.PauseSampling=true;Pump(100);
                var pixels=new byte[4];
                var current=capture.Bitmap!;
                current.CopyPixels(new Int32Rect(current.PixelWidth/2,current.PixelHeight/2,1,1),pixels,4,0);
                Assert.True(pixels[0]>pixels[1] && pixels[0]>pixels[2]);
                capture.PauseSampling=false;capture.SetLucentBlur(100);capture.CaptureFrame();
                Assert.True(capture.Bitmap!.PixelWidth < current.PixelWidth);
                cached=capture.FrameCount;
                window.Left+=10;Pump(380);Assert.True(capture.FrameCount>cached);
                capture.PauseSampling=true;Pump(100);
                var pausedBitmap = capture.Bitmap;
                var pausedFrames = capture.FrameCount;
                window.Left += 24; window.Top += 12;
                Assert.Same(pausedBitmap, image.Source);
                Assert.Equal(pausedFrames, capture.FrameCount);
                Assert.True(GetWindowDisplayAffinity(hwnd,out affinity));Assert.Equal(0u,affinity);
                capture.SetEnabled(false,true);Assert.True(GetWindowDisplayAffinity(hwnd,out affinity));Assert.Equal(0x11u,affinity);
                capture.SetEnabled(false);Assert.False(capture.IsRunning);Assert.True(GetWindowDisplayAffinity(hwnd,out affinity));Assert.Equal(0u,affinity);
        }
        finally {window?.Close();background?.Close();}
    }
    private static void Pump(int ms){var frame=new DispatcherFrame();var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
    [StructLayout(LayoutKind.Sequential)]private struct Rect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool GetWindowDisplayAffinity(IntPtr hwnd,out uint affinity);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
}
