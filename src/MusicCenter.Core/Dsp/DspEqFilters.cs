using System.Globalization;

namespace MusicCenter.Core;

public enum PeqFilterType
{
    Peaking,
    LowShelf,
    HighShelf,
    LowPass,
    HighPass,
    BandPass,
    Notch,
    AllPass,
    RawBiquad,
}

public enum DspChannelMask
{
    All = 0,
    Left = 1,
    Right = 2,
}

public sealed class PeqBand
{
    public bool Enabled { get; set; } = true;
    public PeqFilterType Type { get; set; } = PeqFilterType.Peaking;
    public double Frequency { get; set; } = 1000;
    public double GainDb { get; set; } = 0;
    public double Q { get; set; } = 1.0;
    public DspChannelMask Channel { get; set; } = DspChannelMask.All;
    public double B0 { get; set; } = 1;
    public double B1 { get; set; }
    public double B2 { get; set; }
    public double A1 { get; set; }
    public double A2 { get; set; }
}

internal struct Df1Biquad
{
    public double B0, B1, B2, A1, A2;
    public double X1L, X2L, Y1L, Y2L;
    public double X1R, X2R, Y1R, Y2R;
    public DspChannelMask Channel;

    public void Reset() => X1L = X2L = Y1L = Y2L = X1R = X2R = Y1R = Y2R = 0;

    public double ProcessLeft(double x)
    {
        var y = B0 * x + B1 * X1L + B2 * X2L - A1 * Y1L - A2 * Y2L;
        if (!double.IsFinite(y) || Math.Abs(y) < 1e-25) y = 0;
        X2L = X1L;
        X1L = Math.Abs(x) < 1e-25 ? 0 : x;
        Y2L = Y1L;
        Y1L = y;
        return y;
    }

    public double ProcessRight(double x)
    {
        var y = B0 * x + B1 * X1R + B2 * X2R - A1 * Y1R - A2 * Y2R;
        if (!double.IsFinite(y) || Math.Abs(y) < 1e-25) y = 0;
        X2R = X1R;
        X1R = Math.Abs(x) < 1e-25 ? 0 : x;
        Y2R = Y1R;
        Y1R = y;
        return y;
    }

    public double MagnitudeAt(double w)
    {
        var cw = Math.Cos(w);
        var sw = Math.Sin(w);
        var c2 = Math.Cos(2 * w);
        var s2 = Math.Sin(2 * w);
        var nr = B0 + B1 * cw + B2 * c2;
        var ni = -(B1 * sw + B2 * s2);
        var dr = 1 + A1 * cw + A2 * c2;
        var di = -(A1 * sw + A2 * s2);
        return Math.Sqrt((nr * nr + ni * ni) / Math.Max(dr * dr + di * di, 1e-30));
    }
}

public sealed class ParametricEq
{
    readonly object _gate = new();
    int _sampleRate;
    bool _enabled;
    double _preampDb;
    double _preampGain = 1.0;
    List<PeqBand> _bands = [];
    Df1Biquad[] _biquads = [];

    public void Configure(int sampleRate)
    {
        lock (_gate)
        {
            _sampleRate = sampleRate;
            Rebuild(resetState: true);
        }
    }

    public void Set(bool enabled, double preampDb, IReadOnlyList<PeqBand> bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        lock (_gate)
        {
            _enabled = enabled;
            _preampDb = preampDb;
            _preampGain = Math.Pow(10.0, preampDb / 20.0);
            _bands = new List<PeqBand>(bands.Count);
            foreach (var b in bands)
            {
                _bands.Add(new PeqBand
                {
                    Enabled = b.Enabled,
                    Type = b.Type,
                    Frequency = b.Frequency,
                    GainDb = b.GainDb,
                    Q = b.Q,
                    Channel = b.Channel,
                    B0 = b.B0,
                    B1 = b.B1,
                    B2 = b.B2,
                    A1 = b.A1,
                    A2 = b.A2,
                });
            }
            Rebuild(resetState: true);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            for (var i = 0; i < _biquads.Length; i++) _biquads[i].Reset();
        }
    }

