using System.Diagnostics;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Xunit.Abstractions;

namespace MiyaIsland.Core.Tests;

public sealed class MusicVisualizerCoreTests(ITestOutputHelper output)
{
    [Fact]
    public void FftSeparatesLowBassFromHighTrebleFrequencies()
    {
        var bassAnalyzer = new AudioSpectrumAnalyzer(48000);
        var bassFrame = new VisualizerFrame();
        PushSine(bassAnalyzer, frequencyHz: 95.0, amplitude: 0.65f, durationSeconds: 0.25);
        for (int i = 0; i < 12; i++) bassAnalyzer.Step(1.0 / 60.0, 0.5, 1.0, bassFrame);

        var trebleAnalyzer = new AudioSpectrumAnalyzer(48000);
        var trebleFrame = new VisualizerFrame();
        PushSine(trebleAnalyzer, frequencyHz: 6200.0, amplitude: 0.65f, durationSeconds: 0.25);
        for (int i = 0; i < 12; i++) trebleAnalyzer.Step(1.0 / 60.0, 0.5, 1.0, trebleFrame);

        Assert.True(bassFrame.HasLocalAudio);
        Assert.True(bassFrame.Bass > bassFrame.Treble * 3f,
            $"Expected bass ({bassFrame.Bass:F3}) >> treble ({bassFrame.Treble:F3}) for 95 Hz tone");
        Assert.True(trebleFrame.HasLocalAudio);
        Assert.True(trebleFrame.Treble > trebleFrame.Bass * 3f,
            $"Expected treble ({trebleFrame.Treble:F3}) >> bass ({trebleFrame.Bass:F3}) for 6200 Hz tone");
    }

    [Fact]
    public void BeatDetectorTriggersOnRhythmicKickBursts()
    {
        var analyzer = new AudioSpectrumAnalyzer(48000);
        var frame = new VisualizerFrame();
        const int sr = 48000;
        const int chunkFrames = 800; // 16.67ms per step
        var stereo = new float[chunkFrames * 2];

        float maxBeat = 0;
        int beatPeaks = 0;
        bool wasHigh = false;

        // Simulate 3 seconds of 120 BPM kick-drum pulses (every 0.5s).
        for (int step = 0; step < 180; step++)
        {
            double t0 = step * (1.0 / 60.0);
            double beatPhase = (t0 * 2.0) % 1.0;
            bool inKick = beatPhase < 0.08;
            for (int n = 0; n < chunkFrames; n++)
            {
                double t = t0 + (double)n / sr;
                float env = inKick ? (float)Math.Exp(-beatPhase * 28.0) : 0.04f;
                float sample = env * 0.85f * (float)Math.Sin(2.0 * Math.PI * 72.0 * t);
                stereo[n * 2] = sample;
                stereo[n * 2 + 1] = sample;
            }

            analyzer.PushInterleavedFloat(stereo, stereo.Length, 2, sr);
            analyzer.Step(1.0 / 60.0, 0.55, 1.0, frame);
            if (frame.Beat > maxBeat) maxBeat = frame.Beat;
            bool isHigh = frame.Beat > 0.52f;
            if (isHigh && !wasHigh) beatPeaks++;
            wasHigh = isHigh;
        }

        Assert.True(maxBeat >= 0.55f, $"Expected clear beat pulse, got maxBeat={maxBeat:F3}");
        Assert.InRange(beatPeaks, 2, 10);
    }

    [Fact]
    public void SpotifyConnectOrSilentLocalOutputNeverFabricatesSpectrum()
    {
        var analyzer = new AudioSpectrumAnalyzer(48000);
        var frame = new VisualizerFrame();
        var zeroBytes = new byte[48000 / 60 * 2 * 4]; // silent IEEE float32 stereo

        for (int i = 0; i < 120; i++)
        {
            bool audible = analyzer.PushPcmBytes(zeroBytes, zeroBytes.Length, 32, 2, 48000, isIeeeFloat: true);
            Assert.False(audible);
            analyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
            Assert.False(frame.HasLocalAudio);
            Assert.True(frame.IsSettled);
            Assert.Equal(0f, frame.Volume);
            Assert.Equal(0f, frame.Beat);
            Assert.All(frame.Bands, b => Assert.Equal(0f, b));
        }
    }

