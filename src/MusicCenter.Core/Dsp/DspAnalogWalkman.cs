namespace MusicCenter.Core;

public enum DcPhaseLinearizerMode
{
    Off,
    ALow,
    AMid,
    AHigh,
    BLow,
    BMid,
    BHigh,
}

public enum DcPhaseChannelMode
{
    Independent,
    Joint,
}

public enum VinylProcessorMode
{
    Off,
    Full,
    Arm,
    Platter,
    Surface,
}

internal struct FirstOrderSection
{
    public double B0, B1, A1;
    public double X1, Y1;

    public static FirstOrderSection Passthrough => new() { B0 = 1.0 };

    public static FirstOrderSection HighPass1(double fc, int fs)
    {
        if (fc <= 0 || fc >= fs * 0.5) return Passthrough;
        // HP1(-3.000 dB at fc): K = tan(pi * fc * sqrt(10^0.3 - 1) / fs)
        const double SqrtScale = 0.9976283451109835; // sqrt(10^0.3 - 1)
        double k = Math.Tan(Math.PI * fc * SqrtScale / fs);
        double inv = 1.0 / (1.0 + k);
        return new FirstOrderSection
        {
            B0 = inv,
            B1 = -inv,
            A1 = -(1.0 - k) * inv,
        };
    }

    public static FirstOrderSection LowShelf1(double fz, double gainDb, int fs)
    {
        if (fz <= 0 || fz >= fs * 0.5) return Passthrough;
        double linG = Math.Pow(10.0, gainDb / 20.0);
        double kz = Math.Tan(Math.PI * fz / fs);
        double kp = Math.Tan(Math.PI * fz / linG / fs);
        double inv = 1.0 / (1.0 + kp);
        return new FirstOrderSection
        {
            B0 = (1.0 + kz) * inv,
            B1 = -(1.0 - kz) * inv,
            A1 = -(1.0 - kp) * inv,
        };
    }

    public static FirstOrderSection LowPass1(double fc, int fs)
    {
        if (fc <= 0 || fc >= fs * 0.5) return Passthrough;
        double k = Math.Tan(Math.PI * fc / fs);
        double inv = 1.0 / (1.0 + k);
        double b = k * inv;
        return new FirstOrderSection
        {
            B0 = b,
            B1 = b,
            A1 = -(1.0 - k) * inv,
        };
    }

    public void Reset()
    {
        X1 = 0;
        Y1 = 0;
    }

    public double Process(double x)
    {
        double y = B0 * x + B1 * X1 - A1 * Y1;
        if (!double.IsFinite(y) || Math.Abs(y) < 1e-30) y = 0;
        X1 = Math.Abs(x) < 1e-30 ? 0 : x;
        Y1 = y;
        return y;
    }
}

internal struct SecondOrderSection
{
    public double B0, B1, B2, A1, A2;
    public double X1, X2, Y1, Y2;

    public static SecondOrderSection Passthrough => new() { B0 = 1.0 };

    public static SecondOrderSection LowPass2(double fc, double q, int fs)
    {
        if (fc <= 0 || fc >= fs * 0.5 || q <= 0) return Passthrough;
        double w0 = 2.0 * Math.PI * fc / fs;
        double cw = Math.Cos(w0);
        double sw = Math.Sin(w0);
        double alpha = sw / (2.0 * q);
        double invA0 = 1.0 / (1.0 + alpha);
        double b0 = ((1.0 - cw) * 0.5) * invA0;
        return new SecondOrderSection
        {
            B0 = b0,
            B1 = (1.0 - cw) * invA0,
            B2 = b0,
            A1 = (-2.0 * cw) * invA0,
            A2 = (1.0 - alpha) * invA0,
        };
    }

