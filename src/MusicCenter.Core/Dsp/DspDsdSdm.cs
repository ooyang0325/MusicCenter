namespace MusicCenter.Core;

/// <summary>
/// Out-of-band ultrasonic noise low-pass filter options for DSD-to-PCM decimation.
/// </summary>
public enum DsdPcmNoiseFilter
{
    Low30k,
    Normal50k,
    High70k,
    Ultra100k,
    Flat
}

/// <summary>
/// Roon-style 6-stage x 256-entry lookup-table 8:1 DSD-to-PCM decimator
/// using a 48-tap symmetric Kaiser-windowed FIR and optional 4th-order Butterworth noise filter.
/// </summary>
public sealed class DsdLutDecimator
{
    private const int FirTaps = 48;
    private const int ByteStages = 6;

    private readonly double[,] _lut = new double[ByteStages, 256];
    private readonly byte[] _bufL = new byte[ByteStages];
    private readonly byte[] _bufR = new byte[ByteStages];

    private BiquadSection _bqL1, _bqL2;
    private BiquadSection _bqR1, _bqR2;
    private bool _bypassFilter;

    public double GainDb { get; private set; } = 6.0;

    public DsdLutDecimator()
    {
        Configure(2822400, msbFirst: true);
    }

    public void Configure(int dsdRate, bool msbFirst, DsdPcmNoiseFilter filter = DsdPcmNoiseFilter.Normal50k, double gainDb = 6.0)
    {
        if (dsdRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(dsdRate));

        GainDb = gainDb;
        double gainLinear = Math.Pow(10.0, gainDb / 20.0);

        Span<double> taps = stackalloc double[FirTaps];
        BuildKaiserFir(taps, fcNorm: 0.032, beta: 8.5);

        for (int stage = 0; stage < ByteStages; stage++)
        {
            int tapBase = stage * 8;
            for (int b = 0; b < 256; b++)
            {
                double sum = 0.0;
                for (int bit = 0; bit < 8; bit++)
                {
                    int bitVal = msbFirst ? ((b >> (7 - bit)) & 1) : ((b >> bit) & 1);
                    sum += (bitVal != 0 ? 1.0 : -1.0) * taps[tapBase + bit];
                }
                _lut[stage, b] = sum * gainLinear;
            }
        }

        double pcmRate = dsdRate / 8.0;
        double cutoffHz = filter switch
        {
            DsdPcmNoiseFilter.Low30k => 30000.0,
            DsdPcmNoiseFilter.Normal50k => 50000.0,
            DsdPcmNoiseFilter.High70k => 70000.0,
            DsdPcmNoiseFilter.Ultra100k => 100000.0,
            _ => 0.0
        };

        _bypassFilter = filter == DsdPcmNoiseFilter.Flat || cutoffHz <= 0.0;
        if (!_bypassFilter)
        {
            double clampedCutoff = Math.Min(cutoffHz, pcmRate * 0.45);
            // 4th-order Butterworth: two cascaded 2nd-order sections
            const double q1 = 0.541196100146197;
            const double q2 = 1.3065629648763766;
            _bqL1.SetLowPass(clampedCutoff, pcmRate, q1);
            _bqL2.SetLowPass(clampedCutoff, pcmRate, q2);
            _bqR1.SetLowPass(clampedCutoff, pcmRate, q1);
            _bqR2.SetLowPass(clampedCutoff, pcmRate, q2);
        }

        Reset();
    }

    public int Process(ReadOnlySpan<byte> dsdLeft, ReadOnlySpan<byte> dsdRight, Span<double> pcmInterleaved)
    {
        int frames = Math.Min(Math.Min(dsdLeft.Length, dsdRight.Length), pcmInterleaved.Length / 2);
        if (frames <= 0)
            return 0;

        for (int i = 0; i < frames; i++)
        {
            double sL = DecimateByte(_bufL, dsdLeft[i]);
            double sR = DecimateByte(_bufR, dsdRight[i]);

            if (!_bypassFilter)
            {
                sL = _bqL2.Process(_bqL1.Process(sL));
                sR = _bqR2.Process(_bqR1.Process(sR));
            }

            pcmInterleaved[2 * i] = sL;
            pcmInterleaved[2 * i + 1] = sR;
        }

        return frames * 2;
    }

    public void Reset()
    {
        // 0x66 (01100110) is a zero-DC bit-palindrome so msbFirst and lsbFirst idle states match identically
        Array.Fill(_bufL, (byte)0x66);
        Array.Fill(_bufR, (byte)0x66);
        _bqL1.Reset();
        _bqL2.Reset();
        _bqR1.Reset();
        _bqR2.Reset();
    }

