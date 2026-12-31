using System.Numerics;

namespace MusicCenter.Core;

public enum DitherType
{
    None,
    Rpdf,
    Tpdf,
    Gauss
}

public enum NoiseShaperType
{
    None,
    Ns1,
    Ns5,
    Ns9
}

internal struct FastPrng
{
    private ulong _s0;
    private ulong _s1;
    private ulong _s2;
    private ulong _s3;
    private bool _hasSpareGauss;
    private double _spareGauss;

    public FastPrng(ulong seed)
    {
        _s0 = _s1 = _s2 = _s3 = 0;
        _hasSpareGauss = false;
        _spareGauss = 0.0;
        Seed(seed);
    }

    public void Seed(ulong seed)
    {
        ulong x = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        _s0 = SplitMix64(ref x);
        _s1 = SplitMix64(ref x);
        _s2 = SplitMix64(ref x);
        _s3 = SplitMix64(ref x);
        if ((_s0 | _s1 | _s2 | _s3) == 0)
            _s0 = 1;
        _hasSpareGauss = false;
        _spareGauss = 0.0;
    }

    public ulong NextUInt64()
    {
        ulong result = BitOperations.RotateLeft(_s1 * 5UL, 7) * 9UL;
        ulong t = _s1 << 17;

        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;

        _s2 ^= t;
        _s3 = BitOperations.RotateLeft(_s3, 45);

        return result;
    }

    public double NextUniform01()
    {
        return (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);
    }

    public double NextRpdf()
    {
        return NextUniform01() - 0.5;
    }

    public double NextTpdf()
    {
        return NextUniform01() - NextUniform01();
    }

    public double NextGauss()
    {
        if (_hasSpareGauss)
        {
            _hasSpareGauss = false;
            return _spareGauss;
        }

        double u, v, s;
        do
        {
            u = 2.0 * NextUniform01() - 1.0;
            v = 2.0 * NextUniform01() - 1.0;
            s = u * u + v * v;
        }
        while (s >= 1.0 || s == 0.0);

        // Standard deviation of 0.5 LSB for Gaussian dither.
        double scale = 0.5 * Math.Sqrt(-2.0 * Math.Log(s) / s);
        _spareGauss = v * scale;
        _hasSpareGauss = true;
        return u * scale;
    }

    private static ulong SplitMix64(ref ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        ulong z = x;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

/// <summary>
/// 64-bit floating-point dither generator and error-feedback noise shaper for PCM quantization.
/// </summary>
public sealed class DitherNoiseShaper
{
    private const int MaxOrder = 9;
    private const int Channels = 2;

    private static readonly double[] Ns1Coeffs = [1.0];

    // 5th-order Lipshitz/Wannamaker F-weighted error-feedback coefficients.
    private static readonly double[] Ns5Coeffs =
    [
        2.033, -2.165, 1.959, -1.590, 0.6149
    ];

    // 9th-order Wannamaker F-weighted error-feedback coefficients.
    private static readonly double[] Ns9Coeffs =
    [
        2.412, -3.370, 3.937, -4.174, 3.353, -2.205, 1.281, -0.569, 0.0847
    ];

    private readonly double[] _err = new double[Channels * MaxOrder];
    private FastPrng _prng;
    private int _sampleRate = 44100;

    public DitherNoiseShaper(ulong seed = 0x5A17D174E2564B9DUL)
    {
        _prng = new FastPrng(seed);
    }

    public DitherType Dither { get; set; } = DitherType.Tpdf;

    public NoiseShaperType NoiseShaper { get; set; } = NoiseShaperType.None;

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        _sampleRate = sampleRate;
        Reset();
    }

    public void Reset()
    {
        Array.Clear(_err);
    }

    public void QuantizeToInt16(
        ReadOnlySpan<double> srcInterleaved,
        Span<short> dstInterleaved,
        ClippingDetector? clip = null)
    {
        if (dstInterleaved.Length < srcInterleaved.Length)
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dstInterleaved));
        if (srcInterleaved.IsEmpty)
            return;

        clip?.Inspect(srcInterleaved);

        const double scale = 32768.0;
        const double minVal = -32768.0;
        const double maxVal = 32767.0;

        double[] coeffs = GetActiveCoeffs();
        int order = coeffs.Length;
        DitherType dither = Dither;

