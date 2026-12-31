namespace MusicCenter.Tests;

public sealed class DspDsdSdmTests
{
    [Theory]
    [InlineData(SdmModulatorType.Dsd5)]
    [InlineData(SdmModulatorType.Asdm5)]
    [InlineData(SdmModulatorType.Dsd7)]
    [InlineData(SdmModulatorType.Asdm7)]
    [InlineData(SdmModulatorType.Asdm7Ec)]
    public void SdmModulator_RoundTripDsd64_HighInBandSnrAndNoNaN(SdmModulatorType type)
    {
        const int pcmRate = 44100;
        const int pcmFrames = 4096;
        const int dsdRate = (int)SdmRate.Dsd64; // 2822400
        const double decimatedRate = dsdRate / 8.0; // 352800
        const int fftLen = 16384;
        const int signalBin = 46; // ~990.5 Hz (exact bin at 352.8 kHz / 16384)
        double freqHz = signalBin * decimatedRate / fftLen;

        double[] pcm = new double[pcmFrames * 2];
        for (int i = 0; i < pcmFrames; i++)
        {
            double phase = 2.0 * Math.PI * freqHz * i / pcmRate;
            pcm[2 * i] = 0.5 * Math.Sin(phase);
            pcm[2 * i + 1] = 0.5 * Math.Cos(phase);
        }

        var modulator = new SdmModulator();
        modulator.Configure(pcmRate, SdmRate.Dsd64, type);
        Assert.Equal(dsdRate, modulator.ActualDsdRate);

        int expectedDsdBytes = pcmFrames * 8; // 64x OSR / 8 bits
        byte[] dsdL = new byte[expectedDsdBytes];
        byte[] dsdR = new byte[expectedDsdBytes];
        int bytesWritten = modulator.ProcessToNativeDsd(pcm, dsdL, dsdR);
        Assert.Equal(expectedDsdBytes, bytesWritten);

        var decimator = new DsdLutDecimator();
        decimator.Configure(dsdRate, msbFirst: true, DsdPcmNoiseFilter.Normal50k, gainDb: 6.0);

        double[] recovered = new double[bytesWritten * 2];
        int doublesWritten = decimator.Process(dsdL.AsSpan(0, bytesWritten), dsdR.AsSpan(0, bytesWritten), recovered);
        Assert.Equal(bytesWritten * 2, doublesWritten);

        for (int i = 0; i < doublesWritten; i++)
            Assert.True(double.IsFinite(recovered[i]) && Math.Abs(recovered[i]) < 4.0);

        double snrL = MeasureInBandSnrDb(recovered, channel: 0, startFrame: 2048, fftLen, decimatedRate, signalBin, 20000.0);
        double snrR = MeasureInBandSnrDb(recovered, channel: 1, startFrame: 2048, fftLen, decimatedRate, signalBin, 20000.0);

        Assert.True(snrL > 60.0, $"{type} Left SNR was {snrL:F2} dB");
        Assert.True(snrR > 60.0, $"{type} Right SNR was {snrR:F2} dB");
    }

    [Fact]
    public void SdmModulator_Dsd512_RemainsStableWithoutLatchUpOrNaN()
    {
        const int pcmRate = 48000;
        const int pcmFrames = 512;
        double[] pcm = new double[pcmFrames * 2];
        for (int i = 0; i < pcmFrames; i++)
        {
            double s = 0.9 * Math.Sin(2.0 * Math.PI * 1000.0 * i / pcmRate);
            pcm[2 * i] = s;
            pcm[2 * i + 1] = -s;
        }

        var modulator = new SdmModulator();
        modulator.Configure(pcmRate, SdmRate.Dsd512, SdmModulatorType.Asdm7Ec);
        Assert.Equal((int)SdmRate.Dsd512, modulator.ActualDsdRate);

        int dsdBytes = pcmFrames * 64;
        byte[] dsdL = new byte[dsdBytes];
        byte[] dsdR = new byte[dsdBytes];
        int written = modulator.ProcessToNativeDsd(pcm, dsdL, dsdR);
        Assert.True(written > 0);

        var decimator = new DsdLutDecimator();
        decimator.Configure(modulator.ActualDsdRate, msbFirst: true, DsdPcmNoiseFilter.Normal50k);
        double[] recovered = new double[written * 2];
        decimator.Process(dsdL, dsdR, recovered);

        for (int i = 0; i < recovered.Length; i++)
            Assert.True(double.IsFinite(recovered[i]) && Math.Abs(recovered[i]) < 4.0);
    }