    public static SecondOrderSection Peaking(double fc, double gainDb, double q, int fs)
    {
        if (fc <= 0 || fc >= fs * 0.5 || q <= 0) return Passthrough;
        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * fc / fs;
        double cw = Math.Cos(w0);
        double sw = Math.Sin(w0);
        double alpha = sw / (2.0 * q);
        double invA0 = 1.0 / (1.0 + alpha / a);
        return new SecondOrderSection
        {
            B0 = (1.0 + alpha * a) * invA0,
            B1 = (-2.0 * cw) * invA0,
            B2 = (1.0 - alpha * a) * invA0,
            A1 = (-2.0 * cw) * invA0,
            A2 = (1.0 - alpha / a) * invA0,
        };
    }

    public void Reset()
    {
        X1 = X2 = Y1 = Y2 = 0;
    }

    public double Process(double x)
    {
        double y = B0 * x + B1 * X1 + B2 * X2 - A1 * Y1 - A2 * Y2;
        if (!double.IsFinite(y) || Math.Abs(y) < 1e-30) y = 0;
        X2 = X1;
        X1 = Math.Abs(x) < 1e-30 ? 0 : x;
        Y2 = Y1;
        Y1 = y;
        return y;
    }
}

/// <summary>
/// Clean-room 64-bit Low-Frequency Phase Shaper (DC Phase Linearizer).
/// Signal path: Input -> HP1(fc) -> LS1(fz, 0.4 dB) -> LS1(fz, 0.4 dB).
/// </summary>
public sealed class DcPhaseLinearizer
{
    readonly object _gate = new();
    int _sampleRate = 48000;
    DcPhaseLinearizerMode _mode = DcPhaseLinearizerMode.Off;
    DcPhaseChannelMode _channelMode = DcPhaseChannelMode.Independent;

    FirstOrderSection _hpL, _ls1L, _ls2L;
    FirstOrderSection _hpR, _ls1R, _ls2R;

    double _wetMix;
    double _targetMix;
    double _mixStep;

