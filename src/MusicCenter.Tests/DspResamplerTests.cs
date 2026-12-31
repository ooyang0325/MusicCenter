namespace MusicCenter.Tests;

public class DspResamplerTests
{
    public static TheoryData<ResamplerFilter> AllFilters()
    {
        var data = new TheoryData<ResamplerFilter>();
        foreach (var filter in Enum.GetValues<ResamplerFilter>())
            data.Add(filter);
        return data;
    }

    private static double[] GenerateStereoSine(double freqHz, int sampleRate, int frames, double amplitude = 0.5)
    {
        var buf = new double[frames * 2];
        double w = 2.0 * Math.PI * freqHz / sampleRate;
        for (int i = 0; i < frames; i++)
        {
            double s = amplitude * Math.Sin(w * i);
            buf[i * 2] = s;
            buf[i * 2 + 1] = -s;
        }
        return buf;
    }

    private static (double RmsDb, double DominantFreqHz) AnalyzeSteadyState(
        double[] interleaved, int sampleCount, int sampleRate, double refAmplitude)
    {
        int totalFrames = sampleCount / 2;
        int start = totalFrames / 3;
        int end = (totalFrames * 5) / 6;
        int len = end - start;
        Assert.True(len > 256, $"Insufficient steady-state frames: {len}");

        double sumSq = 0;
        double sumSqR = 0;
        for (int i = start; i < end; i++)
        {
            double l = interleaved[i * 2];
            double r = interleaved[i * 2 + 1];
            Assert.False(double.IsNaN(l) || double.IsInfinity(l));
            Assert.False(double.IsNaN(r) || double.IsInfinity(r));
            sumSq += l * l;
            sumSqR += r * r;
        }

        double refRms = refAmplitude / Math.Sqrt(2.0);
        double rms = Math.Sqrt(sumSq / len);
        double rmsR = Math.Sqrt(sumSqR / len);
        Assert.InRange(Math.Abs(rms - rmsR), 0, 1e-4);

        double rmsDb = 20.0 * Math.Log10(Math.Max(rms, 1e-15) / refRms);

        // Estimate dominant frequency via DFT around expected 1 kHz or zero-crossings
        int crossings = 0;
        for (int i = start + 1; i < end; i++)
        {
            double prev = interleaved[(i - 1) * 2];
            double curr = interleaved[i * 2];
            if (prev <= 0 && curr > 0)
                crossings++;
        }
        double dominantFreq = crossings * (double)sampleRate / len;

        return (rmsDb, dominantFreq);
    }

    [Fact]
    public void ResolveTargetRate_AllModes_BehaveAsExpected()
    {
        Assert.Equal(44100, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.Off, 96000, 384000));
        Assert.Equal(48000, PcmResampler.ResolveTargetRate(48000, ResamplerTargetMode.Off, 96000, 384000));

