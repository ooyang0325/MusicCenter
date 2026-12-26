using System.Numerics;
namespace MusicCenter.Core;

/// <summary>Clean-room time-domain filterbank, PRNG, and FFT convolution primitives for DSEE Ultimate.</summary>
internal static class DseeFilters
{
    static double I0(double x)
    {
        double s = 1, t = 1;
        for (var k = 1; k < 32; k++) { t *= x * 0.5 / k; s += t * t; }
        return s;
    }

    public static float[] KaiserSincLpf(int numTaps, double cutoffNorm, double beta = 8.0)
    {
        double m = (numTaps - 1) / 2.0, i0Beta = I0(beta), sum = 0;
        var h = new double[numTaps];
        for (var i = 0; i < numTaps; i++)
        {
            double n = i - m;
            double sinc = Math.Abs(n) < 1e-12 ? 1.0 : Math.Sin(2.0 * Math.PI * cutoffNorm * n) / (2.0 * Math.PI * cutoffNorm * n);
            double r = 2.0 * i / (numTaps - 1) - 1.0;
            double w = I0(beta * Math.Sqrt(Math.Max(0.0, 1.0 - r * r))) / i0Beta;
            h[i] = 2.0 * cutoffNorm * sinc * w;
            sum += h[i];
        }
        var outF = new float[numTaps];
        for (var i = 0; i < numTaps; i++) outF[i] = (float)(h[i] / sum);
        return outF;
    }

    public static float[][] Build16BandCmfbFilters(int numTaps = 41)
    {
        double m = (numTaps - 1) / 2.0;
        var proto = KaiserSincLpf(numTaps, 1.0 / 32.0, 7.5);
        var bank = new float[16][];
        for (var b = 0; b < 16; b++)
        {
            bank[b] = new float[numTaps];
            double cw = Math.PI * (2.0 * b + 1.0) / 32.0;
            double re = 0, im = 0;
            var tmp = new double[numTaps];
            for (var i = 0; i < numTaps; i++)
            {
                double n = i - m;
                double v = proto[i] * 2.0 * Math.Cos(cw * n);
                tmp[i] = v;
                re += v * Math.Cos(-cw * n);
                im += v * Math.Sin(-cw * n);
            }
            double resp = Math.Max(Math.Sqrt(re * re + im * im), 1e-6);
            for (var i = 0; i < numTaps; i++) bank[b][i] = (float)(tmp[i] / resp);
        }
        return bank;
    }

    public static float[] BuildPolyphaseInterpFir(int ratio)
    {
        if (ratio == 1) return [1f];
        int taps = ratio == 2 ? 63 : 95;
        var h = KaiserSincLpf(taps, 0.485 / ratio, 8.5);
        for (var i = 0; i < h.Length; i++) h[i] *= ratio;
        return h;
    }

    public static float[][] BuildHrDecim4WhiteningBank(int numTaps = 33)
    {
        double m = (numTaps - 1) / 2.0;
        var proto = KaiserSincLpf(numTaps, 1.0 / 16.0, 6.5);
        double[] centers = [13.5 / 48.0, 16.5 / 48.0, 19.5 / 48.0, 22.5 / 48.0];
        var bank = new float[4][];
        for (var b = 0; b < 4; b++)
        {
            bank[b] = new float[numTaps];
            double cw = 2.0 * Math.PI * centers[b], re = 0, im = 0;
            var tmp = new double[numTaps];
            for (var i = 0; i < numTaps; i++)
            {
                double n = i - m;
                double v = proto[i] * 2.0 * Math.Cos(cw * n);
                tmp[i] = v;
                re += v * Math.Cos(-cw * n);
                im += v * Math.Sin(-cw * n);
            }
            double resp = Math.Max(Math.Sqrt(re * re + im * im), 1e-6);
            for (var i = 0; i < numTaps; i++) bank[b][i] = (float)(tmp[i] / resp);
        }
        return bank;
    }

