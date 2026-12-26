namespace MusicCenter.Core;

/// <summary>Tempo, beat grid, chord per beat and position in the bar.</summary>
sealed class ToneRhythm
{
    public const double FramesPerMs = 0.12708880007266998f;
    const int Fft = 4096, MaxBeats = 960;
    readonly ToneFeatures _f; readonly ToneTables _t; readonly int _nf; readonly float[] _onset;
    double _period, _phase; float _beat, _offset;

    public float Spread { get; private set; }
    /// <summary>Estimate of ln(bpm) from the features, used to choose the octave.</summary>
    public float TempoLog { get; private set; }
    public float Bpm { get; private set; }
    public int Beats { get; private set; }
    public float[] Time { get; private set; } = [];
    /// <summary>0..11 major, 12..23 minor.</summary>
    public int[] Chord { get; private set; } = [];
    public float[][] ChordScore { get; private set; } = [];
    public static int Bar(int i) => (i + 4) / 4 + 1;
    public static int InBar(int i) => (i + 4) % 4 + 1;

    public ToneRhythm(ToneFeatures f, ToneTables t)
    {
        (_f, _t, _nf) = (f, t, f.Frames); _onset = new float[ToneFeatures.MaxFrames];
        Tempo(); BeatGrid();
    }

    void Tempo()
    {
        var ns = Math.Clamp(_nf / Fft, 1, 10); var mag = new float[ns, 3][]; var re = new double[Fft]; var im = new double[Fft];
        for (var s = 0; s < ns; s++)
            for (var b = 0; b < 3; b++)
            {
                for (var i = 0; i < Fft; i++) { var at = s * Fft + i; re[i] = at < _nf ? _f.Onset[b][at] : 0; im[i] = 0; }
                Transform(re, im); var m = mag[s, b] = new float[Fft / 2 + 1];
                for (var k = 0; k <= Fft / 2; k++)
                {
                    double x = (float)(re[k] / Fft), y = (float)(im[k] / Fft);
                    m[k] = k is 0 or Fft / 2 ? (float)x : (float)Math.Sqrt((float)(x * x + y * y));
                }
            }
        Spread = SpreadOf(mag, ns);

        var tt = new int[3 * ns];
        // A silent curve has no peak and repeats the last one found, curve by curve.
        for (int b = 0, last = 0; b < 3; b++) for (var s = 0; s < ns; s++) tt[3 * s + b] = last = Peak(mag[s, b], last);
        var votes = new int[tt.Length];
        for (var i = 0; i < tt.Length; i++) if (tt[i] != 0) votes[i]++;
        for (var i = 0; i < tt.Length; i++) for (var j = i + 1; j < tt.Length; j++)
            {
                int a = tt[i], b = tt[j]; if (a == 0 || b == 0) continue;
                var n = (a == b ? 1 : 0) + (Math.Abs(a / 2 - b) < 2 ? 1 : 0) + (Math.Abs(a - b / 2) < 2 ? 1 : 0); votes[i] += n; votes[j] += n;
            }
        var best = tt[Array.IndexOf(votes, votes.Max())]; if (best == 0) best = 1;
        _period = (double)Fft / best; while (_period < 20) { _period *= 2; best = (int)(Fft / _period); }

        double[] mix = [0.8246406316757202f, 1, 0.5270241498947144f];
        for (var b = 0; b < 3; b++) for (var i = 0; i < _nf; i++) _onset[i] = (float)(_onset[i] + _f.Onset[b][i] * mix[b]);

        // Here and below the best value so far is kept as float but compared with unrounded doubles, so an equal one can win again.
        var top = 0f;
        for (var e = 0; e < _nf - 15 * _period; e++)
        {
            double s = 0; var mx = 0f; var mk = 0;
            for (var k = 0; k < 15; k++) { var d = _onset[(int)(k * _period + e)]; s += d; if (d > mx) { mx = d; mk = k; } }
            if (s > top) { top = (float)s; _phase = mk * _period + e; }
        }
        double keep = _period; top = 0;
        for (var q = -210; q <= 210; q++) { var per = ((double)q / ns + Fft) / best; var a = Average(_phase, per, true); if (a > top) { top = (float)a; keep = per; } }
        _period = keep; Phase(); Octave(); Phase();
        if (_period < 1) _period = 1;
    }