    [Fact]
    public void PauseSmoothlyDecaysToStillnessAndSettles()
    {
        var analyzer = new AudioSpectrumAnalyzer(48000);
        var frame = new VisualizerFrame();

        // Active playback for 0.4s (realistic 16.7ms chunk cadence).
        for (int i = 0; i < 24; i++)
        {
            PushSine(analyzer, 140.0, 0.7f, 1.0 / 60.0);
            analyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
        }

        Assert.True(frame.HasLocalAudio);
        Assert.False(frame.IsSettled);
        float activeActivity = frame.Activity;
        Assert.True(activeActivity > 0.6f);

        // Now pause: no more audio chunks arrive.
        float previousActivity = float.MaxValue;
        bool sawMidTransition = false;
        for (int i = 0; i < 160; i++)
        {
            analyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
            if (!frame.HasLocalAudio)
            {
                Assert.True(frame.Activity <= previousActivity + 0.0001f, "Activity should decay smoothly without spikes once silent");
                if (frame.Activity > 0.05f && frame.Activity < activeActivity * 0.85f)
                    sawMidTransition = true;
                previousActivity = frame.Activity;
            }
        }

        Assert.True(sawMidTransition, "Pause transition should be gradual rather than an abrupt cut");
        Assert.False(frame.HasLocalAudio);
        Assert.True(frame.IsSettled);
        Assert.Equal(0f, frame.Activity);
        Assert.Equal(0f, frame.Volume);
        Assert.All(frame.Bands, b => Assert.Equal(0f, b));
    }

