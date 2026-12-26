using System.Numerics;
using System.Runtime.InteropServices;
namespace MusicCenter.Core;

/// <summary>PCM to 72 semitone band energies (6 octaves x 12), about 127 frames per second, in the original's 16-bit fixed point.</summary>
sealed class ToneFrontEnd
{
    const int Octaves = 6, Bands = 12, Skip = 292;
    readonly int _channels, _bits, _decim, _size; readonly double _step; readonly Action<ushort[]> _frame;
    readonly float[] _ring; readonly short[] _mono = new short[4096]; readonly int[] _w = new int[64];
    int _wr, _have, _toggle, _skip = Skip; double _rp, _sum; bool _started;
    readonly int[] _low = new int[256], _high = new int[256]; readonly int[][] _band = new int[Bands][];
    readonly Shift[] _in = new Shift[Octaves], _hi = new Shift[Octaves];
    readonly float[][] _acc = new float[Octaves][], _state = new float[Octaves][], _gain = new float[Octaves][];
    readonly int[] _count = new int[Octaves]; readonly Queue<ushort>[] _q = new Queue<ushort>[Octaves * Bands];
    readonly ushort[] _out = new ushort[Octaves * Bands], _held = new ushort[Bands];

    /// <summary>All-zero sample frames before the first sound.</summary>
    public int Lead { get; private set; }

    public ToneFrontEnd(int rate, int channels, int bits, ToneTables t, Action<ushort[]> frame)
    {
        if (channels is not (1 or 2) || rate is < 8000 or > 96000 || bits is not (16 or 24)) throw new ArgumentException("1 or 2 channels, 8 to 96 kHz, 16 or 24 bit");
        (_channels, _bits, _frame) = (channels, bits, frame);
        _step = rate / (7040 * Math.Pow(2, -1 + 5.0 / 24)); _decim = 1; while (_step >= 2) { _step *= .5; _decim *= 2; }
        _size = 16384 / _decim; _ring = new float[_size];
        for (var i = 0; i < 256; i++) { _low[i] = (short)(int)(t.Lp[i] * 32768); _high[i] = (i & 1) == 0 ? -_low[i] : _low[i]; }
        for (var k = 0; k < Bands; k++) { _band[k] = new int[47]; for (var i = 0; i < 47; i++) _band[k][i] = (short)(int)(Math.Sqrt(t.Gain[k]) * t.Band[k * 47 + i] * 32768); }
        int c = 1, b = 0; var delay = new int[Octaves]; for (var o = 5; o >= 0; o--) { c *= 2; b += 64 * c; delay[o] = 23 * c + b; }
        for (var o = 0; o < Octaves; o++)
        {
            _in[o] = new(256); _hi[o] = new(47); _acc[o] = new float[Bands]; _state[o] = new float[Bands]; _gain[o] = new float[Bands];
            for (var k = 0; k < Bands; k++)
            {
                _gain[o][k] = o < 2 ? (float)Math.Pow(2, k / 12.0 + o - 2) : 1;
                _q[o * Bands + k] = new(Enumerable.Repeat((ushort)0, (delay[0] - delay[o]) * 2 / 64));
            }
        }
    }

    /// <summary>Newest sample first, always contiguous.</summary>
    sealed class Shift(int n)
    {
        readonly int[] _x = new int[2 * n]; int _p;
        public void Push(int v) { _p = _p == 0 ? n - 1 : _p - 1; _x[_p] = _x[_p + n] = v; }
        /// <summary>The 32-bit sum may wrap, as in the original.</summary>
        public short Fir(int[] h)
        {
            var a = MemoryMarshal.Cast<int, Vector<int>>(h); var b = MemoryMarshal.Cast<int, Vector<int>>(_x.AsSpan(_p, n));
            var s = Vector<int>.Zero; for (var i = 0; i < a.Length; i++) s += a[i] * b[i];
            var r = Vector.Sum(s); for (var i = a.Length * Vector<int>.Count; i < n; i++) r += h[i] * _x[_p + i];
            return (short)(r >> 15);
        }
    }

    /// <summary>One input call of the original. Its size changes low bits of the result, see <see cref="ToneAnalyzer.CallBytes"/>.</summary>
    public void Feed(ReadOnlySpan<byte> pcm)
    {
        int width = _bits / 8, step = width * _channels, m = 0;
        for (var p = 0; p + step <= pcm.Length; p += step)
        {
            // 24-bit samples keep their upper two bytes.
            int l = (short)(pcm[p + width - 2] | pcm[p + width - 1] << 8), r = _channels == 1 ? l : (short)(pcm[p + 2 * width - 2] | pcm[p + 2 * width - 1] << 8);
            if (!_started) { if (l == 0 && r == 0) { Lead++; continue; } _started = true; }
            _mono[m++] = (short)(_channels == 1 ? l : l + r >> 1);
            if (m == _mono.Length) { Piece(m); m = 0; }
        }
        if (m > 0) Piece(m);
    }

    void Piece(int n)
    {
        for (var i = 0; i < n; i++)
        {
            _sum += _mono[i] / 32768f; if (++_have < _decim) continue;
            _ring[_wr] = (float)(_sum / _decim); if (++_wr == _size) _wr = 0; _have = 0; _sum = 0;
        }
        while (true)
        {
            var av = _wr - (int)_rp; if (av < 0) av += _size;
            if ((int)(av / _step) < 64) break;
            for (var j = 0; j < 64; j++)
            {
                // The last read of a group can touch a cell that is not written yet. The original does that too.
                var i = (int)_rp; var f = _rp - i; var y = (float)((1 - f) * _ring[i]);
                if (++i == _size) i = 0;
                y = (float)(f * _ring[i] + y); _w[j] = (short)(int)((double)y * 32768);
                _rp = _step + _rp; if (_rp >= _size) _rp -= _size;
            }
            Group();
        }
        for (var n0 = _toggle + 2 * _q[0].Count; n0 > 0; n0--) Pull();
    }

    void Group()
    {
        for (int o = Octaves - 1, len = 32; o >= 0; o--, len /= 2)
        {
            var per = o == 0 ? 1 : 1 << o - 1; var acc = _acc[o];
            for (var j = 0; j < len; j++)
            {
                _in[o].Push(_w[2 * j]); _hi[o].Push(_in[o].Fir(_high)); int lo = _in[o].Fir(_low); _in[o].Push(_w[2 * j + 1]); _w[j] = lo;
                for (var k = 0; k < Bands; k++) { var v = _hi[o].Fir(_band[k]) / 32768.0; acc[k] = (float)(acc[k] + v * v); }
                if (++_count[o] < per) continue;
                _count[o] = 0;
                for (var k = 0; k < Bands; k++)
                {
                    double a = _gain[o][k], e = (double)acc[k] / per * 262144 * a + (1 - a) * _state[o][k];
                    _state[o][k] = (float)e; acc[k] = 0; _q[o * Bands + k].Enqueue((ushort)Math.Min((int)e, 65535));
                }
            }
        }
    }

    void Pull()
    {
        for (var i = Bands; i < _out.Length; i++) _out[i] = _q[i].TryDequeue(out var v) ? v : (ushort)0;
        // The lowest octave has half the rate: every value is used twice.
        if (_toggle == 0) for (var k = 0; k < Bands; k++) _held[k] = _q[k].TryDequeue(out var v) ? v : (ushort)0;
        _held.CopyTo(_out, 0); _toggle ^= 1;
        if (_skip > 0) _skip--; else _frame(_out);
    }
}
