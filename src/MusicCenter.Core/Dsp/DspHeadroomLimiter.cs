namespace MusicCenter.Core;

/// <summary>
/// 64-bit floating-point headroom attenuation stage with click-free gain ramping.
/// </summary>
public sealed class HeadroomProcessor
{
    private const int RampFrames = 256;

    private bool _enabled = true;
    private double _gainDb = -3.0;

    private bool _initialized;
    private double _currentGain = 1.0;
    private double _rampTarget = 1.0;
    private double _rampStep;
    private int _rampFramesRemaining;

    public bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set => Volatile.Write(ref _enabled, value);
    }

    public double GainDb
    {
        get => Volatile.Read(ref _gainDb);
        set => Volatile.Write(ref _gainDb, Math.Clamp(value, -24.0, 0.0));
    }

    public void Process(Span<double> interleaved)
    {
        if (interleaved.IsEmpty)
            return;

        double targetGain = Volatile.Read(ref _enabled)
            ? Math.Pow(10.0, Volatile.Read(ref _gainDb) / 20.0)
            : 1.0;

        if (!_initialized)
        {
            _currentGain = targetGain;
            _rampTarget = targetGain;
            _rampFramesRemaining = 0;
            _initialized = true;
        }
        else if (targetGain != _rampTarget)
        {
            _rampTarget = targetGain;
            _rampStep = (targetGain - _currentGain) / RampFrames;
            _rampFramesRemaining = RampFrames;
        }

        if (_rampFramesRemaining == 0)
        {
            if (_currentGain == 1.0)
                return;

            double g = _currentGain;
            for (int i = 0; i < interleaved.Length; i++)
                interleaved[i] *= g;
            return;
        }

        int n = interleaved.Length;
        int idx = 0;
        while (idx + 1 < n)
        {
            if (_rampFramesRemaining > 0)
            {
                _currentGain += _rampStep;
                if (--_rampFramesRemaining == 0)
                    _currentGain = _rampTarget;
            }

            double g = _currentGain;
            interleaved[idx] *= g;
            interleaved[idx + 1] *= g;
            idx += 2;
        }

        if (idx < n)
        {
            if (_rampFramesRemaining > 0)
            {
                _currentGain += _rampStep;
                if (--_rampFramesRemaining == 0)
                    _currentGain = _rampTarget;
            }

            interleaved[idx] *= _currentGain;
        }
    }
}

/// <summary>
/// Thread-safe per-sample clipping and peak detector for 64-bit audio buffers.
/// </summary>
public sealed class ClippingDetector
{
    private const long RecentWindowMs = 2000;

    private long _totalClippedSamples;
    private long _peakBits = BitConverter.DoubleToInt64Bits(0.0);
    private long _lastClipTick = long.MinValue;

    public long TotalClippedSamples => Interlocked.Read(ref _totalClippedSamples);

    public double PeakLinear => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _peakBits));

    public double PeakDbfs
    {
        get
        {
            double peak = PeakLinear;
            return peak <= 0.0 ? double.NegativeInfinity : 20.0 * Math.Log10(peak);
        }
    }

    public bool ClippedRecently
    {
        get
        {
            if (Interlocked.Read(ref _totalClippedSamples) == 0)
                return false;

            long last = Volatile.Read(ref _lastClipTick);
            return last != long.MinValue && (Environment.TickCount64 - last) <= RecentWindowMs;
        }
    }

    public void Inspect(ReadOnlySpan<double> interleaved)
    {
        if (interleaved.IsEmpty)
            return;

        long clipped = 0;
        double localPeak = 0.0;

        for (int i = 0; i < interleaved.Length; i++)
        {
            double s = interleaved[i];
            double abs = Math.Abs(s);
            if (abs > 1.0)
                clipped++;
            if (abs > localPeak)
                localPeak = abs;
        }

        if (localPeak > 0.0)
            UpdatePeak(localPeak);

        if (clipped > 0)
        {
            Interlocked.Add(ref _totalClippedSamples, clipped);
            Volatile.Write(ref _lastClipTick, Environment.TickCount64);
        }
    }

    public void RecordClip(long count = 1)
    {
        if (count <= 0)
            return;

        Interlocked.Add(ref _totalClippedSamples, count);
        Volatile.Write(ref _lastClipTick, Environment.TickCount64);
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _totalClippedSamples, 0);
        Interlocked.Exchange(ref _peakBits, BitConverter.DoubleToInt64Bits(0.0));
        Volatile.Write(ref _lastClipTick, long.MinValue);
    }

    private void UpdatePeak(double candidate)
    {
        long currentBits = Interlocked.Read(ref _peakBits);
        while (candidate > BitConverter.Int64BitsToDouble(currentBits))
        {
            long nextBits = BitConverter.DoubleToInt64Bits(candidate);
            long prev = Interlocked.CompareExchange(ref _peakBits, nextBits, currentBits);
            if (prev == currentBits)
                break;
            currentBits = prev;
        }
    }
}

