using MusicCenter.Core;

namespace MusicCenter.Tests;

public class DspExtremeSpecsTests
{
    public static TheoryData<int> AllSampleRates =>
    [
        8000, 11025, 16000, 22050, 44100, 48000,
        176400, 192000, 352800, 384000, 705600, 768000
    ];

    public static TheoryData<int, int, ResamplerFilter> ExtremeResamplingMatrix()
    {
        var data = new TheoryData<int, int, ResamplerFilter>();
        (int In, int Out)[] pairs =
        [
            (8000, 768000),
            (768000, 8000),
            (44100, 768000),
            (48000, 705600),
            (768000, 44100),
        ];
        ResamplerFilter[] filters =
        [
            ResamplerFilter.PolyphaseLinearPhase,
            ResamplerFilter.PolyphaseMinimumPhase,
            ResamplerFilter.PolyphaseGaussApodizing,
            ResamplerFilter.PolyphaseLanczos,
            ResamplerFilter.PolyphaseHalfband,
            ResamplerFilter.ClosedFormFft,
            ResamplerFilter.FftSincM,
            ResamplerFilter.FftSincL,
        ];

        foreach (var (inRate, outRate) in pairs)
        {
            foreach (var filter in filters)
                data.Add(inRate, outRate, filter);
        }
        return data;
    }

    public static TheoryData<int, SdmRate, SdmModulatorType> ExtremeSdmMatrix()
    {
        var data = new TheoryData<int, SdmRate, SdmModulatorType>();
        (int Rate, SdmRate Target)[] pairs =
        [
            (768000, SdmRate.Dsd512),
            (705600, SdmRate.Dsd512),
            (8000, SdmRate.Dsd64),
            (8000, SdmRate.Dsd512),
        ];
        SdmModulatorType[] mods =
        [
            SdmModulatorType.Dsd5,
            SdmModulatorType.Asdm5,
            SdmModulatorType.Dsd7,
            SdmModulatorType.Asdm7,
            SdmModulatorType.Asdm7Ec,
        ];

        foreach (var (rate, target) in pairs)
        {
            foreach (var mod in mods)
                data.Add(rate, target, mod);
        }
        return data;
    }

