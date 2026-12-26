using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiyaIsland.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace MiyaIsland.Services;

public readonly record struct VisualizerDiagnostics(
    bool IsCapturing,
    bool HasLocalAudio,
    int ActiveConsumerCount,
    string DeviceName,
    string DefaultDeviceName,
    bool IsUsingDefaultDevice,
    int ActiveRenderDeviceCount,
    string WaveFormatSummary,
    long DataCallbacks,
    long AudibleCallbacks,
    long BytesReceived,
    int LastCallbackAgeMs,
    float LatestRms,
    float LatestPeak,
    float DeviceMeterPeak,
    string? LastError,
    string RecentLogs);

/// <summary>
/// Shared WASAPI loopback audio capture and spectrum hub.
/// Uses system render loopback only (never microphone, never uploads or stores audio).
/// Reference-counted so capture starts only when at least one visible surface needs live audio,
/// and stops completely when all windows are hidden or visualization is off.
/// </summary>
public sealed class AudioVisualizerService : IDisposable
{
    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");
    private const float ActiveDeviceMeterThreshold = 0.0015f;
    private const int MaxLogEntries = 24;

    public static AudioVisualizerService Shared { get; } = new();

    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly HashSet<object> _consumers = [];
    private readonly AudioSpectrumAnalyzer _analyzer = new();
    private readonly VisualizerFrame _sharedFrame = new();
    private readonly Queue<string> _logs = new(MaxLogEntries + 1);
    private readonly System.Threading.Timer _monitorTimer;

    private MMDeviceEnumerator? _notificationEnumerator;
    private DeviceNotificationSink? _notificationSink;
    private MMDevice? _captureDevice;
    private WasapiLoopbackCapture? _capture;

    private bool _disposed;
    private volatile bool _capturing;
    private bool _wakeNotified;
    private bool _monitorActive;
    private long _lastStepTicks;
    private long _lastWakeTicks;
    private long _lastCallbackTicks;
    private long _nextRetryTicks;
    private long _dataCallbacks;
    private long _audibleCallbacks;
    private long _bytesReceived;
    private float _deviceMeterPeak;
    private int _activeRenderDeviceCount;
    private string _deviceId = "";
    private string _deviceName = "未启动";
    private string _defaultDeviceName = "未知";
    private bool _isUsingDefaultDevice = true;
    private string _waveFormatSummary = "—";
    private string? _lastError;

    private BitmapSource? _lastCover;
    private VisualizerRgb? _albumPrimary;
    private VisualizerRgb? _albumSecondary;

    /// <summary>Raised on an audio thread when live loopback audio becomes active after silence.</summary>
    public event Action? AudioWoke;

    /// <summary>Raised on the UI thread when extracted album artwork colors change.</summary>
    public event Action? CoverColorsChanged;

    public AudioVisualizerService()
    {
        _monitorTimer = new System.Threading.Timer(_ => OnMonitorTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsCapturing => _capturing;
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
            if (!_monitorActive && _consumers.Count > 0)
            {
                _monitorActive = true;
                _monitorTimer.Change(1500, 1500);
            }
            if (!_capturing && _consumers.Count > 0)
                shouldStart = true;
        }
        if (shouldStart)
            _ = Task.Run(() => EnsureCaptureStartedAsync(preferredDeviceId: null, reason: "Acquire"));
    }

