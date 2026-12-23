using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MiyaIsland.Services;

/// <summary>Captures a fixed window canvas. Native buffers and bitmap are reused until its physical size changes.</summary>
public sealed class BackdropCapture : IDisposable
{
    private readonly Window _window;
    private readonly Image _image;
    private readonly BlurEffect _effect = new() { RenderingBias=RenderingBias.Performance };
    private readonly DispatcherTimer _timer;
    private readonly Action _failure;
    private readonly Func<int> _fps;
    private IntPtr _handle, _fullDc, _smallDc, _fullBitmap, _smallBitmap, _fullOld, _smallOld, _pixels;
    private int _width, _height, _smallWidth, _smallHeight;
    private bool _enabled, _hide, _disposed;
    private bool? _affinityApplied;
    private int _scale=2, _allocatedScale;
    private bool _paused, _dirtyWhilePaused;
    internal bool PauseSampling
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (!value)
            {
                if (_dirtyWhilePaused)
                {
                    _dirtyWhilePaused = false;
                    _hasHash = false;
                }
                QueueSnapshot(clear: false);
            }
        }
    }
    // Lucent frost is a real blur, not a bigger mosaic. The downsample factor
    // depends only on the quality mode (classic/soft modes keep their old
    // scale 2 and WPF BlurEffect); the frost slider drives a triple box blur
    // (a Gaussian approximation) on the capture thread in GrabPixels, whose
    // radius is several times the downsampled pixel, so no blocks survive.
    private bool _lucentBlur;
    private double _blurSigma;
    private int _publishedRadius = -1;
    private byte[]? _blurA, _blurB;
    internal void SetLucentBlur(double strength, bool lucent = true, string? quality = null)
    {
        _lucentBlur = lucent;
        _scale = !lucent ? 2 : quality switch { "High" => 2, "Eco" => 4, _ => 3 };
        // sigma ~26 physical px at 100% (~13 at the 50% default, close to the
        // 7.33 DIP frost of the reference optics at typical DPI). Three box
        // passes of radius r have sigma ~= r in downsampled pixels.
        _blurSigma = 26 * DesktopCompat.Clamp(strength, 0, 100) / 100;
    }
    private int EffectiveScale(int width, int height)
    {
        if (!_lucentBlur) return _scale;
        // When the island is enlarged (e.g., 130%-160% scale on HiDPI), capping the
        // downsampled frost buffer keeps BitBlt/BoxBlur/WritePixels cost flat with
        // identical visual softness because blur radius scales with effectiveScale.
        int capScale = (int)Math.Ceiling(Math.Max(width / 260.0, height / 220.0));
        return Math.Max(_scale, Math.Max(1, capScale));
    }
    private WriteableBitmap? _bitmap;
    public static bool IsSupported {get;private set;} = Environment.OSVersion.Version >= new Version(10,0,19041);
    public long FrameCount {get;private set;}
    public bool IsRunning => _timer.IsEnabled || (_pending && CanCapture);
    public bool Enabled => _enabled;
    public WriteableBitmap? Bitmap => _bitmap;
    public BackdropCapture(Window window, Image image, Func<int> fps, Action failure)
    {
        _window=window;_image=image;_fps=fps;_failure=failure;image.Effect=_effect;image.IsHitTestVisible=false;
        _timer=new DispatcherTimer(DispatcherPriority.Background,window.Dispatcher) {Interval=TimeSpan.FromMilliseconds(125)};
        _timer.Tick+=Tick;
        window.LocationChanged+=Moved;window.SizeChanged+=Resized;
        window.SourceInitialized+=SourceInitialized;window.IsVisibleChanged+=VisibilityChanged;
        window.StateChanged+=StateChanged;window.Closed+=Closed;
        _handle=new WindowInteropHelper(window).Handle;
    }
    // Keep the capture preference between samples.
    public void SetEnabled(bool enabled, bool hideFromCapture = false)
    {
        if (_disposed) return;
        if (_enabled == enabled && _hide == hideFromCapture && (_affinityApplied == hideFromCapture || _pending)) return;
        _hide = hideFromCapture;
        _enabled = enabled;
        if (enabled && !IsSupported) { Fail(); return; }
        if (_handle != IntPtr.Zero && !ApplyAffinity(_hide))
        {
            if (_enabled) { Fail(); return; }
            System.Diagnostics.Trace.TraceWarning("Unable to set capture affinity: " + Marshal.GetLastWin32Error());
        }
        _image.Visibility = _enabled ? Visibility.Visible : Visibility.Collapsed;
        UpdateRunning();
    }
    private bool ApplyAffinity(bool hide)
    {
        if (_affinityApplied == hide) return true;
        if (!SetWindowDisplayAffinity(_handle, hide ? 0x11u : 0u)) return false;
        _affinityApplied = hide;
        return true;
    }
    public void SetRadius(double islandHeight,double strength=50) => _effect.Radius=DesktopCompat.Clamp(.07*islandHeight,3,16)*1.8*GlassPalette.BlurFactor(strength);
    internal void RestoreBlurEffect()
    {
        if (_image.Effect != _effect) _image.Effect = _effect;
    }
    private void SourceInitialized(object? sender,EventArgs e) {_handle=new WindowInteropHelper(_window).Handle;_affinityApplied=null;SetEnabled(_enabled,_hide);}
    private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)=>UpdateRunning();
    private void StateChanged(object? sender,EventArgs e)=>UpdateRunning();
    private void Closed(object? sender,EventArgs e)=>Dispose();
    private void Moved(object? sender, EventArgs e)
    {
        if (PauseSampling) { _dirtyWhilePaused = true; return; }
        _hasHash = false;
        QueueSnapshot(clear: false);
    }
    private void Resized(object sender, SizeChangedEventArgs e)
    {
        if (PauseSampling) { _dirtyWhilePaused = true; return; }
        QueueSnapshot(clear: true);
    }
    private void QueueSnapshot(bool clear = true)
    {
        if (!CanCapture) return;
        if (clear) _image.Source = null;
        if (!PauseSampling && _timer.Interval.TotalMilliseconds > 24)
            _timer.Interval = TimeSpan.FromMilliseconds(24);
    }
    private bool CanCapture => !_disposed && _enabled && _handle != IntPtr.Zero &&
        _window.IsVisible && _window.WindowState != WindowState.Minimized;
    private TimeSpan Interval => TimeSpan.FromSeconds(1d / DesktopCompat.Clamp(_fps(), 1, _hide ? 30 : 15));
    // All visible glass windows on this dispatcher share one compositor wait.
    [ThreadStatic] private static HashSet<BackdropCapture>? _visible;
    private void UpdateRunning()
    {
        _visible?.Remove(this);
        if (!CanCapture) { _timer.Stop(); ReleaseBuffers(); return; }
        if (!_hide) (_visible ??= new()).Add(this);
        _timer.Interval = TimeSpan.FromMilliseconds(24);
        _timer.Start();
    }
    private static bool Recoverable(Exception ex) =>
        ex is Win32Exception or ExternalException or ArgumentException or InvalidOperationException or OverflowException;
    private void Failed(Exception ex)
    {
        System.Diagnostics.Trace.TraceWarning("Backdrop capture: "+ex.Message);
        Fail();
    }
    private bool _pending, _grabbing, _releasePending;
    private ulong _lastHash;
    private bool _hasHash;
    private async void Tick(object? sender,EventArgs e)
    {
        if (!CanCapture) { UpdateRunning(); return; }
        if (_timer.Interval != Interval) _timer.Interval = Interval;
        if (PauseSampling || _pending) return;
        if (_visible == null && !_hide)
        {
            try { CaptureFrame(); }
            catch(Exception ex) when(Recoverable(ex)) { Failed(ex); }
            return;
        }
        if (_hide)
        {
            _pending = true;
            try
            {
                var job = PrepareCapture();
                var hash = await Task.Run(() => GrabPixels(job));
                Publish(job, hash);
            }
            catch(Exception ex) when(Recoverable(ex)) { if (CanCapture) Failed(ex); }
            finally { _pending = false; FinishRelease(); }
            return;
        }
        var batch = _visible.Where(c => c.CanCapture && !c._hide && !c.PauseSampling && !c._pending).ToArray();
        var errors = new Dictionary<BackdropCapture,Exception>();
        try
        {
            foreach (var c in batch)
            {
                c._pending = true;
                c._timer.Stop();
                if (!c.ApplyAffinity(true)) errors[c] = new Win32Exception();
            }
            // The compositor may need a full refresh cycle. Wait off the input thread.
            // All HWND state, GDI buffers and WPF objects stay on the dispatcher.
            Marshal.ThrowExceptionForHR(await Task.Run(DwmFlush));
            // GDI BitBlt/StretchBlt + change hash run off the UI thread, so a
            // desktop sample can no longer stall breathing/morph/hover frames.
            // Allocation and WriteableBitmap upload stay on the dispatcher.
            var jobs = new List<(BackdropCapture Capture, CaptureJob Job)>();
            foreach (var c in batch)
            {
                if (errors.ContainsKey(c) || !c.CanCapture || c.PauseSampling || c._affinityApplied != true) continue;
                try { jobs.Add((c, c.PrepareCapture())); }
                catch (Exception ex) when (Recoverable(ex)) { errors[c] = ex; }
            }
            var hashes = await Task.Run(() => jobs.Select(j =>
            {
                try { return (j.Capture, j.Job, Hash: (ulong?)j.Capture.GrabPixels(j.Job), Error: (Exception?)null); }
                catch (Exception ex) when (Recoverable(ex)) { return (j.Capture, j.Job, Hash: null, Error: ex); }
            }).ToArray());
            foreach (var (c, job, hash, error) in hashes)
            {
                if (error != null) errors[c] = error;
                else if (hash is ulong h && c.CanCapture) c.Publish(job, h);
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { foreach (var c in batch) errors[c] = ex; }
        finally
        {
            foreach (var c in batch)
            {
                c._pending = false;
                c.FinishRelease();
                if (c._disposed) continue;
                if (!c.ApplyAffinity(c._hide)) errors[c] = new Win32Exception();
                if (!c.CanCapture || c._timer.IsEnabled) continue;
                c._timer.Interval = c.Interval;
                c._timer.Start();
            }
        }
        foreach (var pair in errors) if (pair.Key.CanCapture) pair.Key.Failed(pair.Value);
    }
    public void CaptureFrame()
    {
        if (!CanCapture || PauseSampling || _pending) return;
        if (_hide) { ReadDesktop(); return; }

        // Never publish a self-capture. Restore visibility even if allocation fails.
        if (!ApplyAffinity(true)) throw new Win32Exception();
        try
        {
            Marshal.ThrowExceptionForHR(DwmFlush());
            ReadDesktop();
        }
        finally
        {
            if (!ApplyAffinity(false)) throw new Win32Exception();
        }
    }
    // Snapshot taken on the dispatcher so the background grab never reads
    // WPF objects or fields the dispatcher may be writing.
    private readonly record struct CaptureJob(NativeRect Rect, int Width, int Height, WriteableBitmap Bitmap,
        int BlurRadius, ulong LastHash, bool HasHash, int PublishedRadius, bool ForcePublish);
    private void ReadDesktop()
    {
        var job = PrepareCapture();
        Publish(job, GrabPixels(job));
    }
    // Dispatcher only: window rect and buffer (re)allocation.
    private CaptureJob PrepareCapture()
    {
        if(!GetWindowRect(_handle,out var rect))throw new Win32Exception();
        var width=rect.Right-rect.Left;var height=rect.Bottom-rect.Top;
        if(width<1 || height<1 || width>16000 || height>16000)throw new InvalidOperationException("Invalid capture dimensions");
        int effScale = EffectiveScale(width, height);
        if(width!=_width || height!=_height || effScale!=_allocatedScale)Allocate(width,height,effScale);
        _grabbing = true;
        int blurRadius = _lucentBlur ? (int)Math.Round(_blurSigma / effScale) : 0;
        return new CaptureJob(rect, width, height, _bitmap!, blurRadius,
            _lastHash, _hasHash, _publishedRadius, _image.Source != _bitmap);
    }
    // Any thread: native GDI only, no WPF objects touched. Returns an FNV-1a
    // hash of the downsampled pixels so unchanged desktops skip the upload
    // and the shader re-render entirely (Lucent's change-detection idea,
    // without a wgpu runtime in the exe).
    private ulong GrabPixels(CaptureJob job)
    {
        try
        {
            var screen=GetDC(IntPtr.Zero);if(screen==IntPtr.Zero)throw new Win32Exception();
            try
            {
                if(!BitBlt(_fullDc,0,0,job.Width,job.Height,screen,job.Rect.Left,job.Rect.Top,0x00CC0020))throw new Win32Exception();
                if(!StretchBlt(_smallDc,0,0,_smallWidth,_smallHeight,_fullDc,0,0,job.Width,job.Height,0x00CC0020))throw new Win32Exception();
                GdiFlush();
            }
            finally {ReleaseDC(IntPtr.Zero,screen);}
            int bytes = _smallWidth * _smallHeight * 4;
            if (_blurA == null || _blurA.Length < bytes) { _blurA = new byte[bytes]; _blurB = new byte[bytes]; }
            var src = _blurA;
            Marshal.Copy(_pixels, src, 0, bytes);
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < bytes; i += 4)
            {
                uint px = (uint)(src[i] | (src[i + 1] << 8) | (src[i + 2] << 16));
                hash ^= px;
                hash *= 1099511628211UL;
            }
            // Hash the sharp pixels first: an unchanged desktop at the same
            // frost radius skips the blur and the upload entirely. A cleared
            // image source (move/resize) or a radius change forces both.
            if (job.BlurRadius > 0 &&
                (job.ForcePublish || !job.HasHash || hash != job.LastHash || job.BlurRadius != job.PublishedRadius))
                BoxBlur(_smallWidth, _smallHeight, Math.Min(job.BlurRadius, 16), alreadyCopied: true);
            return hash;
        }
        finally { _grabbing = false; }
    }
    // Capture thread only. Three separable box passes with clamped edges
    // and a sliding window: O(pixels), independent of radius, no per-frame
    // allocation after the buffers reach the capture size. Bgr32's unused
    // fourth byte is carried through untouched.
    private void BoxBlur(int width, int height, int radius, bool alreadyCopied = false)
    {
        int bytes = width * height * 4;
        if (_blurA == null || _blurA.Length < bytes) { _blurA = new byte[bytes]; _blurB = new byte[bytes]; }
        var src = _blurA; var dst = _blurB!;
        if (!alreadyCopied) Marshal.Copy(_pixels, src, 0, bytes);
        Array.Copy(src, dst, bytes);
        for (int pass = 0; pass < 3; pass++)
        {
            BlurLines(src, dst, width, height, radius, horizontal: true);
            BlurLines(dst, src, width, height, radius, horizontal: false);
        }
        Marshal.Copy(src, 0, _pixels, bytes);
    }
    private static void BlurLines(byte[] src, byte[] dst, int width, int height, int radius, bool horizontal)
    {
        int lines = horizontal ? height : width, length = horizontal ? width : height;
        int step = horizontal ? 4 : width * 4, lineStep = horizontal ? width * 4 : 4;
        int window = radius * 2 + 1, half = window / 2;
        for (int line = 0; line < lines; line++)
        {
            int origin = line * lineStep;
            for (int channel = 0; channel < 3; channel++)
            {
                int at = origin + channel, sum = 0;
                for (int i = -radius; i <= radius; i++)
                    sum += src[at + Math.Min(length - 1, Math.Max(0, i)) * step];
                for (int x = 0; x < length; x++)
                {
                    dst[at + x * step] = (byte)((sum + half) / window);
                    sum += src[at + Math.Min(length - 1, x + radius + 1) * step]
                         - src[at + Math.Max(0, x - radius) * step];
                }
            }
        }
    }
    // Dispatcher only.
    private void Publish(CaptureJob job, ulong hash)
    {
        if (_disposed || _bitmap != job.Bitmap || _pixels == IntPtr.Zero) return;
        if (!_hasHash || hash != _lastHash || job.BlurRadius != _publishedRadius || _image.Source != _bitmap)
        {
            _bitmap!.WritePixels(new Int32Rect(0,0,_smallWidth,_smallHeight),_pixels,checked(_smallWidth*_smallHeight*4),_smallWidth*4);
            if (_image.Source != _bitmap) _image.Source = _bitmap;
            _lastHash = hash; _hasHash = true; _publishedRadius = job.BlurRadius;
        }
        FrameCount++;
    }
    private void FinishRelease()
    {
        if (!_releasePending || _grabbing) return;
        _releasePending = false;
        ReleaseBuffers();
    }
    private void Allocate(int width,int height,int scale)
    {
        ReleaseBuffers();_width=width;_height=height;_allocatedScale=scale;
        _smallWidth=(width+scale-1)/scale;_smallHeight=(height+scale-1)/scale;
        _fullDc=CreateCompatibleDC(IntPtr.Zero);_smallDc=CreateCompatibleDC(IntPtr.Zero);
        if(_fullDc==IntPtr.Zero || _smallDc==IntPtr.Zero)throw new Win32Exception();
        var full=Info(width,height);_fullBitmap=CreateDIBSection(_fullDc,ref full,0,out _,IntPtr.Zero,0);
        var small=Info(_smallWidth,_smallHeight);_smallBitmap=CreateDIBSection(_smallDc,ref small,0,out _pixels,IntPtr.Zero,0);
        if(_fullBitmap==IntPtr.Zero || _smallBitmap==IntPtr.Zero)throw new Win32Exception();
        _fullOld=SelectObject(_fullDc,_fullBitmap);_smallOld=SelectObject(_smallDc,_smallBitmap);
        // HALFTONE averages each source block instead of selecting a single
        // pixel. Always on (scale is only 2-4 now, and StretchBlt runs on the
        // capture thread), so switching glass styles needs no reallocation.
        if (SetStretchBltMode(_smallDc,4)==0 || !SetBrushOrgEx(_smallDc,0,0,IntPtr.Zero))
            throw new Win32Exception();
        // Bgr32 ignores GDI's unused alpha byte. No per-frame ImageSource, array or bitmap allocation.
        _bitmap=new WriteableBitmap(_smallWidth,_smallHeight,96,96,PixelFormats.Bgr32,null);_image.Source=_bitmap;
    }
    private static BitmapInfo Info(int width,int height)=>new() {Header=new() {Size=40,Width=width,Height=-height,Planes=1,BitCount=32}};
    private void Fail()
    {
        _visible?.Remove(this);
        _enabled=false;_timer.Stop();_image.Visibility=Visibility.Collapsed;
        if(_handle!=IntPtr.Zero){var hidden=_hide && SetWindowDisplayAffinity(_handle,0x11);if(!hidden)SetWindowDisplayAffinity(_handle,0);_affinityApplied=hidden;}
        ReleaseBuffers();_failure();
    }
    private void ReleaseBuffers()
    {
        // Never free GDI buffers under a background grab; FinishRelease retries.
        if (_grabbing) { _releasePending = true; return; }
        _hasHash = false; _publishedRadius = -1;
        if(_fullOld!=IntPtr.Zero && _fullDc!=IntPtr.Zero)SelectObject(_fullDc,_fullOld);
        if(_smallOld!=IntPtr.Zero && _smallDc!=IntPtr.Zero)SelectObject(_smallDc,_smallOld);
        if(_fullBitmap!=IntPtr.Zero)DeleteObject(_fullBitmap);if(_smallBitmap!=IntPtr.Zero)DeleteObject(_smallBitmap);
        if(_fullDc!=IntPtr.Zero)DeleteDC(_fullDc);if(_smallDc!=IntPtr.Zero)DeleteDC(_smallDc);
        _fullDc=_smallDc=_fullBitmap=_smallBitmap=_fullOld=_smallOld=_pixels=IntPtr.Zero;_width=_height=0;
        _bitmap=null;_image.Source=null;
    }
    public void Dispose()
    {
        if(_disposed)return;_disposed=true;_visible?.Remove(this);_timer.Stop();_timer.Tick-=Tick;
        if(_handle!=IntPtr.Zero)SetWindowDisplayAffinity(_handle,0);
        _window.LocationChanged-=Moved;_window.SizeChanged-=Resized;
        _window.SourceInitialized-=SourceInitialized;_window.IsVisibleChanged-=VisibilityChanged;_window.StateChanged-=StateChanged;_window.Closed-=Closed;
        ReleaseBuffers();
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader {public uint Size;public int Width,Height;public ushort Planes,BitCount;public uint Compression,SizeImage;public int XPels,YPels;public uint Used,Important;}
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo {public BitmapHeader Header;public uint Colors;}
    [DllImport("gdi32.dll",SetLastError=true)] private static extern int SetStretchBltMode(IntPtr dc,int mode);
    [DllImport("gdi32.dll",SetLastError=true)] private static extern bool SetBrushOrgEx(IntPtr dc,int x,int y,IntPtr old);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd,uint affinity);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll",SetLastError=true)] private static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapInfo info,uint usage,out IntPtr bits,IntPtr section,uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll",SetLastError=true)] private static extern bool BitBlt(IntPtr target,int x,int y,int width,int height,IntPtr source,int sx,int sy,uint operation);
    [DllImport("gdi32.dll",SetLastError=true)] private static extern bool StretchBlt(IntPtr target,int x,int y,int width,int height,IntPtr source,int sx,int sy,int sw,int sh,uint operation);
}