/// <summary>
/// 64-bit stereo-linked smooth envelope ramp limiter and declipper.
/// </summary>
public sealed class SmoothRampLimiter
{
    private bool _enabled = true;
    private double _thresholdDb = -0.1;
    private double _attackMs = 0.5;
    private double _releaseMs = 50.0;
    private int _sampleRate = 48000;

    private volatile bool _limitingActive;
    private double _currentGainReductionDb;
    private double _gain = 1.0;

    public bool Enabled
    {
        get => Volatile.Read(ref _enabled);
        set => Volatile.Write(ref _enabled, value);
    }

    public double ThresholdDb
    {
        get => Volatile.Read(ref _thresholdDb);
        set => Volatile.Write(ref _thresholdDb, Math.Clamp(value, -12.0, -0.01));
    }

    public double AttackMs
    {
        get => Volatile.Read(ref _attackMs);
        set => Volatile.Write(ref _attackMs, Math.Max(0.01, value));
    }

    public double ReleaseMs
    {
        get => Volatile.Read(ref _releaseMs);
        set => Volatile.Write(ref _releaseMs, Math.Max(0.1, value));
    }

    public bool LimitingActive => _limitingActive;

    public double CurrentGainReductionDb => Volatile.Read(ref _currentGainReductionDb);

    public void Configure(int sampleRate)
    {
        Volatile.Write(ref _sampleRate, Math.Max(1, sampleRate));
        _gain = 1.0;
        _limitingActive = false;
        Volatile.Write(ref _currentGainReductionDb, 0.0);
    }

    public bool Process(Span<double> interleaved)
    {
        if (interleaved.IsEmpty)
        {
            _limitingActive = false;
            Volatile.Write(ref _currentGainReductionDb, 0.0);
            return false;
        }

        if (!Volatile.Read(ref _enabled))
        {
            _gain = 1.0;
            _limitingActive = false;
            Volatile.Write(ref _currentGainReductionDb, 0.0);
            return false;
        }

        int sr = Volatile.Read(ref _sampleRate);
        double threshold = Math.Pow(10.0, Volatile.Read(ref _thresholdDb) / 20.0);
        double attackCoeff = Math.Exp(-1.0 / (Volatile.Read(ref _attackMs) * 0.001 * sr));
        double releaseCoeff = Math.Exp(-1.0 / (Volatile.Read(ref _releaseMs) * 0.001 * sr));

        bool engaged = false;
        double minGain = 1.0;
        int n = interleaved.Length;

        for (int i = 0; i < n; i += 2)
        {
            double l = interleaved[i];
            double r = i + 1 < n ? interleaved[i + 1] : l;

            double absL = double.IsFinite(l) ? Math.Abs(l) : 0.0;
            double absR = double.IsFinite(r) ? Math.Abs(r) : 0.0;
            double framePeak = Math.Max(absL, absR);

            double desiredGain = framePeak > threshold ? threshold / framePeak : 1.0;

            if (desiredGain < _gain)
            {
                _gain = desiredGain + (_gain - desiredGain) * attackCoeff;
                if (framePeak * _gain > 1.0)
                    _gain = 1.0 / framePeak;
            }
            else if (_gain < 1.0)
            {
                _gain = desiredGain + (_gain - desiredGain) * releaseCoeff;
                if (_gain > 0.9999999 && desiredGain == 1.0)
                    _gain = 1.0;
            }

            if (_gain < 1.0)
            {
                engaged = true;
                if (_gain < minGain)
                    minGain = _gain;

                interleaved[i] = l * _gain;
                if (i + 1 < n)
                    interleaved[i + 1] = r * _gain;
            }
        }

        _limitingActive = engaged;
        Volatile.Write(ref _currentGainReductionDb, engaged ? 20.0 * Math.Log10(minGain) : 0.0);
        return engaged;
    }
}
