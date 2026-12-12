using NAudio.CoreAudioApi;

namespace MiyaIsland.Services;

public sealed class VolumeService : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private MMDevice? _device;

    private MMDevice? GetDevice()
    {
        try
        {
            return _device ??= _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch
        {
            return null;
        }
    }

    public float GetVolume() => GetDevice()?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0;

    // Only the render endpoint's scalar peak. No recording session or microphone.
    public float PlaybackPeak()
    {
        try { return GetDevice()?.AudioMeterInformation.MasterPeakValue ?? 0; }
        catch (System.Runtime.InteropServices.COMException)
        {
            _device?.Dispose();
            _device = null;
            return 0;
        }
        catch (InvalidOperationException) { return 0; }
    }

    public void SetVolume(float value)
    {
        var device = GetDevice();
        if (device is not null)
            device.AudioEndpointVolume.MasterVolumeLevelScalar = DesktopCompat.Clamp(value, 0, 1);
    }

    public void Dispose()
    {
        _device?.Dispose();
        _enumerator.Dispose();
    }
}