    private double DecimateByte(byte[] buf, byte nextByte)
    {
        buf[0] = buf[1];
        buf[1] = buf[2];
        buf[2] = buf[3];
        buf[3] = buf[4];
        buf[4] = buf[5];
        buf[5] = nextByte;

        return _lut[0, buf[0]]
             + _lut[1, buf[1]]
             + _lut[2, buf[2]]
             + _lut[3, buf[3]]
             + _lut[4, buf[4]]
             + _lut[5, buf[5]];
    }

    private static void BuildKaiserFir(Span<double> taps, double fcNorm, double beta)
    {
        int n = taps.Length;
        double m = (n - 1) * 0.5;
        double i0Beta = BesselI0(beta);
        double sum = 0.0;

        for (int i = 0; i < n; i++)
        {
            double k = i - m;
            double sinc = Math.Abs(k) < 1e-12
                ? 2.0 * fcNorm
                : Math.Sin(2.0 * Math.PI * fcNorm * k) / (Math.PI * k);

            double r = (2.0 * i / (n - 1)) - 1.0;
            double w = BesselI0(beta * Math.Sqrt(Math.Max(0.0, 1.0 - r * r))) / i0Beta;
            double h = sinc * w;
            taps[i] = h;
            sum += h;
        }

        double invSum = 1.0 / sum;
        for (int i = 0; i < n; i++)
            taps[i] *= invSum;
    }

    private static double BesselI0(double x)
    {
        double sum = 1.0;
        double term = 1.0;
        double y = 0.25 * x * x;
        int k = 1;
        while (term > 1e-15 * sum)
        {
            term *= y / (k * k);
            sum += term;
            k++;
        }
        return sum;
    }

    private struct BiquadSection
    {
        private double _b0, _b1, _b2, _a1, _a2;
        private double _z1, _z2;

        public void SetLowPass(double fc, double fs, double q)
        {
            double w0 = 2.0 * Math.PI * fc / fs;
            double cosW0 = Math.Cos(w0);
            double sinW0 = Math.Sin(w0);
            double alpha = sinW0 / (2.0 * q);

            double a0Inv = 1.0 / (1.0 + alpha);
            double b1 = (1.0 - cosW0) * a0Inv;
            _b0 = 0.5 * b1;
            _b1 = b1;
            _b2 = _b0;
            _a1 = (-2.0 * cosW0) * a0Inv;
            _a2 = (1.0 - alpha) * a0Inv;
        }

        public double Process(double x)
        {
            double y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }

        public void Reset()
        {
            _z1 = 0.0;
            _z2 = 0.0;
        }
    }
}

/// <summary>
/// Sigma-Delta Modulator topologies for PCM-to-DSD conversion.
/// </summary>
public enum SdmModulatorType
{
    Off,
    Dsd5,
    Asdm5,
    Dsd7,
    Asdm7,
    Asdm7Ec
}

/// <summary>
/// Standard DSD target rates (44.1 kHz family base values; 48 kHz family aligns automatically).
/// </summary>
public enum SdmRate
{
    Dsd64 = 2822400,
    Dsd128 = 5644800,
    Dsd256 = 11289600,
    Dsd512 = 22579200
}

/// <summary>
/// Real-time PCM-to-DSD Sigma-Delta Modulator supporting 5th/7th-order CRFB topologies,
/// HQPlayer-style EC bit-density/quantization-error compensation, cubic oversampling,
/// multi-core stereo processing, and native DSD / DoP Int32 output.
/// </summary>
public sealed class SdmModulator
{
    // Precomputed CRFB feedback (a) and resonator zero (g) coefficients
    private static readonly double[] Dsd5A = [0.000447303133, 0.006383481889, 0.044052989097, 0.214575515828, 0.524919994156];
    private static readonly double[] Dsd5G = [0.000570041269, 0.001719433443];

    private static readonly double[] Asdm5A = [0.000957816144, 0.01167831536, 0.067919298475, 0.286890171386, 0.584291457896];
    private static readonly double[] Asdm5G = [0.000696358873, 0.001825204348];

    private static readonly double[] Dsd7A = [2.377857e-06, 6.3478976e-05, 0.00086246768, 0.007811373021, 0.045624483578, 0.215238592846, 0.525116990293];
    private static readonly double[] Dsd7G = [0.000266868168, 0.001026745779, 0.001825204348];

    private static readonly double[] Asdm7A = [5.237569e-06, 0.000124690772, 0.001498345743, 0.012178187736, 0.062579757042, 0.26615168578, 0.56788770589];
    private static readonly double[] Asdm7G = [0.000309502811, 0.001108846274, 0.001879273083];