    /// <summary>Unregisters a hidden/disabled surface. Stops WASAPI loopback when no consumers remain.</summary>
    public void Release(object consumer)
    {
        if (consumer is null) return;
        bool shouldStop = false;
        lock (_gate)
        {
            _consumers.Remove(consumer);
            if (_consumers.Count == 0)
            {
                if (_monitorActive)
                {
                    _monitorActive = false;
                    _monitorTimer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                if (_capturing || _capture is not null)
                    shouldStop = true;
            }
        }
        if (shouldStop)
            _ = Task.Run(() => StopCaptureAsync("Release(0 consumers)"));
    }

    /// <summary>Manually re-probes active audio output endpoints and restarts loopback capture.</summary>
    public void ForceRestartCapture()
    {
        bool hasConsumers;
        lock (_gate)
        {
            if (_disposed) return;
            hasConsumers = _consumers.Count > 0;
            _nextRetryTicks = 0;
        }
        if (!hasConsumers)
        {
            Log("手动重启跳过：当前无活跃可视化窗口");
            return;
        }
        _ = Task.Run(() => RestartCaptureAsync(preferredDeviceId: null, reason: "ManualRestart", delayMs: 0));
    }

    public int ActiveConsumerCount
    {
        get { lock (_gate) return _consumers.Count; }
    }

    public VisualizerDiagnostics GetDiagnostics()
    {
        long now = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            int ageMs = _lastCallbackTicks == 0
                ? -1
                : (int)Math.Min(999_999, (now - _lastCallbackTicks) * 1000.0 / Stopwatch.Frequency);
            var sb = new StringBuilder();
            foreach (var line in _logs)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(line);
            }
            return new VisualizerDiagnostics(
                IsCapturing: _capturing,
                HasLocalAudio: _analyzer.HasLocalAudio,
                ActiveConsumerCount: _consumers.Count,
                DeviceName: _deviceName == "未启动" ? L10n.T("未启动", "Not started") : _deviceName,
                DefaultDeviceName: _defaultDeviceName == "未知" ? L10n.T("未知", "Unknown") : _defaultDeviceName,
                IsUsingDefaultDevice: _isUsingDefaultDevice,
                ActiveRenderDeviceCount: _activeRenderDeviceCount,
                WaveFormatSummary: _waveFormatSummary,
                DataCallbacks: Interlocked.Read(ref _dataCallbacks),
                AudibleCallbacks: Interlocked.Read(ref _audibleCallbacks),
                BytesReceived: Interlocked.Read(ref _bytesReceived),
                LastCallbackAgeMs: ageMs,
                LatestRms: _analyzer.LatestChunkRms,
                LatestPeak: _analyzer.LatestChunkPeak,
                DeviceMeterPeak: _deviceMeterPeak,
                LastError: _lastError,
                RecentLogs: sb.ToString());
        }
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