    public static float[][] BuildHrUpcon4BandBank(int ratio)
    {
        double fsOut = 48_000.0 * ratio;
        int up = 4 * ratio;
        int numTaps = ratio == 2 ? 83 : 163;
        double m = (numTaps - 1) / 2.0;
        var proto = KaiserSincLpf(numTaps, 3_000.0 / fsOut, 7.5);
        double[] centers = [27_000.0 / fsOut, 33_000.0 / fsOut, 39_000.0 / fsOut, 45_000.0 / fsOut];
        double gain = Math.Sqrt(up);
        var bank = new float[4][];
        for (var b = 0; b < 4; b++)
        {
            bank[b] = new float[numTaps];
            double cw = 2.0 * Math.PI * centers[b], re = 0, im = 0;
            var tmp = new double[numTaps];
            for (var i = 0; i < numTaps; i++)
            {
                double n = i - m;
                double v = proto[i] * 2.0 * Math.Cos(cw * n);
                tmp[i] = v;
                re += v * Math.Cos(-cw * n);
                im += v * Math.Sin(-cw * n);
            }
            double resp = Math.Max(Math.Sqrt(re * re + im * im), 1e-6);
            for (var i = 0; i < numTaps; i++) bank[b][i] = (float)(tmp[i] / resp * gain);
        }
        return bank;
    }

    /// <summary>Sony sub_5b6a0 LCG PRNG generating stereo float32 noise in [-1, 1].</summary>
    public static (float[] L, float[] R) SonyLcgNoise(int numSamples, uint seed = 1)
    {
        var l = new float[numSamples];
        var r = new float[numSamples];
        uint s = seed;
        const uint a = 1103515245u, c = 12345u, mask = 0x7FFFFFFFu;
        for (var i = 0; i < numSamples; i++)
        {
            s = (s * a + c) & mask;
            l[i] = (((s >> 16) & 0x7FFF) * 2f - 32768f) / 32768f;
            s = (s * a + c) & mask;
            r[i] = (((s >> 16) & 0x7FFF) * 2f - 32768f) / 32768f;
        }
        return (l, r);
    }

