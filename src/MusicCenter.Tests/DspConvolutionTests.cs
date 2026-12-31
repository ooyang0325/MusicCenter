using System.Buffers.Binary;

namespace MusicCenter.Tests;

public sealed class DspConvolutionTests
{
    [Fact]
    public void Fft64_ForwardInverseRoundTrip_ReproducesOriginalSignal()
    {
        const int n = 2048;
        var re = new double[n];
        var im = new double[n];
        var origRe = new double[n];
        var origIm = new double[n];

        for (int i = 0; i < n; i++)
        {
            double r = Math.Sin(2.0 * Math.PI * 7.0 * i / n) + 0.35 * Math.Cos(2.0 * Math.PI * 41.0 * i / n);
            double m = 0.25 * Math.Sin(2.0 * Math.PI * 19.0 * i / n);
            re[i] = origRe[i] = r;
            im[i] = origIm[i] = m;
        }

        Fft64.Transform(re, im, inverse: false);
        Fft64.Transform(re, im, inverse: true);

        for (int i = 0; i < n; i++)
        {
            Assert.True(Math.Abs(re[i] - origRe[i]) < 1e-12, $"re[{i}] diff = {Math.Abs(re[i] - origRe[i])}");
            Assert.True(Math.Abs(im[i] - origIm[i]) < 1e-12, $"im[{i}] diff = {Math.Abs(im[i] - origIm[i])}");
        }
    }

    [Fact]
    public void FirConvolutionEngine_UnitImpulse_IsBitAccuratePassthrough()
    {
        var engine = new FirConvolutionEngine();
        engine.Configure(48000);
        engine.LoadImpulse([1.0], [1.0], 48000);

        const int frames = 2500;
        var buffer = new double[frames * 2];
        var expected = new double[frames * 2];
        for (int f = 0; f < frames; f++)
        {
            double l = Math.Sin(2.0 * Math.PI * 440.0 * f / 48000.0);
            double r = Math.Cos(2.0 * Math.PI * 880.0 * f / 48000.0);
            buffer[f * 2] = expected[f * 2] = l;
            buffer[f * 2 + 1] = expected[f * 2 + 1] = r;
        }

        engine.Process(buffer);

        for (int i = 0; i < buffer.Length; i++)
            Assert.Equal(expected[i], buffer[i], 1e-12);
    }

    [Fact]
    public void FirConvolutionEngine_DelayedImpulse_DelaysByExact3Samples()
    {
        var engine = new FirConvolutionEngine();
        engine.Configure(48000);
        engine.LoadImpulse([0.0, 0.0, 0.0, 1.0], [0.0, 0.0, 0.0, 1.0], 48000);

        const int frames = 64;
        var buffer = new double[frames * 2];
        buffer[0] = 0.75;
        buffer[1] = -0.5;
        buffer[10 * 2] = 0.25;
        buffer[10 * 2 + 1] = 0.9;

        engine.Process(buffer);

        for (int f = 0; f < frames; f++)
        {
            double expL = f == 3 ? 0.75 : f == 13 ? 0.25 : 0.0;
            double expR = f == 3 ? -0.5 : f == 13 ? 0.9 : 0.0;
            Assert.Equal(expL, buffer[f * 2], 12);
            Assert.Equal(expR, buffer[f * 2 + 1], 12);
        }
    }

    [Fact]
    public void FirConvolutionEngine_MultiPartitionIr_ExactDelayAcrossPartitionBoundaries()
    {
        var ir = new double[3000];
        ir[2500] = 1.0;

        var engine = new FirConvolutionEngine();
        engine.Configure(48000);
        engine.LoadImpulse(ir, ir, 48000);

        const int frames = 4096;
        var buffer = new double[frames * 2];
        buffer[10 * 2] = 0.8;
        buffer[10 * 2 + 1] = -0.6;
        buffer[600 * 2] = 0.4;
        buffer[600 * 2 + 1] = 0.3;

        engine.Process(buffer);

        for (int f = 0; f < frames; f++)
        {
            double expL = f == 2510 ? 0.8 : f == 3100 ? 0.4 : 0.0;
            double expR = f == 2510 ? -0.6 : f == 3100 ? 0.3 : 0.0;
            Assert.Equal(expL, buffer[f * 2], 12);
            Assert.Equal(expR, buffer[f * 2 + 1], 12);
        }
    }