    public DcPhaseLinearizerMode Mode => _mode;
    public DcPhaseChannelMode ChannelMode => _channelMode;
    public int SampleRate => _sampleRate;

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        lock (_gate)
        {
            _sampleRate = sampleRate;
            _mixStep = 1.0 / Math.Max(1, (int)Math.Round(sampleRate * 0.020));
            Rebuild(resetState: true, snapMix: true);
        }
    }

    public void Set(DcPhaseLinearizerMode mode, DcPhaseChannelMode channelMode = DcPhaseChannelMode.Independent)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (!Enum.IsDefined(channelMode))
            throw new ArgumentOutOfRangeException(nameof(channelMode));

        lock (_gate)
        {
            bool changed = _mode != mode || _channelMode != channelMode;
            _mode = mode;
            _channelMode = channelMode;
            if (changed)
                Rebuild(resetState: false, snapMix: false);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _hpL.Reset();
            _ls1L.Reset();
            _ls2L.Reset();
            _hpR.Reset();
            _ls1R.Reset();
            _ls2R.Reset();
            _targetMix = _mode == DcPhaseLinearizerMode.Off ? 0.0 : 1.0;
            _wetMix = _targetMix;
        }
    }

    void Rebuild(bool resetState, bool snapMix)
    {
        _targetMix = _mode == DcPhaseLinearizerMode.Off ? 0.0 : 1.0;
        if (snapMix) _wetMix = _targetMix;

        if (_mode == DcPhaseLinearizerMode.Off)
        {
            if (resetState) ResetLocked();
            return;
        }

        var (fc, fz) = _mode switch
        {
            DcPhaseLinearizerMode.ALow => (2.0, 40.0),
            DcPhaseLinearizerMode.AMid => (4.0, 40.0),
            DcPhaseLinearizerMode.AHigh => (8.0, 40.0),
            DcPhaseLinearizerMode.BLow => (2.0, 50.0),
            DcPhaseLinearizerMode.BMid => (4.0, 50.0),
            DcPhaseLinearizerMode.BHigh => (8.0, 50.0),
            _ => (0.0, 0.0),
        };

        var hp = FirstOrderSection.HighPass1(fc, _sampleRate);
        var ls = FirstOrderSection.LowShelf1(fz, 0.4, _sampleRate);

        if (!resetState)
        {
            hp.X1 = _hpL.X1; hp.Y1 = _hpL.Y1;
            ls.X1 = _ls1L.X1; ls.Y1 = _ls1L.Y1;
        }
        _hpL = hp;
        _ls1L = ls;

        var ls2 = FirstOrderSection.LowShelf1(fz, 0.4, _sampleRate);
        if (!resetState)
        {
            ls2.X1 = _ls2L.X1; ls2.Y1 = _ls2L.Y1;
        }
        _ls2L = ls2;

        var hpR = FirstOrderSection.HighPass1(fc, _sampleRate);
        var ls1R = FirstOrderSection.LowShelf1(fz, 0.4, _sampleRate);
        var ls2R = FirstOrderSection.LowShelf1(fz, 0.4, _sampleRate);
        if (!resetState)
        {
            hpR.X1 = _hpR.X1; hpR.Y1 = _hpR.Y1;
            ls1R.X1 = _ls1R.X1; ls1R.Y1 = _ls1R.Y1;
            ls2R.X1 = _ls2R.X1; ls2R.Y1 = _ls2R.Y1;
        }
        _hpR = hpR;
        _ls1R = ls1R;
        _ls2R = ls2R;
    }

    void ResetLocked()
    {
        _hpL.Reset();
        _ls1L.Reset();
        _ls2L.Reset();
        _hpR.Reset();
        _ls1R.Reset();
        _ls2R.Reset();
    }

    public void Process(Span<double> interleaved)
    {
        if (interleaved.Length < 2) return;
        lock (_gate)
        {
            if (_mode == DcPhaseLinearizerMode.Off && _wetMix <= 0.0)
                return;

            int len = interleaved.Length & ~1;
            bool joint = _channelMode == DcPhaseChannelMode.Joint;

            for (int i = 0; i < len; i += 2)
            {
                double xL = interleaved[i];
                double xR = interleaved[i + 1];
                double yL, yR;

                if (joint)
                {
                    yL = _ls2L.Process(_ls1L.Process(_hpL.Process(xL)));
                    yR = _ls2L.Process(_ls1L.Process(_hpL.Process(xR)));
                }
                else
                {
                    yL = _ls2L.Process(_ls1L.Process(_hpL.Process(xL)));
                    yR = _ls2R.Process(_ls1R.Process(_hpR.Process(xR)));
                }

                if (_wetMix != _targetMix)
                {
                    if (_wetMix < _targetMix)
                        _wetMix = Math.Min(_targetMix, _wetMix + _mixStep);
                    else
                        _wetMix = Math.Max(_targetMix, _wetMix - _mixStep);

                    double dry = 1.0 - _wetMix;
                    interleaved[i] = xL * dry + yL * _wetMix;
                    interleaved[i + 1] = xR * dry + yR * _wetMix;
                }
                else
                {
                    interleaved[i] = yL;
                    interleaved[i + 1] = yR;
                }
            }
        }
    }

    public void ProcessFloat(ReadOnlySpan<float> input, Span<float> output)
    {
        int len = Math.Min(input.Length, output.Length) & ~1;
        if (len == 0) return;

        lock (_gate)
        {
            if (_mode == DcPhaseLinearizerMode.Off && _wetMix <= 0.0)
            {
                if (!input[..len].Overlaps(output[..len]))
                    input[..len].CopyTo(output[..len]);
                else if (!System.Runtime.InteropServices.MemoryMarshal.GetReference(input).Equals(
                         System.Runtime.InteropServices.MemoryMarshal.GetReference(output)))
                    input[..len].CopyTo(output[..len]);
                return;
            }

            bool joint = _channelMode == DcPhaseChannelMode.Joint;
            for (int i = 0; i < len; i += 2)
            {
                double xL = input[i];
                double xR = input[i + 1];
                double yL, yR;
                if (joint)
                {
                    yL = _ls2L.Process(_ls1L.Process(_hpL.Process(xL)));
                    yR = _ls2L.Process(_ls1L.Process(_hpL.Process(xR)));
                }
                else
                {
                    yL = _ls2L.Process(_ls1L.Process(_hpL.Process(xL)));
                    yR = _ls2R.Process(_ls1R.Process(_hpR.Process(xR)));
                }

                if (_wetMix != _targetMix)
                {
                    _wetMix = _wetMix < _targetMix
                        ? Math.Min(_targetMix, _wetMix + _mixStep)
                        : Math.Max(_targetMix, _wetMix - _mixStep);
                    double dry = 1.0 - _wetMix;
                    yL = xL * dry + yL * _wetMix;
                    yR = xR * dry + yR * _wetMix;
                }

                output[i] = (float)Math.Clamp(yL, -1.0, 1.0);
                output[i + 1] = (float)Math.Clamp(yR, -1.0, 1.0);
            }
        }
    }

    public void ProcessInt32(ReadOnlySpan<int> input, Span<int> output)
    {
        int len = Math.Min(input.Length, output.Length) & ~1;
        if (len == 0) return;

        lock (_gate)
        {
            if (_mode == DcPhaseLinearizerMode.Off && _wetMix <= 0.0)
            {
                input[..len].CopyTo(output[..len]);
                return;
            }

            const double ScaleIn = 1.0 / 2147483648.0;
            const double ScaleOut = 2147483648.0;
            bool joint = _channelMode == DcPhaseChannelMode.Joint;

            for (int i = 0; i < len; i += 2)
            {
                double xL = input[i] * ScaleIn;
                double xR = input[i + 1] * ScaleIn;
                double yL, yR;
                if (joint)
                {
                    yL = _ls2L.Process(_ls1L.Process(_hpL.Process(xL)));
                    yR = _ls2L.Process(_ls1L.Process(_hpL.Process(xR)));
                }
                else
                {
                    yL = _ls2L.Process(_ls1L.Process(_hpL.Process(xL)));
                    yR = _ls2R.Process(_ls1R.Process(_hpR.Process(xR)));
                }

                if (_wetMix != _targetMix)
                {
                    _wetMix = _wetMix < _targetMix
                        ? Math.Min(_targetMix, _wetMix + _mixStep)
                        : Math.Max(_targetMix, _wetMix - _mixStep);
                    double dry = 1.0 - _wetMix;
                    yL = xL * dry + yL * _wetMix;
                    yR = xR * dry + yR * _wetMix;
                }

                output[i] = SaturateInt32(yL * ScaleOut);
                output[i + 1] = SaturateInt32(yR * ScaleOut);
            }
        }
    }

    internal static int SaturateInt32(double v)
    {
        if (v >= int.MaxValue) return int.MaxValue;
        if (v <= int.MinValue) return int.MinValue;
        return (int)Math.Round(v);
    }
}

