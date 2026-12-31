namespace MusicCenter.Core;

public enum LoudnessMode
{
    Off,
    DynamicRms,
    EbuR128Track,
    EbuR128Album
}

public readonly record struct EbuR128Result(double IntegratedLufs, double TruePeakDbfs, double TruePeakLinear);

/// <summary>
/// ITU-R BS.1770-4 / EBU R128 integrated loudness and 4x oversampled True Peak analyzer in 64-bit double.
/// </summary>
public sealed class EbuR128Analyzer
{
    private const int TruePeakTaps = 12;
    private const double TruePeakKaiserBeta = 6.0;
    private const double AbsoluteGateLufs = -70.0;
    private const double RelativeGateOffsetLu = -10.0;

    private static readonly double[][] TruePeakPhases = BuildTruePeakPhases();

    private int _sampleRate = 48000;
    private int _hopFrames = 4800;

    private Df1Biquad _stage1;
    private Df1Biquad _stage2;

    private readonly double[] _subBlockRing = new double[4];
    private int _subBlockIndex;
    private int _totalSubBlocks;
    private double _subBlockSumSq;
    private int _subBlockFrames;
    private double _totalSumSq;
    private long _totalFrames;
    private readonly List<double> _blockEnergies = [];

    private readonly double[] _tpRingL = new double[TruePeakTaps];
    private readonly double[] _tpRingR = new double[TruePeakTaps];
    private int _tpRingPos;
    private double _truePeak;

    public EbuR128Analyzer()
    {
        Configure(48000);
    }

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        _sampleRate = sampleRate;
        _hopFrames = Math.Max(1, (int)Math.Round(sampleRate * 0.1));

        // Stage 1: +4 dB high-shelf pre-filter at ~1681.97 Hz
        double k1 = Math.Tan(Math.PI * 1681.974450955533 / sampleRate);
        double vh = Math.Pow(10.0, 3.999843853973347 / 20.0);
        double vb = Math.Pow(vh, 0.4996667741545416);
        const double q1 = 0.7071752369554196;
        double a0_1 = 1.0 + k1 / q1 + k1 * k1;
        _stage1 = new Df1Biquad
        {
            B0 = (vh + vb * k1 / q1 + k1 * k1) / a0_1,
            B1 = 2.0 * (k1 * k1 - vh) / a0_1,
            B2 = (vh - vb * k1 / q1 + k1 * k1) / a0_1,
            A1 = 2.0 * (k1 * k1 - 1.0) / a0_1,
            A2 = (1.0 - k1 / q1 + k1 * k1) / a0_1
        };

        // Stage 2: RLB high-pass filter at ~38.135 Hz
        double k2 = Math.Tan(Math.PI * 38.13547087602444 / sampleRate);
        const double q2 = 0.5003270373238773;
        double a0_2 = 1.0 + k2 / q2 + k2 * k2;
        _stage2 = new Df1Biquad
        {
            B0 = 1.0 / a0_2,
            B1 = -2.0 / a0_2,
            B2 = 1.0 / a0_2,
            A1 = 2.0 * (k2 * k2 - 1.0) / a0_2,
            A2 = (1.0 - k2 / q2 + k2 * k2) / a0_2
        };

