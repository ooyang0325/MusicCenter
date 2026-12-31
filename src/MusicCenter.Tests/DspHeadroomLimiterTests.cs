namespace MusicCenter.Tests;

public sealed class DspHeadroomLimiterTests
{
    [Fact]
    public void HeadroomProcessor_Minus6Db_HalvesAmplitudeAccuratelyInDouble()
    {
        var processor = new HeadroomProcessor { Enabled = true, GainDb = -6.020599913279624 };
        double[] buffer = [1.0, -1.0, 0.5, -0.25];

        processor.Process(buffer);

        Assert.Equal(0.5, buffer[0], 12);
        Assert.Equal(-0.5, buffer[1], 12);
        Assert.Equal(0.25, buffer[2], 12);
        Assert.Equal(-0.125, buffer[3], 12);
    }

    [Fact]
    public void HeadroomProcessor_GainChange_RampsSmoothlyAndClampsRange()
    {
        var processor = new HeadroomProcessor { GainDb = -40.0 };
        Assert.Equal(-24.0, processor.GainDb);
        processor.GainDb = 5.0;
        Assert.Equal(0.0, processor.GainDb);

        processor.GainDb = 0.0;
        double[] warmup = [1.0, 1.0];
        processor.Process(warmup);
        Assert.Equal(1.0, warmup[0], 12);

        processor.GainDb = -6.0;
        double[] rampBlock = new double[600]; // 300 stereo frames (> 256 frame ramp)
        Array.Fill(rampBlock, 1.0);
        processor.Process(rampBlock);

        // First frame should be near 1.0 (smooth start), final frame at -6 dB
        Assert.True(rampBlock[0] > 0.99);
        double expected = Math.Pow(10.0, -6.0 / 20.0);
        Assert.Equal(expected, rampBlock[^1], 12);
    }

    [Fact]
    public void ClippingDetector_CountsStrictOverflows_TracksPeakDbfs_AndResets()
    {
        var detector = new ClippingDetector();
        double[] samples = [0.5, 1.0, -1.0, 1.0001, -1.5, 2.0, -0.99];

        detector.Inspect(samples);

        Assert.Equal(3, detector.TotalClippedSamples);
        Assert.Equal(2.0, detector.PeakLinear, 12);
        Assert.Equal(20.0 * Math.Log10(2.0), detector.PeakDbfs, 9);
        Assert.True(detector.ClippedRecently);

        detector.Reset();

        Assert.Equal(0, detector.TotalClippedSamples);
        Assert.Equal(0.0, detector.PeakLinear);
        Assert.Equal(double.NegativeInfinity, detector.PeakDbfs);
        Assert.False(detector.ClippedRecently);
    }

    [Fact]
    public void SmoothRampLimiter_QuietSignal_PassesUntouched()
    {
        var limiter = new SmoothRampLimiter { Enabled = true, ThresholdDb = -0.1 };
        limiter.Configure(48000);

        double[] buffer = new double[512];
        double[] original = new double[512];
        for (int i = 0; i < buffer.Length; i += 2)
        {
            double s = 0.25 * Math.Sin(2.0 * Math.PI * 1000.0 * (i / 2) / 48000.0);
            buffer[i] = s;
            buffer[i + 1] = -s;
            original[i] = s;
            original[i + 1] = -s;
        }

        bool engaged = limiter.Process(buffer);

        Assert.False(engaged);
        Assert.False(limiter.LimitingActive);
        Assert.Equal(0.0, limiter.CurrentGainReductionDb);
        for (int i = 0; i < buffer.Length; i++)
            Assert.Equal(original[i], buffer[i]);
    }

    [Fact]
    public void SmoothRampLimiter_Plus6DbfsSine_LimitsSmoothlyWithoutClipOrNaN_AndPreservesStereoBalance()
    {
        const int sampleRate = 48000;
        const int frames = 2048;
        var limiter = new SmoothRampLimiter
        {
            Enabled = true,
            ThresholdDb = -0.1,
            AttackMs = 0.5,
            ReleaseMs = 50.0
        };
        limiter.Configure(sampleRate);

        double amp = Math.Pow(10.0, 6.0 / 20.0); // +6 dBFS (~1.995)
        double[] buffer = new double[frames * 2];
        for (int f = 0; f < frames; f++)
        {
            double s = amp * Math.Sin(2.0 * Math.PI * 1000.0 * f / sampleRate);
            buffer[f * 2] = s;
            buffer[f * 2 + 1] = s * 0.5; // 2:1 L/R stereo ratio
        }

        bool engaged = limiter.Process(buffer);

        Assert.True(engaged);
        Assert.True(limiter.LimitingActive);
        Assert.True(limiter.CurrentGainReductionDb < -5.0);

        double thresholdLinear = Math.Pow(10.0, -0.1 / 20.0);
        for (int f = 0; f < frames; f++)
        {
            double l = buffer[f * 2];
            double r = buffer[f * 2 + 1];
            Assert.False(double.IsNaN(l));
            Assert.False(double.IsNaN(r));
            Assert.True(Math.Abs(l) <= 1.0 + 1e-12);
            Assert.True(Math.Abs(r) <= 1.0 + 1e-12);

            // Stereo balance preserved
            Assert.Equal(l * 0.5, r, 12);

            // After initial attack settles, peaks stay near threshold and never clip
            if (f > 128)
                Assert.True(Math.Abs(l) <= thresholdLinear + 0.015);
        }
    }
}
