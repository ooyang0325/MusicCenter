namespace MusicCenter.Core;

/// <summary>Per-frame features, chroma and onset curves from the 72 bands. Only float variables round to 32 bits, all other arithmetic is double.</summary>
sealed class ToneFeatures
{
    public const int Bands = 72, Block = 128, MaxFrames = 38016, Window = 52;
    readonly ushort[] _block = new ushort[Block * Bands]; int _fill;
    readonly float[] _l = new float[Bands], _q = new float[Bands];
    readonly Set _a = new(true), _b = new(false);
    float _total;

    /// <summary>Accepted frames, a multiple of 128.</summary>
    public int Frames { get; private set; }
    public bool Full => Frames + Block > MaxFrames;
    /// <summary>12 pitch classes per two frames, three weightings.</summary>
    public ushort[][] Chroma { get; } = [new ushort[MaxFrames / 2 * 12], new ushort[MaxFrames / 2 * 12], new ushort[MaxFrames / 2 * 12]];
    public float[][] Onset { get; } = [new float[MaxFrames], new float[MaxFrames], new float[MaxFrames]];

    static readonly (double Mu, double Sigma, double Scale)[] Folds =
        [(22.710531234741211f, 8.827081680297852f, 256), (46.61824417114258f, 10.628070831298828f, 32768), (44.82632064819336f, 7.4820399284362793f, 32768)];
    readonly float[][] _fold = new float[3][]; readonly float[] _sumL = new float[Bands], _sumQ = new float[Bands];
    readonly float[][] _past = new float[Window][]; readonly int[] _run = new int[Bands]; readonly float[] _onsetW = new float[Bands], _onsetY = new float[3];

    public ToneFeatures()
    {
        for (var s = 0; s < 3; s++)
        {
            var w = Gauss(Folds[s].Mu, Folds[s].Sigma);
            for (var c = 0; c < 12; c++) { float t = 0; for (var i = c; i < Bands; i += 12) t += w[i]; var r = (double)(float)(1.0 / t); for (var i = c; i < Bands; i += 12) w[i] = (float)(w[i] * r); }
            _fold[s] = w;
        }
        for (var i = 0; i < Window; i++) _past[i] = new float[Bands];
        for (var i = 0; i < Bands; i++) _onsetW[i] = (float)(Math.Pow(1.4225211143493652f, i * (double)0.0833333358168602f) * 12);
    }

    static float[] Gauss(double mu, double sigma) { var w = new float[Bands]; for (var i = 0; i < Bands; i++) w[i] = (float)Math.Exp(-(i - mu) * (i - mu) / (2 * sigma * sigma)); return w; }

    public void Add(ushort[] frame)
    {
        if (Full) return;
        frame.CopyTo(_block, _fill * Bands); if (++_fill < Block) return;
        _fill = 0;
        for (var f = 0; f < Block; f++) Frame(Frames + f, f, _block.AsSpan(f * Bands, Bands));
        _a.EndBlock(); _b.EndBlock(); Frames += Block;
    }

    void Frame(int g, int inBlock, ReadOnlySpan<ushort> v)
    {
        if ((g & 1) == 0) { Array.Clear(_sumL); Array.Clear(_sumQ); }
        for (var i = 0; i < Bands; i++)
        {
            _l[i] = v[i] > 0 ? (float)(Math.Log(v[i]) * .125) : 0; _q[i] = (float)Math.Sqrt(v[i]);
            _total = (float)((double)_total + _q[i]); _sumL[i] = (float)((double)_sumL[i] + _l[i]); _sumQ[i] = (float)((double)_sumQ[i] + _q[i]);
        }
        _a.Frame(_l, _q, inBlock); _b.Frame(_l, _q, inBlock);
        if ((g & 1) == 1) FoldChroma(g / 2);
        Onsets(g, v);
    }

    void FoldChroma(int at)
    {
        Span<float> c = stackalloc float[12];
        for (var s = 0; s < 3; s++)
        {
            c.Clear(); var x = s == 0 ? _sumQ : _sumL; var w = _fold[s];
            for (var i = 0; i < Bands; i++) c[i % 12] = (float)(c[i % 12] + (double)w[i] * (float)(x[i] * .5));
            for (var k = 0; k < 12; k++) Chroma[s][at * 12 + k] = (ushort)(int)(c[k] * Folds[s].Scale);
        }
    }

