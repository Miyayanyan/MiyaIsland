namespace MiyaIsland.Services;

/// <summary>
/// Pure-C# real-time audio spectrum, volume, and beat analyzer for WASAPI loopback PCM.
/// Preallocates all FFT and smoothing buffers so per-frame analysis allocates zero bytes on the heap.
/// </summary>
public sealed class AudioSpectrumAnalyzer
{
    public const int FftSize = 2048;
    public const int HalfFft = FftSize / 2;
    public const int BandCount = VisualizerFrame.BandCount;
    public const int WaveformCount = VisualizerFrame.WaveformCount;

    // Below -80 dBFS is treated as silence (prevents false movement on DAC noise or remote Spotify Connect
    // while remaining sensitive to quiet desktop playback and multi-channel surround mixes).
    private const float SilenceRmsThreshold = 0.00010f;
    private const double SilenceGraceSeconds = 0.35;
    private const float SettledEpsilon = 0.002f;

    private readonly object _ringLock = new();
    private readonly float[] _ring = new float[FftSize];
    private int _ringWrite;
    private int _sampleRate = 48000;
    private double _silenceElapsed = 10.0;
    private float _latestChunkRms;
    private float _latestChunkPeak;
    private bool _hasUnprocessedAudio;

    // Precomputed FFT lookup tables (zero allocations per frame).
    private readonly float[] _hann = new float[FftSize];
    private readonly int[] _bitReverse = new int[FftSize];
    private readonly float[] _twiddleCos = new float[HalfFft];
    private readonly float[] _twiddleSin = new float[HalfFft];

    // Working buffers for FFT and perceptual band mapping.
    private readonly float[] _sampleCopy = new float[FftSize];
    private readonly float[] _fftReal = new float[FftSize];
    private readonly float[] _fftImag = new float[FftSize];
    private readonly float[] _magnitudes = new float[HalfFft];
    private readonly int[] _bandStart = new int[BandCount];
    private readonly int[] _bandEnd = new int[BandCount];
    private readonly float[] _bandTilt = new float[BandCount];
    private readonly float[] _rawBands = new float[BandCount];
    private readonly float[] _prevRawBands = new float[BandCount];
    private readonly float[] _rawWaveform = new float[WaveformCount];

    // Adaptive gain & beat onset detector state.
    private float _agcPeak = 0.12f;
    private readonly float[] _fluxHistory = new float[43];
    private int _fluxIndex;
    private int _fluxCount;
    private double _beatCooldown;

    private readonly VisualizerFrame _state = new();
    private int _mappedSampleRate;

    public AudioSpectrumAnalyzer(int initialSampleRate = 48000)
    {
        _sampleRate = Math.Max(8000, initialSampleRate);
        InitFftTables();
        RebuildBandMap(_sampleRate);
    }

    public int SampleRate
    {
        get { lock (_ringLock) return _sampleRate; }
    }

    public bool HasRecentAudio
    {
        get { lock (_ringLock) return _silenceElapsed <= SilenceGraceSeconds; }
    }

    public float LatestChunkRms
    {
        get { lock (_ringLock) return _latestChunkRms; }
    }

    public float LatestChunkPeak
    {
        get { lock (_ringLock) return _latestChunkPeak; }
    }

    public bool HasLocalAudio => _state.HasLocalAudio || HasRecentAudio;
    public bool IsSettled => _state.IsSettled && !HasRecentAudio;

