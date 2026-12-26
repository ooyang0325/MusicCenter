namespace MusicCenter.Core;

/// <summary>
/// Graphic EQ with pre-gain. Nine wide peaking bands (Q 0.7) and a high shelf for the top slider, as Music Center
/// lays them out; lower sample rates use fewer bands. Changes glide over 8192 frames so sliders do not click.
/// </summary>
public sealed class Equalizer
{
    public static readonly float[] Frequencies = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    public static readonly EqPreset[] Presets =
    [
        P("Flat", 0,0,0,0,0,0,0,0,0,0),
        P("Vocal", -1.5f,-3,-3,1.5f,4,4,3,1.5f,0,-1.5f),
        P("Pop", -1,-1,0,2,4.5f,4.5f,2,0,-1,-1.5f),
        P("Rock", 4.5f,4,3,1.5f,-1,-1.2f,.8f,2.8f,3.4f,3.2f),
        P("Jazz", 4,3,1.5f,2,-1.5f,-1.5f,0,1.5f,3,4),
        P("Classical", 4.5f,4,3,2.5f,-1.5f,-1.5f,0,2,3,3.5f),
        P("Dance", 3.5f,6.2f,5,0,1.5f,3,5,4.5f,3.5f,0),
        P("Electronic", 4.5f,4,1.5f,0,-2.7f,2.7f,1,1.5f,4,4.5f),
        P("Hip Hop", 5,4,1.5f,3,-1,-1,1.5f,-.8f,2,3),
        P("R&B", 3,7,6,1.5f,-3,-1.5f,2.8f,2.8f,3,4),
        P("Acoustic", 4.5f,4.2f,3.8f,1,2,1.9f,3.5f,4,3.5f,2),
        P("Piano", 3,2,0,2,3,1.5f,3.5f,4.5f,3,4),
        P("Folk", 0,1.5f,2,-1.5f,1.5f,0,0,0,2,1.5f),
        P("Fusion", 3,6,6,4.5f,1.5f,-1.5f,1.5f,4.5f,5,4.5f),
        P("Latin", 4.5f,3,0,0,-1.5f,-1.5f,-1.5f,0,3,4.5f),
        P("Reggae", 1.5f,1.5f,1.5f,-3,0,3,4.5f,0,3,4),
        P("Hard and Heavy", 7.5f,11.5f,9,6,3,-1.5f,4.5f,7.5f,11.5f,6),
        P("Deep", 7.5f,7.5f,4.5f,0,4.5f,4.5f,3,1.5f,-1.5f,-3),
        P("Healing", 1.5f,3,3,0,0,0,0,1.5f,3,3),
        P("Spoken Words", -3.2f,-1.2f,0,1,3.3f,4.4f,4.5f,4,3,-2),
    ];
    static EqPreset P(string n, params float[] b) => new() { Name = n, Bands = b };

    const int Steps = 128, StepFrames = 64; // 8192 frames in all, as the original, but in finer steps
    struct Biquad { public double B0, B1, B2, A1, A2; }
    sealed record Request(bool On, double Pre, double[] Bands);

    readonly object _gate = new();
    volatile Request _want = new(false, 0, new double[10]);
    Request? _seen;
    readonly double[] _z = new double[10 * 4], _from = new double[11], _to = new double[11], _now = new double[11];
    readonly Biquad[] _q = new Biquad[10];
    int _rate, _step = Steps, _left, _count; double _gain = 1;

    public void Configure(int rate) { lock (_gate) { _rate = rate; Array.Clear(_z); _seen = null; _count = Layout(rate).Length; } }
    public void Set(bool enabled, float pregain, float[] bands) => _want = new(enabled, pregain, [.. bands.Select(b => (double)b)]);