    void Onsets(int g, ReadOnlySpan<ushort> v)
    {
        const double al = 0.25892210006713867f, k = 9.999999747378752e-05f / 52.0; var old = _past[g % Window]; Span<double> sum = stackalloc double[3];
        for (var i = 0; i < Bands; i++)
        {
            double x = (float)(Math.Sqrt(v[i]) * .5), o = old[i]; _run[i] += (int)(x * x * 10000); _run[i] += (int)(o * o * -10000); old[i] = (float)x;
            if (_run[i] <= 0) continue;
            double m = (float)(_run[i] * k); if (o * o > m) sum[i < 48 ? 0 : i < 61 ? 1 : 2] += Math.Log(o * o / m) * _onsetW[i];
        }
        for (var r = 0; r < 3; r++) { _onsetY[r] = (float)((1 - al) * sum[r] + al * _onsetY[r]); if (g >= Window) Onset[r][g - Window] = _onsetY[r]; }
    }

    public float Loudness()
    {
        var t = (float)(_total / ((double)Frames * Bands)); return t > 0 ? (float)(Math.Log(t) / Math.Log(2) * 6) : t;
    }

    /// <summary>Mean and deviation over the blocks of [a, b) of each feature's block mean, then of its block deviation.</summary>
    public float[] StatA(int a, int b) => _a.Stat(a / Block, b / Block);
    public float[] StatB(int a, int b) => _b.Stat(a / Block, b / Block);

    public static float Mean(ReadOnlySpan<float> x) { double s = 0; foreach (var v in x) s += v; return (float)(s / x.Length); }
    public static float Sd(ReadOnlySpan<float> x)
    {
        double m = Mean(x), v = 0; foreach (var t in x) v += (t - m) * (t - m);
        if (x.Length > 2) v /= x.Length - 1;
        return (float)(v > 0 ? Math.Sqrt(v) : v);
    }

    /// <summary>The sixteen frame features in one of the two configurations; A weights and smooths the spectrum, B hardly does.</summary>
    sealed class Set
    {
        const double IN = 1f / 72;
        readonly bool _cfgA; readonly int _e1, _e2, _lag, _wide; readonly double _peakAt, _decay;
        readonly float[][] _w; readonly double[] _al; readonly float[][] _s = new float[5][];
        readonly float[][] _hist; int _t; readonly float[] _hold = new float[Bands], _prev = new float[2];
        readonly float[][] _x = new float[16][]; readonly List<float>[] _mean = new List<float>[16], _dev = new List<float>[16];

        public Set(bool a)
        {
            _cfgA = a; (_e1, _e2, _lag, _wide) = a ? (24, 48, 5, 4) : (20, 51, 1, 3); _peakAt = a ? .353f : 0; _decay = a ? Math.Exp(-.113f) : -0.05129329487681389f;
            var b = Gauss(42, 100);
            _w = a ? [Gauss(60, 72), Gauss(81, 14), Gauss(56, 72), Gauss(65, 70.38f), Gauss(26, 41)] : [b, b, b, b, b];
            _al = a ? [.97f, .094f, .118f, .727f, .296f] : new double[5];
            for (var i = 0; i < 5; i++) _s[i] = new float[Bands];
            _hist = new float[_lag][]; for (var i = 0; i < _lag; i++) _hist[i] = new float[Bands];
            for (var i = 0; i < 16; i++) { _x[i] = new float[Block]; _mean[i] = []; _dev[i] = []; }
        }

        public void Frame(float[] l, float[] q, int f)
        {
            var alt = _cfgA ? q : l;
            Smooth(0, l); Smooth(1, l); Smooth(4, alt);
            float[] c = _s[2], d = _s[3]; double ac = _al[2], ad = _al[3];
            for (var i = 0; i < Bands; i++)
            {
                c[i] = _cfgA ? (float)((1 - ac) * _w[2][i] * q[i] + ac * c[i]) : (float)((double)l[i] * _w[2][i]);
                d[i] = _cfgA ? (float)((1 - ad) * q[i] * _w[3][i] + ad * d[i]) : (float)((double)l[i] * _w[3][i]);
            }
            Levels(f); Peaks(f); Correlate(f, c); Decay(f, d); _x[9][f] = Valley(_s[4]);
        }

        void Smooth(int n, float[] x) { double a = _al[n]; var s = _s[n]; var w = _w[n]; for (var i = 0; i < Bands; i++) s[i] = (float)((1 - a) * ((double)x[i] * w[i]) + a * s[i]); }

