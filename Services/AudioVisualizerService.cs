using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiyaIsland.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace MiyaIsland.Services;

/// <summary>
/// Shared WASAPI loopback audio capture and spectrum hub.
/// Uses system render loopback only (never microphone, never uploads or stores audio).
/// Reference-counted so capture starts only when at least one visible surface needs live audio,
/// and stops completely when all windows are hidden or visualization is off.
/// </summary>
public sealed class AudioVisualizerService : IDisposable
{
    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    public static AudioVisualizerService Shared { get; } = new();

    private readonly object _gate = new();
    private readonly HashSet<object> _consumers = [];
    private readonly AudioSpectrumAnalyzer _analyzer = new();
    private readonly VisualizerFrame _sharedFrame = new();

    private MMDeviceEnumerator? _enumerator;
    private DeviceNotificationSink? _notificationSink;
    private MMDevice? _captureDevice;
    private WasapiLoopbackCapture? _capture;
    private bool _disposed;
    private bool _capturing;
    private bool _wakeNotified;
    private bool _restartPending;
    private long _lastStepTicks;
    private long _lastWakeTicks;
    private long _nextRetryTicks;
    private string? _lastError;

    private BitmapSource? _lastCover;
    private VisualizerRgb? _albumPrimary;
    private VisualizerRgb? _albumSecondary;

    /// <summary>Raised (possibly on an audio thread) when live loopback audio becomes active after silence.</summary>
    public event Action? AudioWoke;

    /// <summary>Raised on the UI thread when extracted album artwork colors change.</summary>
    public event Action? CoverColorsChanged;

    public bool IsCapturing
    {
        get { lock (_gate) return _capturing; }
    }

    public bool HasLocalAudio => _analyzer.HasLocalAudio;
    public bool IsSettled => _analyzer.IsSettled;
    public string? LastError { get { lock (_gate) return _lastError; } }
    public (VisualizerRgb? Primary, VisualizerRgb? Secondary) AlbumColors => (_albumPrimary, _albumSecondary);

    /// <summary>Registers an active visible visualizer surface. Starts WASAPI loopback on the first consumer.</summary>
    public void Acquire(object consumer)
    {
        if (consumer is null) return;
        bool shouldStart = false;
        lock (_gate)
        {
            if (_disposed) return;
            _consumers.Add(consumer);
            if (!_capturing && _consumers.Count > 0)
                shouldStart = true;
        }
        if (shouldStart) TryStartCapture();
    }

    /// <summary>Unregisters a hidden/disabled surface. Stops WASAPI loopback when no consumers remain.</summary>
    public void Release(object consumer)
    {
        if (consumer is null) return;
        bool shouldStop = false;
        lock (_gate)
        {
            _consumers.Remove(consumer);
            if (_consumers.Count == 0 && _capturing)
                shouldStop = true;
        }
        if (shouldStop) StopCapture();
    }

    public int ActiveConsumerCount
    {
        get { lock (_gate) return _consumers.Count; }
    }