    static float SpreadOf(float[,][] mag, int ns)
    {
        var hist = new float[256];
        for (var s = 0; s < ns; s++) for (var k = 1; k < Fft / 2; k++)
            {
                // A plain logarithm can fall just below an exact power of two.
                var q = System.Numerics.BitOperations.IsPow2(k) ? 32 * (System.Numerics.BitOperations.Log2((uint)k) - 3) : (int)Math.Truncate(32 * Math.Log2(k / 8.0));
                if (k >= 8 && q is >= 0 and < 256) hist[q] = (float)((double)hist[q] + mag[s, 2][k]);
            }
        double sum = 0, at = 0, v = 0;
        for (var i = 0; i < 246; i++) { sum += hist[10 + i]; at += (double)i * hist[10 + i]; }
        double w = (float)sum, m = w > 0 ? (float)(at / sum) : .5f;
        for (var i = 0; i < 246; i++) v += (i - m) * hist[10 + i] * (i - m);
        return w > 0 && v > 0 ? (float)(Math.Sqrt(v / w) / 245) : 0;
    }

    static int Peak(float[] mag, int pk)
    {
        var top = 0f;
        for (var k = 128; k < 512; k++)
        {
            if (mag[k] <= 0) continue;
            double v = mag[k];
            for (var h = 1; h <= 3; h++) for (var e = -1; e <= 1; e++) { var i = (k >> h) + e; if (i is >= 1 and <= 2047 && mag[i] > 0) v += (0.6f - Math.Abs(e) * (double)0.4f) * mag[i]; }
            if (v > top) { top = (float)v; pk = 2 * k; }
        }
        if (pk < 4 || pk + 4 >= 2047) return pk;
        var at = pk; top = 0; for (var i = pk - 4; i <= pk + 4; i++) if (mag[i] > top) { top = mag[i]; at = i; }
        return at;
    }

    /// <summary>Mean onset strength on a grid of beats.</summary>
    double Average(double phase, double per, bool refine)
    {
        double s = 0; var n = 0;
        for (var k = 0; ; k++) { var t = phase + k * per; if (!(t < _nf - 1)) break; if (t == 0 && refine) continue; s += _onset[(int)t]; n++; }
        for (var k = -1; ; k--) { var t = phase + k * per; if (!(t > 0 || !refine && t == 0)) break; if (t < _nf - 1) { s += _onset[(int)t]; n++; } }
        return n > 0 ? s / n : 0;
    }

    void Phase()
    {
        var from = (int)_phase; var top = 0f;
        for (var c = 0; c < _period; c++) { var a = Average(from + c, _period, false); if (a > top) { top = (float)a; _phase = from + c; } }
    }

    void Octave()
    {
        double bpm = (float)(FramesPerMs * 60000 / _period); int w = (int)(FramesPerMs * 30000), c = Math.Max(1, _nf / w); var ac = 0f;
        for (var i = 0; i < c; i++)
        {
            var f = _f.StatA(i * w, (i + 1) * w); double K(int at) => _t.D(at);
            var y = f[14] * K(0x3e5a0) - (f[57] * K(0x3e598) + f[56] * K(0x3e590)) - f[11] * K(0x3e588) + f[9] * K(0x3e580) - f[0] * K(0x3e578) - f[58] * K(0x3e570) - f[50] * K(0x3e568)
                + f[48] * K(0x3e560) - f[32] * K(0x3e558) + f[46] * K(0x3e550) - f[41] * K(0x3e548) + f[38] * K(0x3e540) + f[16] * K(0x3e538) + f[12] * K(0x3e530) + f[44] * K(0x3e528) + K(0x3e520);
            ac = (float)(ac + y * 0.1f);
        }
        TempoLog = (float)((double)ac / c);
        double b = bpm, lb = Math.Log(b), h = Math.Log(2) / 2; const double l2 = 0.6931471824645996f;
        while (lb < TempoLog - h && b < 250) { b *= 2; lb += l2; _period /= 2; }
        while (lb > TempoLog + h && b > 50) { b /= 2; lb -= l2; _period *= 2; }
        Bpm = (float)b;
    }

