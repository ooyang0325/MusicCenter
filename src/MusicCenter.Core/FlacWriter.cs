using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
namespace MusicCenter.Core;

/// <summary>Stereo 16/24-bit FLAC encoder (fixed predictors, partitioned Rice). The bundled codec only writes 16-bit without a length.</summary>
public sealed class FlacWriter : IDisposable
{
    const int Block = 4096;
    readonly Stream _s; readonly int _rate, _bits; readonly MD5 _md5 = MD5.Create();
    readonly int[][] _in = [new int[Block], new int[Block]]; int _n; uint _frame; long _total; int _minF = int.MaxValue, _maxF;
    byte[] _o = new byte[Block * 10]; int _op; ulong _acc; int _ab;

    public FlacWriter(Stream seekable, int rate, int bits) { _s = seekable; _rate = rate; _bits = bits; _s.Write("fLaC"u8); _s.Write(new byte[38]); }

    public void Write(ReadOnlySpan<float> stereo)
    {
        float scale = 1 << (_bits - 1); int max = (1 << (_bits - 1)) - 1;
        for (var i = 0; i + 1 < stereo.Length; i += 2)
        {
            for (var c = 0; c < 2; c++) _in[c][_n] = (int)Math.Clamp(Math.Round((double)stereo[i + c] * scale), -max - 1, max);
            if (++_n == Block) Flush();
        }
    }

    void Flush()
    {
        if (_n == 0) return;
        int n = _n, by = _bits / 8; var raw = new byte[n * 2 * by];
        for (int i = 0, p = 0; i < n; i++) for (var c = 0; c < 2; c++) { var v = _in[c][i]; for (var b = 0; b < by; b++) raw[p++] = (byte)(v >> (8 * b)); }
        _md5.TransformBlock(raw, 0, raw.Length, null, 0);

        int[] l = _in[0], r = _in[1], m = new int[n], s = new int[n];
        for (var i = 0; i < n; i++) { m[i] = (l[i] + r[i]) >> 1; s[i] = l[i] - r[i]; }
        var L = Plan(l, n, _bits); var R = Plan(r, n, _bits); var M = Plan(m, n, _bits); var S = Plan(s, n, _bits + 1);
        var opts = new[] { (1, L, R), (8, L, S), (9, S, R), (10, M, S) }; var (mode, a, z) = opts.MinBy(x => x.Item2.Cost + x.Item3.Cost);

        _op = 0; _acc = 0; _ab = 0;
        Put(0xFFF8, 16); Put(n == Block ? 12u : 7u, 4);
        Put(_rate switch { 88200 => 1u, 176400 => 2, 192000 => 3, 8000 => 4, 16000 => 5, 22050 => 6, 24000 => 7, 32000 => 8, 44100 => 9, 48000 => 10, 96000 => 11, _ => 0 }, 4);
        Put((uint)mode, 4); Put(_bits == 16 ? 4u : 6u, 3); Put(0, 1); Utf8(_frame++);
        if (n != Block) Put((uint)(n - 1), 16);
        Put(Crc8(_o.AsSpan(0, _op)), 8);
        Emit(a, n); Emit(z, n);
        if (_ab > 0) Put(0, 8 - _ab);
        Put(Crc16(_o.AsSpan(0, _op)), 16);
        _s.Write(_o, 0, _op); _minF = Math.Min(_minF, _op); _maxF = Math.Max(_maxF, _op); _total += n; _n = 0;
    }

    sealed record Sub(int[] X, int Bps, int Order, long[] Res, int Part, int[] K, long Cost);

    static Sub Plan(int[] x, int n, int bps)
    {
        var constant = true; for (var i = 1; i < n && constant; i++) constant = x[i] == x[0];
        if (constant) return new Sub(x, bps, -1, [], 0, [], 8 + bps);
        Sub best = new(x, bps, -2, [], 0, [], 8 + (long)n * bps);
        var d = new long[n]; for (var i = 0; i < n; i++) d[i] = x[i];
        for (var o = 0; o <= 4 && o < n; o++)
        {
            if (o > 0) for (var i = n - 1; i >= o; i--) d[i] -= d[i - 1];
            var maxP = 0; while (maxP < 6 && n % (2 << maxP) == 0 && n >> (maxP + 1) > 4) maxP++;
            var sums = new long[1 << maxP]; var w = n >> maxP;
            for (var i = o; i < n; i++) sums[i / w] += Zig(d[i]);
            for (var p = maxP; p >= 0; p--)
            {
                var k = new int[1 << p]; long cost = 8 + 6 + o * bps; var len = n >> p; var big = false;
                for (var j = 0; j < k.Length; j++)
                {
                    long cnt = len - (j == 0 ? o : 0), sum = sums[j], bc = long.MaxValue;
                    var g = cnt > 0 && sum > cnt ? BitOperations.Log2((ulong)(sum / cnt)) : 0;
                    for (var q = Math.Max(0, g - 1); q <= Math.Min(30, g + 1); q++) { var c = cnt * (q + 1) + (sum >> q); if (c < bc) { bc = c; k[j] = q; } }
                    cost += bc; big |= k[j] > 14;
                }
                cost += k.Length * (big ? 5 : 4);
                if (cost < best.Cost) best = new Sub(x, bps, o, (long[])d.Clone(), p, k, cost);
                if (p > 0) for (var j = 0; j < sums.Length / 2; j++) sums[j] = sums[2 * j] + sums[2 * j + 1];
                if (p > 0) Array.Resize(ref sums, sums.Length / 2);
            }
        }
        return best;
    }
    static long Zig(long v) => (v << 1) ^ (v >> 63);