        Reset();
    }

    public void Reset()
    {
        _stage1.Reset();
        _stage2.Reset();
        Array.Clear(_subBlockRing);
        _subBlockIndex = 0;
        _totalSubBlocks = 0;
        _subBlockSumSq = 0.0;
        _subBlockFrames = 0;
        _totalSumSq = 0.0;
        _totalFrames = 0;
        _blockEnergies.Clear();
        Array.Clear(_tpRingL);
        Array.Clear(_tpRingR);
        _tpRingPos = 0;
        _truePeak = 0.0;
    }

    public void Feed(ReadOnlySpan<float> interleaved)
    {
        for (int i = 0; i + 1 < interleaved.Length; i += 2)
            ProcessFrame(interleaved[i], interleaved[i + 1]);
    }

    public void Feed(ReadOnlySpan<double> interleaved)
    {
        for (int i = 0; i + 1 < interleaved.Length; i += 2)
            ProcessFrame(interleaved[i], interleaved[i + 1]);
    }

    public EbuR128Result Finish()
    {
        double truePeakDbfs = _truePeak <= 0.0 ? double.NegativeInfinity : 20.0 * Math.Log10(_truePeak);

        if (_blockEnergies.Count == 0)
        {
            if (_totalFrames == 0 || _totalSumSq <= 0.0)
                return new EbuR128Result(double.NegativeInfinity, truePeakDbfs, _truePeak);

            double shortEnergy = _totalSumSq / _totalFrames;
            double shortLufs = -0.691 + 10.0 * Math.Log10(shortEnergy);
            return shortLufs < AbsoluteGateLufs
                ? new EbuR128Result(double.NegativeInfinity, truePeakDbfs, _truePeak)
                : new EbuR128Result(shortLufs, truePeakDbfs, _truePeak);
        }

        double absThreshold = Math.Pow(10.0, (AbsoluteGateLufs + 0.691) / 10.0);
        double absSum = 0.0;
        int absCount = 0;
        for (int i = 0; i < _blockEnergies.Count; i++)
        {
            double e = _blockEnergies[i];
            if (e >= absThreshold)
            {
                absSum += e;
                absCount++;
            }
        }

        if (absCount == 0)
            return new EbuR128Result(double.NegativeInfinity, truePeakDbfs, _truePeak);

        double ungatedMean = absSum / absCount;
        double relThreshold = ungatedMean * Math.Pow(10.0, RelativeGateOffsetLu / 10.0);

        double relSum = 0.0;
        int relCount = 0;
        for (int i = 0; i < _blockEnergies.Count; i++)
        {
            double e = _blockEnergies[i];
            if (e >= absThreshold && e >= relThreshold)
            {
                relSum += e;
                relCount++;
            }
        }

        if (relCount == 0)
            return new EbuR128Result(double.NegativeInfinity, truePeakDbfs, _truePeak);

        double integratedLufs = -0.691 + 10.0 * Math.Log10(relSum / relCount);
        return new EbuR128Result(integratedLufs, truePeakDbfs, _truePeak);
    }

    public static EbuR128Result? AnalyzeFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            using var source = AudioSource.Open(path, null, 192000);
            var analyzer = new EbuR128Analyzer();
            analyzer.Configure(source.Rate);

            var buffer = new float[8192];
            while (true)
            {
                int read = source.Read(buffer);
                if (read <= 0)
                    break;
                analyzer.Feed(buffer.AsSpan(0, read));
            }

            return analyzer.Finish();
        }
        catch
        {
            return null;
        }
    }

    public static double ComputeReplayGainLinear(double integratedLufs, double truePeakLinear, double targetLufs = -14.0, bool preventClipping = true)
    {
        if (!double.IsFinite(integratedLufs))
            return 1.0;

        double gainDb = Math.Clamp(targetLufs - integratedLufs, -24.0, 18.0);
        double gain = Math.Pow(10.0, gainDb / 20.0);

        if (preventClipping && double.IsFinite(truePeakLinear) && truePeakLinear > 0.0)
        {
            double maxTruePeak = Math.Pow(10.0, -1.0 / 20.0);
            double maxGain = maxTruePeak / truePeakLinear;
            if (gain > maxGain)
                gain = maxGain;
        }

        return gain;
    }

    private void ProcessFrame(double l, double r)
    {
        UpdateTruePeak(l, r);

        double kl = _stage2.ProcessLeft(_stage1.ProcessLeft(l));
        double kr = _stage2.ProcessRight(_stage1.ProcessRight(r));
        double frameEnergy = 0.5 * (kl * kl + kr * kr);

        _subBlockSumSq += frameEnergy;
        _subBlockFrames++;
        _totalSumSq += frameEnergy;
        _totalFrames++;

        if (_subBlockFrames >= _hopFrames)
        {
            double subEnergy = _subBlockSumSq / _subBlockFrames;
            _subBlockSumSq = 0.0;
            _subBlockFrames = 0;

            _subBlockRing[_subBlockIndex] = subEnergy;
            _subBlockIndex = (_subBlockIndex + 1) & 3;
            _totalSubBlocks++;

            if (_totalSubBlocks >= 4)
            {
                double blockEnergy = 0.25 * (_subBlockRing[0] + _subBlockRing[1] + _subBlockRing[2] + _subBlockRing[3]);
                _blockEnergies.Add(blockEnergy);
            }
        }
    }

    private void UpdateTruePeak(double l, double r)
    {
        _tpRingL[_tpRingPos] = l;
        _tpRingR[_tpRingPos] = r;
        int pos = _tpRingPos;
        _tpRingPos = (pos + 1) % TruePeakTaps;

        double absL = Math.Abs(l);
        if (absL > _truePeak) _truePeak = absL;
        double absR = Math.Abs(r);
        if (absR > _truePeak) _truePeak = absR;

        for (int p = 0; p < TruePeakPhases.Length; p++)
        {
            double[] h = TruePeakPhases[p];
            double accL = 0.0;
            double accR = 0.0;
            int idx = pos;
            for (int k = 0; k < TruePeakTaps; k++)
            {
                double coeff = h[k];
                accL += coeff * _tpRingL[idx];
                accR += coeff * _tpRingR[idx];
                idx = idx == 0 ? TruePeakTaps - 1 : idx - 1;
            }

            double tpL = Math.Abs(accL);
            if (tpL > _truePeak) _truePeak = tpL;
            double tpR = Math.Abs(accR);
            if (tpR > _truePeak) _truePeak = tpR;
        }
    }

    private static double[][] BuildTruePeakPhases()
    {
        double i0Beta = BesselI0(TruePeakKaiserBeta);
        double halfWidth = TruePeakTaps * 0.5;
        var phases = new double[3][];

        for (int p = 1; p <= 3; p++)
        {
            double frac = p * 0.25;
            var h = new double[TruePeakTaps];
            double sum = 0.0;
            for (int k = 0; k < TruePeakTaps; k++)
            {
                double t = (k - (TruePeakTaps / 2 - 1)) - frac;
                double u = t / halfWidth;
                double w = Math.Abs(u) < 1.0
                    ? BesselI0(TruePeakKaiserBeta * Math.Sqrt(1.0 - u * u)) / i0Beta
                    : 0.0;
                double sinc = Math.Abs(t) < 1e-12 ? 1.0 : Math.Sin(Math.PI * t) / (Math.PI * t);
                h[k] = sinc * w;
                sum += h[k];
            }

            for (int k = 0; k < TruePeakTaps; k++)
                h[k] /= sum;

            phases[p - 1] = h;
        }

        return phases;
    }

    private static double BesselI0(double x)
    {
        double sum = 1.0;
        double term = 1.0;
        double y = 0.25 * x * x;
        for (int k = 1; k < 32; k++)
        {
            term *= y / (k * k);
            sum += term;
            if (term < 1e-16 * sum)
                break;
        }
        return sum;
    }
}

