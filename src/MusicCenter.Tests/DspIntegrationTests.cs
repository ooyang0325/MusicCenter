using System.Diagnostics;
using System.Text.Json;
using MusicCenter.Core;

namespace MusicCenter.Tests;

public class DspIntegrationTests : IDisposable
{
    readonly Temp _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void SettingsJson_RoundTrips_DspSettings()
    {
        var settings = new Settings
        {
            Dsp = new DspSettings
            {
                HeadroomEnabled = true,
                HeadroomDb = -4.5,
                LimiterEnabled = true,
                LimiterThresholdDb = -0.3,
                PeqEnabled = true,
                PeqPreampDb = -2.0,
                PeqBands =
                [
                    new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 1000, GainDb = -3.0, Q = 1.4, Channel = DspChannelMask.All },
                    new PeqBand { Enabled = true, Type = PeqFilterType.LowShelf, Frequency = 80, GainDb = 2.5, Q = 0.707, Channel = DspChannelMask.Left }
                ],
                RiaaEnabled = true,
                RiaaSubsonic20Hz = true,
                CleanupFilter = CleanupFilterMode.Junk40k,
                CleanupSkipDsd = false,
                CrossfeedPreset = CrossfeedPreset.JanMeier,
                CrossfeedFcut = 650,
                CrossfeedFeedDb = 9.5,
                ConvolutionEnabled = true,
                ConvolutionIrPath = @"C:\ir\room.wav",
                ConvolutionGainDb = -1.5,
                SpeakerSetupEnabled = true,
                MixLL = 0.9,
                MixRL = 0.1,
                MixLR = 0.1,
                MixRR = 0.9,
                LeftGainDb = -0.5,
                RightGainDb = 0.5,
                InvertLeft = true,
                InvertRight = false,
                LeftDistanceCm = 200,
                RightDistanceCm = 215,
                ResamplerFilter = ResamplerFilter.PolyphaseMinimumPhase,
                ResamplerTarget = ResamplerTargetMode.FamilyPowerOf2,
                ResamplerFixedRate = 176400,
                Dither = DitherType.Tpdf,
                NoiseShaper = NoiseShaperType.Ns9,
                DsdNoiseFilter = DsdPcmNoiseFilter.High70k,
                SdmModulator = SdmModulatorType.Asdm7Ec,
                SdmTargetRate = SdmRate.Dsd128,
                LoudnessMode = LoudnessMode.EbuR128Track,
                TargetLufs = -16.0,
                PreventLoudnessClipping = false,
                AdaptiveLoudnessEnabled = true,
                AdaptiveBassSteepness = 1.2,
                AdaptiveTrebleSteepness = 0.8,
                AdaptiveMaxBoostDb = 9.0,
            }
        };

        var json = JsonSerializer.Serialize(settings, SettingsJson.Default.Settings);
        var roundTrip = JsonSerializer.Deserialize(json, SettingsJson.Default.Settings);

