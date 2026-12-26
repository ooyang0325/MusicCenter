using System.Runtime.Intrinsics;


/// <summary>
/// Music Center's conversion of a decoded file to the analyser's 44.1 kHz, 16 bit (its OmgFsConvFilter, reimplemented):
/// a windowed sinc without dithering, of which the first two channels are kept. All coefficients are computed.
/// </summary>
sealed class RV
{
    Func<float,short> Q = To16; readonly int _channels, _up, _down, _half; readonly float _centre; readonly float[] _h;
    // Both channels of a frame side by side. _at is the newest frame of the next window, _phase its position between two frames.
    Vector128<double>[] _x = new Vector128<double>[1 << 14]; int _n, _at, _phase; short[] _out = [];

    /// <param name="eightBit">The original uses a slightly different filter for 8-bit files.</param>
    public RV(int from, int channels, bool eightBit = false, int to = 44100, double band0 = .95, float loss0 = 60, int shift = 0, Func<float,short>? q = null)
    {
        _channels = channels; if (from == to) { _h = []; return; }
        var g = 1; foreach (var p in new[] { 2, 3, 5, 7 }) while (from / g % p == 0 && to / g % p == 0) g *= p;
        (_up, _down) = (to / g, from / g);
        int nyquist = Math.Min(from, to) / 2, band = eightBit ? (int)(nyquist * .96) : (int)Math.Floor(nyquist * band0 + .5); var loss = eightBit ? 48f : loss0;
        _half = ((int)Math.Ceiling((loss - 7.95) * .06963788300835655 * from / (2 * nyquist - 2 * band)) + 1) / 2;
        var beta = loss < 50 ? (float)(Math.Pow(loss - 21.0, .4) * .5842 + (loss - 21.0) * .07886) : (float)((loss - 8.7) * .1102);
        static double I0(float x) { double s = 1, t = 1; for (var k = 1; k < 30; k++) { t = x * .5 / k * t; s += t * t; } return s; }
        // One table per phase, in the order the original adds them up; phase _up mirrors phase 0.
        var n = _up * _half; float size = n, i0 = (float)I0(beta); var fc = 2.0 * band / unchecked(from * _up); // overflows for odd rates above 48 kHz, as in the original
        _h = new float[n + _half];
        for (var i = 1; i <= n; i++)
        {
            var r = i / (double)size; var w = (float)(I0((float)(Math.Sqrt(1 - r * r) * beta)) / i0); var a = i * 3.14159265359;
            _h[((i - 1) % _up + 1) * _half + _half - 1 - (i - 1) / _up] = (float)(Math.Sin(a * fc) / a * w * _up);
        }
        _h.AsSpan(n, _half).CopyTo(_h);
        _centre = (float)(fc * _up); _n = 2 * _half; _at = 3 * _half + shift; Q = q ?? To16;
    }

    /// <summary>Interleaved samples in, 16-bit stereo out. An empty input ends the sound.</summary>
    public ReadOnlySpan<short> Process(ReadOnlySpan<float> s)
    {
        int frames = s.Length / _channels, w = 0, right = _channels > 1 ? 1 : 0;
        if (_h.Length == 0)
        {
            Room(2 * frames); for (var i = 0; i < frames; i++) { _out[w++] = Q(s[i * _channels]); _out[w++] = Q(s[i * _channels + right]); }
            return _out.AsSpan(0, w);
        }
        var add = s.Length == 0 ? _half : frames; var drop = Math.Min(_at - 2 * _half, _n);
        Array.Copy(_x, drop, _x, 0, _n - drop); _n -= drop; _at -= drop; if (_n + add > _x.Length) Array.Resize(ref _x, 2 * (_n + add));
        if (s.Length == 0) Array.Clear(_x, _n, add); else for (var i = 0; i < add; i++) _x[_n + i] = Vector128.Create((double)s[i * _channels], s[i * _channels + right]);
        _n += add; Room((int)((long)(add + 2) * _up / _down + 2) * 2);
        while (_at < _n)
        {
            var start = _at - 2 * _half + (_phase == 0 ? 0 : 1); var newer = _x.AsSpan(_at - _half + 1, _half); var older = _x.AsSpan(start, _half);
            var h = _h.AsSpan(_phase * _half, _half); var m = _h.AsSpan((_up - _phase) * _half, _half); var sum = Vector128<double>.Zero;
            for (var i = 0; i < h.Length; i++) sum = m[i] * newer[_half - 1 - i] + older[i] * h[i] + sum;
            if (_phase == 0) { var c = _x[_at - _half]; sum += Vector128.Create((double)(float)(c[0] * _centre), (float)(c[1] * _centre)); }
            _out[w++] = Q((float)sum[0]); _out[w++] = Q((float)sum[1]);
            _phase += _down; _at += _phase / _up; _phase %= _up;
        }
        return _out.AsSpan(0, w);
    }
    void Room(int n) { if (_out.Length < n) _out = new short[n]; }

    /// <summary>The original rounds down.</summary>
    static short To16(float v) => (short)Math.Clamp(MathF.Floor(v * 32768), -32768, 32767);
}