/// <summary>
/// Clean-room 64-bit Vinyl Processor (Platter Resonance, Arm Resonance, Needle Click, Surface Noise, Micro-Hiss).
/// Original signal passes at 0 dB with no distortion, compression, RIAA EQ, or wow/flutter.
/// </summary>
public sealed class VinylProcessor
{
    public const ulong DefaultSeed = 0x56494E594C5F5052UL; // "VINYL_PR"

    static readonly double GVib = Math.Pow(10.0, -31.5 / 20.0);
    static readonly double G1 = Math.Pow(10.0, -54.0 / 20.0);
    static readonly double G2 = Math.Pow(10.0, -60.0 / 20.0);
    static readonly double GSurf = Math.Pow(10.0, -48.5 / 20.0);
    static readonly double GHiss = Math.Pow(10.0, -87.0 / 20.0);

    // Calibrated so LP2(13800, 1.65) -> LP1(26000) -> LP2(20000, 0.7071) hits -76.0 dBFS at 96 kHz
    // and -77.2 dBFS at 48 kHz while matching all SPEC 3.5 spectral and temporal targets.
    const double NeedleFc2 = 13800.0;
    const double NeedleQ2 = 1.65;
    const double NeedleFc1 = 26000.0;
    const double NeedleCalibratedGain96k = 3.55801783e-4;