    /// <summary>Extracts Lucent-harmonized accent colors once per unique album cover bitmap.</summary>
    public void UpdateAlbumCover(BitmapSource? cover)
    {
        if (ReferenceEquals(cover, _lastCover)) return;
        _lastCover = cover;
        if (cover is null)
        {
            _albumPrimary = null;
            _albumSecondary = null;
            CoverColorsChanged?.Invoke();
            return;
        }

        try
        {
            BitmapSource source = cover;
            if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
            {
                var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                converted.Freeze();
                source = converted;
            }
            int w = source.PixelWidth;
            int h = source.PixelHeight;
            if (w <= 0 || h <= 0)
            {
                _albumPrimary = _albumSecondary = null;
            }
            else
            {
                var pixels = new byte[w * h * 4];
                source.CopyPixels(pixels, w * 4, 0);
                var extracted = VisualizerColorResolver.ExtractFromBgra32(pixels, w, h);
                _albumPrimary = extracted?.Primary;
                _albumSecondary = extracted?.Secondary;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Album color extraction skipped: " + ex.Message);
            _albumPrimary = _albumSecondary = null;
        }

        CoverColorsChanged?.Invoke();
    }

    public VisualizerPalette ResolvePalette(VisualizerRenderOptions options, GlassPalette glass) =>
        VisualizerColorResolver.Resolve(options.ColorMode, glass, _albumPrimary, _albumSecondary, options.CustomColor);

    /// <summary>
    /// Samples the shared analyzed frame for the current UI frame.
    /// Multiple simultaneous surfaces within the same display refresh share one FFT calculation.
    /// </summary>
    public void SampleFrame(double smoothing, double speed, VisualizerFrame destination)
    {
        long now = Stopwatch.GetTimestamp();
        bool retryNeeded = false;
        lock (_gate)
        {
            if (!_capturing && _consumers.Count > 0 && !_disposed && now >= _nextRetryTicks)
                retryNeeded = true;

            double elapsed = _lastStepTicks == 0
                ? 1.0 / 60.0
                : (double)(now - _lastStepTicks) / Stopwatch.Frequency;

            // Share one FFT evaluation across all visible windows inside the same ~8ms frame window.
            if (_lastStepTicks == 0 || elapsed >= 0.008)
            {
                _lastStepTicks = now;
                _analyzer.Step(elapsed, smoothing, speed, _sharedFrame);
                if (_sharedFrame.IsSettled)
                    _wakeNotified = false;
            }
            destination.CopyFrom(_sharedFrame);
        }

        if (retryNeeded) TryStartCapture();
    }

    /// <summary>
    /// Describes truthful local audio status for the Settings preview badge.
    /// Distinguishes active local playback, Spotify Connect / remote-only silence, and idle pause.
    /// </summary>
    public string DescribeStatus(bool mediaPlaying, bool demoActive)
    {
        if (demoActive) return "演示预览";
        if (HasLocalAudio) return "实时本机音频";
        if (mediaPlaying) return "无本机音频输出（远程播放中）";
        return "等待音频输出";
    }

    private void TryStartCapture()
    {
        lock (_gate)
        {
            if (_disposed || _capturing || _consumers.Count == 0) return;
            try
            {
                if (_enumerator is null)
                {
                    _enumerator = new MMDeviceEnumerator();
                    _notificationSink = new DeviceNotificationSink(OnDefaultRenderDeviceChanged);
                    try { _enumerator.RegisterEndpointNotificationCallback(_notificationSink); }
                    catch (Exception ex) { Trace.TraceWarning("WASAPI endpoint callback unavailable: " + ex.Message); }
                }

                // Strictly DataFlow.Render loopback — never DataFlow.Capture / microphone.
                _captureDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var capture = new WasapiLoopbackCapture(_captureDevice);
                capture.DataAvailable += OnDataAvailable;
                capture.RecordingStopped += OnRecordingStopped;
                capture.StartRecording();

                _capture = capture;
                _capturing = true;
                _restartPending = false;
                _lastError = null;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                _lastError = ex.Message;
                Trace.TraceWarning("WASAPI loopback unavailable: " + ex.Message);
                CleanupCaptureLocked();
                _nextRetryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
            }
        }
    }

    private void StopCapture()
    {
        lock (_gate)
        {
            CleanupCaptureLocked();
            _analyzer.NotifyAudioStopped();
            _sharedFrame.ClearToRest();
            _wakeNotified = false;
            _lastStepTicks = 0;
        }
    }

    private void CleanupCaptureLocked()
    {
        var capture = _capture;
        _capture = null;
        _capturing = false;
        if (capture is not null)
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try { capture.StopRecording(); } catch { }
            try { capture.Dispose(); } catch { }
        }
        if (_captureDevice is not null)
        {
            try { _captureDevice.Dispose(); } catch { }
            _captureDevice = null;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || sender is not WasapiLoopbackCapture capture) return;
        var fmt = capture.WaveFormat;
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (fmt is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype);

        bool audible = _analyzer.PushPcmBytes(e.Buffer, e.BytesRecorded, fmt.BitsPerSample, fmt.Channels, fmt.SampleRate, isFloat);
        if (!audible) return;

        // Wake sleeping render loops when live audio arrives after stillness.
        long now = Stopwatch.GetTimestamp();
        bool shouldFire = false;
        lock (_gate)
        {
            if (!_wakeNotified || (now - _lastWakeTicks) > Stopwatch.Frequency / 4)
            {
                _wakeNotified = true;
                _lastWakeTicks = now;
                shouldFire = true;
            }
        }
        if (shouldFire) AudioWoke?.Invoke();
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        bool shouldRestart = false;
        lock (_gate)
        {
            if (ReferenceEquals(sender, _capture))
            {
                CleanupCaptureLocked();
                _analyzer.NotifyAudioStopped();
                if (!_disposed && _consumers.Count > 0)
                {
                    _nextRetryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                    shouldRestart = !_restartPending;
                    _restartPending = true;
                }
            }
        }
        if (shouldRestart)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(500).ConfigureAwait(false);
                TryStartCapture();
            });
        }
    }

    private void OnDefaultRenderDeviceChanged(DataFlow flow, Role role)
    {
        if (flow != DataFlow.Render || role != Role.Multimedia) return;
        bool shouldRestart;
        lock (_gate)
        {
            if (_disposed || _consumers.Count == 0) return;
            CleanupCaptureLocked();
            _analyzer.NotifyAudioStopped();
            shouldRestart = !_restartPending;
            _restartPending = true;
        }
        if (shouldRestart)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                TryStartCapture();
            });
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _consumers.Clear();
            CleanupCaptureLocked();
            if (_enumerator is not null)
            {
                if (_notificationSink is not null)
                {
                    try { _enumerator.UnregisterEndpointNotificationCallback(_notificationSink); } catch { }
                    _notificationSink = null;
                }
                try { _enumerator.Dispose(); } catch { }
                _enumerator = null;
            }
            _analyzer.NotifyAudioStopped();
            _sharedFrame.ClearToRest();
        }
    }

    private sealed class DeviceNotificationSink(Action<DataFlow, Role> onDefaultChanged) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => onDefaultChanged(flow, role);
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