        void Levels(int f)
        {
            float all = 0, low = 0, mid = 0, high = 0; var s = _s[0];
            for (var i = 0; i < Bands; i++) { all += s[i]; if (i <= _e1) low += s[i]; else if (i <= _e2) mid += s[i]; else high += s[i]; }
            double lo = (float)((double)low / (_e1 + 1)), mi = (float)((double)mid / (_e2 - _e1)), hi = (float)((double)high / (71 - _e2));
            _x[0][f] = (float)(IN * all); _x[1][f] = (float)(hi - mi); _x[2][f] = (float)(lo - mi); _x[3][f] = 1;
            for (var k = 0; k < 2; k++)
            {
                double now = k == 0 ? lo : hi, d = _prev[k] - now; _prev[k] = (float)now;
                _x[4 + k][f] = d < 0 ? (float)(d * d) : 0; _x[6 + k][f] = d > 0 ? (float)(d * d) : 0;
            }
        }

        void Peaks(int f)
        {
            var s = _s[1]; float sum = 0; for (var i = 0; i < Bands; i++) sum += s[i];
            var th = (float)(sum * IN + _peakAt); int above = 0, n = 0, rest = 0; float sharp = 0, on = 0, off = 0;
            for (var k = 1; k < 71; k++)
                if (s[k] > s[k - 1] && s[k] > s[k + 1])
                {
                    if (s[k] > th) above++;
                    n++; sharp = (float)(sharp + (((double)s[k] - s[k + 1]) + ((double)s[k] - s[k - 1]))); on += s[k];
                }
                else { rest++; off += s[k]; }
            _x[8][f] = (float)(IN * above); _x[14][f] = n > 0 ? (float)((double)sharp / n) : 0; _x[15][f] = n > 0 && rest > 0 ? (float)((double)on / n - (double)off / rest) : 0;
        }

        void Correlate(int f, float[] now)
        {
            var old = _hist[_t]; const double iv = 1.0 / 70;
            if (f == 0) _x[10][f] = _x[11][f] = _x[12][f] = 0;
            else
            {
                double m0 = 0, v0 = 0; for (var i = 1; i <= 70; i++) m0 += old[i];
                m0 *= iv; for (var i = 1; i <= 70; i++) v0 += (old[i] - m0) * (old[i] - m0);
                for (var s = 0; s < 3; s++)
                {
                    float sum = 0, v = 0, cov = 0; for (var i = s; i < 70 + s; i++) sum += now[i];
                    double m = (float)(iv * sum);
                    for (var i = 0; i < 70; i++) { double d = now[i + s] - m; v = (float)(v + d * d); cov = (float)(cov + d * (old[i + 1] - m0)); }
                    _x[10 + s][f] = v0 > 0 && v > 0 ? (float)(cov / (Math.Sqrt(v0) * Math.Sqrt(v))) : 0;
                }
            }
            now.CopyTo(old, 0); if (++_t == _lag) _t = 0;
        }

        void Decay(int f, float[] s)
        {
            float e = 0;
            for (var i = 0; i < Bands; i++)
            {
                var p = _cfgA ? (float)((double)(float)_decay * _hold[i]) : (float)(_hold[i] + _decay);
                if (s[i] > p) p = s[i]; else e = (float)(e + ((double)p - s[i]));
                _hold[i] = p;
            }
            _x[13][f] = (float)(IN * e);
        }

        float Valley(float[] s)
        {
            float e = 0;
            for (var j = _wide; j <= 71 - _wide; j++)
            {
                var mn = 100f; for (var k = j - _wide; k < j + _wide; k++) if (s[k] < mn) mn = s[k];
                if (!_cfgA) e = (float)(e + ((double)s[j] - mn)); else if (s[j] > 0) e = (float)(e + (double)mn / s[j]);
            }
            return (float)((double)e / (72 - 2 * _wide));
        }

        public void EndBlock() { for (var i = 0; i < 16; i++) { _mean[i].Add(Mean(_x[i])); _dev[i].Add(Sd(_x[i])); } }

        public float[] Stat(int a, int b)
        {
            var r = new float[64]; var x = new float[Math.Max(1, b - a)];
            for (var i = 0; i < 16; i++)
            {
                Fill(_mean[i]); r[i] = Mean(x); r[16 + i] = Sd(x);
                Fill(_dev[i]); r[32 + i] = Mean(x); r[48 + i] = Sd(x);
            }
            return r;
            // Blocks that were never filled read as zero.
            void Fill(List<float> s) { for (var k = 0; k < x.Length; k++) x[k] = a + k < s.Count ? s[a + k] : 0; }
        }
    }
}
