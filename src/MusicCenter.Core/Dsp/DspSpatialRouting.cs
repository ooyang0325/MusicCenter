namespace MusicCenter.Core;

public enum CrossfeedPreset
{
    Off,
    Default,
    ChuMoy,
    JanMeier,
    Custom
}

/// <summary>
/// 64-bit Bauer Stereophonic-to-Binaural (BS2B) headphone crossfeed filter.
/// </summary>
public sealed class Bs2bCrossfeed
{
    private readonly object _gate = new();

    private int _sampleRate = 44100;
    private CrossfeedPreset _preset = CrossfeedPreset.Off;
    private int _fcut = 700;
    private double _feedDb = 4.5;

    private double _a0Lo;
    private double _b1Lo;
    private double _a0Hi = 1.0;
    private double _a1Hi;
    private double _b1Hi;

    private double _x1L;
    private double _x1R;
    private double _yLoL;
    private double _yLoR;
    private double _yHiL;
    private double _yHiR;

    public Bs2bCrossfeed()
    {
        UpdateCoefficients();
    }

    public CrossfeedPreset Preset { get { lock (_gate) return _preset; } }
    public int CutoffHz { get { lock (_gate) return _fcut; } }
    public double FeedDb { get { lock (_gate) return _feedDb; } }
    public int SampleRate { get { lock (_gate) return _sampleRate; } }

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        lock (_gate)
        {
            _sampleRate = sampleRate;
            UpdateCoefficients();
            ResetState();
        }
    }

    public void Set(CrossfeedPreset preset, int customFcut = 700, double customFeedDb = 4.5)
    {
        lock (_gate)
        {
            _preset = preset;
            switch (preset)
            {
                case CrossfeedPreset.Default:
                    _fcut = 700;
                    _feedDb = 4.5;
                    break;
                case CrossfeedPreset.ChuMoy:
                    _fcut = 700;
                    _feedDb = 6.0;
                    break;
                case CrossfeedPreset.JanMeier:
                    _fcut = 650;
                    _feedDb = 9.5;
                    break;
                case CrossfeedPreset.Custom:
                    _fcut = Math.Clamp(customFcut, 300, 2000);
                    _feedDb = Math.Clamp(customFeedDb, 1.0, 15.0);
                    break;
                case CrossfeedPreset.Off:
                default:
                    _fcut = Math.Clamp(customFcut, 300, 2000);
                    _feedDb = Math.Clamp(customFeedDb, 1.0, 15.0);
                    break;
            }
            UpdateCoefficients();
        }
    }

    public void Reset()
    {
        lock (_gate) ResetState();
    }

    public void Process(Span<double> interleaved)
    {
        if (interleaved.Length < 2) return;

        lock (_gate)
        {
            if (_preset == CrossfeedPreset.Off) return;

            double a0Lo = _a0Lo;
            double b1Lo = _b1Lo;
            double a0Hi = _a0Hi;
            double a1Hi = _a1Hi;
            double b1Hi = _b1Hi;

            double x1L = _x1L;
            double x1R = _x1R;
            double yLoL = _yLoL;
            double yLoR = _yLoR;
            double yHiL = _yHiL;
            double yHiR = _yHiR;

            for (int i = 0; i + 1 < interleaved.Length; i += 2)
            {
                double inL = interleaved[i];
                double inR = interleaved[i + 1];

                yLoL = a0Lo * inL + b1Lo * yLoL;
                yLoR = a0Lo * inR + b1Lo * yLoR;

                yHiL = a0Hi * inL + a1Hi * x1L + b1Hi * yHiL;
                yHiR = a0Hi * inR + a1Hi * x1R + b1Hi * yHiR;

                x1L = inL;
                x1R = inR;

                interleaved[i] = yHiL + yLoR;
                interleaved[i + 1] = yHiR + yLoL;
            }

            _x1L = x1L;
            _x1R = x1R;
            _yLoL = yLoL;
            _yLoR = yLoR;
            _yHiL = yHiL;
            _yHiR = yHiR;
        }
    }

    private void UpdateCoefficients()
    {
        double gLoRaw = Math.Pow(10.0, -_feedDb / 20.0);
        double norm = 1.0 / (1.0 + gLoRaw);
        double gLo = gLoRaw * norm;

        double b1 = Math.Exp(-2.0 * Math.PI * _fcut / _sampleRate);
        _b1Lo = b1;
        _a0Lo = gLo * (1.0 - b1);

        _b1Hi = b1;
        _a0Hi = 1.0 - _a0Lo;
        _a1Hi = -b1;
    }

    private void ResetState()
    {
        _x1L = 0;
        _x1R = 0;
        _yLoL = 0;
        _yLoR = 0;
        _yHiL = 0;
        _yHiR = 0;
    }
}

/// <summary>
/// 64-bit speaker setup processor: 2x2 routing matrix, per-channel gain and phase inversion,
/// and distance-based delay compensation.
/// </summary>
public sealed class SpeakerSetupProcessor
{
    private const double SpeedOfSoundCmPerSec = 34300.0;

    private readonly object _gate = new();

    private int _sampleRate = 48000;
    private bool _enabled = true;

    private double _mixLL = 1.0;
    private double _mixRL;
    private double _mixLR;
    private double _mixRR = 1.0;

    private double _leftGainDb;
    private double _rightGainDb;
    private bool _invertLeft;
    private bool _invertRight;

