namespace MusicCenter.Core;

/// <summary>
/// Real-time Dynamic Normalizer: tracks short-term RMS loudness and smoothly adjusts gain toward a target level
/// with soft-knee limiting so quiet tracks are brought up without clipping loud transients.
/// </summary>
public sealed class Normalizer
{
    readonly object _gate = new();
    volatile bool _enabled;
    int _rate;
    double _envSq = 0.04; // initial ~ -14 dBFS RMS
    double _gain = 1.0;

    const double TargetRms = 0.1778; // ~ -15 dBFS
    const double MinGain = 0.25, MaxGain = 3.5;

    public bool Enabled { get => _enabled; set => _enabled = value; }

    public void Configure(int rate)
    {
        lock (_gate) { _rate = rate; _envSq = 0.04; _gain = 1.0; }
    }

    public void Process(Span<float> interleaved)
    {
        if (!_enabled || interleaved.Length == 0) return;
        lock (_gate)
        {
            if (_rate <= 0) return;
            double atk = Math.Exp(-1.0 / (_rate * 0.4));
            double rel = Math.Exp(-1.0 / (_rate * 1.5));
            double gainSmooth = Math.Exp(-1.0 / (_rate * 0.25));

            for (var i = 0; i + 1 < interleaved.Length; i += 2)
            {
                float l = interleaved[i], r = interleaved[i + 1];
                double p = 0.5 * (l * (double)l + r * (double)r);
                double coeff = p > _envSq ? atk : rel;
                _envSq = coeff * _envSq + (1.0 - coeff) * p;

                double rms = Math.Sqrt(_envSq + 1e-9);
                double desired = rms > 1e-4 ? Math.Clamp(TargetRms / rms, MinGain, MaxGain) : 1.0;
                _gain = gainSmooth * _gain + (1.0 - gainSmooth) * desired;

                float g = (float)_gain;
                interleaved[i] = SoftLimit(l * g);
                interleaved[i + 1] = SoftLimit(r * g);
            }
        }
    }

    static float SoftLimit(float x)
    {
        float ax = MathF.Abs(x);
        if (ax <= 0.89f) return x;
        float excess = ax - 0.89f;
        float limited = 0.89f + 0.11f * MathF.Tanh(excess / 0.11f);
        return x >= 0 ? limited : -limited;
    }
}