    private void InitFftTables()
    {
        int bits = 0;
        for (int n = FftSize; n > 1; n >>= 1) bits++;

        for (int i = 0; i < FftSize; i++)
        {
            _hann[i] = 0.5f * (1f - (float)Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
            int reversed = 0;
            int value = i;
            for (int b = 0; b < bits; b++)
            {
                reversed = (reversed << 1) | (value & 1);
                value >>= 1;
            }
            _bitReverse[i] = reversed;
        }

        for (int i = 0; i < HalfFft; i++)
        {
            double angle = -2.0 * Math.PI * i / FftSize;
            _twiddleCos[i] = (float)Math.Cos(angle);
            _twiddleSin[i] = (float)Math.Sin(angle);
        }
    }

    private void RebuildBandMap(int sampleRate)
    {
        _mappedSampleRate = sampleRate;
        double nyquist = sampleRate * 0.5;
        double minHz = 32.0;
        double maxHz = Math.Min(16000.0, nyquist * 0.96);
        double binHz = (double)sampleRate / FftSize;
        double logRatio = Math.Log(maxHz / minHz);

        for (int b = 0; b < BandCount; b++)
        {
            double f0 = minHz * Math.Exp(logRatio * b / BandCount);
            double f1 = minHz * Math.Exp(logRatio * (b + 1) / BandCount);
            int start = DesktopCompat.Clamp((int)Math.Floor(f0 / binHz), 1, HalfFft - 1);
            int end = DesktopCompat.Clamp((int)Math.Ceiling(f1 / binHz), start + 1, HalfFft);
            _bandStart[b] = start;
            _bandEnd[b] = end;
            // Gentle perceptual tilt (+5.5 dB across spectrum) so vocals & highs balance bass.
            double t = (double)b / (BandCount - 1);
            _bandTilt[b] = (float)(0.85 + 0.95 * Math.Pow(t, 0.85));
        }
    }

    /// <summary>Ingests interleaved floating-point PCM samples (mono or multi-channel). Returns true if non-silent audio was detected.</summary>
    public bool PushInterleavedFloat(float[] samples, int sampleCount, int channels, int sampleRate)
    {
        if (samples is null || sampleCount <= 0 || channels <= 0) return false;
        int frames = Math.Min(sampleCount, samples.Length) / channels;
        if (frames <= 0) return false;

        double monoSumSq = 0;
        double channelSumSq = 0;
        float peak = 0;

        lock (_ringLock)
        {
            _sampleRate = Math.Max(8000, sampleRate);
            // Compensate downmix gain on 5.1/7.1 headsets where stereo audio lives only on FL/FR channels.
            float downmixGain = channels > 2 ? (float)(1.0 / Math.Sqrt(channels)) : (1f / channels);
            int idx = 0;
            for (int f = 0; f < frames; f++)
            {
                float mono = 0;
                for (int c = 0; c < channels; c++)
                {
                    float s = samples[idx++];
                    if (!DesktopCompat.IsFinite(s)) s = 0;
                    float abs = Math.Abs(s);
                    if (abs > peak) peak = abs;
                    channelSumSq += s * s;
                    mono += s;
                }
                mono *= downmixGain;
                monoSumSq += mono * mono;

                _ring[_ringWrite] = mono;
                _ringWrite = (_ringWrite + 1) & (FftSize - 1);
            }

            float monoRms = (float)Math.Sqrt(monoSumSq / frames);
            float channelRms = (float)Math.Sqrt(channelSumSq / (frames * channels));
            float rms = Math.Max(monoRms, channelRms);
            _latestChunkRms = rms;
            _latestChunkPeak = peak;
            bool audible = rms >= SilenceRmsThreshold || peak >= SilenceRmsThreshold * 2.5f;
            if (audible)
            {
                _silenceElapsed = 0;
                _hasUnprocessedAudio = true;
            }
            return audible;
        }
    }

    /// <summary>Ingests raw WASAPI loopback bytes (IEEE float32 or 16/24/32-bit PCM). Returns true if non-silent audio was detected.</summary>
    public bool PushPcmBytes(byte[] buffer, int bytesRecorded, int bitsPerSample, int channels, int sampleRate, bool isIeeeFloat)
    {
        if (buffer is null || bytesRecorded <= 0 || channels <= 0) return false;
        int bytesPerSample = bitsPerSample / 8;
        if (bytesPerSample <= 0) return false;
        int frameBytes = bytesPerSample * channels;
        int frames = Math.Min(bytesRecorded, buffer.Length) / frameBytes;
        if (frames <= 0) return false;

        double monoSumSq = 0;
        double channelSumSq = 0;
        float peak = 0;

        lock (_ringLock)
        {
            _sampleRate = Math.Max(8000, sampleRate);
            float downmixGain = channels > 2 ? (float)(1.0 / Math.Sqrt(channels)) : (1f / channels);
            int offset = 0;
            for (int f = 0; f < frames; f++)
            {
                float mono = 0;
                for (int c = 0; c < channels; c++)
                {
                    float s = ReadSample(buffer, offset, bitsPerSample, isIeeeFloat);
                    offset += bytesPerSample;
                    if (!DesktopCompat.IsFinite(s)) s = 0;
                    float abs = Math.Abs(s);
                    if (abs > peak) peak = abs;
                    channelSumSq += s * s;
                    mono += s;
                }
                mono *= downmixGain;
                monoSumSq += mono * mono;

                _ring[_ringWrite] = mono;
                _ringWrite = (_ringWrite + 1) & (FftSize - 1);
            }

            float monoRms = (float)Math.Sqrt(monoSumSq / frames);
            float channelRms = (float)Math.Sqrt(channelSumSq / (frames * channels));
            float rms = Math.Max(monoRms, channelRms);
            _latestChunkRms = rms;
            _latestChunkPeak = peak;
            bool audible = rms >= SilenceRmsThreshold || peak >= SilenceRmsThreshold * 2.5f;
            if (audible)
            {
                _silenceElapsed = 0;
                _hasUnprocessedAudio = true;
            }
            return audible;
        }
    }

    private static float ReadSample(byte[] buffer, int offset, int bitsPerSample, bool isIeeeFloat)
    {
        if (isIeeeFloat && bitsPerSample == 32)
            return BitConverter.ToSingle(buffer, offset);
        if (bitsPerSample == 16)
            return BitConverter.ToInt16(buffer, offset) / 32768f;
        if (bitsPerSample == 24)
        {
            int raw = buffer[offset] | (buffer[offset + 1] << 8) | ((sbyte)buffer[offset + 2] << 16);
            return raw / 8388608f;
        }
        if (bitsPerSample == 32)
            return BitConverter.ToInt32(buffer, offset) / 2147483648f;
        return 0f;
    }

    /// <summary>Clears ring buffer and marks silence immediately (e.g. when device stops).</summary>
    public void NotifyAudioStopped()
    {
        lock (_ringLock)
        {
            Array.Clear(_ring, 0, FftSize);
            _latestChunkRms = 0;
            _latestChunkPeak = 0;
            _silenceElapsed = SilenceGraceSeconds + 1.0;
            _hasUnprocessedAudio = false;
        }
    }

    /// <summary>
    /// Advances spectral/beat smoothing by <paramref name="dtSeconds"/> and writes the result to <paramref name="destination"/>.
    /// When no real local audio is present (including Spotify Connect remote playback), never fabricates spectrum data
    /// and smoothly decays all values to rest.
    /// </summary>
    public void Step(double dtSeconds, double smoothing, double speed, VisualizerFrame destination)
    {
        double dt = DesktopCompat.Clamp(DesktopCompat.IsFinite(dtSeconds) ? dtSeconds : 1.0 / 60.0, 0.001, 0.1);
        double smooth = DesktopCompat.Clamp(DesktopCompat.IsFinite(smoothing) ? smoothing : 0.72, 0.10, 0.95);
        double speedMul = DesktopCompat.Clamp(DesktopCompat.IsFinite(speed) ? speed : 1.0, 0.30, 2.0);

        bool hasLocalAudio;
        bool needFft;
        int sampleRate;
        float chunkRms;
        float chunkPeak;

        lock (_ringLock)
        {
            _silenceElapsed += dt;
            hasLocalAudio = _silenceElapsed <= SilenceGraceSeconds;
            needFft = hasLocalAudio && _hasUnprocessedAudio;
            sampleRate = _sampleRate;
            chunkRms = hasLocalAudio ? _latestChunkRms : 0f;
            chunkPeak = hasLocalAudio ? _latestChunkPeak : 0f;

            if (needFft)
            {
                int first = FftSize - _ringWrite;
                Array.Copy(_ring, _ringWrite, _sampleCopy, 0, first);
                Array.Copy(_ring, 0, _sampleCopy, first, _ringWrite);
                _hasUnprocessedAudio = false;
            }
        }

        if (_mappedSampleRate != sampleRate)
            RebuildBandMap(sampleRate);

        float targetVolume = 0f;
        float targetPeak = 0f;
        float targetBass = 0f;
        float targetMid = 0f;
        float targetTreble = 0f;
        float beatTrigger = 0f;

        if (hasLocalAudio)
        {
            if (needFft)
            {
                ComputeFftAndBands();
                beatTrigger = DetectBeat();
            }

            // Compute perceptual sub-energies from latest raw bands.
            float bassSum = 0, midSum = 0, trebleSum = 0, totalSum = 0;
            for (int i = 0; i < BandCount; i++)
            {
                float v = _rawBands[i];
                totalSum += v;
                if (i < 6) bassSum += v;
                else if (i < 20) midSum += v;
                else trebleSum += v;
            }

            targetBass = bassSum / 6f;
            targetMid = midSum / 14f;
            targetTreble = trebleSum / 12f;

            // Blend RMS and spectral energy so volume feels responsive and balanced.
            float normRms = SoftCompress(chunkRms / Math.Max(0.05f, _agcPeak * 0.72f));
            targetVolume = DesktopCompat.Clamp(0.45f * normRms + 0.55f * (totalSum / BandCount * 1.35f), 0f, 1f);
            targetPeak = DesktopCompat.Clamp(SoftCompress(chunkPeak / Math.Max(0.08f, _agcPeak)), 0f, 1f);
        }
        else
        {
            Array.Clear(_rawBands, 0, BandCount);
            Array.Clear(_prevRawBands, 0, BandCount);
            Array.Clear(_rawWaveform, 0, WaveformCount);
            _agcPeak = Lerp(_agcPeak, 0.12f, (float)Blend(dt, 1.2));
        }

        // Convert user smoothing (0.10..0.95) into musical exponential attack/release rates.
        double releaseRate = LerpDouble(18.0, 2.8, smooth);
        double attackRate = LerpDouble(42.0, 10.5, smooth);
        if (!hasLocalAudio)
        {
            // Graceful pause settle (~0.65s natural calm-down regardless of high smoothing).
            releaseRate = Math.Max(releaseRate, 5.2);
        }

        float attackAlpha = (float)Blend(dt, attackRate);
        float releaseAlpha = (float)Blend(dt, releaseRate);

        float maxResidual = 0f;
        for (int i = 0; i < BandCount; i++)
        {
            float target = _rawBands[i];
            float current = _state.Bands[i];
            float alpha = target > current ? attackAlpha : releaseAlpha;
            float next = current + (target - current) * alpha;
            if (!hasLocalAudio && next < SettledEpsilon) next = 0f;
            _state.Bands[i] = next;
            if (next > maxResidual) maxResidual = next;
        }

        float waveAlpha = (float)Blend(dt, hasLocalAudio ? LerpDouble(32.0, 11.0, smooth) : 7.0);
        for (int i = 0; i < WaveformCount; i++)
        {
            float next = _state.Waveform[i] + (_rawWaveform[i] - _state.Waveform[i]) * waveAlpha;
            if (!hasLocalAudio && Math.Abs(next) < SettledEpsilon) next = 0f;
            _state.Waveform[i] = next;
            float abs = Math.Abs(next);
            if (abs > maxResidual) maxResidual = abs;
        }

        _state.Volume = SmoothScalar(_state.Volume, targetVolume, attackAlpha, releaseAlpha, hasLocalAudio);
        _state.Peak = SmoothScalar(_state.Peak, targetPeak, attackAlpha, releaseAlpha, hasLocalAudio);
        _state.Bass = SmoothScalar(_state.Bass, targetBass, attackAlpha, releaseAlpha, hasLocalAudio);
        _state.Mid = SmoothScalar(_state.Mid, targetMid, attackAlpha, releaseAlpha, hasLocalAudio);
        _state.Treble = SmoothScalar(_state.Treble, targetTreble, attackAlpha, releaseAlpha, hasLocalAudio);

        _beatCooldown = Math.Max(0, _beatCooldown - dt);
        float beatDecay = (float)Math.Exp(-dt * (hasLocalAudio ? 6.5 : 7.5));
        float nextBeat = Math.Max(_state.Beat * beatDecay, beatTrigger);
        if (!hasLocalAudio && nextBeat < SettledEpsilon) nextBeat = 0f;
        _state.Beat = DesktopCompat.Clamp(nextBeat, 0f, 1f);

        float targetRhythm = hasLocalAudio ? DesktopCompat.Clamp(_state.Bass * 0.65f + _state.Beat * 0.55f, 0f, 1f) : 0f;
        _state.RhythmEnergy = SmoothScalar(_state.RhythmEnergy, targetRhythm, (float)Blend(dt, 14.0), (float)Blend(dt, 4.5), hasLocalAudio);

        float targetActivity = hasLocalAudio ? 1f : 0f;
        float activityAlpha = (float)Blend(dt, hasLocalAudio ? 8.5 : 4.2);
        float nextActivity = _state.Activity + (targetActivity - _state.Activity) * activityAlpha;
        if (!hasLocalAudio && nextActivity < SettledEpsilon) nextActivity = 0f;
        _state.Activity = DesktopCompat.Clamp(nextActivity, 0f, 1f);

        if (_state.Activity > 0f)
        {
            double motionRate = speedMul * (0.55 + 0.95 * _state.Volume + 0.65 * _state.Beat);
            _state.Phase += dt * motionRate * _state.Activity;
        }

        _state.HasLocalAudio = hasLocalAudio;
        maxResidual = Math.Max(maxResidual, Math.Max(_state.Activity, Math.Max(_state.Volume, _state.Beat)));
        _state.IsSettled = !hasLocalAudio && maxResidual <= SettledEpsilon;
        if (_state.IsSettled)
            _state.ClearToRest();

        destination.CopyFrom(_state);
    }

    private void ComputeFftAndBands()
    {
        // Track peak for gentle adaptive gain (AGC).
        float framePeak = 0f;
        for (int i = 0; i < FftSize; i++)
        {
            float s = _sampleCopy[i];
            float abs = Math.Abs(s);
            if (abs > framePeak) framePeak = abs;

            int j = _bitReverse[i];
            _fftReal[j] = s * _hann[i];
            _fftImag[j] = 0f;
        }

        if (framePeak > _agcPeak)
            _agcPeak = Lerp(_agcPeak, framePeak, 0.22f);
        else
            _agcPeak = Math.Max(0.045f, Lerp(_agcPeak, framePeak, 0.015f));

        // Downsample time-domain contour for Heartbeat/Ocean waveforms.
        int stride = FftSize / WaveformCount;
        float waveScale = 1f / Math.Max(0.08f, _agcPeak);
        for (int w = 0; w < WaveformCount; w++)
        {
            int start = w * stride;
            float sum = 0f;
            for (int k = 0; k < stride; k += 4)
                sum += _sampleCopy[start + k];
            float avg = sum / (stride / 4f);
            _rawWaveform[w] = DesktopCompat.Clamp(avg * waveScale * 1.4f, -1f, 1f);
        }

        // In-place radix-2 Cooley-Tukey FFT.
        for (int len = 2; len <= FftSize; len <<= 1)
        {
            int half = len >> 1;
            int step = FftSize / len;
            for (int i = 0; i < FftSize; i += len)
            {
                int tw = 0;
                for (int j = 0; j < half; j++)
                {
                    float cos = _twiddleCos[tw];
                    float sin = _twiddleSin[tw];
                    tw += step;

                    int u = i + j;
                    int v = u + half;
                    float tr = _fftReal[v] * cos - _fftImag[v] * sin;
                    float ti = _fftReal[v] * sin + _fftImag[v] * cos;

                    _fftReal[v] = _fftReal[u] - tr;
                    _fftImag[v] = _fftImag[u] - ti;
                    _fftReal[u] += tr;
                    _fftImag[u] += ti;
                }
            }
        }

        float norm = 2.0f / FftSize;
        for (int i = 1; i < HalfFft; i++)
        {
            float r = _fftReal[i];
            float im = _fftImag[i];
            _magnitudes[i] = (float)Math.Sqrt(r * r + im * im) * norm;
        }

        Array.Copy(_rawBands, _prevRawBands, BandCount);
        float gainNorm = 1f / Math.Max(0.045f, _agcPeak * 0.42f);

        for (int b = 0; b < BandCount; b++)
        {
            int start = _bandStart[b];
            int end = _bandEnd[b];
            float sumSq = 0f;
            float maxVal = 0f;
            int count = Math.Max(1, end - start);
            for (int k = start; k < end; k++)
            {
                float m = _magnitudes[k];
                sumSq += m * m;
                if (m > maxVal) maxVal = m;
            }
            float bandRms = (float)Math.Sqrt(sumSq / count);
            // Combine band RMS and local peak for crisp harmonic detail without jagged noise.
            float weighted = (0.65f * bandRms + 0.35f * maxVal) * _bandTilt[b] * gainNorm;
            // Perceptual log compression (smooth curve from 0..1).
            float compressed = (float)(Math.Log(1.0 + weighted * 5.2) / Math.Log(1.0 + 5.2));
            _rawBands[b] = DesktopCompat.Clamp(compressed, 0f, 1f);
        }
    }

    private float DetectBeat()
    {
        // Bass + low-mid spectral flux onset detection.
        float flux = 0f;
        for (int i = 0; i < 12; i++)
        {
            float diff = _rawBands[i] - _prevRawBands[i];
            if (diff > 0f)
            {
                float weight = i < 5 ? 1.45f : 0.9f;
                flux += diff * weight;
            }
        }
        flux /= 12f;

        _fluxHistory[_fluxIndex] = flux;
        _fluxIndex = (_fluxIndex + 1) % _fluxHistory.Length;
        if (_fluxCount < _fluxHistory.Length) _fluxCount++;

        float mean = 0f;
        for (int i = 0; i < _fluxCount; i++) mean += _fluxHistory[i];
        mean /= Math.Max(1, _fluxCount);

        float variance = 0f;
        for (int i = 0; i < _fluxCount; i++)
        {
            float d = _fluxHistory[i] - mean;
            variance += d * d;
        }
        float std = (float)Math.Sqrt(variance / Math.Max(1, _fluxCount));
        float threshold = Math.Max(0.045f, mean + 1.35f * std);

        if (flux > threshold && _beatCooldown <= 0)
        {
            _beatCooldown = 0.17;
            float strength = DesktopCompat.Clamp((flux - mean) / Math.Max(0.05f, std * 2.2f), 0.55f, 1f);
            return strength;
        }

        return 0f;
    }

    private static float SmoothScalar(float current, float target, float attackAlpha, float releaseAlpha, bool hasLocalAudio)
    {
        float alpha = target > current ? attackAlpha : releaseAlpha;
        float next = current + (target - current) * alpha;
        if (!hasLocalAudio && next < SettledEpsilon) return 0f;
        return DesktopCompat.Clamp(next, 0f, 1f);
    }

    private static float SoftCompress(float x) => x <= 0f ? 0f : x / (1f + 0.55f * x);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static double LerpDouble(double a, double b, double t) => a + (b - a) * t;
    private static double Blend(double dt, double rate) => 1.0 - Math.Exp(-rate * dt);
}