    private readonly ChannelState _chL = new();
    private readonly ChannelState _chR = new();

    private double[] _pcmBufL = [];
    private double[] _pcmBufR = [];
    private byte[] _dsdBufL = [];
    private byte[] _dsdBufR = [];
    private byte[] _dopDsdL = [];
    private byte[] _dopDsdR = [];

    private int _pcmRate = 44100;
    private SdmModulatorType _type = SdmModulatorType.Asdm7;
    private byte _dopMarker = 0x05;
    private bool _dopCarryValid;
    private byte _dopCarryL;
    private byte _dopCarryR;

    public int ActualDsdRate { get; private set; } = (int)SdmRate.Dsd64;
    public int DopSampleRate => ActualDsdRate / 16;
    public double GainDb { get; set; }

    public SdmModulator()
    {
        Configure(44100, SdmRate.Dsd64, SdmModulatorType.Asdm7);
    }

    public void Configure(int pcmRate, SdmRate targetRate, SdmModulatorType type)
    {
        if (pcmRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(pcmRate));

        _pcmRate = pcmRate;
        _type = type;

        // Always emit standard 44.1 kHz-family DSD (DoP 176.4/352.8/705.6/1411.2 kHz):
        // DoP v1.1 and USB DACs (e.g. Sony Audio) reject 48 kHz-family DoP rates (192 kHz) as "DSD 0 MHz".
        ActualDsdRate = (int)targetRate;

        double phaseStep = (double)pcmRate / ActualDsdRate;
        _chL.Configure(type, phaseStep);
        _chR.Configure(type, phaseStep);
        _dopMarker = 0x05;
        _dopCarryValid = false;
    }

    public int ProcessToNativeDsd(ReadOnlySpan<double> pcmInterleaved, Span<byte> dsdLeft, Span<byte> dsdRight, ClippingDetector? clip = null)
    {
        if (_type == SdmModulatorType.Off)
            return 0;

        int pcmFrames = pcmInterleaved.Length / 2;
        int maxBytes = Math.Min(dsdLeft.Length, dsdRight.Length);
        if (pcmFrames <= 0 || maxBytes <= 0)
            return 0;

        double gain = GainDb == 0.0 ? 1.0 : Math.Pow(10.0, GainDb / 20.0);
        double modGain = 0.5 * gain;

        EnsureChannelBuffers(pcmFrames, maxBytes);

        // Deinterleave, scale to [-0.5, +0.5], and report clipping overflows
        long clippedCount = 0;
        double localPeak = 0.0;
        for (int i = 0; i < pcmFrames; i++)
        {
            double l = pcmInterleaved[2 * i] * gain;
            double r = pcmInterleaved[2 * i + 1] * gain;

            if (clip != null)
            {
                double absL = Math.Abs(l);
                double absR = Math.Abs(r);
                if (absL > 1.0) clippedCount++;
                if (absR > 1.0) clippedCount++;
                if (absL > localPeak) localPeak = absL;
                if (absR > localPeak) localPeak = absR;
            }

            _pcmBufL[i] = Math.Clamp(pcmInterleaved[2 * i] * modGain, -0.5, 0.5);
            _pcmBufR[i] = Math.Clamp(pcmInterleaved[2 * i + 1] * modGain, -0.5, 0.5);
        }

        if (clip != null)
        {
            if (gain == 1.0)
            {
                clip.Inspect(pcmInterleaved.Slice(0, pcmFrames * 2));
            }
            else
            {
                if (clippedCount > 0)
                    clip.RecordClip(clippedCount);
                if (localPeak > 0.0 && localPeak <= 1.0)
                {
                    Span<double> peakSample = [localPeak];
                    clip.Inspect(peakSample);
                }
            }
        }

        // Run L/R synchronously on the real-time audio thread: avoids ThreadPool dispatch jitter
        // (especially on window-focus changes) and per-callback closure/Task GC allocations.
        int writtenL = _chL.Process(_pcmBufL.AsSpan(0, pcmFrames), _dsdBufL.AsSpan(0, maxBytes));
        int writtenR = _chR.Process(_pcmBufR.AsSpan(0, pcmFrames), _dsdBufR.AsSpan(0, maxBytes));

        int written = Math.Min(writtenL, writtenR);
        _dsdBufL.AsSpan(0, written).CopyTo(dsdLeft);
        _dsdBufR.AsSpan(0, written).CopyTo(dsdRight);
        return written;
    }

