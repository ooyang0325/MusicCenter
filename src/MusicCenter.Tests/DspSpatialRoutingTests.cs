namespace MusicCenter.Tests;

public class DspSpatialRoutingTests
{
    private static double RmsChannel(ReadOnlySpan<double> interleaved, int channel, int skipFrames = 0)
    {
        double sum = 0;
        int count = 0;
        for (int i = skipFrames * 2 + channel; i < interleaved.Length; i += 2)
        {
            sum += interleaved[i] * interleaved[i];
            count++;
        }
        return count > 0 ? Math.Sqrt(sum / count) : 0;
    }

    [Fact]
    public void Bs2bCrossfeed_OffIsBitExactPassthrough()
    {
        var bs2b = new Bs2bCrossfeed();
        bs2b.Configure(48000);
        bs2b.Set(CrossfeedPreset.Off);

        double[] input = [0.25, -0.5, 0.75, -0.125, 0.0, 0.9];
        double[] buf = [.. input];

        bs2b.Process(buf);

        for (int i = 0; i < input.Length; i++)
            Assert.Equal(BitConverter.DoubleToInt64Bits(input[i]), BitConverter.DoubleToInt64Bits(buf[i]));
    }

    [Fact]
    public void Bs2bCrossfeed_LowFreqCrossfeedsMoreThanHighFreq()
    {
        const int sampleRate = 48000;
        const int frames = 4800;

        static double[] MakeLeftOnlySine(double freqHz)
        {
            var buf = new double[frames * 2];
            for (int n = 0; n < frames; n++)
                buf[n * 2] = Math.Sin(2.0 * Math.PI * freqHz * n / sampleRate);
            return buf;
        }

        var bs2b = new Bs2bCrossfeed();
        bs2b.Configure(sampleRate);
        bs2b.Set(CrossfeedPreset.Default);

        double[] lowBuf = MakeLeftOnlySine(100.0);
        bs2b.Process(lowBuf);
        double lowRightRms = RmsChannel(lowBuf, 1, skipFrames: 480);

        bs2b.Reset();
        double[] highBuf = MakeLeftOnlySine(10000.0);
        bs2b.Process(highBuf);
        double highRightRms = RmsChannel(highBuf, 1, skipFrames: 480);

        Assert.True(lowRightRms > 0.1, $"Expected substantial 100 Hz crossfeed in Right channel, got {lowRightRms}");
        Assert.True(highRightRms < lowRightRms * 0.2, $"Expected 10 kHz crossfeed ({highRightRms}) << 100 Hz crossfeed ({lowRightRms})");
    }

    [Fact]
    public void SpeakerSetup_SwapLeftAndRight()
    {
        var proc = new SpeakerSetupProcessor
        {
            MixLL = 0.0,
            MixRL = 1.0,
            MixLR = 1.0,
            MixRR = 0.0
        };
        proc.Configure(48000);

        double[] buf = [0.4, -0.7, 0.1, 0.9];
        proc.Process(buf);

        Assert.Equal(-0.7, buf[0], 12);
        Assert.Equal(0.4, buf[1], 12);
        Assert.Equal(0.9, buf[2], 12);
        Assert.Equal(0.1, buf[3], 12);
    }

    [Fact]
    public void SpeakerSetup_MonoDownmix()
    {
        var proc = new SpeakerSetupProcessor
        {
            MixLL = 0.5,
            MixRL = 0.5,
            MixLR = 0.5,
            MixRR = 0.5
        };
        proc.Configure(48000);

        double[] buf = [0.8, 0.2, -0.6, 0.4];
        proc.Process(buf);

        Assert.Equal(0.5, buf[0], 12);
        Assert.Equal(0.5, buf[1], 12);
        Assert.Equal(-0.1, buf[2], 12);
        Assert.Equal(-0.1, buf[3], 12);
    }

    [Fact]
    public void SpeakerSetup_PhaseInvertNegatesExactSamples()
    {
        var proc = new SpeakerSetupProcessor
        {
            InvertLeft = true,
            InvertRight = false
        };
        proc.Configure(48000);

        double[] buf = [0.35, -0.65, -0.25, 0.85];
        proc.Process(buf);

        Assert.Equal(-0.35, buf[0], 15);
        Assert.Equal(-0.65, buf[1], 15);
        Assert.Equal(0.25, buf[2], 15);
        Assert.Equal(0.85, buf[3], 15);
    }

    [Fact]
    public void SpeakerSetup_PerChannelGainMinus6Db()
    {
        var proc = new SpeakerSetupProcessor
        {
            LeftGainDb = -6.0,
            RightGainDb = 0.0
        };
        proc.Configure(48000);

        double expectedLeft = Math.Pow(10.0, -6.0 / 20.0);
        double[] buf = [1.0, 1.0];
        proc.Process(buf);

        Assert.Equal(expectedLeft, buf[0], 12);
        Assert.Equal(1.0, buf[1], 12);
    }

    [Fact]
    public void SpeakerSetup_DistanceDelayDelaysCloserSpeaker()
    {
        var proc = new SpeakerSetupProcessor
        {
            LeftDistanceCm = 100.0,
            RightDistanceCm = 443.0
        };
        proc.Configure(48000);

        Assert.Equal(480, proc.LeftDelaySamples);
        Assert.Equal(0, proc.RightDelaySamples);

        var buf = new double[1000 * 2];
        buf[0] = 1.0; // Left impulse at frame 0
        buf[1] = 1.0; // Right impulse at frame 0

        proc.Process(buf);

        int peakL = -1;
        int peakR = -1;
        for (int n = 0; n < 1000; n++)
        {
            if (buf[n * 2] > 0.5) peakL = n;
            if (buf[n * 2 + 1] > 0.5) peakR = n;
        }

        Assert.Equal(480, peakL);
        Assert.Equal(0, peakR);
    }
}