        for (int i = 0; i < srcInterleaved.Length; i++)
        {
            double s = srcInterleaved[i];
            if (!double.IsFinite(s))
                s = 0.0;

            double q = ShapeAndQuantize(s * scale, i & 1, coeffs, order, dither, minVal, maxVal);
            dstInterleaved[i] = (short)q;
        }
    }

    public void QuantizeToInt24(
        ReadOnlySpan<double> srcInterleaved,
        Span<int> dstInterleaved,
        ClippingDetector? clip = null)
    {
        if (dstInterleaved.Length < srcInterleaved.Length)
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dstInterleaved));
        if (srcInterleaved.IsEmpty)
            return;

        clip?.Inspect(srcInterleaved);

        const double scale = 8388608.0;
        const double minVal = -8388608.0;
        const double maxVal = 8388607.0;

        double[] coeffs = GetActiveCoeffs();
        int order = coeffs.Length;
        DitherType dither = Dither;

        for (int i = 0; i < srcInterleaved.Length; i++)
        {
            double s = srcInterleaved[i];
            if (!double.IsFinite(s))
                s = 0.0;

            double q = ShapeAndQuantize(s * scale, i & 1, coeffs, order, dither, minVal, maxVal);
            dstInterleaved[i] = (int)q;
        }
    }

    public void QuantizeToInt32(
        ReadOnlySpan<double> srcInterleaved,
        Span<int> dstInterleaved,
        ClippingDetector? clip = null)
    {
        if (dstInterleaved.Length < srcInterleaved.Length)
            throw new ArgumentException("Destination span is shorter than source span.", nameof(dstInterleaved));
        if (srcInterleaved.IsEmpty)
            return;

        clip?.Inspect(srcInterleaved);

        const double scale = 2147483648.0;
        const double minVal = -2147483648.0;
        const double maxVal = 2147483647.0;

        double[] coeffs = GetActiveCoeffs();
        int order = coeffs.Length;
        DitherType dither = Dither;

        for (int i = 0; i < srcInterleaved.Length; i++)
        {
            double s = srcInterleaved[i];
            if (!double.IsFinite(s))
                s = 0.0;

            double q = ShapeAndQuantize(s * scale, i & 1, coeffs, order, dither, minVal, maxVal);
            dstInterleaved[i] = (int)q;
        }
    }

    public void ProcessInPlace(Span<double> interleaved, int targetBits)
    {
        double scale = targetBits switch
        {
            16 => 32768.0,
            24 => 8388608.0,
            32 => 2147483648.0,
            _ => throw new ArgumentOutOfRangeException(nameof(targetBits), "Supported targetBits are 16, 24, or 32.")
        };

        if (interleaved.IsEmpty)
            return;

        double minVal = -scale;
        double maxVal = scale - 1.0;
        double invScale = 1.0 / scale;

        double[] coeffs = GetActiveCoeffs();
        int order = coeffs.Length;
        DitherType dither = Dither;

        for (int i = 0; i < interleaved.Length; i++)
        {
            double s = interleaved[i];
            if (!double.IsFinite(s))
                s = 0.0;

            double q = ShapeAndQuantize(s * scale, i & 1, coeffs, order, dither, minVal, maxVal);
            interleaved[i] = q * invScale;
        }
    }

    private double[] GetActiveCoeffs()
    {
        return NoiseShaper switch
        {
            NoiseShaperType.Ns1 => Ns1Coeffs,
            NoiseShaperType.Ns5 => _sampleRate >= 176400 ? Ns1Coeffs : Ns5Coeffs,
            NoiseShaperType.Ns9 => _sampleRate > 96000 ? Ns1Coeffs : Ns9Coeffs,
            _ => []
        };
    }

    private double ShapeAndQuantize(
        double x,
        int channel,
        double[] coeffs,
        int order,
        DitherType dither,
        double minVal,
        double maxVal)
    {
        double d = dither switch
        {
            DitherType.Rpdf => _prng.NextRpdf(),
            DitherType.Tpdf => _prng.NextTpdf(),
            DitherType.Gauss => _prng.NextGauss(),
            _ => 0.0
        };

        if (order == 0)
            return Math.Clamp(Math.Round(x + d), minVal, maxVal);

        int offset = channel * MaxOrder;
        double acc = 0.0;
        for (int k = 0; k < order; k++)
            acc += coeffs[k] * _err[offset + k];

        double u = x - acc;
        double yUnclamped = Math.Round(u + d);
        double y = Math.Clamp(yUnclamped, minVal, maxVal);

        // Clamp feedback error so clipping/overload cannot destabilize high-order shapers.
        double e = Math.Clamp(yUnclamped - u, -4.0, 4.0);
        if (!double.IsFinite(e))
            e = 0.0;

        for (int k = order - 1; k > 0; k--)
            _err[offset + k] = _err[offset + k - 1];
        _err[offset] = e;

        return y;
    }
}