/// <summary>
/// ISO 226 equal-loudness contour adaptive volume compensation in 64-bit double.
/// </summary>
public sealed class Iso226AdaptiveLoudness
{
    private const double BassShelfHz = 80.0;
    private const double TrebleShelfHz = 10000.0;
    private const double GainUpdateThresholdDb = 0.05;

    private double _bassSteepness = 1.0;
    private double _trebleSteepness = 1.0;
    private double _maxBoostDb = 12.0;
    private double _minLevelDb = -40.0;

    private int _sampleRate;
    private bool _trebleDisabled;
    private double _appliedBassDb;
    private double _appliedTrebleDb;
    private Df1Biquad _bassFilter;
    private Df1Biquad _trebleFilter;

    public bool Enabled { get; set; }
    public double ReferenceVolumeDb { get; set; }

    public double BassSteepness
    {
        get => _bassSteepness;
        set => _bassSteepness = Math.Clamp(value, 0.0, 2.0);
    }

    public double TrebleSteepness
    {
        get => _trebleSteepness;
        set => _trebleSteepness = Math.Clamp(value, 0.0, 2.0);
    }

    public double MaxBoostDb
    {
        get => _maxBoostDb;
        set => _maxBoostDb = Math.Clamp(value, 0.0, 18.0);
    }

    public double MinLevelDb
    {
        get => _minLevelDb;
        set => _minLevelDb = Math.Clamp(value, -60.0, -6.0);
    }