        Assert.Equal(352800, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.MaxDacRate, 0, 384000));
        Assert.Equal(384000, PcmResampler.ResolveTargetRate(48000, ResamplerTargetMode.MaxDacRate, 0, 384000));
        Assert.Equal(176400, PcmResampler.ResolveTargetRate(88200, ResamplerTargetMode.MaxDacRate, 0, 192000));
        Assert.Equal(32000, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.MaxDacRate, 0, 32000));

        Assert.Equal(352800, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.FamilyPowerOf2, 0, 384000));
        Assert.Equal(352800, PcmResampler.ResolveTargetRate(88200, ResamplerTargetMode.FamilyPowerOf2, 0, 384000));
        Assert.Equal(384000, PcmResampler.ResolveTargetRate(48000, ResamplerTargetMode.FamilyPowerOf2, 0, 384000));
        Assert.Equal(384000, PcmResampler.ResolveTargetRate(96000, ResamplerTargetMode.FamilyPowerOf2, 0, 384000));

        Assert.Equal(96000, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.FixedRate, 96000, 384000));
        Assert.Equal(44100, PcmResampler.ResolveTargetRate(44100, ResamplerTargetMode.FixedRate, 0, 384000));
    }

    [Theory]
    [MemberData(nameof(AllFilters))]
    public void Upsample_44100To88200_ProducesClean1kHzSine(ResamplerFilter filter)
    {
        const int inRate = 44100;
        const int outRate = 88200;
        const int inFrames = 44100; // 1.0 second
        const double amp = 0.5;

        var resampler = new PcmResampler(inRate, outRate, filter);
        var input = GenerateStereoSine(1000.0, inRate, inFrames, amp);
        var output = new double[resampler.EstimateOutputSamples(input.Length)];

        int written = resampler.Process(input, output);
        int outFrames = written / 2;
        double expectedFrames = inFrames * ((double)outRate / inRate);
        Assert.InRange(outFrames, expectedFrames * 0.70, expectedFrames * 1.05);

        var (rmsDb, freq) = AnalyzeSteadyState(output, written, outRate, amp);
        Assert.InRange(rmsDb, -0.5, 0.5);
        Assert.InRange(freq, 985.0, 1015.0);
    }

    [Theory]
    [MemberData(nameof(AllFilters))]
    public void RationalResample_44100To48000_ProducesClean1kHzSine(ResamplerFilter filter)
    {
        const int inRate = 44100;
        const int outRate = 48000;
        const int inFrames = 44100; // 1.0 second
        const double amp = 0.5;

        var resampler = new PcmResampler(inRate, outRate, filter);
        var input = GenerateStereoSine(1000.0, inRate, inFrames, amp);
        var output = new double[resampler.EstimateOutputSamples(input.Length)];

        int written = resampler.Process(input, output);
        int outFrames = written / 2;
        double expectedFrames = inFrames * ((double)outRate / inRate);
        Assert.InRange(outFrames, expectedFrames * 0.70, expectedFrames * 1.05);

        var (rmsDb, freq) = AnalyzeSteadyState(output, written, outRate, amp);
        Assert.InRange(rmsDb, -0.5, 0.5);
        Assert.InRange(freq, 985.0, 1015.0);
    }

    [Theory]
    [MemberData(nameof(AllFilters))]
    public void Downsample_96000To48000_AttenuatesAboveNyquist(ResamplerFilter filter)
    {
        const int inRate = 96000;
        const int outRate = 48000;
        const int inFrames = 96000; // 1.0 second
        const double amp = 0.5;

        var resampler = new PcmResampler(inRate, outRate, filter);
        // 32 kHz is well above 24 kHz output Nyquist
        var input = GenerateStereoSine(32000.0, inRate, inFrames, amp);
        var output = new double[resampler.EstimateOutputSamples(input.Length)];

        int written = resampler.Process(input, output);
        int outFrames = written / 2;
        int start = outFrames / 3;
        int end = (outFrames * 5) / 6;
        int len = end - start;
        Assert.True(len > 256);

        double sumSq = 0;
        for (int i = start; i < end; i++)
        {
            double l = output[i * 2];
            Assert.False(double.IsNaN(l) || double.IsInfinity(l));
            sumSq += l * l;
        }

        double refRms = amp / Math.Sqrt(2.0);
        double outRms = Math.Sqrt(sumSq / len);
        double attenuationDb = 20.0 * Math.Log10(Math.Max(outRms, 1e-15) / refRms);
        Assert.True(attenuationDb < -40.0, $"{filter} stopband attenuation was only {attenuationDb:F2} dB");
    }

    [Fact]
    public void MinimumPhase_HasSignificantlyLessPreRingingThanLinearPhase()
    {
        const int inRate = 44100;
        const int outRate = 88200;
        const int frames = 256;

        var impulse = new double[frames * 2];
        // Place impulse at frame 64 so both filters have room before & after
        impulse[64 * 2] = 1.0;
        impulse[64 * 2 + 1] = 1.0;

        var lin = new PcmResampler(inRate, outRate, ResamplerFilter.PolyphaseLinearPhase);
        var min = new PcmResampler(inRate, outRate, ResamplerFilter.PolyphaseMinimumPhase);

        var outLin = new double[lin.EstimateOutputSamples(impulse.Length)];
        var outMin = new double[min.EstimateOutputSamples(impulse.Length)];

        int nLin = lin.Process(impulse, outLin) / 2;
        int nMin = min.Process(impulse, outMin) / 2;

        static double PreRingingEnergy(double[] buf, int frameCount)
        {
            int peakIdx = 0;
            double peakVal = 0;
            for (int i = 0; i < frameCount; i++)
            {
                double v = Math.Abs(buf[i * 2]);
                if (v > peakVal)
                {
                    peakVal = v;
                    peakIdx = i;
                }
            }

            double preEnergy = 0;
            int limit = Math.Max(0, peakIdx - 4);
            for (int i = 0; i < limit; i++)
            {
                double v = buf[i * 2];
                preEnergy += v * v;
            }
            return preEnergy;
        }

        double preLin = PreRingingEnergy(outLin, nLin);
        double preMin = PreRingingEnergy(outMin, nMin);

        Assert.True(preLin > 1e-3, $"Expected linear-phase pre-ringing, got {preLin}");
        Assert.True(preMin < preLin * 0.05, $"Expected minimum-phase pre-ringing ({preMin}) << linear-phase ({preLin})");
    }

    [Fact]
    public void ChunkedProcessing_MatchesSingleShotAndResetWorks()
    {
        var resampler = new PcmResampler(44100, 48000, ResamplerFilter.PolyphaseLinearPhase);
        var input = GenerateStereoSine(1000.0, 44100, 4096, 0.5);

        var singleOut = new double[resampler.EstimateOutputSamples(input.Length)];
        int singleLen = resampler.Process(input, singleOut);

        resampler.Reset();
        var chunkedOut = new double[singleOut.Length];
        int offset = 0;
        int chunkOutPos = 0;
        const int chunkSamples = 257 * 2; // odd frame count to stress boundary handling
        while (offset < input.Length)
        {
            int len = Math.Min(chunkSamples, input.Length - offset);
            chunkOutPos += resampler.Process(input.AsSpan(offset, len), chunkedOut.AsSpan(chunkOutPos));
            offset += len;
        }

        Assert.Equal(singleLen, chunkOutPos);
        for (int i = 0; i < singleLen; i++)
            Assert.Equal(singleOut[i], chunkedOut[i], 12);
    }
}