    [Fact]
    public void FirConvolutionEngine_MatrixImpulse_SwapsLeftAndRight()
    {
        var engine = new FirConvolutionEngine();
        engine.Configure(48000);
        engine.LoadMatrixImpulse([0.0], [1.0], [1.0], [0.0], 48000);
        Assert.True(engine.IsMatrix);

        var buffer = new double[32 * 2];
        for (int f = 0; f < 32; f++)
        {
            buffer[f * 2] = 0.1 * (f + 1);
            buffer[f * 2 + 1] = -0.05 * (f + 1);
        }

        engine.Process(buffer);

        for (int f = 0; f < 32; f++)
        {
            Assert.Equal(-0.05 * (f + 1), buffer[f * 2], 12);
            Assert.Equal(0.1 * (f + 1), buffer[f * 2 + 1], 12);
        }
    }

    [Fact]
    public void FirConvolutionEngine_Load24BitStereoWav_AndAutoResample()
    {
        string wavPath = Path.Combine(AppContext.BaseDirectory, $"test_ir_{Guid.NewGuid():N}.wav");
        try
        {
            const int irRate = 44100;
            const int irFrames = 512;
            var left = new double[irFrames];
            var right = new double[irFrames];
            // Unit-gain delayed impulse at sample 100 (left) and 200 (right)
            left[100] = 0.5;
            right[200] = 0.5;

            Write24BitStereoWav(wavPath, irRate, left, right);

            var engine = new FirConvolutionEngine();
            engine.Configure(48000);
            engine.LoadWav(wavPath);

            Assert.Equal(irRate, engine.IrSampleRate);
            Assert.False(engine.IsMatrix);
            int expectedResampledTaps = (int)Math.Round(irFrames * (48000.0 / 44100.0));
            Assert.Equal(expectedResampledTaps, engine.IrTaps);

            // Feed DC signal to verify resampled IR preserves gain (~0.5 on both channels)
            const int testFrames = 2048;
            var buffer = new double[testFrames * 2];
            Array.Fill(buffer, 1.0);
            engine.Process(buffer);

            // Steady-state after IR settles (frame > 600)
            double outL = buffer[(testFrames - 1) * 2];
            double outR = buffer[(testFrames - 1) * 2 + 1];
            Assert.InRange(outL, 0.495, 0.505);
            Assert.InRange(outR, 0.495, 0.505);
        }
        finally
        {
            if (File.Exists(wavPath))
                File.Delete(wavPath);
        }
    }

    private static void Write24BitStereoWav(string path, int sampleRate, double[] left, double[] right)
    {
        int frames = left.Length;
        int dataBytes = frames * 2 * 3;
        var wav = new byte[44 + dataBytes];

        wav[0] = (byte)'R'; wav[1] = (byte)'I'; wav[2] = (byte)'F'; wav[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        wav[8] = (byte)'W'; wav[9] = (byte)'A'; wav[10] = (byte)'V'; wav[11] = (byte)'E';
        wav[12] = (byte)'f'; wav[13] = (byte)'m'; wav[14] = (byte)'t'; wav[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), 2); // Stereo
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 6);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32, 2), 6); // Block align
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), 24); // Bits per sample
        wav[36] = (byte)'d'; wav[37] = (byte)'a'; wav[38] = (byte)'t'; wav[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);

        int offset = 44;
        for (int f = 0; f < frames; f++)
        {
            WriteSample24(wav.AsSpan(offset, 3), left[f]);
            offset += 3;
            WriteSample24(wav.AsSpan(offset, 3), right[f]);
            offset += 3;
        }

        File.WriteAllBytes(path, wav);
    }

    private static void WriteSample24(Span<byte> dst, double sample)
    {
        int v = (int)Math.Clamp(Math.Round(sample * 8388608.0), -8388608.0, 8388607.0);
        dst[0] = (byte)(v & 0xFF);
        dst[1] = (byte)((v >> 8) & 0xFF);
        dst[2] = (byte)((v >> 16) & 0xFF);
    }
}
