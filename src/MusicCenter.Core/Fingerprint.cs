using System.Numerics;
namespace MusicCenter.Core;

/// <summary>Acoustic fingerprint compatible with Chromaprint algorithm 2, the one AcoustID looks up. Written from the published algorithm.</summary>
public static class Fingerprint
{
    public const int MaxSeconds = 120, Rate = 11025;
    const int Frame = 4096, Hop = Frame / 3, Bands = 12, Window = 16;

    // Trained constants of the published algorithm: filter type, first band, bands, frames, then the three quantizer steps.
    static readonly (int Type, int Y, int H, int W, double A, double B, double C)[] Classifiers =
    [
        (0, 4, 3, 15, 1.98215, 2.35817, 2.63523), (4, 4, 6, 15, -1.03809, -.651211, -.282167), (1, 0, 4, 16, -.298702, .119262, .558497), (3, 8, 2, 12, -.105439, .0153946, .135898),
        (3, 4, 4, 8, -.142891, .0258736, .200632), (4, 0, 3, 5, -.826319, -.590612, -.368214), (1, 2, 2, 9, -.557409, -.233035, .0534525), (2, 7, 3, 4, -.0646826, .00620476, .0784847),
        (2, 6, 2, 16, -.192387, -.029699, .215855), (2, 1, 3, 2, -.0397818, -.00568076, .0292026), (5, 10, 1, 15, -.53823, -.369934, -.190235), (3, 6, 2, 10, -.124877, .0296483, .139239),
        (2, 1, 1, 14, -.101475, .0225617, .231971), (3, 5, 6, 4, -.0799915, -.00729616, .063262), (1, 9, 2, 12, -.272556, .019424, .302559), (3, 4, 2, 14, -.164292, -.0321188, .0846339),
    ];
    static readonly uint[] Gray = [0, 1, 3, 2];
    static readonly double[] Smooth = [.25, .75, 1, .75, .25];