    public int ProcessToDopInt32(ReadOnlySpan<double> pcmInterleaved, Span<int> dopInterleaved, ClippingDetector? clip = null)
    {
        if (_type == SdmModulatorType.Off)
            return 0;

        int maxDopFrames = dopInterleaved.Length / 2;
        if (pcmInterleaved.Length < 2 || maxDopFrames <= 0)
            return 0;

        int maxDsdBytes = maxDopFrames * 2;
        if (_dopDsdL.Length < maxDsdBytes)
        {
            _dopDsdL = new byte[maxDsdBytes];
            _dopDsdR = new byte[maxDsdBytes];
        }

        int bytesPerCh = ProcessToNativeDsd(
            pcmInterleaved,
            _dopDsdL.AsSpan(0, maxDsdBytes),
            _dopDsdR.AsSpan(0, maxDsdBytes),
            clip);

        int outFrame = 0;
        int idx = 0;
        if (_dopCarryValid && bytesPerCh > 0 && outFrame < maxDopFrames)
        {
            int m = _dopMarker << 24;
            dopInterleaved[0] = m | (_dopCarryL << 16) | (_dopDsdL[0] << 8);
            dopInterleaved[1] = m | (_dopCarryR << 16) | (_dopDsdR[0] << 8);
            _dopMarker = _dopMarker == 0x05 ? (byte)0xFA : (byte)0x05;
            _dopCarryValid = false;
            outFrame = 1;
            idx = 1;
        }

        while (idx + 1 < bytesPerCh && outFrame < maxDopFrames)
        {
            int m = _dopMarker << 24;
            dopInterleaved[2 * outFrame] = m | (_dopDsdL[idx] << 16) | (_dopDsdL[idx + 1] << 8);
            dopInterleaved[2 * outFrame + 1] = m | (_dopDsdR[idx] << 16) | (_dopDsdR[idx + 1] << 8);
            _dopMarker = _dopMarker == 0x05 ? (byte)0xFA : (byte)0x05;
            idx += 2;
            outFrame++;
        }

        if (idx < bytesPerCh)
        {
            _dopCarryL = _dopDsdL[idx];
            _dopCarryR = _dopDsdR[idx];
            _dopCarryValid = true;
        }

        return outFrame * 2;
    }

    public void Reset()
    {
        _chL.Reset();
        _chR.Reset();
        _dopMarker = 0x05;
        _dopCarryValid = false;
    }

    private void EnsureChannelBuffers(int pcmFrames, int maxDsdBytes)
    {
        if (_pcmBufL.Length < pcmFrames)
        {
            _pcmBufL = new double[pcmFrames];
            _pcmBufR = new double[pcmFrames];
        }
        if (_dsdBufL.Length < maxDsdBytes)
        {
            _dsdBufL = new byte[maxDsdBytes];
            _dsdBufR = new byte[maxDsdBytes];
        }
    }

    private sealed class ChannelState
    {
        private const int EcWindowSize = 16;
        private const double IntegratorGuardLimit = 12.0;

        private readonly double[] _x = new double[7];
        private readonly double[] _ecWindow = new double[EcWindowSize];

        private double[] _a = Asdm7A;
        private double[] _g = Asdm7G;
        private int _order = 7;
        private bool _ecEnabled;
        private double _phaseStep;

        private double _s0, _s1, _s2, _s3;
        private double _phase;
        private double _y;
        private double _ecSum;
        private double _ecErrPrev;
        private int _ecIdx;
        private int _bitAcc;
        private int _bitCount;

        public void Configure(SdmModulatorType type, double phaseStep)
        {
            _phaseStep = phaseStep;
            _ecEnabled = type == SdmModulatorType.Asdm7Ec;

            switch (type)
            {
                case SdmModulatorType.Dsd5:
                    _order = 5; _a = Dsd5A; _g = Dsd5G;
                    break;
                case SdmModulatorType.Asdm5:
                    _order = 5; _a = Asdm5A; _g = Asdm5G;
                    break;
                case SdmModulatorType.Dsd7:
                    _order = 7; _a = Dsd7A; _g = Dsd7G;
                    break;
                case SdmModulatorType.Asdm7:
                case SdmModulatorType.Asdm7Ec:
                default:
                    _order = 7; _a = Asdm7A; _g = Asdm7G;
                    break;
            }

            Reset();
        }