    public void Process(Span<double> interleaved)
    {
        lock (_gate)
        {
            if (!_enabled || _sampleRate <= 0 || interleaved.Length == 0) return;

            var gain = _preampGain;
            var hasPreamp = Math.Abs(_preampDb) > 1e-12;
            var biquads = _biquads;

            for (var i = 0; i + 1 < interleaved.Length; i += 2)
            {
                var l = hasPreamp ? interleaved[i] * gain : interleaved[i];
                var r = hasPreamp ? interleaved[i + 1] * gain : interleaved[i + 1];

                for (var b = 0; b < biquads.Length; b++)
                {
                    var ch = biquads[b].Channel;
                    if (ch != DspChannelMask.Right) l = biquads[b].ProcessLeft(l);
                    if (ch != DspChannelMask.Left) r = biquads[b].ProcessRight(r);
                }

                interleaved[i] = l;
                interleaved[i + 1] = r;
            }
        }
    }

    void Rebuild(bool resetState)
    {
        if (_sampleRate <= 0 || _bands.Count == 0)
        {
            _biquads = [];
            return;
        }

        var list = new List<Df1Biquad>(_bands.Count);
        foreach (var b in _bands)
        {
            if (!b.Enabled) continue;
            if (TryDesign(b, _sampleRate, out var q)) list.Add(q);
        }

        _biquads = [.. list];
        if (resetState)
        {
            for (var i = 0; i < _biquads.Length; i++) _biquads[i].Reset();
        }
    }

    static bool TryDesign(PeqBand band, int fs, out Df1Biquad q)
    {
        q = new Df1Biquad { Channel = band.Channel };
        if (band.Type == PeqFilterType.RawBiquad)
        {
            q.B0 = band.B0;
            q.B1 = band.B1;
            q.B2 = band.B2;
            q.A1 = band.A1;
            q.A2 = band.A2;
            return true;
        }

        if (band.Frequency <= 0 || band.Frequency >= fs * 0.499) return false;

        var qVal = Math.Max(band.Q, 1e-4);
        var w0 = 2.0 * Math.PI * band.Frequency / fs;
        var cosW0 = Math.Cos(w0);
        var sinW0 = Math.Sin(w0);
        var alpha = sinW0 / (2.0 * qVal);
        var a = Math.Pow(10.0, band.GainDb / 40.0);

        double b0, b1, b2, a0, a1, a2;
        switch (band.Type)
        {
            case PeqFilterType.Peaking:
                b0 = 1 + alpha * a;
                b1 = -2 * cosW0;
                b2 = 1 - alpha * a;
                a0 = 1 + alpha / a;
                a1 = -2 * cosW0;
                a2 = 1 - alpha / a;
                break;

            case PeqFilterType.LowShelf:
            {
                var r = 2.0 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) - (a - 1) * cosW0 + r);
                b1 = 2 * a * ((a - 1) - (a + 1) * cosW0);
                b2 = a * ((a + 1) - (a - 1) * cosW0 - r);
                a0 = (a + 1) + (a - 1) * cosW0 + r;
                a1 = -2 * ((a - 1) + (a + 1) * cosW0);
                a2 = (a + 1) + (a - 1) * cosW0 - r;
                break;
            }

