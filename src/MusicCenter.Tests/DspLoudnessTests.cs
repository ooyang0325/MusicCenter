namespace MusicCenter.Tests;

public class DspLoudnessTests
{
    private static double[] MakeStereoSine(double freqHz, int sampleRate, double durationSec, double amplitude)
    {
        int frames = (int)(sampleRate * durationSec);
        var buf = new double[frames * 2];
        double w = 2.0 * Math.PI * freqHz / sampleRate;
        for (int i = 0; i < frames; i++)
        {
            double s = amplitude * Math.Sin(w * i);
            buf[i * 2] = s;
            buf[i * 2 + 1] = s;
        }
        return buf;
    }

    [Fact]
    public void EbuR128Analyzer_FullScale1kHzSine_MeasuresMinus3LufsAndZeroDbtp()
    {
        var analyzer = new EbuR128Analyzer();
        analyzer.Configure(48000);

        var sine = MakeStereoSine(1000.0, 48000, 2.0, 1.0);
        analyzer.Feed(sine);

        var result = analyzer.Finish();
        Assert.InRange(result.IntegratedLufs, -3.51, -2.51);
        Assert.InRange(result.TruePeakDbfs, -0.15, 0.15);
        Assert.InRange(result.TruePeakLinear, 0.98, 1.02);
    }

    [Fact]
    public void EbuR128Analyzer_Minus20Dbfs1kHzSine_MeasuresMinus23Lufs()
    {
        var analyzer = new EbuR128Analyzer();
        analyzer.Configure(48000);

        double amp = Math.Pow(10.0, -20.0 / 20.0);
        var sine = MakeStereoSine(1000.0, 48000, 2.0, amp);
        analyzer.Feed(sine);

        var result = analyzer.Finish();
        Assert.InRange(result.IntegratedLufs, -23.51, -22.51);
    }

    [Fact]
    public void EbuR128Analyzer_InterSamplePeakAtQuarterFs_ExceedsSamplePeak()
    {
        var analyzer = new EbuR128Analyzer();
        analyzer.Configure(48000);

        var buf = new double[400 * 2];
        double[] pattern = [0.9, 0.9, -0.9, -0.9];
        for (int i = 0; i < 400; i++)
        {
            double s = pattern[i & 3];
            buf[i * 2] = s;
            buf[i * 2 + 1] = s;
        }

        analyzer.Feed(buf);
        var result = analyzer.Finish();

        Assert.True(result.TruePeakLinear > 0.9, $"Expected TruePeakLinear > 0.9, got {result.TruePeakLinear}");
    }

    [Fact]
    public void ComputeReplayGainLinear_BoostsAndPreventsClipping()
    {
        double uncapped = EbuR128Analyzer.ComputeReplayGainLinear(-20.0, 0.1, targetLufs: -14.0, preventClipping: true);
        Assert.InRange(uncapped, 1.99, 2.01);

        double capped = EbuR128Analyzer.ComputeReplayGainLinear(-20.0, 0.9, targetLufs: -14.0, preventClipping: true);
        double maxCeiling = Math.Pow(10.0, -1.0 / 20.0);
        Assert.True(0.9 * capped <= maxCeiling + 1e-12);
        Assert.True(capped < 1.0);
    }

    [Fact]
    public void Iso226AdaptiveLoudness_FullVolumeIsTransparent_LowVolumeBoostsBassOverMid()
    {
        var loudness = new Iso226AdaptiveLoudness { Enabled = true };
        loudness.Configure(48000);

        var fullVolBuf = MakeStereoSine(60.0, 48000, 0.5, 0.25);
        var fullVolCopy = (double[])fullVolBuf.Clone();
        loudness.Process(fullVolBuf, 1.0);
        Assert.Equal(fullVolCopy, fullVolBuf);

        double volMinus30Db = Math.Pow(10.0, -30.0 / 20.0);

        loudness.Reset();
        var bassBuf = MakeStereoSine(60.0, 48000, 1.0, 0.25);
        double bassInSq = SumSquaresLeft(bassBuf, 24000);
        loudness.Process(bassBuf, volMinus30Db);
        double bassOutSq = SumSquaresLeft(bassBuf, 24000);
        double bassGainDb = 10.0 * Math.Log10(bassOutSq / bassInSq);

        loudness.Reset();
        var midBuf = MakeStereoSine(1000.0, 48000, 1.0, 0.25);
        double midInSq = SumSquaresLeft(midBuf, 24000);
        loudness.Process(midBuf, volMinus30Db);
        double midOutSq = SumSquaresLeft(midBuf, 24000);
        double midGainDb = 10.0 * Math.Log10(midOutSq / midInSq);

        Assert.True(bassGainDb > midGainDb + 3.0, $"Expected bassGainDb ({bassGainDb:F2}) > midGainDb ({midGainDb:F2}) + 3 dB");
    }

    [Fact]
    public void Iso226AdaptiveLoudness_NyquistGuard_DisablesCleanlyAtLowSampleRate()
    {
        var loudness = new Iso226AdaptiveLoudness { Enabled = true };
        loudness.Configure(160); // 0.45 * 160 = 72 Hz < 80 Hz bass shelf
        Assert.True(loudness.DisabledByNyquist);

        var buf = MakeStereoSine(40.0, 160, 1.0, 0.25);
        var copy = (double[])buf.Clone();
        loudness.Process(buf, 0.03);
        Assert.Equal(copy, buf);
    }

    private static double SumSquaresLeft(double[] interleaved, int skipFrames)
    {
        double sum = 0.0;
        for (int i = skipFrames * 2; i < interleaved.Length; i += 2)
            sum += interleaved[i] * interleaved[i];
        return sum;
    }
}