    [Theory]
    [InlineData(16, false)]
    [InlineData(24, false)]
    [InlineData(32, false)]
    [InlineData(32, true)]
    public void PushPcmBytesSupportsAllCommonWindowsWaveFormats(int bitsPerSample, bool isFloat)
    {
        var analyzer = new AudioSpectrumAnalyzer(44100);
        const int frames = 2048;
        const int channels = 2;
        int bps = bitsPerSample / 8;
        var bytes = new byte[frames * channels * bps];
        int offset = 0;
        for (int i = 0; i < frames; i++)
        {
            double sample = 0.5 * Math.Sin(2.0 * Math.PI * 440.0 * i / 44100.0);
            for (int c = 0; c < channels; c++)
            {
                if (isFloat && bitsPerSample == 32)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes((float)sample), 0, bytes, offset, 4);
                }
                else if (bitsPerSample == 16)
                {
                    Buffer.BlockCopy(BitConverter.GetBytes((short)(sample * 32767)), 0, bytes, offset, 2);
                }
                else if (bitsPerSample == 24)
                {
                    int v = (int)(sample * 8388607);
                    bytes[offset] = (byte)(v & 0xFF);
                    bytes[offset + 1] = (byte)((v >> 8) & 0xFF);
                    bytes[offset + 2] = (byte)((v >> 16) & 0xFF);
                }
                else
                {
                    Buffer.BlockCopy(BitConverter.GetBytes((int)(sample * int.MaxValue)), 0, bytes, offset, 4);
                }
                offset += bps;
            }
        }

        bool audible = analyzer.PushPcmBytes(bytes, bytes.Length, bitsPerSample, channels, 44100, isFloat);
        Assert.True(audible);

        var frame = new VisualizerFrame();
        for (int i = 0; i < 6; i++) analyzer.Step(1.0 / 60.0, 0.5, 1.0, frame);
        Assert.True(frame.HasLocalAudio);
        float peakMidBand = frame.Bands.Skip(6).Take(14).Max();
        Assert.True(peakMidBand > 0.35f, $"Expected strong 440Hz mid band, got {peakMidBand:F3}");
        Assert.True(frame.Mid > frame.Bass * 2f);
    }

    [Fact]
    public void AlbumColorExtractionAndGlassHarmonizationAvoidNeonAndSupportLightDarkGlass()
    {
        // Construct a synthetic 64x64 BGRA32 album cover with hyper-saturated magenta + teal regions.
        const int w = 64, h = 64;
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int idx = (y * w + x) * 4;
            bool left = x < w * 2 / 3;
            pixels[idx] = left ? (byte)255 : (byte)240;     // B
            pixels[idx + 1] = left ? (byte)0 : (byte)255;   // G
            pixels[idx + 2] = left ? (byte)255 : (byte)0;   // R
            pixels[idx + 3] = 255;
        }

        var extracted = VisualizerColorResolver.ExtractFromBgra32(pixels, w, h);
        Assert.NotNull(extracted);

        var darkGlass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Smoke" });
        var lightGlass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Milk" });

        var darkPalette = VisualizerColorResolver.Resolve(
            VisualizerColorMode.AlbumCover, darkGlass, extracted!.Value.Primary, extracted.Value.Secondary, null);
        var lightPalette = VisualizerColorResolver.Resolve(
            VisualizerColorMode.AlbumCover, lightGlass, extracted.Value.Primary, extracted.Value.Secondary, null);

        VisualizerColorResolver.RgbToHsl(darkPalette.Primary.R, darkPalette.Primary.G, darkPalette.Primary.B, out _, out double darkSat, out double darkLum);
        VisualizerColorResolver.RgbToHsl(lightPalette.Primary.R, lightPalette.Primary.G, lightPalette.Primary.B, out _, out double lightSat, out double lightLum);

        // Saturation must be restrained (Lucent frosted elegance, no neon 1.0 saturation).
        Assert.True(darkSat <= 0.70, $"Dark glass saturation too neon: {darkSat:F2}");
        Assert.True(lightSat <= 0.70, $"Light glass saturation too neon: {lightSat:F2}");
        // Dark glass gets brighter luminous tint; light glass gets deeper readable pigment.
        Assert.True(darkLum > lightLum, $"Expected darkLum ({darkLum:F2}) > lightLum ({lightLum:F2})");

        // Fallback to theme color when no album cover is present.
        var fallback = VisualizerColorResolver.Resolve(VisualizerColorMode.AlbumCover, darkGlass, null, null, null);
        var theme = VisualizerColorResolver.Resolve(VisualizerColorMode.Theme, darkGlass, null, null, null);
        Assert.Equal(theme, fallback);
    }

    [Fact]
    public void SettingsSupportAllEightThemesIndependentlyPerSurfaceAndSanitizeInvalidValues()
    {
        Assert.Equal(9, VisualizerCatalog.ThemeKeys.Length); // Off + 8 themes
        var expected = new[] { "Ocean", "Serenity", "Sunset", "Ripple", "Heartbeat", "Aurora", "Spectrum", "Breathe" };
        foreach (var theme in expected)
            Assert.Contains(theme, VisualizerCatalog.ThemeKeys);

        var raw = """
        {
          "VisualizerEnabled": true,
          "VisualizerIslandTheme": "Heartbeat",
          "VisualizerMusicPanelTheme": "Aurora",
          "VisualizerLyricsTheme": "Ripple",
          "VisualizerColorMode": "Custom",
          "VisualizerCustomColor": "#6DB8F2",
          "VisualizerAmplitude": 999,
          "VisualizerSpeed": 5,
          "VisualizerOpacity": 200,
          "VisualizerSmoothing": 99
        }
        """;

        var migrated = AppearanceSettingsMigration.Deserialize(raw);
        Assert.Equal(VisualizerTheme.Heartbeat, migrated.VisualizerThemeFor(VisualizerSurface.MainIsland));
        Assert.Equal(VisualizerTheme.Aurora, migrated.VisualizerThemeFor(VisualizerSurface.MusicPanel));
        Assert.Equal(VisualizerTheme.Ripple, migrated.VisualizerThemeFor(VisualizerSurface.FloatingLyrics));
        Assert.Equal("Custom", migrated.VisualizerColorMode);
        Assert.Equal("#FF6DB8F2", migrated.VisualizerCustomColor);
        Assert.Equal(200, migrated.VisualizerAmplitude);
        Assert.Equal(30, migrated.VisualizerSpeed);
        Assert.Equal(100, migrated.VisualizerOpacity);
        Assert.Equal(95, migrated.VisualizerSmoothing);

        migrated.ReduceMotion = true;
        Assert.False(migrated.CanAnimateVisualizer());
        migrated.ReduceMotion = false;
        migrated.QuietMode = true;
        Assert.False(migrated.CanAnimateVisualizer());
    }

    [Fact]
    public void AudioAnalyzerPerformanceMeetsBudgetWithZeroPerFrameAllocations()
    {
        var analyzer = new AudioSpectrumAnalyzer(48000);
        var frame = new VisualizerFrame();
        var chunk = new float[800 * 2]; // 16.67ms stereo chunk at 48kHz
        for (int i = 0; i < 800; i++)
        {
            float s = 0.45f * (float)Math.Sin(2.0 * Math.PI * 110.0 * i / 48000.0)
                    + 0.25f * (float)Math.Sin(2.0 * Math.PI * 880.0 * i / 48000.0)
                    + 0.15f * (float)Math.Sin(2.0 * Math.PI * 4400.0 * i / 48000.0);
            chunk[i * 2] = s;
            chunk[i * 2 + 1] = s;
        }

        // Warmup JIT.
        for (int i = 0; i < 50; i++)
        {
            analyzer.PushInterleavedFloat(chunk, chunk.Length, 2, 48000);
            analyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
        }

        const int iterations = 1000;
        var timesMs = new double[iterations];
        var totalSw = new Stopwatch();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        totalSw.Start();

        for (int i = 0; i < iterations; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            analyzer.PushInterleavedFloat(chunk, chunk.Length, 2, 48000);
            analyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
            long t1 = Stopwatch.GetTimestamp();
            timesMs[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
        }

        totalSw.Stop();
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Array.Sort(timesMs);
        double avgMs = totalSw.Elapsed.TotalMilliseconds / iterations;
        double p95Ms = timesMs[(int)(iterations * 0.95)];
        double p99Ms = timesMs[(int)(iterations * 0.99)];

        output.WriteLine($"[FFT+Beat Benchmark] {iterations} frames (2048-pt FFT, 32 bands): avg={avgMs:F4} ms, p95={p95Ms:F4} ms, p99={p99Ms:F4} ms, alloc={allocBytes} B");

        Assert.Equal(0, allocBytes);
        Assert.True(avgMs < 1.5, $"Average FFT+Step took {avgMs:F3} ms, exceeding 1.5 ms budget");
    }

    [Fact]
    public void ExtendedPipelineBenchmarksCoverExtractionSilenceAndSettleTime()
    {
        // 1. 256x256 album cover color extraction (matches MediaService DecodePixelWidth = 256).
        var cover = new byte[256 * 256 * 4];
        for (int i = 0; i < 256 * 256; i++)
        {
            cover[i * 4] = (byte)(80 + (i % 150));
            cover[i * 4 + 1] = (byte)(60 + ((i / 256) % 140));
            cover[i * 4 + 2] = (byte)(140 + ((i * 3) % 100));
            cover[i * 4 + 3] = 255;
        }
        VisualizerColorResolver.ExtractFromBgra32(cover, 256, 256); // warmup
        var coverSw = Stopwatch.StartNew();
        for (int i = 0; i < 500; i++)
            VisualizerColorResolver.ExtractFromBgra32(cover, 256, 256);
        coverSw.Stop();
        double coverAvgMs = coverSw.Elapsed.TotalMilliseconds / 500.0;

        // 2. Silence / Spotify Connect fast-path overhead (zero FFT executed).
        var silentAnalyzer = new AudioSpectrumAnalyzer(48000);
        var frame = new VisualizerFrame();
        var zeroBytes = new byte[800 * 2 * 4];
        for (int i = 0; i < 20; i++) silentAnalyzer.PushPcmBytes(zeroBytes, zeroBytes.Length, 32, 2, 48000, true);
        var silentSw = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            silentAnalyzer.PushPcmBytes(zeroBytes, zeroBytes.Length, 32, 2, 48000, true);
            silentAnalyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
        }
        silentSw.Stop();
        double silentAvgMs = silentSw.Elapsed.TotalMilliseconds / 1000.0;

        // 3. Measure exact time from pause to settled idle (0% UI render cost).
        var pauseAnalyzer = new AudioSpectrumAnalyzer(48000);
        for (int i = 0; i < 30; i++)
        {
            PushSine(pauseAnalyzer, 120.0, 0.75f, 1.0 / 60.0);
            pauseAnalyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
        }
        int framesToSettle = 0;
        while (!frame.IsSettled && framesToSettle < 300)
        {
            pauseAnalyzer.Step(1.0 / 60.0, 0.72, 1.0, frame);
            framesToSettle++;
        }
        double settleSeconds = framesToSettle / 60.0;

        output.WriteLine($"[Cover Extraction 256x256] avg={coverAvgMs:F4} ms/cover");
        output.WriteLine($"[Silent/Remote Fast-Path]  avg={silentAvgMs:F4} ms/frame (0 FFT)");
        output.WriteLine($"[Pause -> Idle Sleep]      {framesToSettle} frames ({settleSeconds:F2} s)");

        Assert.True(coverAvgMs < 1.0);
        Assert.True(silentAvgMs < 0.05);
        Assert.InRange(settleSeconds, 0.5, 2.5);
    }

    [Fact]
    public void LiquidEngineAllEightThemesSimulatePhysicallyAndStayFiniteAtMaxSpeed()
    {
        var demo = new VisualizerDemoSignal();
        var frame = new VisualizerFrame();
        var engine = new VisualizerLiquidEngine();
        var glass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Smoke" });
        var palette = VisualizerColorResolver.ResolveThemePalette(glass);
        var rippleBuf = new byte[VisualizerLiquidEngine.MaxRippleWidth * VisualizerLiquidEngine.MaxRippleHeight * 4];

        VisualizerTheme[] themes =
        [
            VisualizerTheme.Ocean, VisualizerTheme.Serenity, VisualizerTheme.Sunset, VisualizerTheme.Ripple,
            VisualizerTheme.Heartbeat, VisualizerTheme.Aurora, VisualizerTheme.Spectrum, VisualizerTheme.Breathe
        ];
        var surfaces = new[]
        {
            (Surface: VisualizerSurface.MainIsland, W: 210.0, H: 42.0),
            (Surface: VisualizerSurface.MusicPanel, W: 376.0, H: 220.0),
            (Surface: VisualizerSurface.FloatingLyrics, W: 560.0, H: 44.0)
        };

        foreach (var theme in themes)
        {
            foreach (var (surface, w, h) in surfaces)
            {
                demo.Reset();
                engine.Reset(theme, w, h, surface);
                int maxBubbles = 0, maxPlumes = 0, maxPulses = 0, maxDroplets = 0;
                double maxWave = 0, maxBreathe = 0;

                // Simulate 3 seconds at max speed (2.0) and max amplitude (2.0) to verify numerical stability.
                for (int step = 0; step < 180; step++)
                {
                    demo.Sample(1.0 / 60.0, 2.0, frame);
                    bool alive = engine.Step(theme, frame, 1.0 / 60.0, w, h, surface, amplitude: 2.0, speed: 2.0);
                    Assert.True(alive);
                    Assert.True(DesktopCompat.IsFinite(engine.FadeEnvelope));
                    Assert.InRange(engine.FadeEnvelope, 0.0, 1.001);

                    switch (theme)
                    {
                        case VisualizerTheme.Ocean:
                            maxBubbles = Math.Max(maxBubbles, engine.OceanBubbleCount);
                            for (int i = 0; i < engine.OceanCount; i++)
                            {
                                Assert.True(DesktopCompat.IsFinite(engine.OceanFront[i].Y));
                                maxWave = Math.Max(maxWave, Math.Abs(engine.OceanY[i]));
                            }
                            break;
                        case VisualizerTheme.Serenity:
                            for (int i = 0; i < engine.SerenityBlobCount; i++)
                            {
                                Assert.True(DesktopCompat.IsFinite(engine.SerenityBlobs[i].X));
                                Assert.True(DesktopCompat.IsFinite(engine.SerenityBlobs[i].Swell.X));
                            }
                            break;
                        case VisualizerTheme.Sunset:
                            maxPlumes = Math.Max(maxPlumes, engine.SunsetPlumeCount);
                            Assert.True(DesktopCompat.IsFinite(engine.SunsetHorizonY));
                            break;
                        case VisualizerTheme.Ripple:
                            for (int i = 0; i < engine.RippleW * engine.RippleH; i += 17)
                                Assert.True(DesktopCompat.IsFinite(engine.RippleCurrent[i]));
                            break;
                        case VisualizerTheme.Heartbeat:
                            maxPulses = Math.Max(maxPulses, engine.HeartPulseCount + engine.HeartPeakCount);
                            Assert.True(DesktopCompat.IsFinite(engine.HeartHeadX) && DesktopCompat.IsFinite(engine.HeartHeadY));
                            for (int i = 0; i < engine.HeartSampleCount; i += 4)
                            {
                                var pt = engine.SampleHeartbeatPoint(i, w);
                                Assert.True(DesktopCompat.IsFinite(pt.X) && DesktopCompat.IsFinite(pt.Y));
                            }
                            break;
                        case VisualizerTheme.Aurora:
                            for (int r = 0; r < VisualizerLiquidEngine.AuroraRibbonCount; r++)
                                Assert.True(DesktopCompat.IsFinite(engine.AuroraRibbons[r].Top[0].Y));
                            break;
                        case VisualizerTheme.Spectrum:
                            maxDroplets = Math.Max(maxDroplets, engine.SpectrumDropletCount);
                            for (int i = 0; i < engine.SpectrumCount; i++)
                                Assert.True(DesktopCompat.IsFinite(engine.SpectrumX[i]) && engine.SpectrumX[i] >= 0);
                            break;
                        case VisualizerTheme.Breathe:
                            maxBreathe = Math.Max(maxBreathe, engine.BreatheSpring.X);
                            Assert.True(DesktopCompat.IsFinite(engine.BreatheSpring.X));
                            break;
                    }
                }

                if (theme == VisualizerTheme.Ocean)
                {
                    Assert.True(maxBubbles > 0, $"Ocean should spawn bubbles on beats ({surface})");
                    Assert.True(maxWave > 0.5, $"Ocean surface should physically slosh ({surface})");
                }
                else if (theme == VisualizerTheme.Sunset)
                {
                    Assert.True(maxPlumes > 0, $"Sunset should spawn rising dye plumes ({surface})");
                }
                else if (theme == VisualizerTheme.Ripple)
                {
                    engine.RenderRipplePixelsPbgra32(rippleBuf, palette, 1.0, 1.0);
                    int lit = 0;
                    for (int i = 3; i < engine.RippleW * engine.RippleH * 4; i += 4)
                        if (rippleBuf[i] > 20) lit++;
                    Assert.True(lit > 20, $"Ripple 2D heightfield should render visible refraction pixels ({surface})");
                }
                else if (theme == VisualizerTheme.Heartbeat)
                {
                    Assert.True(maxPulses > 0, $"Heartbeat should emit scanning ECG waves and peak blooms on beats ({surface})");
                    Assert.True(VisualizerLiquidEngine.EvaluateEcg(0.36) > 0.8, "Heartbeat ECG R-peak should rise cleanly");
                    Assert.True(VisualizerLiquidEngine.EvaluateEcg(0.445) < -0.15, "Heartbeat ECG S-dip should dip below baseline");
                }
                else if (theme == VisualizerTheme.Spectrum)
                {
                    Assert.True(maxDroplets > 0, $"Spectrum should fling droplets on strong peaks ({surface})");
                }
                else if (theme == VisualizerTheme.Breathe)
                {
                    Assert.True(maxBreathe > 0.3, $"Breathe envelope should rise smoothly with audio ({surface})");
                }
            }
        }
    }

    [Fact]
    public void LiquidEngineAllEightThemesSettleNaturallyToSleepOnPauseAndStayIdleOnRemote()
    {
        var analyzer = new AudioSpectrumAnalyzer(48000);
        var frame = new VisualizerFrame();
        var engine = new VisualizerLiquidEngine();

        VisualizerTheme[] themes =
        [
            VisualizerTheme.Ocean, VisualizerTheme.Serenity, VisualizerTheme.Sunset, VisualizerTheme.Ripple,
            VisualizerTheme.Heartbeat, VisualizerTheme.Aurora, VisualizerTheme.Spectrum, VisualizerTheme.Breathe
        ];

        foreach (var theme in themes)
        {
            analyzer.NotifyAudioStopped();
            engine.Reset(theme, 376, 220, VisualizerSurface.MusicPanel);

            // Active playback for 0.6s
            for (int i = 0; i < 36; i++)
            {
                PushSine(analyzer, 110.0, 0.8f, 1.0 / 60.0);
                analyzer.Step(1.0 / 60.0, 0.55, 1.0, frame);
                engine.Step(theme, frame, 1.0 / 60.0, 376, 220, VisualizerSurface.MusicPanel, 1.0, 1.0);
            }
            Assert.True(engine.FadeEnvelope > 0.8);

            // Pause: no more audio chunks arrive; verify smooth inertial settle to sleep.
            int settleFrames = 0;
            bool stillRunning = true;
            while (stillRunning && settleFrames < 480)
            {
                analyzer.Step(1.0 / 60.0, 0.55, 1.0, frame);
                stillRunning = engine.Step(theme, frame, 1.0 / 60.0, 376, 220, VisualizerSurface.MusicPanel, 1.0, 1.0);
                settleFrames++;
            }

            Assert.False(stillRunning, $"Theme {theme} did not settle within 8 seconds after pause");
            Assert.Equal(0.0, engine.FadeEnvelope);
            Assert.True(engine.IsSettled(theme, frame, 220));
            output.WriteLine($"[Liquid Pause->Sleep] {theme,-10}: {settleFrames} frames ({settleFrames / 60.0:F2} s)");
        }
    }

    [Fact]
    public void LiquidEngineSteadyStateZeroAllocationAndFrameTimeBenchmark()
    {
        var demo = new VisualizerDemoSignal();
        var frame = new VisualizerFrame();
        var engine = new VisualizerLiquidEngine();
        var glass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Smoke" });
        var palette = VisualizerColorResolver.ResolveThemePalette(glass);
        var rippleBuf = new byte[VisualizerLiquidEngine.MaxRippleWidth * VisualizerLiquidEngine.MaxRippleHeight * 4];

        VisualizerTheme[] themes =
        [
            VisualizerTheme.Ocean, VisualizerTheme.Serenity, VisualizerTheme.Sunset, VisualizerTheme.Ripple,
            VisualizerTheme.Heartbeat, VisualizerTheme.Aurora, VisualizerTheme.Spectrum, VisualizerTheme.Breathe
        ];

        const int iterations = 300;
        var sw = new Stopwatch();
        foreach (var theme in themes)
        {
            demo.Reset();
            engine.Reset(theme, 376, 220, VisualizerSurface.MusicPanel);
            for (int i = 0; i < 30; i++)
            {
                demo.Sample(1.0 / 60.0, 1.0, frame);
                engine.Step(theme, frame, 1.0 / 60.0, 376, 220, VisualizerSurface.MusicPanel, 1.0, 1.0);
                if (theme == VisualizerTheme.Ripple)
                    engine.RenderRipplePixelsPbgra32(rippleBuf, palette, 1.0, 1.0);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            for (int i = 0; i < iterations; i++)
            {
                demo.Sample(1.0 / 60.0, 1.0, frame);
                engine.Step(theme, frame, 1.0 / 60.0, 376, 220, VisualizerSurface.MusicPanel, 1.0, 1.0);
                if (theme == VisualizerTheme.Ripple)
                    engine.RenderRipplePixelsPbgra32(rippleBuf, palette, 1.0, 1.0);
            }
            sw.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            double avgUs = sw.Elapsed.TotalMilliseconds * 1000.0 / iterations;
            output.WriteLine($"[Liquid Physics CPU] {theme,-10} (376x220): avg={avgUs:F1} us/frame, alloc={allocated} B");

            Assert.Equal(0, allocated);
            Assert.True(avgUs < 2000.0, $"Theme {theme} physics took {avgUs:F1} us/frame");
        }
    }

    [Fact]
    public void PushPcmBytesDetectsMultiChannelSurroundAndMarksHasLocalAudioImmediately()
    {
        var analyzer = new AudioSpectrumAnalyzer(48000);
        const int frames = 1024;
        const int channels = 8; // 7.1 surround headset with stereo audio only on FL/FR
        var bytes = new byte[frames * channels * 4];
        int offset = 0;
        for (int f = 0; f < frames; f++)
        {
            float sample = 0.08f * (float)Math.Sin(2.0 * Math.PI * 320.0 * f / 48000.0);
            for (int c = 0; c < channels; c++)
            {
                float s = c < 2 ? sample : 0f;
                Buffer.BlockCopy(BitConverter.GetBytes(s), 0, bytes, offset, 4);
                offset += 4;
            }
        }

        bool audible = analyzer.PushPcmBytes(bytes, bytes.Length, 32, channels, 48000, isIeeeFloat: true);
        Assert.True(audible);
        // Must report HasLocalAudio immediately even before the first UI Step() runs.
        Assert.True(analyzer.HasLocalAudio);
        Assert.True(analyzer.LatestChunkRms > 0.01f);
        Assert.True(analyzer.LatestChunkPeak > 0.05f);
    }

    private static void PushSine(AudioSpectrumAnalyzer analyzer, double frequencyHz, float amplitude, double durationSeconds)
    {
        const int sr = 48000;
        int totalFrames = (int)(sr * durationSeconds);
        var stereo = new float[totalFrames * 2];
        for (int i = 0; i < totalFrames; i++)
        {
            float s = amplitude * (float)Math.Sin(2.0 * Math.PI * frequencyHz * i / sr);
            stereo[i * 2] = s;
            stereo[i * 2 + 1] = s;
        }
        analyzer.PushInterleavedFloat(stereo, stereo.Length, 2, sr);
    }
}