    void Emit(Sub u, int n)
    {
        void Sample(int v) => Put((uint)v & (uint)((1UL << u.Bps) - 1), u.Bps);
        if (u.Order == -1) { Put(0, 8); Sample(u.X[0]); return; }
        if (u.Order == -2) { Put(2, 8); for (var i = 0; i < n; i++) Sample(u.X[i]); return; }
        Put((uint)(8 + u.Order) << 1, 8); for (var i = 0; i < u.Order; i++) Sample(u.X[i]);
        var wide = u.K.Any(k => k > 14); Put(wide ? 1u : 0, 2); Put((uint)u.Part, 4);
        var len = n >> u.Part;
        for (var j = 0; j < u.K.Length; j++)
        {
            var k = u.K[j]; Put((uint)k, wide ? 5 : 4);
            for (var i = Math.Max(j * len, u.Order); i < (j + 1) * len; i++)
            {
                var z = (ulong)Zig(u.Res[i]); var q = (long)(z >> k);
                for (; q >= 32; q -= 32) Put(0, 32);
                Put(1, (int)q + 1); if (k > 0) Put((uint)(z & ((1UL << k) - 1)), k);
            }
        }
    }

    void Put(uint v, int bits)
    {
        _acc = (_acc << bits) | v; _ab += bits;
        if (_op + 8 > _o.Length) Array.Resize(ref _o, _o.Length * 2);
        while (_ab >= 8) { _ab -= 8; _o[_op++] = (byte)(_acc >> _ab); }
    }
    void Utf8(uint v)
    {
        if (v < 0x80) { Put(v, 8); return; }
        var extra = v < 0x800 ? 1 : v < 0x10000 ? 2 : v < 0x200000 ? 3 : v < 0x4000000 ? 4 : 5;
        Put((uint)(0xFF00 >> (extra + 1)) & 0xFF | v >> (6 * extra), 8);
        for (var i = extra - 1; i >= 0; i--) Put(0x80 | (v >> (6 * i)) & 0x3F, 8);
    }
    static byte Crc8(ReadOnlySpan<byte> d) { byte c = 0; foreach (var b in d) { c ^= b; for (var i = 0; i < 8; i++) c = (byte)((c & 0x80) != 0 ? c << 1 ^ 7 : c << 1); } return c; }
    static readonly ushort[] T16 = Enumerable.Range(0, 256).Select(i => { var c = (ushort)(i << 8); for (var k = 0; k < 8; k++) c = (ushort)((c & 0x8000) != 0 ? c << 1 ^ 0x8005 : c << 1); return c; }).ToArray();
    static ushort Crc16(ReadOnlySpan<byte> d) { ushort c = 0; foreach (var b in d) c = (ushort)(c << 8 ^ T16[c >> 8 ^ b]); return c; }

    public void Dispose()
    {
        Flush(); _md5.TransformFinalBlock([], 0, 0);
        Span<byte> h = stackalloc byte[38]; h[0] = 0x80; h[3] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(h[4..], Block); BinaryPrimitives.WriteUInt16BigEndian(h[6..], Block);
        if (_total > 0) { h[8] = (byte)(_minF >> 16); h[9] = (byte)(_minF >> 8); h[10] = (byte)_minF; h[11] = (byte)(_maxF >> 16); h[12] = (byte)(_maxF >> 8); h[13] = (byte)_maxF; }
        BinaryPrimitives.WriteUInt64BigEndian(h[14..], (ulong)_rate << 44 | 1UL << 41 | (ulong)(_bits - 1) << 36 | (ulong)_total);
        _md5.Hash!.CopyTo(h[22..]); _s.Position = 4; _s.Write(h); _s.Position = _s.Length; _md5.Dispose();
    }
}
