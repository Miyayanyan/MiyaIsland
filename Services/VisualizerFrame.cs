namespace MiyaIsland.Services;

/// <summary>
/// Single analyzed audio frame handed to Lucent visualizer renderers.
/// Reused in-place per view to avoid per-frame GC allocations.
/// </summary>
public sealed class VisualizerFrame
{
    public const int BandCount = 32;
    public const int WaveformCount = 32;

    public float[] Bands { get; } = new float[BandCount];
    public float[] Waveform { get; } = new float[WaveformCount];

    public float Volume { get; set; }
    public float Peak { get; set; }
    public float Bass { get; set; }
    public float Mid { get; set; }
    public float Treble { get; set; }
    public float Beat { get; set; }
    public float RhythmEnergy { get; set; }
    public float Activity { get; set; }
    public double Phase { get; set; }
    public bool HasLocalAudio { get; set; }
    public bool IsSettled { get; set; } = true;

    public void CopyFrom(VisualizerFrame source)
    {
        Array.Copy(source.Bands, Bands, BandCount);
        Array.Copy(source.Waveform, Waveform, WaveformCount);
        Volume = source.Volume;
        Peak = source.Peak;
        Bass = source.Bass;
        Mid = source.Mid;
        Treble = source.Treble;
        Beat = source.Beat;
        RhythmEnergy = source.RhythmEnergy;
        Activity = source.Activity;
        Phase = source.Phase;
        HasLocalAudio = source.HasLocalAudio;
        IsSettled = source.IsSettled;
    }

    public void ClearToRest()
    {
        Array.Clear(Bands, 0, BandCount);
        Array.Clear(Waveform, 0, WaveformCount);
        Volume = 0;
        Peak = 0;
        Bass = 0;
        Mid = 0;
        Treble = 0;
        Beat = 0;
        RhythmEnergy = 0;
        Activity = 0;
        HasLocalAudio = false;
        IsSettled = true;
    }
}