    readonly object _gate = new();
    int _sampleRate = 48000;
    ulong _seed = DefaultSeed;
    VinylProcessorMode _mode = VinylProcessorMode.Off;

    // 3.3 Platter resonance: 7-stage filter per channel + 12 ms even-frame delay
    SecondOrderSection _p1L, _p2L, _p3L, _p4L, _p5L, _p6L, _p7L;
    SecondOrderSection _p1R, _p2R, _p3R, _p4R, _p5R, _p6R, _p7R;
    double[] _delayL = [];
    double[] _delayR = [];
    int _delayLen;
    int _delayPos;

    // 3.4 Arm resonance: drift-free periodic LUTs
    double[] _armSin1 = [];
    double[] _armSin2 = [];
    int _armPos1;
    int _armPos2;

    // 3.5 Needle click: periodic post-LP2 LUT
    double[] _needleLut = [];
    int _needlePeriod;
    int _needleHalf;
    int _needleQuarter;
    int _needleThreeQuarter;
    int _needlePos;

    // 3.6 Surface noise: independent per-channel PRNG + 3-stage filter
    Xoshiro256 _rngL;
    Xoshiro256 _rngR;
    FirstOrderSection _surfLp1L, _surfLp1R;
    SecondOrderSection _surfPkL, _surfPkR;
    SecondOrderSection _surfLp2L, _surfLp2R;

    // 3.7 Constant micro-hiss: LP1(20 kHz)
    FirstOrderSection _hissLp1L, _hissLp1R;

    // Smooth enable/disable crossfade
    double _wetMix;
    double _targetMix;
    double _mixStep;

    // Internal test hooks for isolated sub-component verification (T3/T6)
    internal bool BypassDryForTest { get; set; }
    internal bool? OverrideHissForTest { get; set; }

    public VinylProcessorMode Mode => _mode;
    public int SampleRate => _sampleRate;
    public int PlatterDelayFrames => _delayLen;
    public int NeedlePeriodFrames => _needlePeriod;

