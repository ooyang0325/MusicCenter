namespace MusicCenter.Tests;

public class DspEqFiltersTests
{
    static double MeasureGainDb(Action<Span<double>> process, double freqHz, int sampleRate, int frames = 48000, int skipFrames = 24000)
    {
        var buf = new double[frames * 2];
        var w = 2.0 * Math.PI * freqHz / sampleRate;
        for (var i = 0; i < frames; i++)
        {
            var s = 0.25 * Math.Sin(w * i);
            buf[i * 2] = s;
            buf[i * 2 + 1] = s;
        }

        double inSq = 0;
        for (var i = skipFrames; i < frames; i++)
        {
            var v = buf[i * 2];
            inSq += v * v;
        }

        process(buf);

        double outSq = 0;
        for (var i = skipFrames; i < frames; i++)
        {
            var v = buf[i * 2];
            outSq += v * v;
        }

        return 10.0 * Math.Log10(outSq / inSq);
    }

    [Fact]
    public void ParametricEq_PeakingBoost_MatchesExpectedGain()
    {
        var eq = new ParametricEq();
        eq.Configure(48000);
        eq.Set(true, 0, [new PeqBand { Type = PeqFilterType.Peaking, Frequency = 1000, GainDb = 6.0, Q = 1.0 }]);

        var gainDb = MeasureGainDb(s => eq.Process(s), 1000, 48000);
        Assert.InRange(gainDb, 5.8, 6.2);
    }

    [Fact]
    public void ParametricEq_LowPassAndHighPass_AttenuateStopband()
    {
        var lp = new ParametricEq();
        lp.Configure(48000);
        lp.Set(true, 0, [new PeqBand { Type = PeqFilterType.LowPass, Frequency = 1000, Q = 0.7071 }]);
        Assert.InRange(MeasureGainDb(s => lp.Process(s), 200, 48000), -0.2, 0.2);
        Assert.True(MeasureGainDb(s => lp.Process(s), 8000, 48000) < -30.0);

        var hp = new ParametricEq();
        hp.Configure(48000);
        hp.Set(true, 0, [new PeqBand { Type = PeqFilterType.HighPass, Frequency = 2000, Q = 0.7071 }]);
        Assert.InRange(MeasureGainDb(s => hp.Process(s), 10000, 48000), -0.2, 0.2);
        Assert.True(MeasureGainDb(s => hp.Process(s), 250, 48000) < -30.0);
    }

    [Fact]
    public void ParametricEq_DirectFormI_LowFreqHighQ_IsStable()
    {
        var eq = new ParametricEq();
        eq.Configure(192000);
        eq.Set(true, 0, [new PeqBand { Type = PeqFilterType.Peaking, Frequency = 20, GainDb = 12.0, Q = 10.0 }]);

        var buf = new double[192000 * 2];
        var w = 2.0 * Math.PI * 20.0 / 192000.0;
        for (var i = 0; i < 192000; i++)
        {
            var v = 0.1 * Math.Sin(w * i);
            buf[i * 2] = v;
            buf[i * 2 + 1] = v;
        }

        eq.Process(buf);

        for (var i = 0; i < buf.Length; i++)
        {
            Assert.True(double.IsFinite(buf[i]));
            Assert.InRange(buf[i], -2.0, 2.0);
        }
    }

