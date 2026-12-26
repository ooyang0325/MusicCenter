using System.Buffers.Binary;
using System.Numerics;
namespace MusicCenter.Core;

internal sealed record DenseBlockWeights(float[][] Weights, float[][] Biases, int[] InChannels);

internal sealed record SrdnWeights(
    float[] Srdn1stW, float[] Srdn1stB,
    float[] SrdnOutW, float[] SrdnOutB,
    DenseBlockWeights[] DenseBlocks)
{
    public const int FileBytes = 0x68250; // 426,576 bytes

    public static SrdnWeights Load(string path)
    {
        var buf = File.ReadAllBytes(path);
        if (buf.Length != FileBytes) throw new InvalidDataException($"Expected {FileBytes} bytes in {Path.GetFileName(path)}, got {buf.Length}.");
        int off = 0;
        static float[] ReadF32(byte[] b, ref int o, int count)
        {
            var a = new float[count];
            for (var i = 0; i < count; i++) { a[i] = BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o, 4)); o += 4; }
            return a;
        }
        static DenseBlockWeights ReadBlock(byte[] b, ref int o, int[] inCh)
        {
            var ws = new float[inCh.Length][];
            var bs = new float[inCh.Length][];
            for (var i = 0; i < inCh.Length; i++)
            {
                ws[i] = ReadF32(b, ref o, 8 * inCh[i] * 6);
                bs[i] = ReadF32(b, ref o, 8);
            }
            return new(ws, bs, inCh);
        }

        var w1 = ReadF32(buf, ref off, 16 * 6);
        var b1 = ReadF32(buf, ref off, 16);
        var wo = ReadF32(buf, ref off, 36 * 288 * 7);
        var bo = ReadF32(buf, ref off, 36);
        var blocks = new[]
        {
            ReadBlock(buf, ref off, [32, 48, 64, 80]),
            ReadBlock(buf, ref off, [16, 32, 48, 64]),
            ReadBlock(buf, ref off, [16, 32, 48, 64]),
            ReadBlock(buf, ref off, [16, 32, 48, 64]),
        };
        return new(w1, b1, wo, bo, blocks);
    }
}

/// <summary>STFT-domain SRDN DenseNet dynamic-range restoration engine (48 kHz).</summary>
internal sealed class DrxSrdnEngine
{
    readonly SrdnWeights _w;
    readonly int _fftSize, _hop, _nBins;
    readonly float _strength;
    readonly float[] _win, _winSq, _uncovered;
    readonly int[] _poolLo = new int[37], _poolHi = new int[37], _expandLo = new int[36], _expandHi = new int[36];
    readonly float[] _allFeats = new float[288 * 37];
    readonly float[] _out36 = new float[36];

    public DrxSrdnEngine(SrdnWeights weights, int fftSize = 2048, float strength = 1.0f)
    {
        _w = weights; _fftSize = fftSize; _hop = fftSize / 2; _nBins = fftSize / 2 + 1; _strength = strength;
        _win = new float[fftSize]; _winSq = new float[fftSize];
        for (var i = 0; i < fftSize; i++) { _win[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (fftSize - 1))); _winSq[i] = _win[i] * _win[i]; }

        // 38 log-spaced band edges over [1..nBins]
        var edgeSet = new SortedSet<int>();
        for (var i = 0; i < 38; i++) edgeSet.Add((int)Math.Round(Math.Pow(_nBins, i / 37.0)));
        int[] edges = edgeSet.Count >= 38 ? [.. edgeSet] : [.. Enumerable.Range(0, 38).Select(i => i * _nBins / 37)];

