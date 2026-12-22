namespace MiyaIsland.Services;

/// <summary>
/// Musical synthetic preview signal used ONLY inside the Settings live-preview card
/// when the user explicitly toggles demo preview while no local audio is playing.
/// Never used on Main Island, Expanded Music Panel, or Floating Lyrics.
/// </summary>
public sealed class VisualizerDemoSignal
{
    private double _time;

    public void Reset() => _time = 0;

    public void Sample(double dtSeconds, double speed, VisualizerFrame destination)
    {
        double dt = DesktopCompat.Clamp(dtSeconds, 0.001, 0.1);
        double speedMul = DesktopCompat.Clamp(speed, 0.3, 2.0);
        _time += dt * speedMul;

        // 116 BPM musical groove (0.517s per beat).
        const double beatsPerSec = 116.0 / 60.0;
        double beatCycle = (_time * beatsPerSec) % 1.0;
        float kick = (float)Math.Exp(-beatCycle * 7.2);
        double halfBeat = ((_time * beatsPerSec + 0.5) % 1.0);
        float snare = (float)(0.55 * Math.Exp(-halfBeat * 9.5));

        float bassSum = 0, midSum = 0, trebleSum = 0, total = 0;
        for (int i = 0; i < VisualizerFrame.BandCount; i++)
        {
            double x = (double)i / (VisualizerFrame.BandCount - 1);
            double bassEnv = Math.Exp(-x * 6.5) * (0.42 + 0.58 * kick);
            double vocalEnv = Math.Exp(-Math.Pow((x - 0.38) / 0.22, 2)) * (0.48 + 0.36 * Math.Sin(_time * 1.9 + i * 0.25));
            double shimmerEnv = Math.Exp(-Math.Pow((x - 0.78) / 0.20, 2)) * (0.28 + 0.42 * snare + 0.22 * Math.Sin(_time * 3.7 + i * 0.6));
            float value = DesktopCompat.Clamp((float)(bassEnv * 0.85 + vocalEnv * 0.72 + shimmerEnv * 0.60), 0.03f, 0.96f);
            destination.Bands[i] = value;

            total += value;
            if (i < 6) bassSum += value;
            else if (i < 20) midSum += value;
            else trebleSum += value;
        }

        for (int i = 0; i < VisualizerFrame.WaveformCount; i++)
        {
            double u = (double)i / (VisualizerFrame.WaveformCount - 1);
            double wave = 0.55 * Math.Sin(u * Math.PI * 4.0 - _time * 6.5) * (0.4 + 0.6 * kick)
                        + 0.28 * Math.Sin(u * Math.PI * 9.0 + _time * 9.2);
            destination.Waveform[i] = DesktopCompat.Clamp((float)wave, -1f, 1f);
        }

        destination.Bass = bassSum / 6f;
        destination.Mid = midSum / 14f;
        destination.Treble = trebleSum / 12f;
        destination.Volume = DesktopCompat.Clamp(total / VisualizerFrame.BandCount * 1.35f, 0f, 1f);
        destination.Peak = DesktopCompat.Clamp(0.45f + 0.5f * kick, 0f, 1f);
        destination.Beat = DesktopCompat.Clamp(kick, 0f, 1f);
        destination.RhythmEnergy = DesktopCompat.Clamp(0.45f * destination.Bass + 0.55f * kick, 0f, 1f);
        destination.Activity = 1f;
        destination.Phase = _time * 1.35;
        destination.HasLocalAudio = true;
        destination.IsSettled = false;
    }
}