    [Fact]
    public void ParametricEq_ParseAutoEq_ParsesPreampAndFilters()
    {
        const string txt = """
            # AutoEQ test
            Preamp: -4.2 dB
            Filter 1: ON PK Fc 105 Hz Gain -3.5 dB Q 0.71
            Filter 2: OFF LSC Fc 80 Hz Gain 2.5 dB Q 0.7071
            Filter 3: ON HSC Fc 10000 Hz Gain -1.5 dB Q 0.80
            Filter 4: ON LPQ Fc 18000 Hz Q 0.707
            """;

        var (preamp, bands) = ParametricEq.ParseAutoEq(txt);

        Assert.Equal(-4.2, preamp, 3);
        Assert.Equal(4, bands.Count);

        Assert.True(bands[0].Enabled);
        Assert.Equal(PeqFilterType.Peaking, bands[0].Type);
        Assert.Equal(105, bands[0].Frequency, 3);
        Assert.Equal(-3.5, bands[0].GainDb, 3);
        Assert.Equal(0.71, bands[0].Q, 3);

        Assert.False(bands[1].Enabled);
        Assert.Equal(PeqFilterType.LowShelf, bands[1].Type);
        Assert.Equal(80, bands[1].Frequency, 3);
        Assert.Equal(2.5, bands[1].GainDb, 3);

        Assert.True(bands[2].Enabled);
        Assert.Equal(PeqFilterType.HighShelf, bands[2].Type);
        Assert.Equal(10000, bands[2].Frequency, 3);
        Assert.Equal(-1.5, bands[2].GainDb, 3);

        Assert.True(bands[3].Enabled);
        Assert.Equal(PeqFilterType.LowPass, bands[3].Type);
        Assert.Equal(18000, bands[3].Frequency, 3);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(192000)]
    public void RiaaEqualizer_CurveMatchesStandard(int sampleRate)
    {
        var riaa = new RiaaEqualizer { Enabled = true };
        riaa.Configure(sampleRate);

        var frames = sampleRate * 2;
        var skip = sampleRate;

        riaa.Reset();
        var g1k = MeasureGainDb(s => riaa.Process(s), 1000, sampleRate, frames, skip);
        Assert.InRange(g1k, -0.2, 0.2);

        riaa.Reset();
        var g50 = MeasureGainDb(s => riaa.Process(s), 50, sampleRate, frames, skip);
        Assert.InRange(g50, 16.5, 17.5);

        riaa.Reset();
        var g10k = MeasureGainDb(s => riaa.Process(s), 10000, sampleRate, frames, skip);
        Assert.InRange(g10k, -14.2, -13.2);
    }

    [Fact]
    public void RiaaEqualizer_Subsonic20Hz_Attenuates10Hz()
    {
        var riaaNoSub = new RiaaEqualizer { Enabled = true, Subsonic20Hz = false };
        riaaNoSub.Configure(48000);
        var gNoSub = MeasureGainDb(s => riaaNoSub.Process(s), 10, 48000, 96000, 48000);

        var riaaSub = new RiaaEqualizer { Enabled = true, Subsonic20Hz = true };
        riaaSub.Configure(48000);
        var gSub = MeasureGainDb(s => riaaSub.Process(s), 10, 48000, 96000, 48000);

        Assert.True(gNoSub - gSub > 5.0);
    }

    [Theory]
    [InlineData(CleanupFilterMode.Junk20kLinear)]
    [InlineData(CleanupFilterMode.Junk18kMin)]
    public void CleanupFilter_Passes1kHzAndAttenuates35kHz(CleanupFilterMode mode)
    {
        var filter = new CleanupFilter { Mode = mode };
        filter.Configure(96000);

        var g1k = MeasureGainDb(s => filter.Process(s), 1000, 96000, 24000, 12000);
        Assert.InRange(g1k, -0.2, 0.2);

        filter.Reset();
        var g35k = MeasureGainDb(s => filter.Process(s), 35000, 96000, 24000, 12000);
        Assert.True(g35k < -20.0);
    }

    [Fact]
    public void CleanupFilter_SkipForDsd_BypassesWhenDsdSource()
    {
        var filter = new CleanupFilter { Mode = CleanupFilterMode.Junk18kMin, SkipForDsd = true };
        filter.Configure(96000, isDsdSource: true);

        var g35k = MeasureGainDb(s => filter.Process(s), 35000, 96000, 24000, 12000);
        Assert.InRange(g35k, -0.05, 0.05);
    }
}