        Assert.NotNull(roundTrip);
        var d = roundTrip.Dsp;
        Assert.True(d.HeadroomEnabled);
        Assert.Equal(-4.5, d.HeadroomDb);
        Assert.True(d.LimiterEnabled);
        Assert.Equal(-0.3, d.LimiterThresholdDb);
        Assert.True(d.PeqEnabled);
        Assert.Equal(-2.0, d.PeqPreampDb);
        Assert.Equal(2, d.PeqBands.Count);
        Assert.Equal(PeqFilterType.LowShelf, d.PeqBands[1].Type);
        Assert.Equal(DspChannelMask.Left, d.PeqBands[1].Channel);
        Assert.True(d.RiaaEnabled);
        Assert.True(d.RiaaSubsonic20Hz);
        Assert.Equal(CleanupFilterMode.Junk40k, d.CleanupFilter);
        Assert.False(d.CleanupSkipDsd);
        Assert.Equal(CrossfeedPreset.JanMeier, d.CrossfeedPreset);
        Assert.True(d.ConvolutionEnabled);
        Assert.Equal(@"C:\ir\room.wav", d.ConvolutionIrPath);
        Assert.True(d.SpeakerSetupEnabled);
        Assert.True(d.InvertLeft);
        Assert.Equal(215, d.RightDistanceCm);
        Assert.Equal(ResamplerFilter.PolyphaseMinimumPhase, d.ResamplerFilter);
        Assert.Equal(ResamplerTargetMode.FamilyPowerOf2, d.ResamplerTarget);
        Assert.Equal(DitherType.Tpdf, d.Dither);
        Assert.Equal(NoiseShaperType.Ns9, d.NoiseShaper);
        Assert.Equal(SdmModulatorType.Asdm7Ec, d.SdmModulator);
        Assert.Equal(SdmRate.Dsd128, d.SdmTargetRate);
        Assert.Equal(LoudnessMode.EbuR128Track, d.LoudnessMode);
        Assert.Equal(-16.0, d.TargetLufs);
        Assert.False(d.PreventLoudnessClipping);
        Assert.True(d.AdaptiveLoudnessEnabled);
        Assert.Equal(9.0, d.AdaptiveMaxBoostDb);
    }

    [Fact]
    public void DspEngine_DefaultSettings_IsBitPerfectPassthrough()
    {
        var engine = new DspEngine();
        engine.Configure(48000);
        Assert.False(engine.HasActivePcmDsp);
        Assert.False(engine.SdmEnabled);

        double[] buf = [0.25, -0.5, 0.75, -0.125, 0.0, 0.999];
        double[] expected = [.. buf];
        engine.ProcessDouble(buf, volumeLinear: 1.0, applyDitherInPlace: true, targetBits: 24);

        Assert.Equal(expected, buf);
        Assert.Equal(0, engine.Clipping.TotalClippedSamples);
    }

    [Fact]
    public void DspEngine_ChainOrder_AppliesGainHeadroomLimiterAndClipping()
    {
        var engine = new DspEngine();
        engine.ApplySettings(new DspSettings
        {
            HeadroomEnabled = true,
            HeadroomDb = -6.0,
            LimiterEnabled = true,
            LimiterThresholdDb = -0.1,
            LoudnessMode = LoudnessMode.EbuR128Track,
        });
        engine.ReplayGainLinear = 2.0; // +6 dB before -6 dB headroom -> ~1.0x
        engine.Configure(48000);

        double[] buf = new double[2048];
        for (int i = 0; i < buf.Length; i++)
            buf[i] = 0.8;

        engine.ProcessDouble(buf, volumeLinear: 0.5);

        // 0.8 * 2.0 (RG) * ~0.501187 (-6 dB headroom) * 0.5 (vol) ~= 0.40095
        double expected = 0.8 * 2.0 * Math.Pow(10.0, -6.0 / 20.0) * 0.5;
        Assert.InRange(buf[^1], expected - 1e-4, expected + 1e-4);
        Assert.Equal(0, engine.Clipping.TotalClippedSamples);

        // Now push past 1.0 on a fresh engine with no limiter to trigger ClippingDetector
        var clipEngine = new DspEngine();
        clipEngine.Configure(48000);
        double[] clipBuf = [1.5, -1.5];
        clipEngine.ProcessDouble(clipBuf, volumeLinear: 1.0);
        Assert.Equal(2, clipEngine.Clipping.TotalClippedSamples);
        Assert.True(clipEngine.Clipping.ClippedRecently);
    }

    [Fact]
    public void Pipeline_ReadDouble_PassthroughVsActiveDsp_AndZeroAlloc()
    {
        var wav = _tmp.Wav("tone.wav", 48000, 48000, i => (short)(Math.Sin(2 * Math.PI * 1000 * i / 48000.0) * 16000));
        using var pipe = new Pipeline();
        pipe.Volume = 1.0;

        using var src1 = AudioSource.Open(wav);
        pipe.Start(src1);

        var dBuf = new double[2048];
        int got = 0;
        for (int tries = 0; tries < 50 && got == 0; tries++)
        {
            got = pipe.ReadDouble(dBuf);
            if (got == 0) Thread.Sleep(5);
        }
        Assert.Equal(2048, got);
        double rmsPassthrough = Rms(dBuf);

        // Now enable -6 dB headroom and verify output is ~half amplitude
        pipe.Dsp.ApplySettings(new DspSettings { HeadroomEnabled = true, HeadroomDb = -6.0206 });
        pipe.Start(AudioSource.Open(wav));

        // Read past the 256-frame click-free headroom ramp, then measure steady-state RMS
        for (int b = 0; b < 2; b++)
        {
            got = 0;
            for (int tries = 0; tries < 50 && got == 0; tries++)
            {
                got = pipe.ReadDouble(dBuf);
                if (got == 0) Thread.Sleep(5);
            }
            Assert.Equal(2048, got);
        }
        double rmsAttenuated = Rms(dBuf);
        Assert.InRange(rmsAttenuated / rmsPassthrough, 0.48, 0.52);

        // Zero per-callback heap allocations after warmup
        var fBuf = new float[2048];
        pipe.Read(fBuf);
        pipe.ReadDouble(dBuf);

        long allocRead = GC.GetAllocatedBytesForCurrentThread();
        pipe.Read(fBuf);
        allocRead = GC.GetAllocatedBytesForCurrentThread() - allocRead;

        long allocReadDouble = GC.GetAllocatedBytesForCurrentThread();
        pipe.ReadDouble(dBuf);
        allocReadDouble = GC.GetAllocatedBytesForCurrentThread() - allocReadDouble;

        Assert.Equal(0, allocRead);
        Assert.Equal(0, allocReadDouble);
    }

    [Fact]
    public void Pipeline_PcmToDsd_Sdm_ProducesDopAndNativeDsd()
    {
        var wav = _tmp.Wav("pcm.wav", 44100, 44100, i => (short)(Math.Sin(2 * Math.PI * 1000 * i / 44100.0) * 16000));
        using var pipe = new Pipeline();
        pipe.Volume = 1.0;
        pipe.Dsp.ApplySettings(new DspSettings
        {
            SdmModulator = SdmModulatorType.Asdm7,
            SdmTargetRate = SdmRate.Dsd64
        });

        pipe.Start(AudioSource.Open(wav));

        var dopBuf = new int[1024];
        int dopGot = 0;
        for (int tries = 0; tries < 50 && dopGot == 0; tries++)
        {
            dopGot = pipe.ReadDopInt32(dopBuf);
            if (dopGot == 0) Thread.Sleep(5);
        }
        Assert.True(dopGot > 0);
        // Verify DoP 0x05/0xFA alternating markers in MSB
        Assert.Equal(0x05, (dopBuf[0] >> 24) & 0xFF);
        Assert.Equal(0xFA, (dopBuf[2] >> 24) & 0xFF);

        // Also verify Native DSD output
        pipe.Seek(0);
        var ch0 = new byte[512];
        var ch1 = new byte[512];
        int dsdGot = 0;
        for (int tries = 0; tries < 50 && dsdGot == 0; tries++)
        {
            dsdGot = pipe.ReadNativeDsd(ch0, ch1);
            if (dsdGot == 0) Thread.Sleep(5);
        }
        Assert.True(dsdGot > 0);
    }

    [Fact]
    public void SignalPath_Build_ReportsAllActiveDspStagesAndClipping()
    {
        var wav = _tmp.Wav("sp.wav", 44100, 44100, i => (short)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 16000));
        var track = new Track
        {
            Path = wav,
            Title = "Test",
            Codec = "WAV",
            SampleRate = 44100,
            BitDepth = 16,
            Channels = 2,
            LoudnessLufs = -10.0,
            TruePeakDbfs = -0.5,
        };

        var fakeOut = new FakeOutput { Mode = AudioOutputMode.Exclusive };
        using var player = new Player(fakeOut, a => a(), seed: 1);

        var dspCfg = new DspSettings
        {
            CleanupFilter = CleanupFilterMode.Junk50k,
            RiaaEnabled = true,
            RiaaSubsonic20Hz = true,
            HeadroomEnabled = true,
            HeadroomDb = -3.0,
            PeqEnabled = true,
            PeqPreampDb = -1.0,
            PeqBands = [new PeqBand { Enabled = true, Frequency = 1000, GainDb = 2.0, Q = 1.0 }],
            CrossfeedPreset = CrossfeedPreset.Default,
            AdaptiveLoudnessEnabled = true,
            SpeakerSetupEnabled = true,
            LeftDistanceCm = 200,
            RightDistanceCm = 220,
            InvertLeft = true,
            LimiterEnabled = true,
            LimiterThresholdDb = -0.1,
            ResamplerFilter = ResamplerFilter.PolyphaseLinearPhase,
            ResamplerTarget = ResamplerTargetMode.FixedRate,
            ResamplerFixedRate = 96000,
            Dither = DitherType.Tpdf,
            NoiseShaper = NoiseShaperType.Ns5,
            LoudnessMode = LoudnessMode.EbuR128Track,
            TargetLufs = -14.0,
            SdmModulator = SdmModulatorType.Asdm7,
            SdmTargetRate = SdmRate.Dsd64,
        };

        player.ApplyDspSettings(dspCfg);
        player.Play([track], 0);

        // Load a synthetic impulse into Convolution so Convolution stage also appears
        double[] ir = new double[256];
        ir[0] = 1.0;
        player.Pipe.Dsp.Convolution.LoadImpulse(ir, ir, 96000);
        dspCfg.ConvolutionEnabled = true;

        // Trigger recent clipping
        player.Pipe.Dsp.Clipping.RecordClip(1);

        var settings = new Settings { Dsp = dspCfg };
        var path = SignalPath.Build(player, settings);

        Assert.Equal(SignalQuality.Enhanced, path.Quality);
        var titles = path.Stages.Select(s => s.Title).ToList();
        Assert.Contains("Resampler", titles);
        Assert.Contains("Cleanup Filter", titles);
        Assert.Contains("RIAA Phono EQ", titles);
        Assert.Contains("EBU R128 Volume Leveling", titles);
        Assert.Contains("Headroom Management", titles);
        Assert.Contains("Parametric EQ", titles);
        Assert.Contains("FIR Convolution", titles);
        Assert.Contains("BS2B Crossfeed", titles);
        Assert.Contains("ISO 226 Adaptive Loudness", titles);
        Assert.Contains("Speaker Setup", titles);
        Assert.Contains("Smooth Ramp Limiter", titles);
        Assert.Contains("Dither / Noise Shaping", titles);
        Assert.Contains("PCM → DSD SDM Modulator", titles);

        var resamplerStage = path.Stages.First(s => s.Title == "Resampler");
        Assert.Contains(nameof(ResamplerFilter.PolyphaseLinearPhase), resamplerStage.Detail);

        var outputStage = path.Stages.Last();
        Assert.Equal("CLIPPING", outputStage.Badge);
    }

    [Fact]
    public void Library_AnalyzeLoudness_ComputesAndSavesLufs()
    {
        var lib = _tmp.Lib();
        var wav = _tmp.Wav("loud.wav", 44100, 44100, i => (short)(Math.Sin(2 * Math.PI * 1000 * i / 44100.0) * 16000));
        var track = new Track { Path = wav, Title = "Loud", Codec = "WAV", SampleRate = 44100, BitDepth = 16, Channels = 2 };
        lib.Adopt(track);

        int reported = 0;
        lib.AnalyzeLoudness([track], (done, total) => reported = done);

        Assert.Equal(1, reported);
        Assert.True(track.LoudnessLufs.HasValue);
        Assert.True(track.TruePeakDbfs.HasValue);
        Assert.True(double.IsFinite(track.LoudnessLufs.Value));
    }

    [Fact]
    public void Performance_Full64BitPcmDspChain_96kHz_IsWellUnderRealTime_ZeroCallbackAlloc()
    {
        const int sampleRate = 96000;
        const int callbackFrames = 1024;
        const int callbackSamples = callbackFrames * 2;
        int totalCallbacks = (sampleRate / callbackFrames) + 1; // > 1.0s of 96 kHz stereo

        var peqBands = Enumerable.Range(0, 10)
            .Select(i => new PeqBand
            {
                Enabled = true,
                Type = PeqFilterType.Peaking,
                Frequency = 60.0 * Math.Pow(1.8, i),
                GainDb = (i % 2 == 0 ? 1.5 : -1.5),
                Q = 1.2
            })
            .ToList();

        var cfg = new DspSettings
        {
            CleanupFilter = CleanupFilterMode.Junk50k,
            RiaaEnabled = true,
            RiaaSubsonic20Hz = true,
            HeadroomEnabled = true,
            HeadroomDb = -3.0,
            PeqEnabled = true,
            PeqPreampDb = -1.5,
            PeqBands = peqBands,
            ConvolutionEnabled = true,
            CrossfeedPreset = CrossfeedPreset.Default,
            AdaptiveLoudnessEnabled = true,
            SpeakerSetupEnabled = true,
            LeftDistanceCm = 200.0,
            RightDistanceCm = 215.0,
            LimiterEnabled = true,
            LimiterThresholdDb = -0.1,
            Dither = DitherType.Tpdf,
            NoiseShaper = NoiseShaperType.Ns9,
        };

        var engine = new DspEngine();
        engine.ApplySettings(cfg);
        var ir = new double[4096];
        ir[0] = 0.8;
        ir[64] = 0.15;
        engine.Convolution.LoadImpulse(ir, ir, sampleRate);
        engine.Configure(sampleRate);

        var buf = new double[callbackSamples];
        for (int i = 0; i < callbackFrames; i++)
        {
            double s = 0.4 * Math.Sin(2.0 * Math.PI * 1000.0 * i / sampleRate);
            buf[2 * i] = s;
            buf[2 * i + 1] = s;
        }

        // Warmup past .NET Tier-1 JIT threshold (30 calls) so PGO/tiered compilation does not allocate during measurement
        for (int w = 0; w < 40; w++)
            engine.ProcessDouble(buf, volumeLinear: 0.7, applyDitherInPlace: true, targetBits: 24);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        for (int c = 0; c < totalCallbacks; c++)
        {
            engine.ProcessDouble(buf, volumeLinear: 0.7, applyDitherInPlace: true, targetBits: 24);
        }
        double elapsedMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        long allocAfter = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Assert.Equal(0, allocAfter);
        Assert.True(elapsedMs < 250.0,
            $"Full 64-bit DSP chain for 1.0s @ 96kHz took {elapsedMs:0.0} ms (expected < 250 ms)");
    }

    [Theory]
    [InlineData(SdmRate.Dsd64)]
    [InlineData(SdmRate.Dsd128)]
    [InlineData(SdmRate.Dsd256)]
    [InlineData(SdmRate.Dsd512)]
    public void Performance_SdmModulator_Asdm7Ec_IsFasterThanRealTime(SdmRate rate)
    {
        const int pcmRate = 44100;
        const int totalFrames = pcmRate / 2; // 0.5s
        const int chunkFrames = 512;

        var sdm = new SdmModulator();
        sdm.Configure(pcmRate, rate, SdmModulatorType.Asdm7Ec);

        var pcm = new double[chunkFrames * 2];
        for (int i = 0; i < chunkFrames; i++)
        {
            double s = 0.4 * Math.Sin(2.0 * Math.PI * 1000.0 * i / pcmRate);
            pcm[2 * i] = s;
            pcm[2 * i + 1] = s;
        }

        int maxDsdBytes = chunkFrames * 64;
        var dsdL = new byte[maxDsdBytes];
        var dsdR = new byte[maxDsdBytes];

        // Warmup
        sdm.ProcessToNativeDsd(pcm, dsdL, dsdR);

        var sw = Stopwatch.StartNew();
        int chunks = totalFrames / chunkFrames;
        for (int c = 0; c < chunks; c++)
        {
            sdm.ProcessToNativeDsd(pcm, dsdL, dsdR);
        }
        sw.Stop();

#if DEBUG
        double maxMs = rate >= SdmRate.Dsd256 ? 2500.0 : 600.0;
#else
        double maxMs = rate == SdmRate.Dsd512 ? 750.0 : 450.0;
#endif
        Assert.True(sw.Elapsed.TotalMilliseconds < maxMs,
            $"Asdm7Ec at {rate} for 0.5s @ 44.1kHz took {sw.Elapsed.TotalMilliseconds:0.0} ms (expected < {maxMs:0} ms)");
    }

    [Fact]
    public void Pcm32Bit768kHz_EndToEnd_PipelineDsp_ZeroAlloc_AndRealtime()
    {
        const int sampleRate = 768000;
        const int fileFrames = sampleRate / 4; // 0.25s stereo 32-bit/768kHz WAV
        var wavPath = _tmp["tone768k_32bit.wav"];
        WriteWav32(wavPath, sampleRate, fileFrames, i => (int)(Math.Sin(2.0 * Math.PI * 1000.0 * i / sampleRate) * 0.5 * int.MaxValue));

        using var src = AudioSource.Open(wavPath, bitDepth: 32);
        Assert.Equal(sampleRate, src.Rate);
        Assert.Equal(sampleRate, src.NativeRate);
        Assert.Equal(32, src.BitDepth);

        using var pipe = new Pipeline();
        pipe.Volume = 1.0;
        pipe.Dsp.ApplySettings(new DspSettings
        {
            HeadroomEnabled = true,
            HeadroomDb = -3.0,
            PeqEnabled = true,
            PeqBands = [new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 1000, GainDb = 1.5, Q = 1.2 }],
            CrossfeedPreset = CrossfeedPreset.Default,
            LimiterEnabled = true,
            LimiterThresholdDb = -0.1,
            Dither = DitherType.Tpdf,
        });
        pipe.Start(src);

        const int callbackFrames = 2048;
        var dBuf = new double[callbackFrames * 2];
        var qBuf = new int[callbackFrames * 2];

        int got = 0;
        for (int tries = 0; tries < 100 && got == 0; tries++)
        {
            got = pipe.ReadDouble(dBuf);
            if (got == 0) Thread.Sleep(5);
        }
        Assert.Equal(dBuf.Length, got);
        pipe.Dsp.Dither.QuantizeToInt32(dBuf, qBuf, pipe.Dsp.Clipping);

        for (int i = 0; i < got; i++)
            Assert.True(double.IsFinite(dBuf[i]));
        Assert.True(Rms(dBuf) > 0.1);
        Assert.Contains(qBuf, s => s != 0);
        Assert.Equal(0, pipe.Dsp.Clipping.TotalClippedSamples);

        // Zero per-callback heap allocations
        long allocRead = GC.GetAllocatedBytesForCurrentThread();
        pipe.ReadDouble(dBuf);
        allocRead = GC.GetAllocatedBytesForCurrentThread() - allocRead;

        long allocQuant = GC.GetAllocatedBytesForCurrentThread();
        pipe.Dsp.Dither.QuantizeToInt32(dBuf, qBuf, pipe.Dsp.Clipping);
        allocQuant = GC.GetAllocatedBytesForCurrentThread() - allocQuant;

        Assert.Equal(0, allocRead);
        Assert.Equal(0, allocQuant);

        // Real-time throughput check: 0.5s @ 768 kHz stereo (188 callbacks * 2048 frames = 385,024 frames)
        var perfBuf = new double[callbackFrames * 2];
        for (int i = 0; i < callbackFrames; i++)
        {
            double s = 0.4 * Math.Sin(2.0 * Math.PI * 1000.0 * i / sampleRate);
            perfBuf[2 * i] = s;
            perfBuf[2 * i + 1] = s;
        }
        pipe.Dsp.ProcessDouble(perfBuf, volumeLinear: 0.8, applyDitherInPlace: false);

        long t0 = Stopwatch.GetTimestamp();
        for (int c = 0; c < 188; c++)
        {
            pipe.Dsp.ProcessDouble(perfBuf, volumeLinear: 0.8, applyDitherInPlace: false);
            pipe.Dsp.Dither.QuantizeToInt32(perfBuf, qBuf, pipe.Dsp.Clipping);
        }
        double elapsedMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