    public void Configure(int sampleRate, ulong seed = DefaultSeed)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        lock (_gate)
        {
            _sampleRate = sampleRate;
            _seed = seed;
            _mixStep = 1.0 / Math.Max(1, (int)Math.Round(sampleRate * 0.020));
            RebuildAll();
        }
    }

    public void Set(VinylProcessorMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        lock (_gate)
        {
            _mode = mode;
            _targetMix = mode == VinylProcessorMode.Off ? 0.0 : 1.0;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            ResetStatesLocked();
            _targetMix = _mode == VinylProcessorMode.Off ? 0.0 : 1.0;
            _wetMix = _targetMix;
        }
    }

    void RebuildAll()
    {
        int fs = _sampleRate;

        // 3.3 Platter resonance filters (Appendix A.1)
        _p1L = _p1R = SecondOrderSection.Peaking(50.0, 13.0, 3.0, fs);
        _p2L = _p2R = SecondOrderSection.Peaking(120.0, 6.0, 9.0, fs);
        _p3L = _p3R = SecondOrderSection.Peaking(175.0, -12.0, 2.5, fs);
        _p4L = _p4R = SecondOrderSection.Peaking(342.0, -10.0, 5.0, fs);
        _p5L = _p5R = SecondOrderSection.Peaking(400.0, 5.0, 9.0, fs);
        _p6L = _p6R = SecondOrderSection.Peaking(632.0, 9.0, 9.0, fs);
        _p7L = _p7R = SecondOrderSection.LowPass2(200.0, 0.7071, fs);

        _delayLen = 2 * ((int)Math.Floor(fs * 0.012) / 2);
        if (_delayLen < 2) _delayLen = 2;
        _delayL = new double[_delayLen];
        _delayR = new double[_delayLen];

        // 3.4 Arm resonance LUTs: exact integer periods P1, P2
        int p1 = Math.Max(1, (int)Math.Floor(fs / 10.5));
        int p2 = Math.Max(1, (int)Math.Floor(fs / 12.5));
        _armSin1 = new double[p1];
        for (int n = 0; n < p1; n++)
            _armSin1[n] = G1 * Math.Sin(2.0 * Math.PI * n / p1);
        _armSin2 = new double[p2];
        for (int n = 0; n < p2; n++)
            _armSin2[n] = G2 * Math.Sin(2.0 * Math.PI * n / p2);

        // 3.5 Needle click period & post-LP2 LUT
        _needlePeriod = Math.Max(4, (int)Math.Floor(fs / 0.7));
        _needleHalf = _needlePeriod / 2;
        _needleQuarter = _needlePeriod / 4;
        _needleThreeQuarter = (_needlePeriod * 3) / 4;
        _needleLut = BuildNeedlePulsePostLp2(fs);

        // 3.6 Surface noise filters (Appendix A.2)
        _surfLp1L = _surfLp1R = FirstOrderSection.LowPass1(20.0, fs);
        _surfPkL = _surfPkR = SecondOrderSection.Peaking(1200.0, -7.0, 0.53, fs);
        _surfLp2L = _surfLp2R = SecondOrderSection.LowPass2(20000.0, 2.7, fs);

        // 3.7 Constant micro-hiss filter
        _hissLp1L = _hissLp1R = FirstOrderSection.LowPass1(20000.0, fs);

        ResetStatesLocked();
        _targetMix = _mode == VinylProcessorMode.Off ? 0.0 : 1.0;
        _wetMix = _targetMix;
    }

    void ResetStatesLocked()
    {
        _p1L.Reset(); _p2L.Reset(); _p3L.Reset(); _p4L.Reset(); _p5L.Reset(); _p6L.Reset(); _p7L.Reset();
        _p1R.Reset(); _p2R.Reset(); _p3R.Reset(); _p4R.Reset(); _p5R.Reset(); _p6R.Reset(); _p7R.Reset();
        Array.Clear(_delayL);
        Array.Clear(_delayR);
        _delayPos = 0;

        _armPos1 = 0;
        _armPos2 = 0;
        _needlePos = 0;

        _rngL = Xoshiro256.Create(_seed);
        _rngR = Xoshiro256.Create(_seed ^ 0x9E3779B97F4A7C15UL);

        _surfLp1L.Reset(); _surfPkL.Reset(); _surfLp2L.Reset();
        _surfLp1R.Reset(); _surfPkR.Reset(); _surfLp2R.Reset();
        _hissLp1L.Reset(); _hissLp1R.Reset();
    }

    /// <summary>Synthesizes the raw (pre-LP2) needle click impulse response at the requested sample rate.</summary>
    public static double[] BuildNeedlePulsePreLp2(int sampleRate)
    {
        int len = Math.Clamp((int)Math.Ceiling(sampleRate * 0.004), 64, 4096);
        var buf = new double[len];
        var lp2 = SecondOrderSection.LowPass2(NeedleFc2, NeedleQ2, sampleRate);
        var lp1 = FirstOrderSection.LowPass1(NeedleFc1, sampleRate);
        double amp = NeedleCalibratedGain96k * (sampleRate / 96000.0);
        for (int i = 0; i < len; i++)
        {
            double x = i == 0 ? amp : 0.0;
            buf[i] = lp1.Process(lp2.Process(x));
        }
        return buf;
    }

    static double[] BuildNeedlePulsePostLp2(int sampleRate)
    {
        var raw = BuildNeedlePulsePreLp2(sampleRate);
        var post = new double[raw.Length];
        var lp2 = SecondOrderSection.LowPass2(20000.0, 0.7071, sampleRate);
        for (int i = 0; i < raw.Length; i++)
            post[i] = lp2.Process(raw[i]);
        return post;
    }

    void ProcessFrame(double xL, double xR, out double addL, out double addR)
    {
        addL = 0;
        addR = 0;

        bool doPlatter = _mode is VinylProcessorMode.Full or VinylProcessorMode.Platter;
        bool doArm = _mode is VinylProcessorMode.Full or VinylProcessorMode.Arm;
        bool doNeedle = _mode is VinylProcessorMode.Full or VinylProcessorMode.Surface;
        bool doSurface = _mode is VinylProcessorMode.Full or VinylProcessorMode.Surface;
        bool doHiss = OverrideHissForTest ?? (_mode != VinylProcessorMode.Off);

        if (doPlatter)
        {
            double vL = _p7L.Process(_p6L.Process(_p5L.Process(_p4L.Process(_p3L.Process(_p2L.Process(_p1L.Process(xL * GVib)))))));
            double vR = _p7R.Process(_p6R.Process(_p5R.Process(_p4R.Process(_p3R.Process(_p2R.Process(_p1R.Process(xR * GVib)))))));

            addL += _delayL[_delayPos];
            addR += _delayR[_delayPos];
            _delayL[_delayPos] = vL;
            _delayR[_delayPos] = vR;
            if (++_delayPos >= _delayLen) _delayPos = 0;
        }

        if (doArm)
        {
            double s = _armSin1[_armPos1] + _armSin2[_armPos2];
            if (++_armPos1 >= _armSin1.Length) _armPos1 = 0;
            if (++_armPos2 >= _armSin2.Length) _armPos2 = 0;
            addL += s;
            addR -= s;
        }

        if (doNeedle)
        {
            int p = _needlePos;
            int lutLen = _needleLut.Length;

            if (p < lutLen)
                addL += _needleLut[p];
            else
            {
                int dHalf = p - _needleHalf;
                if ((uint)dHalf < (uint)lutLen)
                    addL -= _needleLut[dHalf];
            }

            int dQ1 = p - _needleQuarter;
            if ((uint)dQ1 < (uint)lutLen)
                addR += _needleLut[dQ1];
            else
            {
                int dQ3 = p - _needleThreeQuarter;
                if ((uint)dQ3 < (uint)lutLen)
                    addR -= _needleLut[dQ3];
            }

            if (++_needlePos >= _needlePeriod) _needlePos = 0;
        }

        if (doSurface || doHiss)
        {
            ulong rL = _rngL.Next();
            ulong rR = _rngR.Next();

            if (doSurface)
            {
                int tL = (int)(rL & 1UL) + (int)((rL >> 1) & 1UL) - 1;
                int tR = (int)(rR & 1UL) + (int)((rR >> 1) & 1UL) - 1;
                addL += _surfLp2L.Process(_surfPkL.Process(_surfLp1L.Process(tL * GSurf)));
                addR += _surfLp2R.Process(_surfPkR.Process(_surfLp1R.Process(tR * GSurf)));
            }

            if (doHiss)
            {
                int hL = (int)((rL >> 2) & 1UL) + (int)((rL >> 3) & 1UL) - 1;
                int hR = (int)((rR >> 2) & 1UL) + (int)((rR >> 3) & 1UL) - 1;
                addL += _hissLp1L.Process(hL * GHiss);
                addR += _hissLp1R.Process(hR * GHiss);
            }
        }
    }

    public void Process(Span<double> interleaved)
    {
        if (interleaved.Length < 2) return;
        lock (_gate)
        {
            if (_mode == VinylProcessorMode.Off && _wetMix <= 0.0)
                return;

            int len = interleaved.Length & ~1;
            double dryScale = BypassDryForTest ? 0.0 : 1.0;

            for (int i = 0; i < len; i += 2)
            {
                double xL = interleaved[i];
                double xR = interleaved[i + 1];
                ProcessFrame(xL, xR, out double addL, out double addR);

                if (_wetMix != _targetMix)
                {
                    _wetMix = _wetMix < _targetMix
                        ? Math.Min(_targetMix, _wetMix + _mixStep)
                        : Math.Max(_targetMix, _wetMix - _mixStep);
                    interleaved[i] = xL * dryScale + addL * _wetMix;
                    interleaved[i + 1] = xR * dryScale + addR * _wetMix;
                }
                else
                {
                    interleaved[i] = xL * dryScale + addL;
                    interleaved[i + 1] = xR * dryScale + addR;
                }
            }
        }
    }

    public void ProcessFloat(ReadOnlySpan<float> input, Span<float> output)
    {
        int len = Math.Min(input.Length, output.Length) & ~1;
        if (len == 0) return;

        lock (_gate)
        {
            if (_mode == VinylProcessorMode.Off && _wetMix <= 0.0)
            {
                input[..len].CopyTo(output[..len]);
                return;
            }

            double dryScale = BypassDryForTest ? 0.0 : 1.0;
            for (int i = 0; i < len; i += 2)
            {
                double xL = input[i];
                double xR = input[i + 1];
                ProcessFrame(xL, xR, out double addL, out double addR);

                double yL, yR;
                if (_wetMix != _targetMix)
                {
                    _wetMix = _wetMix < _targetMix
                        ? Math.Min(_targetMix, _wetMix + _mixStep)
                        : Math.Max(_targetMix, _wetMix - _mixStep);
                    yL = xL * dryScale + addL * _wetMix;
                    yR = xR * dryScale + addR * _wetMix;
                }
                else
                {
                    yL = xL * dryScale + addL;
                    yR = xR * dryScale + addR;
                }

                output[i] = (float)Math.Clamp(yL, -1.0, 1.0);
                output[i + 1] = (float)Math.Clamp(yR, -1.0, 1.0);
            }
        }
    }

    public void ProcessInt32(ReadOnlySpan<int> input, Span<int> output)
    {
        int len = Math.Min(input.Length, output.Length) & ~1;
        if (len == 0) return;

        lock (_gate)
        {
            if (_mode == VinylProcessorMode.Off && _wetMix <= 0.0)
            {
                input[..len].CopyTo(output[..len]);
                return;
            }

            const double ScaleIn = 1.0 / 2147483648.0;
            const double ScaleOut = 2147483648.0;
            double dryScale = BypassDryForTest ? 0.0 : 1.0;

            for (int i = 0; i < len; i += 2)
            {
                double xL = input[i] * ScaleIn;
                double xR = input[i + 1] * ScaleIn;
                ProcessFrame(xL, xR, out double addL, out double addR);

                double yL, yR;
                if (_wetMix != _targetMix)
                {
                    _wetMix = _wetMix < _targetMix
                        ? Math.Min(_targetMix, _wetMix + _mixStep)
                        : Math.Max(_targetMix, _wetMix - _mixStep);
                    yL = xL * dryScale + addL * _wetMix;
                    yR = xR * dryScale + addR * _wetMix;
                }
                else
                {
                    yL = xL * dryScale + addL;
                    yR = xR * dryScale + addR;
                }

                output[i] = DcPhaseLinearizer.SaturateInt32(yL * ScaleOut);
                output[i + 1] = DcPhaseLinearizer.SaturateInt32(yR * ScaleOut);
            }
        }
    }

    struct Xoshiro256
    {
        ulong _s0, _s1, _s2, _s3;

        public static Xoshiro256 Create(ulong seed)
        {
            return new Xoshiro256
            {
                _s0 = SplitMix64(ref seed),
                _s1 = SplitMix64(ref seed),
                _s2 = SplitMix64(ref seed),
                _s3 = SplitMix64(ref seed),
            };
        }

        static ulong SplitMix64(ref ulong x)
        {
            ulong z = x += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public ulong Next()
        {
            ulong result = System.Numerics.BitOperations.RotateLeft(_s1 * 5UL, 7) * 9UL;
            ulong t = _s1 << 17;
            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;
            _s2 ^= t;
            _s3 = System.Numerics.BitOperations.RotateLeft(_s3, 45);
            return result;
        }
    }
}