    public bool DisabledByNyquist { get; private set; }

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        _sampleRate = sampleRate;
        double nyquistLimit = 0.45 * sampleRate;
        DisabledByNyquist = BassShelfHz >= nyquistLimit;
        _trebleDisabled = DisabledByNyquist || TrebleShelfHz >= nyquistLimit;
        Reset();
    }

    public void Reset()
    {
        _bassFilter.Reset();
        _trebleFilter.Reset();
        _appliedBassDb = 0.0;
        _appliedTrebleDb = 0.0;
        SetIdentity(ref _bassFilter);
        SetIdentity(ref _trebleFilter);
    }

    public void Process(Span<double> interleaved, double currentVolumeLinear)
    {
        if (!Enabled || DisabledByNyquist || _sampleRate <= 0 || interleaved.IsEmpty)
            return;

        double volDb = 20.0 * Math.Log10(Math.Max(currentVolumeLinear, 1e-4));
        double targetBassDb = 0.0;
        double targetTrebleDb = 0.0;

        if (volDb < ReferenceVolumeDb - 0.5)
        {
            double effectiveVolDb = Math.Max(volDb, _minLevelDb);
            double drop = Math.Max(0.0, ReferenceVolumeDb - effectiveVolDb);
            targetBassDb = Math.Min(0.35 * drop * _bassSteepness, _maxBoostDb);
            if (!_trebleDisabled)
                targetTrebleDb = Math.Min(0.14 * drop * _trebleSteepness, _maxBoostDb * 0.5);
        }

        if (targetBassDb == 0.0 && targetTrebleDb == 0.0 && _appliedBassDb == 0.0 && _appliedTrebleDb == 0.0)
            return;

        if ((targetBassDb == 0.0 && _appliedBassDb != 0.0) || Math.Abs(targetBassDb - _appliedBassDb) > GainUpdateThresholdDb)
        {
            _appliedBassDb = targetBassDb;
            if (targetBassDb <= 0.0)
                SetIdentity(ref _bassFilter);
            else
                SetLowShelf(ref _bassFilter, BassShelfHz, targetBassDb, _sampleRate);
        }

        if (!_trebleDisabled && ((targetTrebleDb == 0.0 && _appliedTrebleDb != 0.0) || Math.Abs(targetTrebleDb - _appliedTrebleDb) > GainUpdateThresholdDb))
        {
            _appliedTrebleDb = targetTrebleDb;
            if (targetTrebleDb <= 0.0)
                SetIdentity(ref _trebleFilter);
            else
                SetHighShelf(ref _trebleFilter, TrebleShelfHz, targetTrebleDb, _sampleRate);
        }

        bool runBass = _appliedBassDb > 0.0;
        bool runTreble = !_trebleDisabled && _appliedTrebleDb > 0.0;
        if (!runBass && !runTreble)
            return;

        for (int i = 0; i + 1 < interleaved.Length; i += 2)
        {
            double l = interleaved[i];
            double r = interleaved[i + 1];

            if (runBass)
            {
                l = _bassFilter.ProcessLeft(l);
                r = _bassFilter.ProcessRight(r);
            }

            if (runTreble)
            {
                l = _trebleFilter.ProcessLeft(l);
                r = _trebleFilter.ProcessRight(r);
            }

            interleaved[i] = l;
            interleaved[i + 1] = r;
        }
    }

    private static void SetIdentity(ref Df1Biquad bq)
    {
        bq.B0 = 1.0;
        bq.B1 = 0.0;
        bq.B2 = 0.0;
        bq.A1 = 0.0;
        bq.A2 = 0.0;
    }

    private static void SetLowShelf(ref Df1Biquad bq, double freq, double gainDb, int sampleRate)
    {
        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * freq / sampleRate;
        double cosW0 = Math.Cos(w0);
        double sinW0 = Math.Sin(w0);
        double alpha = sinW0 / Math.Sqrt(2.0);
        double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

        double a0 = (a + 1.0) + (a - 1.0) * cosW0 + twoSqrtAAlpha;
        bq.B0 = a * ((a + 1.0) - (a - 1.0) * cosW0 + twoSqrtAAlpha) / a0;
        bq.B1 = 2.0 * a * ((a - 1.0) - (a + 1.0) * cosW0) / a0;
        bq.B2 = a * ((a + 1.0) - (a - 1.0) * cosW0 - twoSqrtAAlpha) / a0;
        bq.A1 = -2.0 * ((a - 1.0) + (a + 1.0) * cosW0) / a0;
        bq.A2 = ((a + 1.0) + (a - 1.0) * cosW0 - twoSqrtAAlpha) / a0;
    }

    private static void SetHighShelf(ref Df1Biquad bq, double freq, double gainDb, int sampleRate)
    {
        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * freq / sampleRate;
        double cosW0 = Math.Cos(w0);
        double sinW0 = Math.Sin(w0);
        double alpha = sinW0 / Math.Sqrt(2.0);
        double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

        double a0 = (a + 1.0) - (a - 1.0) * cosW0 + twoSqrtAAlpha;
        bq.B0 = a * ((a + 1.0) + (a - 1.0) * cosW0 + twoSqrtAAlpha) / a0;
        bq.B1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cosW0) / a0;
        bq.B2 = a * ((a + 1.0) + (a - 1.0) * cosW0 - twoSqrtAAlpha) / a0;
        bq.A1 = 2.0 * ((a - 1.0) - (a + 1.0) * cosW0) / a0;
        bq.A2 = ((a + 1.0) - (a - 1.0) * cosW0 - twoSqrtAAlpha) / a0;
    }
}