    /// <summary>In-place radix-2 Cooley-Tukey FFT (inverse = true divides by N).</summary>
    public static void Fft(Span<Complex> buf, bool inverse = false)
    {
        int n = buf.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (buf[i], buf[j]) = (buf[j], buf[i]);
        }
        double sign = inverse ? 2.0 * Math.PI : -2.0 * Math.PI;
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = sign / len;
            var wlen = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                int half = len >> 1;
                for (int j = 0; j < half; j++)
                {
                    var u = buf[i + j];
                    var v = buf[i + j + half] * w;
                    buf[i + j] = u + v;
                    buf[i + j + half] = u - v;
                    w *= wlen;
                }
            }
        }
        if (inverse)
        {
            double inv = 1.0 / n;
            for (var i = 0; i < n; i++) buf[i] *= inv;
        }
    }

    /// <summary>1D linear convolution (same length) for x[C][N] and kernels[K][T_k] using fast float32 inner loops.</summary>
    public static float[][] Conv1dSame(float[][] x, float[][] kernels)
    {
        int c = x.Length, n = x[0].Length, kCnt = kernels.Length, tK = kernels[0].Length;
        int pad = tK / 2;
        var output = new float[c * kCnt][];
        for (var i = 0; i < output.Length; i++) output[i] = new float[n];

        var revBuf = tK <= 256 ? stackalloc float[tK] : new float[tK];
        for (var ch = 0; ch < c; ch++)
        {
            var src = x[ch];
            int mainEnd = n - tK + pad + 1;
            for (var k = 0; k < kCnt; k++)
            {
                var hk = kernels[k];
                var dst = output[ch * kCnt + k];
                // Flip kernel once for linear dot product
                for (var j = 0; j < tK; j++) revBuf[j] = hk[tK - 1 - j];
                // Left edge
                int leftEnd = Math.Min(pad, n);
                for (var i = 0; i < leftEnd; i++)
                {
                    float sum = 0f;
                    int jStart = pad - i;
                    int jEnd = Math.Min(tK, n + pad - i);
                    for (var j = jStart; j < jEnd; j++)
                        sum += src[i - pad + j] * revBuf[j];
                    dst[i] = sum;
                }
                // Interior (branch-free, unrolled by 4 on reversed kernel)
                int mainStart = Math.Min(pad, n);
                int interiorEnd = Math.Max(mainStart, Math.Min(mainEnd, n));
                for (var i = mainStart; i < interiorEnd; i++)
                {
                    int off = i - pad;
                    float sum = 0f;
                    int j = 0;
                    for (; j + 4 <= tK; j += 4)
                        sum += src[off + j] * revBuf[j] + src[off + j + 1] * revBuf[j + 1]
                             + src[off + j + 2] * revBuf[j + 2] + src[off + j + 3] * revBuf[j + 3];
                    for (; j < tK; j++)
                        sum += src[off + j] * revBuf[j];
                    dst[i] = sum;
                }
                // Right edge
                for (var i = interiorEnd; i < n; i++)
                {
                    float sum = 0f;
                    int jStart = Math.Max(0, pad - i);
                    int jEnd = Math.Min(tK, n + pad - i);
                    for (var j = jStart; j < jEnd; j++)
                        sum += src[i - pad + j] * revBuf[j];
                    dst[i] = sum;
                }
            }
        }
        return output;
    }

    public static float[][] PolyphaseUpcon(float[][] x, float[] kernel, int stride)
    {
        int c = x.Length, nIn = x[0].Length;
        if (stride == 1)
        {
            var copy = new float[c][];
            for (var ch = 0; ch < c; ch++) copy[ch] = [.. x[ch]];
            return copy;
        }
        int tK = kernel.Length, half = tK / 2;
        int padL = (stride - (half % stride)) % stride;
        int padR = (stride - ((tK + padL) % stride)) % stride;
        int subLen = (tK + padL + padR) / stride;
        int centerIn = (half + padL) / stride;

        var subRev = new float[stride][];
        for (var p = 0; p < stride; p++)
        {
            subRev[p] = new float[subLen];
            for (var j = 0; j < subLen; j++)
            {
                int srcJ = subLen - 1 - j;
                int idx = srcJ * stride + p - padL;
                subRev[p][j] = (uint)idx < (uint)tK ? kernel[idx] : 0f;
            }
        }

        var output = new float[c][];
        for (var ch = 0; ch < c; ch++)
        {
            var src = x[ch];
            var dst = output[ch] = new float[nIn * stride];
            int mainStart = Math.Min(centerIn, nIn);
            int interiorEnd = Math.Max(mainStart, Math.Min(nIn - subLen + centerIn + 1, nIn));

            // Left edge
            for (var i = 0; i < mainStart; i++)
            {
                int jStart = centerIn - i;
                int jEnd = Math.Min(subLen, nIn + centerIn - i);
                int outOff = i * stride;
                for (var p = 0; p < stride; p++)
                {
                    var hp = subRev[p];
                    float sum = 0f;
                    for (var j = jStart; j < jEnd; j++) sum += src[i - centerIn + j] * hp[j];
                    dst[outOff + p] = sum;
                }
            }
            // Interior
            for (var i = mainStart; i < interiorEnd; i++)
            {
                int off = i - centerIn;
                int outOff = i * stride;
                for (var p = 0; p < stride; p++)
                {
                    var hp = subRev[p];
                    float sum = 0f;
                    int j = 0;
                    for (; j + 4 <= subLen; j += 4)
                        sum += src[off + j] * hp[j] + src[off + j + 1] * hp[j + 1]
                             + src[off + j + 2] * hp[j + 2] + src[off + j + 3] * hp[j + 3];
                    for (; j < subLen; j++) sum += src[off + j] * hp[j];
                    dst[outOff + p] = sum;
                }
            }
            // Right edge
            for (var i = interiorEnd; i < nIn; i++)
            {
                int jStart = Math.Max(0, centerIn - i);
                int jEnd = Math.Min(subLen, nIn + centerIn - i);
                int outOff = i * stride;
                for (var p = 0; p < stride; p++)
                {
                    var hp = subRev[p];
                    float sum = 0f;
                    for (var j = jStart; j < jEnd; j++) sum += src[i - centerIn + j] * hp[j];
                    dst[outOff + p] = sum;
                }
            }
        }
        return output;
    }
}