    private static DspSettings CreateFull12StageSettings() => new()
    {
        CleanupFilter = CleanupFilterMode.Junk40k,
        CleanupSkipDsd = false,
        RiaaEnabled = true,
        RiaaSubsonic20Hz = true,
        LoudnessMode = LoudnessMode.EbuR128Track,
        HeadroomEnabled = true,
        HeadroomDb = -3.0,
        PeqEnabled = true,
        PeqPreampDb = -1.5,
        PeqBands =
        [
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 20, GainDb = 3.0, Q = 10.0 },
            new PeqBand { Enabled = true, Type = PeqFilterType.LowShelf, Frequency = 60, GainDb = 2.0, Q = 0.707 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 125, GainDb = -2.0, Q = 1.4 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 250, GainDb = 1.5, Q = 1.2 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 500, GainDb = -1.0, Q = 1.0 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 1000, GainDb = 2.0, Q = 2.0 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 2500, GainDb = -2.5, Q = 1.5 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 6000, GainDb = 1.0, Q = 1.8 },
            new PeqBand { Enabled = true, Type = PeqFilterType.HighShelf, Frequency = 12000, GainDb = -1.5, Q = 0.707 },
            new PeqBand { Enabled = true, Type = PeqFilterType.Peaking, Frequency = 20000, GainDb = 3.0, Q = 4.0 },
        ],
        ConvolutionEnabled = true,
        ConvolutionGainDb = 0.0,
        CrossfeedPreset = CrossfeedPreset.Default,
        AdaptiveLoudnessEnabled = true,
        AdaptiveBassSteepness = 1.0,
        AdaptiveTrebleSteepness = 1.0,
        AdaptiveMaxBoostDb = 12.0,
        SpeakerSetupEnabled = true,
        MixLL = 0.95,
        MixRL = 0.05,
        MixLR = 0.05,
        MixRR = 0.95,
        LeftDistanceCm = 0.0,
        RightDistanceCm = 1000.0,
        LimiterEnabled = true,
        LimiterThresholdDb = -0.1,
        Dither = DitherType.Tpdf,
        NoiseShaper = NoiseShaperType.Ns9,
    };

    private static void LoadShortIr(DspEngine engine, int sampleRate)
    {
        var ir = new double[64];
        ir[0] = 0.8;
        ir[1] = 0.15;
        ir[2] = -0.05;
        engine.Convolution.LoadImpulse(ir, ir, sampleRate);
    }

    private static void AssertAllFiniteAndBounded(ReadOnlySpan<double> buf, double maxAbs = 10.0)
    {
        for (int i = 0; i < buf.Length; i++)
        {
            double v = buf[i];
            Assert.True(double.IsFinite(v), $"Non-finite value {v} at index {i}");
            Assert.True(Math.Abs(v) <= maxAbs, $"Unbounded value {v} (limit {maxAbs}) at index {i}");
        }
    }

    [Theory]
    [MemberData(nameof(AllSampleRates))]
    public void Full12StageChain_AllSampleRates_ZeroNanOrBlowUp(int sampleRate)
    {
        var engine = new DspEngine();
        engine.ApplySettings(CreateFull12StageSettings());
        engine.ReplayGainLinear = 0.95;
        LoadShortIr(engine, sampleRate);
        engine.Configure(sampleRate);

        const int frames = 2048;
        var buf = new double[frames * 2];
        for (int b = 0; b < 3; b++)
        {
            for (int i = 0; i < frames; i++)
            {
                double t = (b * frames + i) / (double)sampleRate;
                double s = 0.5 * Math.Sin(2.0 * Math.PI * 440.0 * t)
                         + 0.2 * Math.Sin(2.0 * Math.PI * 100.0 * t);
                buf[2 * i] = s;
                buf[2 * i + 1] = -s * 0.9;
            }

            engine.ProcessDouble(buf, volumeLinear: 0.85, applyDitherInPlace: true, targetBits: 24);
            AssertAllFiniteAndBounded(buf, maxAbs: 2.0);
        }
    }

    [Theory]
    [MemberData(nameof(ExtremeResamplingMatrix))]
    public void ExtremeResampling_AllFilters_ValidOutputAndNoNan(int inRate, int outRate, ResamplerFilter filter)
    {
        var resampler = new PcmResampler(inRate, outRate, filter);
        int inFrames = inRate > outRate ? 16384 : 1024;
        var input = new double[inFrames * 2];
        for (int i = 0; i < inFrames; i++)
        {
            double s = 0.5 * Math.Sin(2.0 * Math.PI * 500.0 * i / inRate);
            input[2 * i] = s;
            input[2 * i + 1] = s * 0.8;
        }

        int outCap = resampler.EstimateOutputSamples(input.Length);
        var output = new double[outCap];

        int totalOutSamples = 0;
        for (int block = 0; block < 16 && totalOutSamples == 0; block++)
        {
            totalOutSamples = resampler.Process(input, output);
            AssertAllFiniteAndBounded(output.AsSpan(0, totalOutSamples), maxAbs: 2.0);
        }

        Assert.True(totalOutSamples > 0, $"Expected > 0 output samples for {inRate}->{outRate} ({filter})");
        Assert.Equal(0, totalOutSamples % 2);
    }

    [Theory]
    [MemberData(nameof(ExtremeSdmMatrix))]
    public void ExtremeSdm_NativeAndDop_ZeroLatchUpOnOverdrive(int pcmRate, SdmRate targetRate, SdmModulatorType modType)
    {
        var sdm = new SdmModulator();
        sdm.Configure(pcmRate, targetRate, modType);

        if (pcmRate == 768000 && targetRate == SdmRate.Dsd512)
            Assert.Equal(24_576_000, sdm.ActualDsdRate);
        else if (pcmRate == 705600 && targetRate == SdmRate.Dsd512)
            Assert.Equal(22_579_200, sdm.ActualDsdRate);

        // +6 dBFS overdriven sine (~2.0 peak)
        double overdriveAmp = Math.Pow(10.0, 6.0 / 20.0);
        int pcmFrames = pcmRate <= 16000 ? 64 : 1024;
        var pcm = new double[pcmFrames * 2];
        for (int i = 0; i < pcmFrames; i++)
        {
            double s = overdriveAmp * Math.Sin(2.0 * Math.PI * 1000.0 * i / pcmRate);
            pcm[2 * i] = s;
            pcm[2 * i + 1] = -s;
        }

        int maxDsdBytes = (int)Math.Ceiling((double)pcmFrames * sdm.ActualDsdRate / (8.0 * pcmRate)) + 64;
        var dsdL = new byte[maxDsdBytes];
        var dsdR = new byte[maxDsdBytes];

        var clip = new ClippingDetector();
        int bytesWritten = sdm.ProcessToNativeDsd(pcm, dsdL, dsdR, clip);
        Assert.True(bytesWritten > 0);
        Assert.True(clip.TotalClippedSamples > 0);

        // Verify zero latch-up: output must not be stuck at all 0x00 or all 0xFF
        bool hasNonZeroL = false, hasNonFFL = false;
        bool hasNonZeroR = false, hasNonFFR = false;
        for (int i = 0; i < bytesWritten; i++)
        {
            if (dsdL[i] != 0x00) hasNonZeroL = true;
            if (dsdL[i] != 0xFF) hasNonFFL = true;
            if (dsdR[i] != 0x00) hasNonZeroR = true;
            if (dsdR[i] != 0xFF) hasNonFFR = true;
        }
        Assert.True(hasNonZeroL && hasNonFFL, $"Left channel latched up on {pcmRate}->{targetRate} ({modType})");
        Assert.True(hasNonZeroR && hasNonFFR, $"Right channel latched up on {pcmRate}->{targetRate} ({modType})");

        // Now verify DoP Int32 markers alternate 0x05 / 0xFA
        sdm.Configure(pcmRate, targetRate, modType);
        var dop = new int[maxDsdBytes + 32];
        int dopSamples = sdm.ProcessToDopInt32(pcm, dop);
        Assert.True(dopSamples >= 4);

        byte expectedMarker = 0x05;
        for (int i = 0; i < dopSamples; i += 2)
        {
            byte mL = (byte)((dop[i] >> 24) & 0xFF);
            byte mR = (byte)((dop[i + 1] >> 24) & 0xFF);
            Assert.Equal(expectedMarker, mL);
            Assert.Equal(expectedMarker, mR);
            expectedMarker = expectedMarker == 0x05 ? (byte)0xFA : (byte)0x05;
        }
    }

    [Theory]
    [InlineData(22579200)]
    [InlineData(24576000)]
    public void DsdLutDecimator_Dsd512_AllNoiseFilters_FiniteAndBounded(int dsdRate)
    {
        DsdPcmNoiseFilter[] filters =
        [
            DsdPcmNoiseFilter.Low30k,
            DsdPcmNoiseFilter.Normal50k,
            DsdPcmNoiseFilter.High70k,
            DsdPcmNoiseFilter.Ultra100k,
            DsdPcmNoiseFilter.Flat,
        ];

        const int dsdBytes = 4096;
        var dsdL = new byte[dsdBytes];
        var dsdR = new byte[dsdBytes];
        // Alternating DSD pattern (0x66 = zero-DC, 0xAA/0x55 = high-freq idle)
        for (int i = 0; i < dsdBytes; i++)
        {
            dsdL[i] = (i & 1) == 0 ? (byte)0x69 : (byte)0x96;
            dsdR[i] = (i & 1) == 0 ? (byte)0x55 : (byte)0xAA;
        }

        var pcm = new double[dsdBytes * 2];
        foreach (var filter in filters)
        {
            var dec = new DsdLutDecimator();
            dec.Configure(dsdRate, msbFirst: true, filter: filter, gainDb: 6.0);
            int written = dec.Process(dsdL, dsdR, pcm);
            Assert.Equal(dsdBytes * 2, written);
            AssertAllFiniteAndBounded(pcm.AsSpan(0, written), maxAbs: 4.0);
        }
    }

    [Theory]
    [InlineData("Overdrive24dB")]
    [InlineData("PureDc")]
    [InlineData("UnitImpulse")]
    [InlineData("Silence")]
    public void ExtremeSignals_FullChainAndQuantizers_ControlledAndAccurate(string signalKind)
    {
        var engine = new DspEngine();
        engine.ApplySettings(CreateFull12StageSettings());
        LoadShortIr(engine, 48000);
        engine.Configure(48000);

        const int frames = 2048;
        var buf = new double[frames * 2];
        switch (signalKind)
        {
            case "Overdrive24dB":
                double amp = Math.Pow(10.0, 24.0 / 20.0); // ~15.85 (+24 dBFS)
                for (int i = 0; i < frames; i++)
                {
                    double s = amp * Math.Sin(2.0 * Math.PI * 1000.0 * i / 48000.0);
                    buf[2 * i] = s;
                    buf[2 * i + 1] = -s;
                }
                break;
            case "PureDc":
                Array.Fill(buf, 1.0);
                break;
            case "UnitImpulse":
                buf[0] = 1.0;
                buf[1] = 1.0;
                break;
            case "Silence":
                break;
        }

        // Process with Limiter enabled and volume = 1.0
        engine.ProcessDouble(buf, volumeLinear: 1.0, applyDitherInPlace: true, targetBits: 24);
        AssertAllFiniteAndBounded(buf, maxAbs: 1.5);

        // Quantize to Int16, Int24, Int32 with ClippingDetector
        var q16 = new short[buf.Length];
        var q24 = new int[buf.Length];
        var q32 = new int[buf.Length];
        var clip = new ClippingDetector();

        engine.Dither.QuantizeToInt16(buf, q16, clip);
        engine.Dither.QuantizeToInt24(buf, q24, clip);
        engine.Dither.QuantizeToInt32(buf, q32, clip);

        // Also verify ClippingDetector accurately counts overflows on un-limited +24 dBFS input
        if (signalKind == "Overdrive24dB")
        {
            var clipEngine = new DspEngine();
            clipEngine.Configure(48000);
            var rawOverdrive = new double[256];
            Array.Fill(rawOverdrive, Math.Pow(10.0, 24.0 / 20.0));
            clipEngine.ProcessDouble(rawOverdrive, volumeLinear: 1.0);
            Assert.Equal(256, clipEngine.Clipping.TotalClippedSamples);
            Assert.True(clipEngine.Clipping.ClippedRecently);
        }
    }

    [Fact]
    public void LongIr_AutoResample44100To768000_ClampsGracefullyToMaxTaps()
    {
        var conv = new FirConvolutionEngine();
        const int rawTaps = 32768;
        var ir = new double[rawTaps];
        ir[0] = 1.0;
        for (int i = 1; i < rawTaps; i++)
            ir[i] = 0.001 * Math.Exp(-i / 4000.0);

        conv.LoadImpulse(ir, ir, 44100);
        // 32768 * 768000 / 44100 ≈ 570,656 > MaxTaps (262,144)
        conv.Configure(768000);

        Assert.InRange(conv.IrTaps, 1, FirConvolutionEngine.MaxTaps);
        Assert.Equal(FirConvolutionEngine.MaxTaps, conv.IrTaps);

        var audio = new double[4096];
        for (int i = 0; i < audio.Length; i++)
            audio[i] = 0.25 * Math.Sin(2.0 * Math.PI * 1000.0 * (i / 2) / 768000.0);

        conv.Process(audio);
        AssertAllFiniteAndBounded(audio, maxAbs: 4.0);
    }

    [Fact]
    public void RapidLiveRateAndSettingsSwitching_ContinuousAudio_ZeroExceptionsOrNan()
    {
        var engine = new DspEngine();
        int[] rates = [8000, 768000, 44100, 352800, 192000];
        var buf = new double[2048];

        for (int step = 0; step < rates.Length; step++)
        {
            int rate = rates[step];
            var cfg = CreateFull12StageSettings();
            cfg.HeadroomDb = -1.0 - step;
            cfg.CrossfeedPreset = (step % 2 == 0) ? CrossfeedPreset.JanMeier : CrossfeedPreset.ChuMoy;
            cfg.SdmModulator = (step % 2 == 0) ? SdmModulatorType.Asdm7Ec : SdmModulatorType.Dsd5;
            cfg.SdmTargetRate = SdmRate.Dsd128;

            engine.ApplySettings(cfg);
            LoadShortIr(engine, rate);
            engine.Configure(rate);

            for (int b = 0; b < 3; b++)
            {
                for (int i = 0; i < buf.Length / 2; i++)
                {
                    double s = 0.4 * Math.Sin(2.0 * Math.PI * 440.0 * i / rate);
                    buf[2 * i] = s;
                    buf[2 * i + 1] = s;
                }

                engine.ProcessDouble(buf, volumeLinear: 0.75, applyDitherInPlace: true, targetBits: 24);
                AssertAllFiniteAndBounded(buf, maxAbs: 2.0);
            }
        }
    }
}