    [Fact]
    public void SdmModulator_ProcessToDopInt32_PacksAlternating05FaMarkers()
    {
        var modulator = new SdmModulator();
        modulator.Configure(48000, SdmRate.Dsd64, SdmModulatorType.Asdm7);
        Assert.Equal(2822400 / 16, modulator.DopSampleRate);

        const int pcmFrames = 64;
        double[] pcm = new double[pcmFrames * 2];
        for (int i = 0; i < pcmFrames; i++)
        {
            double s = 0.5 * Math.Sin(2.0 * Math.PI * 1000.0 * i / 48000.0);
            pcm[2 * i] = s;
            pcm[2 * i + 1] = s;
        }

        // 64 PCM frames @ 48 kHz -> 2.8224 MHz DSD64 (~470 DSD bytes = 235 DoP frames)
        int[] dop = new int[256 * 2];
        int written = modulator.ProcessToDopInt32(pcm, dop);
        Assert.True(written >= 460 && written % 2 == 0, $"Unexpected DoP int count {written}");

        int dopFrames = written / 2;
        for (int f = 0; f < dopFrames; f++)
        {
            int expectedMarker = (f & 1) == 0 ? 0x05 : 0xFA;
            int markerL = (dop[2 * f] >> 24) & 0xFF;
            int markerR = (dop[2 * f + 1] >> 24) & 0xFF;
            Assert.Equal(expectedMarker, markerL);
            Assert.Equal(expectedMarker, markerR);
        }

        // Verify 768 kHz -> DSD64 emits standard 176.4 kHz DoP and preserves odd-byte carry across blocks
        var mod768 = new SdmModulator();
        mod768.Configure(768000, SdmRate.Dsd64, SdmModulatorType.Asdm7);
        Assert.Equal(2822400, mod768.ActualDsdRate);
        Assert.Equal(176400, mod768.DopSampleRate);
        var pcmChunk = new double[256 * 2];
        var dopOut = new int[512 * 2];
        int totalDopFrames = 0;
        byte expect = 0x05;
        for (int blk = 0; blk < 10; blk++)
        {
            for (int i = 0; i < 256; i++)
            {
                double s = 0.5 * Math.Sin(2.0 * Math.PI * 1000.0 * (blk * 256 + i) / 768000.0);
                pcmChunk[2 * i] = s;
                pcmChunk[2 * i + 1] = s;
            }
            int w = mod768.ProcessToDopInt32(pcmChunk, dopOut);
            for (int f = 0; f < w / 2; f++)
            {
                Assert.Equal(expect, (byte)((uint)dopOut[2 * f] >> 24));
                Assert.Equal(expect, (byte)((uint)dopOut[2 * f + 1] >> 24));
                expect = expect == 0x05 ? (byte)0xFA : (byte)0x05;
            }
            totalDopFrames += w / 2;
        }
        // 2560 frames @ 768 kHz = 3.333 ms -> 588 DoP frames @ 176.4 kHz (zero dropped bytes)
        Assert.InRange(totalDopFrames, 586, 589);

        // Verify steady-state ProcessToNativeDsd & ProcessToDopInt32 allocate 0 bytes on the audio callback thread
        var mod128 = new SdmModulator();
        mod128.Configure(192000, SdmRate.Dsd128, SdmModulatorType.Asdm7Ec);
        var dsdL = new byte[4096];
        var dsdR = new byte[4096];
        for (int i = 0; i < 40; i++) mod128.ProcessToNativeDsd(pcmChunk, dsdL, dsdR);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        mod128.ProcessToNativeDsd(pcmChunk, dsdL, dsdR);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, allocAfter - allocBefore);
    }

    [Fact]
    public void DsdLutDecimator_LsbFirstVsMsbFirst_ProducesIdenticalPcm()
    {
        const int byteCount = 512;
        byte[] msbL = new byte[byteCount];
        byte[] msbR = new byte[byteCount];
        byte[] lsbL = new byte[byteCount];
        byte[] lsbR = new byte[byteCount];

        var rng = new Random(42);
        rng.NextBytes(msbL);
        rng.NextBytes(msbR);

        for (int i = 0; i < byteCount; i++)
        {
            lsbL[i] = ReverseBits(msbL[i]);
            lsbR[i] = ReverseBits(msbR[i]);
        }

        var decMsb = new DsdLutDecimator();
        decMsb.Configure(2822400, msbFirst: true, DsdPcmNoiseFilter.Normal50k, gainDb: 6.0);

        var decLsb = new DsdLutDecimator();
        decLsb.Configure(2822400, msbFirst: false, DsdPcmNoiseFilter.Normal50k, gainDb: 6.0);

        double[] pcmMsb = new double[byteCount * 2];
        double[] pcmLsb = new double[byteCount * 2];

        int nMsb = decMsb.Process(msbL, msbR, pcmMsb);
        int nLsb = decLsb.Process(lsbL, lsbR, pcmLsb);

        Assert.Equal(nMsb, nLsb);
        for (int i = 0; i < nMsb; i++)
            Assert.Equal(pcmMsb[i], pcmLsb[i], 12);
    }

    [Fact]
    public void DsdLutDecimator_Low30kFilter_Attenuates60kHzComparedToFlat()
    {
        const int pcmRate = 352800; // 2822400 / 8
        const int pcmFrames = 2048;
        double[] pcm60k = new double[pcmFrames * 2];
        for (int i = 0; i < pcmFrames; i++)
        {
            double s = 0.5 * Math.Sin(2.0 * Math.PI * 60000.0 * i / pcmRate);
            pcm60k[2 * i] = s;
            pcm60k[2 * i + 1] = s;
        }

        // Modulate 352.8 kHz PCM -> DSD64 (8x OSR = 1 byte per PCM frame)
        var mod = new SdmModulator();
        mod.Configure(pcmRate, SdmRate.Dsd64, SdmModulatorType.Asdm7);
        byte[] dsdL = new byte[pcmFrames];
        byte[] dsdR = new byte[pcmFrames];
        int bytes = mod.ProcessToNativeDsd(pcm60k, dsdL, dsdR);
        Assert.Equal(pcmFrames, bytes);

        var decFlat = new DsdLutDecimator();
        decFlat.Configure(2822400, msbFirst: true, DsdPcmNoiseFilter.Flat);
        double[] outFlat = new double[bytes * 2];
        decFlat.Process(dsdL, dsdR, outFlat);

        var decLow = new DsdLutDecimator();
        decLow.Configure(2822400, msbFirst: true, DsdPcmNoiseFilter.Low30k);
        double[] outLow = new double[bytes * 2];
        decLow.Process(dsdL, dsdR, outLow);

        double rmsFlat = ComputeRms(outFlat, startSample: 1024);
        double rmsLow = ComputeRms(outLow, startSample: 1024);
        double attenuationDb = 20.0 * Math.Log10(rmsFlat / Math.Max(1e-12, rmsLow));

        // 4th-order Butterworth at 30 kHz has ~24 dB attenuation at 60 kHz
        Assert.True(attenuationDb > 18.0, $"Expected > 18 dB attenuation at 60 kHz, got {attenuationDb:F2} dB");
    }

    [Fact]
    public void SdmModulator_ExceedingFullScale_RecordsClippingDetectorOverflow()
    {
        var clip = new ClippingDetector();
        var modulator = new SdmModulator();
        modulator.Configure(44100, SdmRate.Dsd64, SdmModulatorType.Dsd5);

        double[] pcm = new double[128 * 2];
        pcm[0] = 1.25;
        pcm[1] = -1.5;
        pcm[10] = 0.99;
        pcm[11] = -1.01;

        byte[] dsdL = new byte[128 * 8];
        byte[] dsdR = new byte[128 * 8];
        modulator.ProcessToNativeDsd(pcm, dsdL, dsdR, clip);

        Assert.Equal(3, clip.TotalClippedSamples);
        Assert.Equal(1.5, clip.PeakLinear, 12);
        Assert.True(clip.ClippedRecently);
    }

    private static byte ReverseBits(byte b)
    {
        int v = b;
        int r = 0;
        for (int i = 0; i < 8; i++)
        {
            r = (r << 1) | (v & 1);
            v >>= 1;
        }
        return (byte)r;
    }

    private static double ComputeRms(double[] interleaved, int startSample)
    {
        double sumSq = 0.0;
        int count = interleaved.Length - startSample;
        for (int i = startSample; i < interleaved.Length; i++)
            sumSq += interleaved[i] * interleaved[i];
        return Math.Sqrt(sumSq / count);
    }

    private static double MeasureInBandSnrDb(
        double[] interleaved,
        int channel,
        int startFrame,
        int fftLen,
        double sampleRate,
        int signalBin,
        double maxFreqHz)
    {
        int maxBin = (int)(maxFreqHz * fftLen / sampleRate);
        double sigPower = 0.0;
        double noisePower = 0.0;

        for (int k = 1; k <= maxBin; k++)
        {
            double w = 2.0 * Math.PI * k / fftLen;
            double re = 0.0;
            double im = 0.0;
            for (int n = 0; n < fftLen; n++)
            {
                double x = interleaved[(startFrame + n) * 2 + channel];
                re += x * Math.Cos(w * n);
                im -= x * Math.Sin(w * n);
            }

            double p = re * re + im * im;
            if (k == signalBin)
                sigPower = p;
            else
                noisePower += p;
        }

        return 10.0 * Math.Log10(sigPower / Math.Max(1e-30, noisePower));
    }
}