    /// <summary>Radix-2 FFT, forward.</summary>
    static void Transform(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit; if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var len = 2; len <= n; len <<= 1)
            for (var k = 0; k < len / 2; k++)
            {
                var (s, c) = Math.SinCos(-2 * Math.PI * k / len);
                for (var i = k; i < n; i += len)
                {
                    var j = i + len / 2; double x = re[j] * c - im[j] * s, y = re[j] * s + im[j] * c;
                    re[j] = re[i] - x; im[j] = im[i] - y; re[i] += x; im[i] += y;
                }
            }
    }

    void BeatGrid()
    {
        _beat = (float)_period; _offset = (float)(_phase % _period);
        var nb = Math.Min((int)(((double)_nf - _offset) / _beat) + 1, MaxBeats);
        var chord = new int[nb]; var sc = new float[nb][];
        for (var i = 0; i < nb; i++) { sc[i] = new float[24]; chord[i] = ChordOf((int)(i * (double)_beat + _offset), (int)_beat, sc[i]); }

        var ac = new float[4];
        for (var i = 1; i <= nb - 2; i++)
        {
            var f = new double[18];
            if (i >= 2 && i < nb - 2)
            {
                for (var j = 0; j < 16; j++) { var q = i - 8 + j; f[j] = q >= 0 && q + 1 < nb && chord[q] != chord[q + 1] ? 1 : 0; }
                f[16] = Correlation(sc[i], sc[i - 2]); f[17] = Correlation(sc[i], sc[i - 1]);
            }
            double K(int at) => _t.D(at);
            // The original adds one more term from a variable it never sets; it is zero in practice.
            var y = f[11] * K(0x3e500) - f[17] * K(0x3e4f8) - f[0] * K(0x3e4f0) - f[16] * K(0x3e4e0) + f[15] * K(0x3e4d8) - f[9] * K(0x3e4d0) - f[7] * K(0x3e4c8) - f[4] * K(0x3e4c0)
                + f[3] * K(0x3e4b8) - f[13] * K(0x3e4b0) - f[2] * K(0x3e4a8) - f[6] * K(0x3e4a0) + K(0x3e498);
            ac[i % 4] = (float)(ac[i % 4] + y);
        }
        var s = 0; var top = 0f; for (var i = 0; i < 4; i++) if (ac[i] > top) { top = ac[i]; s = i; }
        s = Math.Min(s, nb); _offset = (float)(s * (double)_beat + _offset); Beats = nb - s; Chord = chord[s..]; ChordScore = sc[s..];
        Time = new float[Beats]; for (var i = 0; i < Beats; i++) Time[i] = (float)((i * (double)_beat + _offset) / FramesPerMs);

        // One chord per half bar.
        for (var i = 0; i < Beats; i += 2)
        {
            var best = 0f; var at = 0;
            for (var k = 0; k < 24; k++) { var v = ChordScore[i][k] + (i + 1 < Beats ? .5 * ChordScore[i + 1][k] : 0); if (v > best) { best = (float)v; at = k; } }
            Chord[i] = at; if (i + 1 < Beats) Chord[i + 1] = at;
        }
    }

    static float Correlation(float[] x, float[] y)
    {
        const double iv = 1f / 24; double mx = (float)(iv * Sum(x)), my = (float)(iv * Sum(y)); float vx = 0, vy = 0, c = 0;
        for (var i = 0; i < 24; i++) { double a = x[i] - mx, b = y[i] - my; vx = (float)(vx + a * a); vy = (float)(vy + b * b); c = (float)(c + a * b); }
        vx = (float)(iv * vx); vy = (float)(iv * vy); return vx > 0 && vy > 0 ? (float)((double)(float)(iv * c) / (Math.Sqrt(vy) * Math.Sqrt(vx))) : 0;
        static float Sum(float[] v) { float s = 0; foreach (var x in v) s += x; return s; }
    }

    /// <summary>Probability of a "true" answer given a regression score: two normal distributions compared.</summary>
    public static float Posterior(double value, float m1, float s1, float m2, float s2)
    {
        double x = (float)value, a = x - m1, b = x - m2;
        if (s1 <= 0 || s2 <= 0) return .5f;
        double u = a * a / (2.0 * s1 * s1), v = b * b / (2.0 * s2 * s2), g = Math.Exp(-u), h = Math.Exp(-v);
        // The original's 80-bit registers do not underflow here, except (and then the score itself comes back) beyond their own range.
        if (g + h < 1e-280) return Math.Min(u, v) > 11399 ? (float)x : (float)(1 / (1 + Math.Exp(u - v)));
        return (float)(g / (h + g));
    }

    double[] Chroma(int set, double k, int s, int n)
    {
        var c = _f.Chroma[set]; var x = new float[12]; double sum = 0, var = 0;
        for (var p = 0; p < 12; p++) { double t = 0; for (var i = 0; i < n; i++) t += (float)(c[(s + i) * 12 + p] * k); x[p] = (float)(t / n); sum += x[p]; }
        double m = (float)(1.0 / 12 * sum); foreach (var v in x) var += (v - m) * (v - m);
        var = (float)((double)(1f / 12) * var); var f = Math.Abs(var) > 1e-8 ? 1 / Math.Sqrt(var) : 1; return Array.ConvertAll(x, v => (double)(float)((v - m) * f));
    }

    int ChordOf(int st, int len, float[] sc)
    {
        len = Math.Min(len, ToneFeatures.MaxFrames - st); if (len < 2) return 0;
        int s = st / 2, n = len / 2, root = 0, mode = 0; var v = new double[12]; double K(int at) => _t.D(at); var top = 0f;
        var x = Chroma(0, 1.0 / 256, s, n);
        for (var r = 0; r < 12; r++)
        {
            for (var i = 0; i < 12; i++) v[i] = x[(i + r) % 12];
            var y = v[4] * K(0x3e458) - v[11] * K(0x3e450) + v[7] * K(0x3e448) - v[9] * K(0x3e440) - v[8] * K(0x3e438) + v[3] * K(0x3e430) - v[2] * K(0x3e428) + v[0] * K(0x3e420) - v[5] * K(0x3e418) + K(0x3e410);
            sc[r] = sc[r + 12] = Posterior(y, 63.67926f, 6.3020105f, 36.49342f, 5.9609237f); if (sc[r] > top) { top = sc[r]; root = r; }
        }
        x = Chroma(1, 1.0 / 32768, s, n);
        for (var r = 0; r < 12; r++)
        {
            for (var i = 0; i < 12; i++) v[i] = x[(i + r) % 12];
            var y = v[1] * K(0x3e400) - (v[11] * K(0x3e3f8) + v[2] * K(0x3e3f0) + v[4] * K(0x3e3e8)) + v[10] * K(0x3e3e0) + v[3] * K(0x3e3d8) + v[0] * K(0x3e3d0) + v[7] * K(0x3e3c8) + v[6] * K(0x3e3c0) + K(0x3e3b8);
            double p = Posterior(y, 70.92759f, 8.103009f, 41.03323f, 6.2537117f);
            sc[r] = (float)((1 - p) * sc[r]); sc[r + 12] = (float)(p * sc[r + 12]);
            if (sc[r] > sc[root + 12 * mode]) (root, mode) = (r, 0);
            if (sc[r + 12] > sc[root + 12 * mode]) (root, mode) = (r, 1);
        }
        return root + 12 * mode;
    }
}