    private double _leftDistanceCm;
    private double _rightDistanceCm;

    private int _leftDelaySamples;
    private int _rightDelaySamples;
    private double[] _delayBufL = [];
    private double[] _delayBufR = [];
    private int _writeIdxL;
    private int _writeIdxR;

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set { lock (_gate) _enabled = value; }
    }

    public double MixLL
    {
        get { lock (_gate) return _mixLL; }
        set { lock (_gate) _mixLL = value; }
    }

    public double MixRL
    {
        get { lock (_gate) return _mixRL; }
        set { lock (_gate) _mixRL = value; }
    }

    public double MixLR
    {
        get { lock (_gate) return _mixLR; }
        set { lock (_gate) _mixLR = value; }
    }

    public double MixRR
    {
        get { lock (_gate) return _mixRR; }
        set { lock (_gate) _mixRR = value; }
    }

    public double LeftGainDb
    {
        get { lock (_gate) return _leftGainDb; }
        set { lock (_gate) _leftGainDb = Math.Clamp(value, -30.0, 12.0); }
    }

    public double RightGainDb
    {
        get { lock (_gate) return _rightGainDb; }
        set { lock (_gate) _rightGainDb = Math.Clamp(value, -30.0, 12.0); }
    }

    public bool InvertLeft
    {
        get { lock (_gate) return _invertLeft; }
        set { lock (_gate) _invertLeft = value; }
    }

    public bool InvertRight
    {
        get { lock (_gate) return _invertRight; }
        set { lock (_gate) _invertRight = value; }
    }

    public double LeftDistanceCm
    {
        get { lock (_gate) return _leftDistanceCm; }
        set
        {
            lock (_gate)
            {
                _leftDistanceCm = Math.Clamp(value, 0.0, 2000.0);
                UpdateDelays();
            }
        }
    }

    public double RightDistanceCm
    {
        get { lock (_gate) return _rightDistanceCm; }
        set
        {
            lock (_gate)
            {
                _rightDistanceCm = Math.Clamp(value, 0.0, 2000.0);
                UpdateDelays();
            }
        }
    }

    public int LeftDelaySamples { get { lock (_gate) return _leftDelaySamples; } }
    public int RightDelaySamples { get { lock (_gate) return _rightDelaySamples; } }

    public void Configure(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        lock (_gate)
        {
            _sampleRate = sampleRate;
            UpdateDelays();
            ResetBuffers();
        }
    }

    public void Reset()
    {
        lock (_gate) ResetBuffers();
    }

    public void Process(Span<double> interleaved)
    {
        if (interleaved.Length < 2) return;

        lock (_gate)
        {
            if (!_enabled) return;

            double mixLL = _mixLL;
            double mixRL = _mixRL;
            double mixLR = _mixLR;
            double mixRR = _mixRR;

            double gainL = Math.Pow(10.0, _leftGainDb / 20.0) * (_invertLeft ? -1.0 : 1.0);
            double gainR = Math.Pow(10.0, _rightGainDb / 20.0) * (_invertRight ? -1.0 : 1.0);

            int dL = _leftDelaySamples;
            int dR = _rightDelaySamples;
            double[] bufL = _delayBufL;
            double[] bufR = _delayBufR;
            int lenL = bufL.Length;
            int lenR = bufR.Length;
            int wL = _writeIdxL;
            int wR = _writeIdxR;

            for (int i = 0; i + 1 < interleaved.Length; i += 2)
            {
                double inL = interleaved[i];
                double inR = interleaved[i + 1];

                double outL = (mixLL * inL + mixRL * inR) * gainL;
                double outR = (mixLR * inL + mixRR * inR) * gainR;

                if (dL > 0)
                {
                    bufL[wL] = outL;
                    int rL = wL - dL;
                    if (rL < 0) rL += lenL;
                    outL = bufL[rL];
                    if (++wL >= lenL) wL = 0;
                }

                if (dR > 0)
                {
                    bufR[wR] = outR;
                    int rR = wR - dR;
                    if (rR < 0) rR += lenR;
                    outR = bufR[rR];
                    if (++wR >= lenR) wR = 0;
                }

                interleaved[i] = outL;
                interleaved[i + 1] = outR;
            }

            _writeIdxL = wL;
            _writeIdxR = wR;
        }
    }

    private void UpdateDelays()
    {
        double maxDist = Math.Max(_leftDistanceCm, _rightDistanceCm);
        _leftDelaySamples = (int)Math.Round((maxDist - _leftDistanceCm) / SpeedOfSoundCmPerSec * _sampleRate);
        _rightDelaySamples = (int)Math.Round((maxDist - _rightDistanceCm) / SpeedOfSoundCmPerSec * _sampleRate);

        int needL = _leftDelaySamples > 0 ? _leftDelaySamples + 1 : 0;
        if (needL > _delayBufL.Length)
        {
            _delayBufL = new double[needL];
            _writeIdxL = 0;
        }

        int needR = _rightDelaySamples > 0 ? _rightDelaySamples + 1 : 0;
        if (needR > _delayBufR.Length)
        {
            _delayBufR = new double[needR];
            _writeIdxR = 0;
        }
    }

    private void ResetBuffers()
    {
        if (_delayBufL.Length > 0) Array.Clear(_delayBufL);
        if (_delayBufR.Length > 0) Array.Clear(_delayBufR);
        _writeIdxL = 0;
        _writeIdxR = 0;
    }
}