        public int Process(ReadOnlySpan<double> pcmIn, Span<byte> dsdOut)
        {
            int bytesWritten = 0;
            int maxBytes = dsdOut.Length;
            double phaseStep = _phaseStep;
            int order = _order;
            double[] a = _a;
            double[] g = _g;
            bool ec = _ecEnabled;

            double x0 = _x[0], x1 = _x[1], x2 = _x[2], x3 = _x[3], x4 = _x[4], x5 = _x[5], x6 = _x[6];
            double a0 = a[0], a1 = a[1], a2 = a[2], a3 = a[3], a4 = a[4];
            double a5 = order == 7 ? a[5] : 0.0;
            double a6 = order == 7 ? a[6] : 0.0;
            double g0 = g[0], g1 = g[1];
            double g2 = order == 7 ? g[2] : 0.0;
            double[] ecWindow = _ecWindow;

            for (int n = 0; n < pcmIn.Length && bytesWritten < maxBytes; n++)
            {
                _s0 = _s1;
                _s1 = _s2;
                _s2 = _s3;
                _s3 = pcmIn[n];

                // Catmull-Rom 4-point cubic interpolation coefficients
                double c3 = -0.5 * _s0 + 1.5 * _s1 - 1.5 * _s2 + 0.5 * _s3;
                double c2 = _s0 - 2.5 * _s1 + 2.0 * _s2 - 0.5 * _s3;
                double c1 = -0.5 * _s0 + 0.5 * _s2;
                double c0 = _s1;

                while (_phase < 1.0 && bytesWritten < maxBytes)
                {
                    double t = _phase;
                    double u = ((c3 * t + c2) * t + c1) * t + c0;
                    _phase += phaseStep;

                    // CRFB loop: delaying stage 0 + LDI resonator pairs
                    double y = _y;
                    double x0Old = x0;
                    x0 = x0Old + a0 * (u - y);

                    double x2Old = x2;
                    x1 = x1 + x0Old - g0 * x2Old - a1 * y;
                    x2 = x2Old + x1 - a2 * y;

                    double x4Old = x4;
                    x3 = x3 + x2Old - g1 * x4Old - a3 * y;
                    x4 = x4Old + x3 - a4 * y;

                    double v;
                    if (order == 7)
                    {
                        double x6Old = x6;
                        x5 = x5 + x4Old - g2 * x6Old - a5 * y;
                        x6 = x6Old + x5 - a6 * y;
                        v = x6;
                    }
                    else
                    {
                        v = x4;
                    }

                    // Stability guard against integrator latch-up on extreme signals
                    if (!(v <= IntegratorGuardLimit && v >= -IntegratorGuardLimit))
                    {
                        x0 = double.IsFinite(x0) ? Math.Clamp(x0 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                        x1 = double.IsFinite(x1) ? Math.Clamp(x1 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                        x2 = double.IsFinite(x2) ? Math.Clamp(x2 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                        x3 = double.IsFinite(x3) ? Math.Clamp(x3 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                        x4 = double.IsFinite(x4) ? Math.Clamp(x4 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                        if (order == 7)
                        {
                            x5 = double.IsFinite(x5) ? Math.Clamp(x5 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                            x6 = double.IsFinite(x6) ? Math.Clamp(x6 * 0.5, -IntegratorGuardLimit, IntegratorGuardLimit) : 0.0;
                            v = x6;
                        }
                        else
                        {
                            v = x4;
                        }
                    }

                    double yNew;
                    if (ec)
                    {
                        double density = _ecSum * (1.0 / EcWindowSize);
                        double vCorr = v + 0.015 * _ecErrPrev - 0.008 * density * (1.0 - density * density);
                        yNew = vCorr >= 0.0 ? 1.0 : -1.0;
                        _ecErrPrev = yNew - v;
                        _ecSum -= ecWindow[_ecIdx];
                        ecWindow[_ecIdx] = yNew;
                        _ecSum += yNew;
                        _ecIdx = (_ecIdx + 1) & (EcWindowSize - 1);
                    }
                    else
                    {
                        yNew = v >= 0.0 ? 1.0 : -1.0;
                    }

                    _y = yNew;
                    _bitAcc = (_bitAcc << 1) | (yNew > 0.0 ? 1 : 0);
                    if (++_bitCount == 8)
                    {
                        dsdOut[bytesWritten++] = (byte)_bitAcc;
                        _bitAcc = 0;
                        _bitCount = 0;
                    }
                }

                if (_phase >= 1.0)
                    _phase -= 1.0;
            }

            _x[0] = x0; _x[1] = x1; _x[2] = x2; _x[3] = x3; _x[4] = x4; _x[5] = x5; _x[6] = x6;
            return bytesWritten;
        }

        public void Reset()
        {
            Array.Clear(_x);
            Array.Clear(_ecWindow);
            _s0 = _s1 = _s2 = _s3 = 0.0;
            _phase = 0.0;
            _y = 0.0;
            _ecSum = 0.0;
            _ecErrPrev = 0.0;
            _ecIdx = 0;
            _bitAcc = 0;
            _bitCount = 0;
        }
    }
}