            case PeqFilterType.HighShelf:
            {
                var r = 2.0 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) + (a - 1) * cosW0 + r);
                b1 = -2 * a * ((a - 1) + (a + 1) * cosW0);
                b2 = a * ((a + 1) + (a - 1) * cosW0 - r);
                a0 = (a + 1) - (a - 1) * cosW0 + r;
                a1 = 2 * ((a - 1) - (a + 1) * cosW0);
                a2 = (a + 1) - (a - 1) * cosW0 - r;
                break;
            }

            case PeqFilterType.LowPass:
                b0 = (1 - cosW0) * 0.5;
                b1 = 1 - cosW0;
                b2 = b0;
                a0 = 1 + alpha;
                a1 = -2 * cosW0;
                a2 = 1 - alpha;
                break;

            case PeqFilterType.HighPass:
                b0 = (1 + cosW0) * 0.5;
                b1 = -(1 + cosW0);
                b2 = b0;
                a0 = 1 + alpha;
                a1 = -2 * cosW0;
                a2 = 1 - alpha;
                break;

            case PeqFilterType.BandPass:
                b0 = alpha;
                b1 = 0;
                b2 = -alpha;
                a0 = 1 + alpha;
                a1 = -2 * cosW0;
                a2 = 1 - alpha;
                break;

            case PeqFilterType.Notch:
                b0 = 1;
                b1 = -2 * cosW0;
                b2 = 1;
                a0 = 1 + alpha;
                a1 = -2 * cosW0;
                a2 = 1 - alpha;
                break;

            case PeqFilterType.AllPass:
                b0 = 1 - alpha;
                b1 = -2 * cosW0;
                b2 = 1 + alpha;
                a0 = 1 + alpha;
                a1 = -2 * cosW0;
                a2 = 1 - alpha;
                break;

            default:
                return false;
        }

        q.B0 = b0 / a0;
        q.B1 = b1 / a0;
        q.B2 = b2 / a0;
        q.A1 = a1 / a0;
        q.A2 = a2 / a0;
        return true;
    }

    public static (double PreampDb, List<PeqBand> Bands) ParseAutoEq(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        double preampDb = 0;
        var bands = new List<PeqBand>();

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == ';') continue;

            if (trimmed.StartsWith("Preamp:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = trimmed[7..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 1 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pre))
                    preampDb = pre;
                continue;
            }

            if (!trimmed.StartsWith("Filter", StringComparison.OrdinalIgnoreCase)) continue;
            var colonIdx = trimmed.IndexOf(':');
            if (colonIdx < 0) continue;

            var tokens = trimmed[(colonIdx + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) continue;

            var idx = 0;
            bool enabled;
            if (tokens[idx].Equals("ON", StringComparison.OrdinalIgnoreCase)) { enabled = true; idx++; }
            else if (tokens[idx].Equals("OFF", StringComparison.OrdinalIgnoreCase)) { enabled = false; idx++; }
            else continue;

            if (idx >= tokens.Length) continue;
            var typeToken = tokens[idx++].ToUpperInvariant();
            var filterType = typeToken switch
            {
                "PK" or "PEQ" => PeqFilterType.Peaking,
                "LSC" or "LS" => PeqFilterType.LowShelf,
                "HSC" or "HS" => PeqFilterType.HighShelf,
                "LP" or "LPQ" => PeqFilterType.LowPass,
                "HP" or "HPQ" => PeqFilterType.HighPass,
                "BP" => PeqFilterType.BandPass,
                "NO" => PeqFilterType.Notch,
                "AP" => PeqFilterType.AllPass,
                _ => (PeqFilterType?)null,
            };
            if (filterType is null) continue;

            double fc = 1000, gain = 0;
            double q = 0.7071067811865475;

            while (idx < tokens.Length)
            {
                var key = tokens[idx++];
                if (key.Equals("Fc", StringComparison.OrdinalIgnoreCase) && idx < tokens.Length)
                {
                    if (double.TryParse(tokens[idx++], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) fc = v;
                    if (idx < tokens.Length && tokens[idx].Equals("Hz", StringComparison.OrdinalIgnoreCase)) idx++;
                }
                else if (key.Equals("Gain", StringComparison.OrdinalIgnoreCase) && idx < tokens.Length)
                {
                    if (double.TryParse(tokens[idx++], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) gain = v;
                    if (idx < tokens.Length && tokens[idx].Equals("dB", StringComparison.OrdinalIgnoreCase)) idx++;
                }
                else if (key.Equals("Q", StringComparison.OrdinalIgnoreCase) && idx < tokens.Length)
                {
                    if (double.TryParse(tokens[idx++], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) q = v;
                }
            }

            bands.Add(new PeqBand
            {
                Enabled = enabled,
                Type = filterType.Value,
                Frequency = fc,
                GainDb = gain,
                Q = q,
            });
        }

        return (preampDb, bands);
    }
}

public sealed class RiaaEqualizer
{
    const double P1 = 1.0 / 0.00318;                  // 3180 us pole
    const double Z1 = 1.0 / 0.0003182780583779529;    // 318 us zero
    const double P3 = 1.0 / 0.000075;                 // 75 us pole

    readonly object _gate = new();
    int _sampleRate;
    bool _enabled;
    bool _subsonic20Hz;
    Df1Biquad[] _stages = [];
    double _normGain = 1.0;

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set { lock (_gate) _enabled = value; }
    }

    public bool Subsonic20Hz
    {
        get { lock (_gate) return _subsonic20Hz; }
        set
        {
            lock (_gate)
            {
                if (_subsonic20Hz == value) return;
                _subsonic20Hz = value;
                Rebuild();
            }
        }
    }

    public void Configure(int sampleRate)
    {
        lock (_gate)
        {
            _sampleRate = sampleRate;
            Rebuild();
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            for (var i = 0; i < _stages.Length; i++) _stages[i].Reset();
        }
    }

    public void Process(Span<double> interleaved)
    {
        lock (_gate)
        {
            if (!_enabled || _sampleRate <= 0 || _stages.Length == 0 || interleaved.Length == 0) return;

            var gain = _normGain;
            var stages = _stages;

            for (var i = 0; i + 1 < interleaved.Length; i += 2)
            {
                var l = interleaved[i] * gain;
                var r = interleaved[i + 1] * gain;

                for (var s = 0; s < stages.Length; s++)
                {
                    l = stages[s].ProcessLeft(l);
                    r = stages[s].ProcessRight(r);
                }

                interleaved[i] = l;
                interleaved[i + 1] = r;
            }
        }
    }

    void Rebuild()
    {
        if (_sampleRate <= 0)
        {
            _stages = [];
            _normGain = 1.0;
            return;
        }

        double fs = _sampleRate;
        var list = new List<Df1Biquad>(3);

        // Stage 1: 3180 us pole + 318 us zero via bilinear transform
        var k = 2.0 * fs;
        var a0 = 1.0 + k / P1;
        list.Add(new Df1Biquad
        {
            B0 = (1.0 + k / Z1) / a0,
            B1 = (1.0 - k / Z1) / a0,
            A1 = (1.0 - k / P1) / a0,
        });

        // Stage 2: 75 us pole (+ optional 50 kHz extra pole when fs <= 100 kHz)
        // Compensate the 75 us zero placement so 10 kHz / 1 kHz matches exact analog RIAA at low rates.
        var zp3 = Math.Exp(-P3 / fs);
        var zp4 = fs <= 100000 ? Math.Exp(-2.0 * Math.PI * 50000.0 / fs) : 0.0;
        var c = Solve75UsZero(fs, zp3, zp4, list[0]);

        list.Add(new Df1Biquad
        {
            B0 = 1.0,
            B1 = c,
            A1 = -(zp3 + zp4),
            A2 = zp3 * zp4,
        });

        if (_subsonic20Hz)
        {
            var hp = Math.Exp(-2.0 * Math.PI * 20.0 / fs);
            var g = 0.5 * (1.0 + hp);
            list.Add(new Df1Biquad
            {
                B0 = g,
                B1 = -g,
                A1 = -hp,
            });
        }

        _stages = [.. list];

        // Normalize to exact 0.0 dB at 1000 Hz
        var w1k = 2.0 * Math.PI * 1000.0 / fs;
        double mag1k = 1.0;
        for (var i = 0; i < _stages.Length; i++) mag1k *= _stages[i].MagnitudeAt(w1k);
        _normGain = mag1k > 1e-30 ? 1.0 / mag1k : 1.0;
    }

    static double Solve75UsZero(double fs, double zp3, double zp4, Df1Biquad stage1)
    {
        if (fs > 100000) return 1.0;

        var fRef = Math.Min(10000.0, fs * 0.35);
        var w1 = 2.0 * Math.PI * 1000.0 / fs;
        var w2 = 2.0 * Math.PI * fRef / fs;

        static double AnalogRiaaMag(double f)
        {
            var w = 2.0 * Math.PI * f;
            var num = Math.Sqrt(1.0 + (w / Z1) * (w / Z1));
            var d1 = Math.Sqrt(1.0 + (w / P1) * (w / P1));
            var d3 = Math.Sqrt(1.0 + (w / P3) * (w / P3));
            return num / (d1 * d3);
        }

        var targetRatio = AnalogRiaaMag(fRef) / AnalogRiaaMag(1000.0);

        var s1Ratio = stage1.MagnitudeAt(w2) / stage1.MagnitudeAt(w1);
        var poles = new Df1Biquad { B0 = 1.0, A1 = -(zp3 + zp4), A2 = zp3 * zp4 };
        var pRatio = poles.MagnitudeAt(w2) / poles.MagnitudeAt(w1);

        var r = targetRatio / Math.Max(s1Ratio * pRatio, 1e-30);
        var k = r * r;
        var a = 1.0 - k;
        if (Math.Abs(a) < 1e-12) return 0.0;

        var b = 2.0 * (Math.Cos(w2) - k * Math.Cos(w1));
        var disc = b * b - 4.0 * a * a;
        if (disc < 0) return Math.Clamp(-b / (2.0 * a), 0.0, 1.0);

        var sqrtDisc = Math.Sqrt(disc);
        var c1 = (-b + sqrtDisc) / (2.0 * a);
        var c2 = (-b - sqrtDisc) / (2.0 * a);
        if (c1 >= 0.0 && c1 <= 1.0) return c1;
        if (c2 >= 0.0 && c2 <= 1.0) return c2;
        return Math.Clamp(Math.Abs(c1) < Math.Abs(c2) ? c1 : c2, 0.0, 1.0);
    }
}

public enum CleanupFilterMode
{
    Off,
    Junk50k,
    Junk40k,
    Junk30k,
    Junk18kLinear,
    Junk20kLinear,
    Junk18kMin,
    Junk20kMin,
    Source8x,
    Source4x,
    Source2x,
}

public sealed class CleanupFilter
{
    const int FirTaps = 65;

    readonly object _gate = new();
    int _sampleRate;
    bool _isDsdSource;
    CleanupFilterMode _mode = CleanupFilterMode.Off;
    bool _skipForDsd = true;

    Df1Biquad[] _iir = [];
    double[] _fir = [];
    readonly double[] _firDelayL = new double[FirTaps];
    readonly double[] _firDelayR = new double[FirTaps];
    int _firPos;

    public CleanupFilterMode Mode
    {
        get { lock (_gate) return _mode; }
        set
        {
            lock (_gate)
            {
                if (_mode == value) return;
                _mode = value;
                Rebuild();
            }
        }
    }

    public bool SkipForDsd
    {
        get { lock (_gate) return _skipForDsd; }
        set
        {
            lock (_gate)
            {
                if (_skipForDsd == value) return;
                _skipForDsd = value;
                Rebuild();
            }
        }
    }

    public void Configure(int sampleRate, bool isDsdSource = false)
    {
        lock (_gate)
        {
            _sampleRate = sampleRate;
            _isDsdSource = isDsdSource;
            Rebuild();
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            for (var i = 0; i < _iir.Length; i++) _iir[i].Reset();
            Array.Clear(_firDelayL);
            Array.Clear(_firDelayR);
            _firPos = 0;
        }
    }

    public void Process(Span<double> interleaved)
    {
        lock (_gate)
        {
            if (_sampleRate <= 0 || interleaved.Length == 0) return;

            if (_fir.Length == FirTaps)
            {
                var fir = _fir;
                var dL = _firDelayL;
                var dR = _firDelayR;
                var pos = _firPos;

                for (var i = 0; i + 1 < interleaved.Length; i += 2)
                {
                    dL[pos] = interleaved[i];
                    dR[pos] = interleaved[i + 1];

                    double sumL = 0, sumR = 0;
                    var idx = pos;
                    for (var t = 0; t < FirTaps; t++)
                    {
                        var h = fir[t];
                        sumL += h * dL[idx];
                        sumR += h * dR[idx];
                        if (--idx < 0) idx = FirTaps - 1;
                    }

                    interleaved[i] = Math.Abs(sumL) < 1e-25 ? 0 : sumL;
                    interleaved[i + 1] = Math.Abs(sumR) < 1e-25 ? 0 : sumR;
                    if (++pos == FirTaps) pos = 0;
                }

                _firPos = pos;
                return;
            }

            if (_iir.Length > 0)
            {
                var iir = _iir;
                for (var i = 0; i + 1 < interleaved.Length; i += 2)
                {
                    var l = interleaved[i];
                    var r = interleaved[i + 1];
                    for (var s = 0; s < iir.Length; s++)
                    {
                        l = iir[s].ProcessLeft(l);
                        r = iir[s].ProcessRight(r);
                    }
                    interleaved[i] = l;
                    interleaved[i + 1] = r;
                }
            }
        }
    }

    void Rebuild()
    {
        _iir = [];
        _fir = [];
        Array.Clear(_firDelayL);
        Array.Clear(_firDelayR);
        _firPos = 0;

        if (_sampleRate <= 0 || _mode == CleanupFilterMode.Off || (_skipForDsd && _isDsdSource))
            return;

        double fs = _sampleRate;
        var (cutoff, isLinear) = _mode switch
        {
            CleanupFilterMode.Junk50k => (50000.0, false),
            CleanupFilterMode.Junk40k => (40000.0, false),
            CleanupFilterMode.Junk30k => (30000.0, false),
            CleanupFilterMode.Junk18kMin => (18000.0, false),
            CleanupFilterMode.Junk20kMin => (20000.0, false),
            CleanupFilterMode.Junk18kLinear => (18000.0, true),
            CleanupFilterMode.Junk20kLinear => (20000.0, true),
            CleanupFilterMode.Source8x => (fs / 16.0, false),
            CleanupFilterMode.Source4x => (fs / 8.0, false),
            CleanupFilterMode.Source2x => (fs / 4.0, false),
            _ => (0.0, false),
        };

        if (cutoff <= 0 || cutoff >= 0.48 * fs) return;

        if (isLinear)
        {
            _fir = DesignKaiserSincLpf(FirTaps, cutoff / fs, beta: 8.0);
        }
        else
        {
            // 4th-order Butterworth minimum-phase low-pass cascade
            const double q1 = 0.541196100146197;   // 1 / (2 * cos(pi/8))
            const double q2 = 1.3065629648763766;  // 1 / (2 * cos(3*pi/8))
            _iir = [DesignButterworthLp(cutoff, fs, q1), DesignButterworthLp(cutoff, fs, q2)];
        }
    }

    static Df1Biquad DesignButterworthLp(double cutoff, double fs, double q)
    {
        var w0 = 2.0 * Math.PI * cutoff / fs;
        var cosW0 = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2.0 * q);
        var a0 = 1.0 + alpha;
        var b0 = (1.0 - cosW0) * 0.5 / a0;
        return new Df1Biquad
        {
            B0 = b0,
            B1 = (1.0 - cosW0) / a0,
            B2 = b0,
            A1 = -2.0 * cosW0 / a0,
            A2 = (1.0 - alpha) / a0,
        };
    }

    static double[] DesignKaiserSincLpf(int numTaps, double cutoffNorm, double beta)
    {
        static double I0(double x)
        {
            double s = 1, t = 1;
            for (var k = 1; k < 32; k++)
            {
                t *= x * 0.5 / k;
                s += t * t;
            }
            return s;
        }

        double m = (numTaps - 1) / 2.0;
        double i0Beta = I0(beta);
        double sum = 0;
        var h = new double[numTaps];

        for (var i = 0; i < numTaps; i++)
        {
            var n = i - m;
            var sinc = Math.Abs(n) < 1e-12
                ? 1.0
                : Math.Sin(2.0 * Math.PI * cutoffNorm * n) / (2.0 * Math.PI * cutoffNorm * n);
            var r = 2.0 * i / (numTaps - 1) - 1.0;
            var w = I0(beta * Math.Sqrt(Math.Max(0.0, 1.0 - r * r))) / i0Beta;
            h[i] = 2.0 * cutoffNorm * sinc * w;
            sum += h[i];
        }

        for (var i = 0; i < numTaps; i++) h[i] /= sum;
        return h;
    }
}