        if (retryNeeded)
            _ = Task.Run(() => EnsureCaptureStartedAsync(preferredDeviceId: null, reason: "SampleRetry"));
    }

    /// <summary>
    /// Describes truthful local audio status for the Settings preview badge.
    /// Distinguishes active local playback, capture errors, Spotify Connect / remote-only silence, and idle pause.
    /// </summary>
    public string DescribeStatus(bool mediaPlaying, bool demoActive)
    {
        if (demoActive) return L10n.T("演示预览", "Demo Preview");
        if (HasLocalAudio) return L10n.T("实时本机音频", "System Audio");

        bool capturing;
        int consumers;
        string? error;
        lock (_gate)
        {
            capturing = _capturing;
            consumers = _consumers.Count;
            error = _lastError;
        }

        if (!capturing && !string.IsNullOrEmpty(error)) return L10n.T("音频捕获异常（见下方诊断）", "Capture Error (See Diagnostics)");
        if (!capturing && consumers > 0) return L10n.T("音频采集启动中…", "Starting Capture…");
        if (mediaPlaying) return L10n.T("无本机音频输出（远程播放中）", "No Local Audio (Remote Playback)");
        return L10n.T("等待音频输出", "Waiting for Audio");
    }

    /// <summary>
    /// Testable helper: selects the render endpoint to capture. Prefers the default Multimedia endpoint
    /// when it has live audio or when all endpoints are silent; switches to another active render endpoint
    /// only when the default endpoint is silent and another render endpoint clearly outputs audio.
    /// </summary>
    internal static string? SelectBestRenderDeviceId(
        string? defaultDeviceId,
        float defaultPeak,
        IReadOnlyList<(string Id, string Name, float Peak)> activeRenderDevices)
    {
        if (activeRenderDevices is null || activeRenderDevices.Count == 0)
            return defaultDeviceId;

        if (!string.IsNullOrEmpty(defaultDeviceId) && defaultPeak >= ActiveDeviceMeterThreshold)
            return defaultDeviceId;

        string? loudestId = null;
        float loudestPeak = 0f;
        for (int i = 0; i < activeRenderDevices.Count; i++)
        {
            var d = activeRenderDevices[i];
            if (d.Peak > loudestPeak)
            {
                loudestPeak = d.Peak;
                loudestId = d.Id;
            }
        }

        if (!string.IsNullOrEmpty(loudestId) && loudestPeak >= ActiveDeviceMeterThreshold)
            return loudestId;

        return !string.IsNullOrEmpty(defaultDeviceId) ? defaultDeviceId : activeRenderDevices[0].Id;
    }

    private void OnMonitorTick()
    {
        bool needStart;
        bool needProbe;
        string currentDeviceId;
        lock (_gate)
        {
            if (_disposed || _consumers.Count == 0) return;
            long now = Stopwatch.GetTimestamp();
            needStart = !_capturing && now >= _nextRetryTicks;
            needProbe = _capturing && !_analyzer.HasLocalAudio;
            currentDeviceId = _deviceId;
        }

        if (needStart)
        {
            _ = Task.Run(() => EnsureCaptureStartedAsync(preferredDeviceId: null, reason: "MonitorRetry"));
            return;
        }

        if (needProbe)
        {
            _ = Task.Run(() => ProbeActiveRenderDeviceAsync(currentDeviceId));
        }
    }

    private async Task ProbeActiveRenderDeviceAsync(string currentDeviceId)
    {
        if (!await _lifecycleLock.WaitAsync(0).ConfigureAwait(false)) return;
        string? switchToId = null;
        string? switchToName = null;
        float switchPeak = 0;
        try
        {
            lock (_gate)
            {
                if (_disposed || !_capturing || _consumers.Count == 0 || _analyzer.HasLocalAudio)
                    return;
            }

            using var enumerator = new MMDeviceEnumerator();
            var (defaultId, defaultName, defaultPeak, devices) = EnumerateRenderEndpoints(enumerator);
            float currentPeak = 0f;
            for (int i = 0; i < devices.Count; i++)
            {
                if (string.Equals(devices[i].Id, currentDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    currentPeak = devices[i].Peak;
                    break;
                }
            }

            lock (_gate)
            {
                _defaultDeviceName = defaultName;
                _activeRenderDeviceCount = devices.Count;
                _deviceMeterPeak = currentPeak;
            }

            // Only switch if the currently captured endpoint is silent and another render endpoint clearly plays audio.
            if (currentPeak < ActiveDeviceMeterThreshold)
            {
                var bestId = SelectBestRenderDeviceId(defaultId, defaultPeak, devices);
                if (!string.IsNullOrEmpty(bestId) &&
                    !string.Equals(bestId, currentDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < devices.Count; i++)
                    {
                        if (string.Equals(devices[i].Id, bestId, StringComparison.OrdinalIgnoreCase) &&
                            devices[i].Peak >= ActiveDeviceMeterThreshold)
                        {
                            switchToId = devices[i].Id;
                            switchToName = devices[i].Name;
                            switchPeak = devices[i].Peak;
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log($"设备探测失败: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (!string.IsNullOrEmpty(switchToId))
        {
            Log($"检测到有声输出设备「{switchToName}」(peak={switchPeak:F3})，自动切换回环采集");
            await RestartCaptureAsync(switchToId, "AutoSwitchActiveRender", delayMs: 0).ConfigureAwait(false);
        }
    }

    private async Task EnsureCaptureStartedAsync(string? preferredDeviceId, string reason)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_disposed || _capturing || _consumers.Count == 0) return;
            }
            StartCaptureOnMta(preferredDeviceId, reason);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopCaptureAsync(string reason)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            DetachAndDisposeCapture(reason);
            lock (_gate)
            {
                _analyzer.NotifyAudioStopped();
                _sharedFrame.ClearToRest();
                _wakeNotified = false;
                _lastStepTicks = 0;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task RestartCaptureAsync(string? preferredDeviceId, string reason, int delayMs)
    {
        if (delayMs > 0)
            await Task.Delay(delayMs).ConfigureAwait(false);

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            DetachAndDisposeCapture($"Restart:{reason}");
            lock (_gate)
            {
                _analyzer.NotifyAudioStopped();
                if (_disposed || _consumers.Count == 0) return;
            }
            StartCaptureOnMta(preferredDeviceId, reason);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>
    /// Starts WASAPI loopback capture on an MTA thread (so NAudio never captures WPF's STA SynchronizationContext
    /// and never crosses COM apartments). Caller must hold _lifecycleLock.
    /// </summary>
    private void StartCaptureOnMta(string? preferredDeviceId, string reason)
    {
        MMDevice? device = null;
        WasapiLoopbackCapture? capture = null;
        try
        {
            EnsureEndpointNotificationsLocked();

            using var enumerator = new MMDeviceEnumerator();
            var (defaultId, defaultName, defaultPeak, devices) = EnumerateRenderEndpoints(enumerator);

            string? targetId = !string.IsNullOrEmpty(preferredDeviceId)
                ? preferredDeviceId
                : SelectBestRenderDeviceId(defaultId, defaultPeak, devices);

            if (!string.IsNullOrEmpty(targetId))
            {
                try { device = enumerator.GetDevice(targetId); }
                catch (Exception ex) { Log($"按 ID 打开设备失败，回退默认设备: {ex.Message}"); }
            }

            device ??= TryGetDefaultRenderDevice(enumerator);
            if (device is null)
                throw new InvalidOperationException("未找到可用的音频播放设备（DataFlow.Render）");

            string deviceId = SafeRead(() => device.ID, "");
            string deviceName = SafeRead(() => device.FriendlyName, "未知播放设备");
            float meterPeak = SafeRead(() => device.AudioMeterInformation.MasterPeakValue, 0f);
            bool usingDefault = string.Equals(deviceId, defaultId, StringComparison.OrdinalIgnoreCase);

            // Strictly DataFlow.Render loopback — never DataFlow.Capture / microphone.
            capture = new WasapiLoopbackCapture(device);
            var fmt = capture.WaveFormat;
            string fmtSummary = FormatWaveFormat(fmt);

            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;

            lock (_gate)
            {
                _captureDevice = device;
                _capture = capture;
                _capturing = true;
                _deviceId = deviceId;
                _deviceName = deviceName;
                _defaultDeviceName = defaultName;
                _isUsingDefaultDevice = usingDefault;
                _activeRenderDeviceCount = devices.Count;
                _deviceMeterPeak = meterPeak;
                _waveFormatSummary = fmtSummary;
                _lastError = null;
                _lastCallbackTicks = 0;
                Interlocked.Exchange(ref _dataCallbacks, 0);
                Interlocked.Exchange(ref _audibleCallbacks, 0);
                Interlocked.Exchange(ref _bytesReceived, 0);
            }

            // StartRecording spawns NAudio's background CaptureThread.
            capture.StartRecording();
            Log($"采集已启动 ({reason}): 「{deviceName}」{(usingDefault ? " [默认]" : " [活跃输出]")} | {fmtSummary}");
        }
        catch (Exception ex)
        {
            string err = $"{ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}";
            Log($"WASAPI 回环启动失败 ({reason}): {err}");
            lock (_gate)
            {
                _lastError = err;
                _capturing = false;
                _nextRetryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
            }
            DetachAndDisposeCapture("StartFailed");
            if (capture is not null && !ReferenceEquals(capture, _capture))
            {
                try { capture.Dispose(); } catch { }
            }
            if (device is not null && !ReferenceEquals(device, _captureDevice))
            {
                try { device.Dispose(); } catch { }
            }
        }
    }

    /// <summary>
    /// Detaches capture references under _gate and disposes them OUTSIDE _gate to prevent
    /// deadlocking against NAudio's CaptureThread.Join() during StopRecording/Dispose.
    /// </summary>
    private void DetachAndDisposeCapture(string reason)
    {
        WasapiLoopbackCapture? capture;
        MMDevice? device;
        lock (_gate)
        {
            capture = _capture;
            device = _captureDevice;
            _capture = null;
            _captureDevice = null;
            _capturing = false;
        }

        if (capture is not null)
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try { capture.StopRecording(); } catch (Exception ex) { Log($"StopRecording ({reason}): {ex.Message}"); }
            try { capture.Dispose(); } catch (Exception ex) { Log($"Capture.Dispose ({reason}): {ex.Message}"); }
        }
        if (device is not null)
        {
            try { device.Dispose(); } catch { }
        }
    }

    private void EnsureEndpointNotificationsLocked()
    {
        if (_notificationEnumerator is not null) return;
        try
        {
            var enumerator = new MMDeviceEnumerator();
            var sink = new DeviceNotificationSink(OnDefaultRenderDeviceChanged);
            enumerator.RegisterEndpointNotificationCallback(sink);
            _notificationEnumerator = enumerator;
            _notificationSink = sink;
        }
        catch (Exception ex)
        {
            Log($"音频设备变更通知注册失败（不影响主采集）: {ex.Message}");
        }
    }

    private static MMDevice? TryGetDefaultRenderDevice(MMDeviceEnumerator enumerator)
    {
        try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); } catch { }
        try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console); } catch { }
        try
        {
            var active = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            return active.Count > 0 ? active[0] : null;
        }
        catch { return null; }
    }

    private static (string? DefaultId, string DefaultName, float DefaultPeak, List<(string Id, string Name, float Peak)> Devices)
        EnumerateRenderEndpoints(MMDeviceEnumerator enumerator)
    {
        string? defaultId = null;
        string defaultName = "未找到默认设备";
        float defaultPeak = 0f;

        try
        {
            using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            defaultId = SafeRead(() => def.ID, null);
            defaultName = SafeRead(() => def.FriendlyName, "默认播放设备");
            defaultPeak = SafeRead(() => def.AudioMeterInformation.MasterPeakValue, 0f);
        }
        catch
        {
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
                defaultId = SafeRead(() => def.ID, null);
                defaultName = SafeRead(() => def.FriendlyName, "默认播放设备");
                defaultPeak = SafeRead(() => def.AudioMeterInformation.MasterPeakValue, 0f);
            }
            catch { }
        }

        var list = new List<(string Id, string Name, float Peak)>(4);
        try
        {
            var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            for (int i = 0; i < endpoints.Count; i++)
            {
                using var dev = endpoints[i];
                string id = SafeRead(() => dev.ID, "");
                string name = SafeRead(() => dev.FriendlyName, "播放设备");
                float peak = SafeRead(() => dev.AudioMeterInformation.MasterPeakValue, 0f);
                if (!string.IsNullOrEmpty(id))
                    list.Add((id, name, peak));
            }
        }
        catch { }

        return (defaultId, defaultName, defaultPeak, list);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        try
        {
            if (e.BytesRecorded <= 0 || sender is not WasapiLoopbackCapture capture) return;

            Interlocked.Increment(ref _dataCallbacks);
            Interlocked.Add(ref _bytesReceived, e.BytesRecorded);
            long now = Stopwatch.GetTimestamp();
            lock (_gate) _lastCallbackTicks = now;

            var fmt = capture.WaveFormat;
            bool isFloat = IsIeeeFloatFormat(fmt);

            bool audible = _analyzer.PushPcmBytes(e.Buffer, e.BytesRecorded, fmt.BitsPerSample, fmt.Channels, fmt.SampleRate, isFloat);
            if (!audible) return;

            Interlocked.Increment(ref _audibleCallbacks);

            // Wake sleeping render loops when live audio arrives after stillness.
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
            if (shouldFire) InvokeAudioWokeSafe();
        }
        catch (Exception ex)
        {
            // Never let an unhandled exception escape into NAudio's CaptureThread and kill capture!
            string err = $"OnDataAvailable 异常: {ex.GetType().Name}: {ex.Message}";
            lock (_gate) _lastError = err;
            Log(err);
        }
    }

    internal static bool IsIeeeFloatFormat(WaveFormat fmt)
    {
        if (fmt.Encoding == WaveFormatEncoding.IeeeFloat) return true;
        if (fmt is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype) return true;
        return false;
    }

    private static string FormatWaveFormat(WaveFormat fmt)
    {
        string kind = IsIeeeFloatFormat(fmt)
            ? "IEEE Float"
            : fmt.Encoding == WaveFormatEncoding.Extensible ? "Extensible PCM" : fmt.Encoding.ToString();
        return $"{fmt.SampleRate} Hz · {fmt.BitsPerSample}-bit {kind} · {fmt.Channels}ch";
    }

    internal void RaiseAudioWokeForTest() => InvokeAudioWokeSafe();

    private void InvokeAudioWokeSafe()
    {
        var handlers = AudioWoke;
        if (handlers is null) return;
        foreach (var d in handlers.GetInvocationList())
        {
            try
            {
                ((Action)d)();
            }
            catch (Exception ex)
            {
                Log($"AudioWoke 订阅者异常（已隔离，未中断采集）: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        bool isCurrent;
        bool shouldRestart;
        lock (_gate)
        {
            isCurrent = ReferenceEquals(sender, _capture);
            if (e.Exception is not null)
                _lastError = $"采集线程停止: {e.Exception.GetType().Name} (0x{e.Exception.HResult:X8}): {e.Exception.Message}";
            shouldRestart = isCurrent && !_disposed && _consumers.Count > 0;
            if (isCurrent)
            {
                _capturing = false;
                _nextRetryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            }
        }

        if (e.Exception is not null)
            Log($"RecordingStopped 异常: {e.Exception.GetType().Name} (0x{e.Exception.HResult:X8}): {e.Exception.Message}");
        else if (isCurrent)
            Log("RecordingStopped: 采集流已停止");

        if (shouldRestart)
            _ = Task.Run(() => RestartCaptureAsync(preferredDeviceId: null, reason: "RecordingStopped", delayMs: 500));
    }

    private void OnDefaultRenderDeviceChanged(DataFlow flow, Role role)
    {
        if (flow != DataFlow.Render || (role != Role.Multimedia && role != Role.Console)) return;
        bool shouldRestart;
        lock (_gate)
        {
            shouldRestart = !_disposed && _consumers.Count > 0;
        }
        Log($"系统默认播放设备变更 ({role})");
        if (shouldRestart)
            _ = Task.Run(() => RestartCaptureAsync(preferredDeviceId: null, reason: $"DefaultDeviceChanged:{role}", delayMs: 250));
    }

    private void Log(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        Trace.TraceInformation("[AudioVisualizer] " + message);
        lock (_gate)
        {
            if (_logs.Count >= MaxLogEntries)
                _logs.Dequeue();
            _logs.Enqueue(entry);
        }
    }

    private static T SafeRead<T>(Func<T> getter, T fallback)
    {
        try { return getter(); }
        catch { return fallback; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _consumers.Clear();
            _monitorActive = false;
        }

        _monitorTimer.Dispose();
        DetachAndDisposeCapture("Dispose");

        if (_notificationEnumerator is not null)
        {
            if (_notificationSink is not null)
            {
                try { _notificationEnumerator.UnregisterEndpointNotificationCallback(_notificationSink); } catch { }
                _notificationSink = null;
            }
            try { _notificationEnumerator.Dispose(); } catch { }
            _notificationEnumerator = null;
        }

        lock (_gate)
        {
            _analyzer.NotifyAudioStopped();
            _sharedFrame.ClearToRest();
        }
        _lifecycleLock.Dispose();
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
