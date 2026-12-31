namespace MusicCenter.Tests;

public sealed class DspDitherShaperTests
{
    [Fact]
    public void Silence_TpdfProducesBoundedLsbNoiseWithNearZeroDc_NoneProducesExactZeros()
    {
        const int sampleCount = 32768;
        double[] silence = new double[sampleCount];
        short[] dstNone = new short[sampleCount];
        short[] dstTpdf = new short[sampleCount];

        var shaperNone = new DitherNoiseShaper
        {
            Dither = DitherType.None,
            NoiseShaper = NoiseShaperType.None
        };
        shaperNone.Configure(44100);
        shaperNone.QuantizeToInt16(silence, dstNone);

        for (int i = 0; i < sampleCount; i++)
            Assert.Equal((short)0, dstNone[i]);

        var shaperTpdf = new DitherNoiseShaper
        {
            Dither = DitherType.Tpdf,
            NoiseShaper = NoiseShaperType.None
        };
        shaperTpdf.Configure(44100);
        shaperTpdf.QuantizeToInt16(silence, dstTpdf);

        long sum = 0;
        int nonZero = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            short v = dstTpdf[i];
            Assert.InRange(v, (short)-1, (short)1);
            sum += v;
            if (v != 0)
                nonZero++;
        }

        double mean = (double)sum / sampleCount;
        Assert.True(nonZero > sampleCount / 10, "TPDF dither should produce non-zero LSB activity on silence.");
        Assert.InRange(mean, -0.02, 0.02);
    }

    [Theory]
    [InlineData(NoiseShaperType.Ns5)]
    [InlineData(NoiseShaperType.Ns9)]
    public void QuantizeToInt16_NoiseShaping_ReducesSub5kHzNoiseAndStaysStableOver100kSamples(
        NoiseShaperType shaperType)
    {
        const int sampleRate = 44100;
        const int dftFrames = 2048;
        double[] src = new double[dftFrames * 2];
        for (int f = 0; f < dftFrames; f++)
        {
            double s = 0.25 * Math.Sin(2.0 * Math.PI * 1000.0 * f / sampleRate);
            src[f * 2] = s;
            src[f * 2 + 1] = -s;
        }

        short[] unshapedDst = new short[src.Length];
        var unshaped = new DitherNoiseShaper
        {
            Dither = DitherType.Tpdf,
            NoiseShaper = NoiseShaperType.None
        };
        unshaped.Configure(sampleRate);
        unshaped.QuantizeToInt16(src, unshapedDst);

        short[] shapedDst = new short[src.Length];
        var shaped = new DitherNoiseShaper
        {
            Dither = DitherType.Tpdf,
            NoiseShaper = shaperType
        };
        shaped.Configure(sampleRate);
        shaped.QuantizeToInt16(src, shapedDst);

        double unshapedLowBandEnergy = MeasureLowBandErrorEnergy(src, unshapedDst, sampleRate, 5000.0);
        double shapedLowBandEnergy = MeasureLowBandErrorEnergy(src, shapedDst, sampleRate, 5000.0);

        // Noise shaping must push quantization noise well below unshaped TPDF in < 5 kHz band.
        Assert.True(
            shapedLowBandEnergy < unshapedLowBandEnergy * 0.15,
            $"Expected {shaperType} <5 kHz noise energy ({shapedLowBandEnergy:G4}) < 15% of unshaped ({unshapedLowBandEnergy:G4}).");

        // Verify unconditional stability over 100,000 samples including full-scale & slight overload.
        const int longSamples = 100_000;
        double[] longBuf = new double[longSamples];
        for (int i = 0; i < longSamples; i++)
            longBuf[i] = 1.02 * Math.Sin(2.0 * Math.PI * 997.0 * (i / 2) / sampleRate);

        shaped.Reset();
        shaped.ProcessInPlace(longBuf, 16);

        for (int i = 0; i < longSamples; i++)
        {
            Assert.True(double.IsFinite(longBuf[i]));
            Assert.InRange(longBuf[i], -1.0, 1.0);
        }
    }

    [Fact]
    public void QuantizeToInt24AndInt32_PreserveSignalsAndReportClipping()
    {
        var shaper = new DitherNoiseShaper
        {
            Dither = DitherType.None,
            NoiseShaper = NoiseShaperType.None
        };
        shaper.Configure(48000);

        double[] src =
        [
            1.0,
            -1.0,
            1e-5,
            -1e-5,
            1.25,
            -1.5
        ];

        int[] dst24 = new int[src.Length];
        var clip24 = new ClippingDetector();
        shaper.QuantizeToInt24(src, dst24, clip24);

        Assert.Equal(8388607, dst24[0]);
        Assert.Equal(-8388608, dst24[1]);
        Assert.Equal((int)Math.Round(1e-5 * 8388608.0), dst24[2]);
        Assert.Equal((int)Math.Round(-1e-5 * 8388608.0), dst24[3]);
        Assert.Equal(8388607, dst24[4]);
        Assert.Equal(-8388608, dst24[5]);
        Assert.Equal(2, clip24.TotalClippedSamples);
        Assert.Equal(1.5, clip24.PeakLinear, 12);

        int[] dst32 = new int[src.Length];
        var clip32 = new ClippingDetector();
        shaper.QuantizeToInt32(src, dst32, clip32);

        Assert.Equal(int.MaxValue, dst32[0]);
        Assert.Equal(int.MinValue, dst32[1]);
        Assert.Equal((int)Math.Round(1e-5 * 2147483648.0), dst32[2]);
        Assert.Equal((int)Math.Round(-1e-5 * 2147483648.0), dst32[3]);
        Assert.Equal(int.MaxValue, dst32[4]);
        Assert.Equal(int.MinValue, dst32[5]);
        Assert.Equal(2, clip32.TotalClippedSamples);
        Assert.Equal(1.5, clip32.PeakLinear, 12);
    }

    [Fact]
    public void HighSampleRates_AndAlternativeDitherModes_RemainStable()
    {
        var shaper = new DitherNoiseShaper
        {
            Dither = DitherType.Gauss,
            NoiseShaper = NoiseShaperType.Ns9
        };
        shaper.Configure(192000);

        double[] buf = new double[2048];
        for (int i = 0; i < buf.Length; i++)
            buf[i] = 0.5 * Math.Sin(2.0 * Math.PI * 1000.0 * (i / 2) / 192000.0);

        shaper.ProcessInPlace(buf, 24);
        for (int i = 0; i < buf.Length; i++)
        {
            Assert.True(double.IsFinite(buf[i]));
            Assert.InRange(buf[i], -1.0, 1.0);
        }

        shaper.Dither = DitherType.Rpdf;
        shaper.NoiseShaper = NoiseShaperType.Ns5;
        shaper.Configure(176400);
        shaper.ProcessInPlace(buf, 32);
        for (int i = 0; i < buf.Length; i++)
        {
            Assert.True(double.IsFinite(buf[i]));
            Assert.InRange(buf[i], -1.0, 1.0);
        }
    }

    private static double MeasureLowBandErrorEnergy(
        ReadOnlySpan<double> srcInterleaved,
        ReadOnlySpan<short> dstInterleaved,
        int sampleRate,
        double maxFreqHz)
    {
        int n = srcInterleaved.Length / 2;
        double[] err = new double[n];
        for (int i = 0; i < n; i++)
            err[i] = dstInterleaved[i * 2] - srcInterleaved[i * 2] * 32768.0;

        int maxBin = (int)Math.Floor(maxFreqHz * n / sampleRate);
        double energy = 0.0;
        for (int k = 1; k <= maxBin; k++)
        {
            double re = 0.0;
            double im = 0.0;
            double w = 2.0 * Math.PI * k / n;
            for (int t = 0; t < n; t++)
            {
                re += err[t] * Math.Cos(w * t);
                im -= err[t] * Math.Sin(w * t);
            }
            energy += re * re + im * im;
        }
        return energy;
    }
}