    /// <summary>Fingerprint of the first two minutes; null when the file is too short or cannot be decoded.</summary>
    public static string? Compute(string path, CancellationToken ct = default)
    {
        try
        {
            using var src = AudioSource.Open(path, maxRate: 48000);
            var mono = new short[src.Rate * MaxSeconds]; var buf = new float[16384]; var n = 0;
            while (n < mono.Length)
            {
                ct.ThrowIfCancellationRequested();
                var g = src.Read(buf.AsSpan(0, Math.Min(buf.Length, (mono.Length - n) * 2))); if (g == 0) break;
                for (var i = 0; i + 1 < g; i += 2) mono[n++] = (short)((ToShort(buf[i] * 32768.0) + ToShort(buf[i + 1] * 32768.0)) / 2);
            }
            var fp = Raw(mono.AsSpan(0, n), src.Rate, ct);
            return fp.Length == 0 ? null : Encode(fp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { return null; }
    }

    static short ToShort(double v) => (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);

    /// <summary>One 32-bit value per hop of mono 16-bit samples.</summary>
    public static uint[] Raw(ReadOnlySpan<short> mono, int rate, CancellationToken ct = default)
    {
        var x = rate == Rate ? mono : Resample(mono, rate);
        var rows = x.Length < Frame ? 0 : (x.Length - Frame) / Hop + 1;
        if (rows < Smooth.Length + Window - 1) return [];
        var chroma = Chroma(x, rows, ct);

        // Summed-area table over smoothed, normalised rows.
        var m = rows - Smooth.Length + 1; var sum = new double[m + 1, Bands + 1]; var row = new double[Bands];
        for (var t = 0; t < m; t++)
        {
            double norm = 0, line = 0;
            for (var b = 0; b < Bands; b++) { row[b] = 0; for (var k = 0; k < Smooth.Length; k++) row[b] += chroma[t + k, b] * Smooth[k]; norm += row[b] * row[b]; }
            norm = Math.Sqrt(norm);
            for (var b = 0; b < Bands; b++) { line += norm < .01 ? 0 : row[b] / norm; sum[t + 1, b + 1] = sum[t, b + 1] + line; }
        }
        var fp = new uint[m - Window + 1];
        for (var t = 0; t < fp.Length; t++)
            foreach (var c in Classifiers)
            {
                var v = Filter(sum, c.Type, t, c.Y, c.W, c.H);
                fp[t] = fp[t] << 2 | Gray[v < c.A ? 0 : v < c.B ? 1 : v < c.C ? 2 : 3];
            }
        return fp;
    }

    static double Filter(double[,] s, int type, int x, int y, int w, int h)
    {
        double Area(int x0, int y0, int ww, int hh) => s[x0 + ww, y0 + hh] - s[x0, y0 + hh] - s[x0 + ww, y0] + s[x0, y0];
        var all = Area(x, y, w, h); int w2 = w / 2, h2 = h / 2, w3 = w / 3, h3 = h / 3;
        var plus = type switch
        {
            0 => all,
            1 => Area(x, y + h2, w, h - h2),
            2 => Area(x + w2, y, w - w2, h),
            3 => Area(x, y + h2, w2, h - h2) + Area(x + w2, y, w - w2, h2),
            4 => Area(x, y + h3, w, h3),
            _ => Area(x + w3, y, w3, h),
        };
        return Math.Log((1 + plus) / (1 + all - plus));
    }

    /// <summary>Spectral energy per semitone, octaves folded, for 28 to 3520 Hz.</summary>
    static double[,] Chroma(ReadOnlySpan<short> x, int rows, CancellationToken ct)
    {
        int lo = (int)Math.Round(28.0 * Frame / Rate), hi = (int)Math.Round(3520.0 * Frame / Rate);
        var note = new int[hi]; var win = new double[Frame]; var a = new Complex[Frame]; var tw = new Complex[Frame / 2]; var r = new double[rows, Bands];
        for (var i = lo; i < hi; i++) { var o = Math.Log2((double)i * Rate / Frame / 27.5); note[i] = (int)(Bands * (o - Math.Floor(o))); }
        for (var i = 0; i < Frame; i++) win[i] = (.54 - .46 * Math.Cos(2 * Math.PI * i / (Frame - 1))) / short.MaxValue;
        for (var i = 0; i < tw.Length; i++) tw[i] = Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Frame);
        // Two real frames per complex transform.
        for (var t = 0; t < rows; t += 2)
        {
            ct.ThrowIfCancellationRequested();
            var two = t + 1 < rows;
            for (var i = 0; i < Frame; i++) a[i] = new(x[t * Hop + i] * win[i], two ? x[(t + 1) * Hop + i] * win[i] : 0);
            Fft(a, tw);
            for (var i = lo; i < hi; i++)
            {
                var p = a[i]; var q = Complex.Conjugate(a[Frame - i]); var e = (p + q) / 2; var o = (p - q) / 2;
                r[t, note[i]] += e.Real * e.Real + e.Imaginary * e.Imaginary;
                if (two) r[t + 1, note[i]] += o.Real * o.Real + o.Imaginary * o.Imaginary;
            }
        }
        return r;
    }

    static void Fft(Complex[] a, Complex[] tw)
    {
        var n = a.Length;
        for (int i = 1, j = 0; i < n; i++) { var bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit; if (i < j) (a[i], a[j]) = (a[j], a[i]); }
        for (var len = 2; len <= n; len <<= 1)
            for (int i = 0, half = len / 2, step = n / len; i < n; i += len)
                for (var k = 0; k < half; k++) { var u = a[i + k]; var v = a[i + k + half] * tw[k * step]; a[i + k] = u + v; a[i + k + half] = u - v; }
    }

    /// <summary>Kaiser-windowed sinc with the reference's shape (16 lobe taps, cutoff 0.8, 256 phases), so values agree with fpcalc.</summary>
    static short[] Resample(ReadOnlySpan<short> x, int rate)
    {
        const int phases = 256; var f = Math.Min(1, .8 * Rate / rate); var taps = (int)Math.Ceiling(16 / f); var mid = (taps - 1) / 2;
        static double I0(double v) { double s = 1, t = 1; for (var k = 1; k < 50; k++) { t *= v / (2 * k) * (v / (2 * k)); s += t; } return s; }
        var h = new float[phases][];
        for (var p = 0; p < phases; p++)
        {
            var c = new double[taps]; double sum = 0;
            for (var i = 0; i < taps; i++)
            {
                var d = (i - mid - (double)p / phases) * f; var w = d / 8;
                sum += c[i] = (d == 0 ? 1 : Math.Sin(Math.PI * d) / (Math.PI * d)) * I0(9 * Math.Sqrt(Math.Max(1 - w * w, 0)));
            }
            h[p] = Array.ConvertAll(c, v => (float)(v / sum));
        }
        var o = new List<short>((int)((long)x.Length * Rate / rate) + 1);
        for (long k = 0; ; k++)
        {
            var pos = k * rate * phases / Rate - (long)phases * mid; var at = (int)(pos >> 8); if (at + taps > x.Length) break;
            var c = h[pos & 255]; double v = 0;
            for (var i = 0; i < taps; i++) v += c[i] * x[Math.Min(Math.Abs(at + i), x.Length - 1)]; // mirrored before the start
            o.Add(ToShort(v));
        }
        return [.. o];
    }

    /// <summary>Compressed URL-safe text form, as fpcalc prints it.</summary>
    public static string Encode(ReadOnlySpan<uint> fp, byte algorithm = 1)
    {
        List<int> small = [], large = []; uint last = 0;
        foreach (var v in fp)
        {
            var x = v ^ last; last = v;
            for (int bit = 1, prev = 0; x != 0; x >>= 1, bit++)
                if ((x & 1) != 0) { var d = bit - prev; prev = bit; small.Add(Math.Min(d, 7)); if (d >= 7) large.Add(d - 7); }
            small.Add(0);
        }
        List<byte> o = [algorithm, (byte)(fp.Length >> 16), (byte)(fp.Length >> 8), (byte)fp.Length];
        void Pack(List<int> vs, int width)
        {
            int acc = 0, n = 0;
            foreach (var v in vs) { acc |= v << n; for (n += width; n >= 8; n -= 8) { o.Add((byte)acc); acc >>= 8; } }
            if (n > 0) o.Add((byte)acc);
        }
        Pack(small, 3); Pack(large, 5);
        return Convert.ToBase64String([.. o]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