        for (var b = 0; b < 37; b++)
        {
            int lo = edges[b], hi = Math.Min(Math.Max(edges[b + 1], lo + 1), _nBins);
            _poolLo[b] = lo; _poolHi[b] = hi;
        }
        _uncovered = new float[_nBins];
        var covered = new bool[_nBins];
        for (var b = 0; b < 36; b++)
        {
            int lo = edges[b], hi = Math.Min(edges[b + 1], _nBins);
            _expandLo[b] = lo; _expandHi[b] = hi;
            for (var k = lo; k < hi; k++) covered[k] = true;
        }
        for (var k = 0; k < _nBins; k++) if (!covered[k]) _uncovered[k] = 1f;
    }

    public float[] InferBandGains(ReadOnlySpan<float> band37)
    {
        // Pad (37,) -> (42,) with edge replication: left 2, right 3
        Span<float> xPad = stackalloc float[42];
        xPad[0] = band37[0]; xPad[1] = band37[0];
        band37.CopyTo(xPad[2..]);
        xPad[39] = band37[36]; xPad[40] = band37[36]; xPad[41] = band37[36];

        // First conv: (37, 6) @ (6, 16) -> CReLU (32, 37)
        var allFeats = _allFeats;
        for (var p = 0; p < 37; p++)
            for (var oc = 0; oc < 16; oc++)
            {
                float s = _w.Srdn1stB[oc];
                for (var k = 0; k < 6; k++) s += xPad[p + k] * _w.Srdn1stW[oc * 6 + k];
                allFeats[oc * 37 + p] = s > 0f ? s : 0f;
                allFeats[(16 + oc) * 37 + p] = s < 0f ? -s : 0f;
            }

        int featOffset = 32;
        for (var blkIdx = 0; blkIdx < 4; blkIdx++)
        {
            var blk = _w.DenseBlocks[blkIdx];
            int accStart = blkIdx == 0 ? 0 : featOffset - 16;
            int accCh = blkIdx == 0 ? 32 : 16;
            for (var sub = 0; sub < 4; sub++)
            {
                int inCh = blk.InChannels[sub];
                var w = blk.Weights[sub];
                var b = blk.Biases[sub];
                for (var p = 0; p < 37; p++)
                {
                    for (var oc = 0; oc < 8; oc++)
                    {
                        float s = b[oc];
                        for (var ic = 0; ic < inCh; ic++)
                        {
                            var row = allFeats.AsSpan((accStart + ic) * 37, 37);
                            var wRow = w.AsSpan((oc * inCh + ic) * 6, 6);
                            for (var k = 0; k < 6; k++)
                            {
                                int idx = Math.Clamp(p - 2 + k, 0, 36);
                                s += row[idx] * wRow[k];
                            }
                        }
                        allFeats[(featOffset + oc) * 37 + p] = s > 0f ? s : 0f;
                        allFeats[(featOffset + 8 + oc) * 37 + p] = s < 0f ? -s : 0f;
                    }
                }
                accCh += 16;
                featOffset += 16;
            }
        }

        // Output conv: (288, 37) padded (3,3) -> (36,)
        var out36 = _out36;
        for (var p = 0; p < 36; p++)
        {
            float s = _w.SrdnOutB[p];
            for (var ic = 0; ic < 288; ic++)
            {
                var row = allFeats.AsSpan(ic * 37, 37);
                var wRow = _w.SrdnOutW.AsSpan((p * 288 + ic) * 7, 7);
                for (var k = 0; k < 7; k++)
                {
                    int idx = Math.Clamp(p - 3 + k, 0, 36);
                    s += row[idx] * wRow[k];
                }
            }
            out36[p] = s;
        }
        return out36;
    }

    public float[][] Process(float[][] pcm48)
    {
        int nSamples = pcm48[0].Length;
        int padTail = (_hop - (nSamples % _hop)) % _hop + _fftSize;
        int padLen = _hop + nSamples + padTail;
        int nFrames = (padLen - _fftSize) / _hop + 1;

        var outFull = new[] { new float[padLen], new float[padLen] };
        var winSum = new float[padLen];
        var spec = new Complex[_fftSize];
        var mag = new float[_nBins];
        Span<float> bands37 = stackalloc float[37];
        var gainCurve = new float[_nBins];

        for (var ch = 0; ch < 2; ch++)
        {
            var src = pcm48[ch];
            var dst = outFull[ch];
            for (var fi = 0; fi < nFrames; fi++)
            {
                int start = fi * _hop;
                for (var i = 0; i < _fftSize; i++)
                {
                    int si = start + i - _hop;
                    float v = (uint)si < (uint)nSamples ? src[si] : 0f;
                    spec[i] = v * _win[i];
                }
                DseeFilters.Fft(spec);
                for (var k = 0; k < _nBins; k++) mag[k] = (float)spec[k].Magnitude;

                for (var b = 0; b < 37; b++)
                {
                    int lo = _poolLo[b], hi = _poolHi[b];
                    float sum = 0f;
                    for (var k = lo; k < hi; k++) sum += mag[k];
                    bands37[b] = MathF.Log10(sum / (hi - lo) + 1e-7f);
                }

                var rawGains = InferBandGains(bands37);
                Array.Copy(_uncovered, gainCurve, _nBins);
                for (var b = 0; b < 36; b++)
                {
                    int lo = _expandLo[b], hi = _expandHi[b];
                    float dbDelta = MathF.Tanh(rawGains[b] * 0.25f) * 3.0f * _strength;
                    float linGain = MathF.Pow(10f, dbDelta / 20f);
                    for (var k = lo; k < hi; k++) gainCurve[k] += linGain;
                }

                spec[0] *= gainCurve[0];
                for (var k = 1; k < _nBins - 1; k++)
                {
                    spec[k] *= gainCurve[k];
                    spec[_fftSize - k] *= gainCurve[k];
                }
                spec[_nBins - 1] *= gainCurve[_nBins - 1];

                DseeFilters.Fft(spec, inverse: true);
                for (var i = 0; i < _fftSize; i++)
                {
                    dst[start + i] += (float)spec[i].Real * _win[i];
                    if (ch == 0) winSum[start + i] += _winSq[i];
                }
            }
        }

        var result = new[] { new float[nSamples], new float[nSamples] };
        for (var i = 0; i < nSamples; i++)
        {
            float ws = winSum[_hop + i];
            float inv = ws > 1e-6f ? 1f / ws : 1f;
            result[0][i] = Math.Clamp(outFull[0][_hop + i] * inv, -1f, 1f);
            result[1][i] = Math.Clamp(outFull[1][_hop + i] * inv, -1f, 1f);
        }
        return result;
    }
}