    /// <summary>Centre frequency and Q of every band at a sample rate; the last one is a high shelf.</summary>
    internal static (double F, double Q)[] Layout(int rate)
    {
        var (n, shelf, q) = rate switch
        {
            < 11025 => (6, 1050, .5), < 12000 => (7, 2150, .5), < 16000 => (7, 2100, .5), < 22050 => (7, 2200, .5),
            < 24000 => (8, 4200, .5), < 32000 => (8, 4250, .5), < 44100 => (9, 8300, .3), < 88200 => (9, 8400, .4), _ => (9, 8300, .5),
        };
        var l = new (double, double)[n + 1];
        for (var i = 0; i < n; i++) l[i] = (Frequencies[i], rate is >= 32000 and < 88200 && i == 8 ? (rate < 44100 ? .5 : .6) : .7);
        l[n] = (shelf, q); return l;
    }

    void Design()
    {
        _gain = Math.Pow(10, _now[10] / 20);
        var layout = Layout(_rate);
        for (var i = 0; i < _count; i++)
        {
            var (f, q) = layout[i]; double a = Math.Pow(10, _now[i] / 40), w = 2 * Math.PI * f / _rate, al = Math.Sin(w) / (2 * q), c = Math.Cos(w), a0;
            if (i < _count - 1)
            {
                a0 = 1 + al / a;
                _q[i] = new() { B0 = (1 + al * a) / a0, B1 = -2 * c / a0, B2 = (1 - al * a) / a0, A1 = -2 * c / a0, A2 = (1 - al / a) / a0 };
            }
            else
            {
                double m = a - 1, p = a + 1, r = 2 * Math.Sqrt(a) * al; a0 = p - m * c + r;
                _q[i] = new() { B0 = a * (p + m * c + r) / a0, B1 = -2 * a * (m + p * c) / a0, B2 = a * (p + m * c - r) / a0, A1 = 2 * (m - p * c) / a0, A2 = (p - m * c - r) / a0 };
            }
        }
    }

    public void Process(Span<float> x)
    {
        lock (_gate)
        {
            if (_rate == 0) return;
            var want = _want;
            if (want != _seen)
            {
                for (var i = 0; i < 10; i++) _to[i] = want.On ? want.Bands[i] : 0;
                _to[10] = want.On ? want.Pre : 0;
                // A new stream starts at the wanted setting; only live changes glide.
                if (_seen == null) { _to.CopyTo(_now, 0); _step = Steps; Design(); } else { _now.CopyTo(_from, 0); _step = 0; _left = 0; }
                _seen = want;
            }
            while (x.Length > 0)
            {
                var n = x.Length;
                if (_step < Steps)
                {
                    if (_left == 0) { _step++; _left = StepFrames; for (var i = 0; i < 11; i++) _now[i] = _step == Steps ? _to[i] : _from[i] + (_to[i] - _from[i]) * _step / Steps; Design(); }
                    n = Math.Min(n, _left * 2); _left -= n / 2;
                }
                else if (Array.TrueForAll(_now, v => v == 0)) { Array.Clear(_z); return; }
                Filter(x[..n]); x = x[n..];
            }
        }
    }

    void Filter(Span<float> x)
    {
        for (var ch = 0; ch < 2; ch++)
            for (var i = ch; i < x.Length; i += 2)
            {
                var v = x[i] * _gain;
                for (var b = 0; b < _count; b++)
                {
                    ref var q = ref _q[b]; var k = b * 4 + ch * 2;
                    var y = q.B0 * v + _z[k]; _z[k] = q.B1 * v - q.A1 * y + _z[k + 1]; _z[k + 1] = q.B2 * v - q.A2 * y; v = y;
                }
                // Boosted bands can exceed full scale: soft-limit rather than wrap or hard clip.
                var m = Math.Abs(v);
                x[i] = (float)(m > .9 ? Math.CopySign(.9 + .1 * Math.Tanh((m - .9) / .1), v) : v);
            }
        for (var k = 0; k < _z.Length; k++) if (!double.IsFinite(_z[k]) || Math.Abs(_z[k]) < 1e-25) _z[k] = 0;
    }
}