#if DEBUG
        double max768Ms = 500.0;
#else
        double max768Ms = 200.0;
#endif
        Assert.True(elapsedMs < max768Ms, $"768 kHz 32-bit DSP + QuantizeToInt32 for 0.5s took {elapsedMs:0.0} ms (expected < {max768Ms:0} ms)");
    }

    [Fact]
    public void Resampler_44100To705600_And_48000To768000_UpsamplesCleanly()
    {
        Assert.Equal(705600, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.MaxDacRate, 0, 768000));
        Assert.Equal(768000, PcmResampler.ResolveTargetRate(48000, ResamplerTargetMode.MaxDacRate, 0, 768000));
        Assert.Equal(705600, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.FamilyPowerOf2, 0, 768000));
        Assert.Equal(768000, PcmResampler.ResolveTargetRate(48000, ResamplerTargetMode.FamilyPowerOf2, 0, 768000));

        Assert.Equal(705600, DeviceOutput.RankRates(705600, r => r is 44100 or 352800 or 705600));
        Assert.Equal(768000, DeviceOutput.RankRates(768000, r => r is 48000 or 384000 or 768000));

        foreach (var (inRate, outRate, filter) in new[]
        {
            (44100, 705600, ResamplerFilter.PolyphaseLinearPhase),
            (48000, 768000, ResamplerFilter.PolyphaseHalfband),
        })
        {
            var resampler = new PcmResampler(inRate, outRate, filter);
            var input = new double[1024 * 2];
            for (int i = 0; i < 1024; i++)
            {
                double s = 0.5 * Math.Sin(2.0 * Math.PI * 1000.0 * i / inRate);
                input[2 * i] = s;
                input[2 * i + 1] = s;
            }

            var output = new double[resampler.EstimateOutputSamples(input.Length)];
            int outSamples = resampler.Process(input, output);
            Assert.True(outSamples > input.Length * 14);
            for (int i = 0; i < outSamples; i++)
                Assert.True(double.IsFinite(output[i]));
            Assert.True(Rms(output.AsSpan(0, outSamples)) > 0.15);
        }
    }

    [Theory]
    [InlineData(44100, 22579200, 1411200, SdmModulatorType.Asdm7)]
    [InlineData(48000, 22579200, 1411200, SdmModulatorType.Asdm7Ec)]
    public void Pipeline_PcmToDsd512_EndToEnd_NativeDopDecimatorAndSignalPath(
        int pcmRate, int expectedDsdRate, int expectedDopRate, SdmModulatorType modType)
    {
        var wav = _tmp.Wav($"pcm_{pcmRate}.wav", pcmRate, pcmRate / 2, i => (short)(Math.Sin(2.0 * Math.PI * 1000 * i / pcmRate) * 16000));
        using var pipe = new Pipeline();
        pipe.Volume = 1.0;
        pipe.Dsp.ApplySettings(new DspSettings
        {
            SdmModulator = modType,
            SdmTargetRate = SdmRate.Dsd512
        });

        pipe.Start(AudioSource.Open(wav));
        pipe.EnableDirectDop(); // Must be a no-op for PCM->DSD SDM (CoreAudioDopOutput safety)
        Assert.Equal(expectedDsdRate, pipe.Dsp.Sdm.ActualDsdRate);
        Assert.Equal(expectedDopRate, pipe.Dsp.Sdm.DopSampleRate);

        // Verify DoP Int32 with alternating 0x05 / 0xFA markers
        var dopBuf = new int[4096];
        int dopGot = 0;
        for (int tries = 0; tries < 50 && dopGot == 0; tries++)
        {
            dopGot = pipe.ReadDopInt32(dopBuf);
            if (dopGot == 0) Thread.Sleep(5);
        }
        Assert.True(dopGot >= 4);
        Assert.Equal(0x05, (dopBuf[0] >> 24) & 0xFF);
        Assert.Equal(0xFA, (dopBuf[2] >> 24) & 0xFF);

        // Verify Native DSD output & zero latch-up + DsdLutDecimator at DSD512
        pipe.Seek(0);
        var ch0 = new byte[4096];
        var ch1 = new byte[4096];
        int dsdGot = 0;
        for (int tries = 0; tries < 50 && dsdGot == 0; tries++)
        {
            dsdGot = pipe.ReadNativeDsd(ch0, ch1);
            if (dsdGot == 0) Thread.Sleep(5);
        }
        Assert.True(dsdGot > 0);
        Assert.Contains(ch0.AsSpan(0, dsdGot).ToArray(), b => b != 0x00 && b != 0xFF);

        var decimator = new DsdLutDecimator();
        decimator.Configure(expectedDsdRate, msbFirst: true, DsdPcmNoiseFilter.Normal50k);
        var decOut = new double[dsdGot * 2];
        int decGot = decimator.Process(ch0.AsSpan(0, dsdGot), ch1.AsSpan(0, dsdGot), decOut);
        Assert.Equal(dsdGot * 2, decGot);
        for (int i = 0; i < decGot; i++)
        {
            Assert.True(double.IsFinite(decOut[i]));
            Assert.InRange(decOut[i], -4.0, 4.0);
        }

        // Verify SignalPath.Build reports DSD512
        var track = new Track { Path = wav, Title = "DSD512 Test", Codec = "WAV", SampleRate = pcmRate, BitDepth = 16, Channels = 2 };
        var fakeOut = new FakeOutput { Mode = AudioOutputMode.Exclusive };
        using var player = new Player(fakeOut, a => a(), seed: 1);
        var dspCfg = new DspSettings { SdmModulator = modType, SdmTargetRate = SdmRate.Dsd512 };
        player.ApplyDspSettings(dspCfg);
        player.Play([track], 0);
        var path = SignalPath.Build(player, new Settings { Dsp = dspCfg });
        var sdmStage = path.Stages.First(s => s.Title == "PCM → DSD SDM Modulator");
        string expectedRateLabel = $"{expectedDsdRate / 1e6:0.0} MHz";
        Assert.Contains(expectedRateLabel, sdmStage.Detail, StringComparison.OrdinalIgnoreCase);
    }

    static void WriteWav32(string path, int rate, int frames, Func<int, int> sampleFunc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new BinaryWriter(File.Create(path));
        int blockAlign = 8; // 2 channels * 4 bytes
        int dataBytes = frames * blockAlign;
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write((short)2); // stereo
        w.Write(rate);
        w.Write(rate * blockAlign);
        w.Write((short)blockAlign);
        w.Write((short)32);
        w.Write("data"u8);
        w.Write(dataBytes);
        for (int i = 0; i < frames; i++)
        {
            int s = sampleFunc(i);
            w.Write(s);
            w.Write(s);
        }
    }

    static double Rms(ReadOnlySpan<double> s)
    {
        double sum = 0;
        for (int i = 0; i < s.Length; i++) sum += s[i] * s[i];
        return Math.Sqrt(sum / Math.Max(1, s.Length));
    }
}
