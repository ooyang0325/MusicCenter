using System.Buffers.Binary;
namespace MusicCenter.Core;

/// <summary>3D float32 tensor with layout (C, T, F) row-major.</summary>
internal readonly record struct Tensor3D(int C, int T, int F, float[] Data)
{
    public static Tensor3D Allocate(int c, int t, int f) => new(c, t, f, new float[c * t * f]);
    public Span<float> Slice(int c, int t) => Data.AsSpan((c * T + t) * F, F);
    public ReadOnlySpan<float> ReadSlice(int c, int t) => Data.AsSpan((c * T + t) * F, F);
}

internal abstract class LibnnLayer
{
    public int Tag { get; set; } = -1;
    public virtual void Reset() { }
}

internal sealed class DeltaLayer(float param) : LibnnLayer
{
    public float Param { get; } = param;
    float[]? _history; int _histC, _histF;

    public override void Reset() => _history = null;

    public Tensor3D Forward(Tensor3D x)
    {
        int c = x.C, t = x.T, f = x.F;
        if (_history == null || _histC != c || _histF != f) { _history = new float[c * 2 * f]; _histC = c; _histF = f; }
        var outT = Tensor3D.Allocate(c, t, 3 * f);
        for (var ch = 0; ch < c; ch++)
        {
            var h0 = _history.AsSpan(ch * 2 * f, f);
            var h1 = _history.AsSpan(ch * 2 * f + f, f);
            for (var ti = 0; ti < t; ti++)
            {
                var x0 = x.ReadSlice(ch, ti);
                var x1 = ti >= 1 ? x.ReadSlice(ch, ti - 1) : h1;
                var x2 = ti >= 2 ? x.ReadSlice(ch, ti - 2) : (ti == 1 ? h1 : h0);
                var dst = outT.Slice(ch, ti);
                for (var fi = 0; fi < f; fi++)
                {
                    float v0 = x0[fi], v1 = x1[fi], v2 = x2[fi];
                    dst[fi] = v0;
                    dst[f + fi] = v0 - v1;
                    dst[2 * f + fi] = v0 - 2f * v1 + v2;
                }
            }
            if (t >= 2)
            {
                x.ReadSlice(ch, t - 2).CopyTo(h0);
                x.ReadSlice(ch, t - 1).CopyTo(h1);
            }
            else if (t == 1)
            {
                h1.CopyTo(h0);
                x.ReadSlice(ch, 0).CopyTo(h1);
            }
        }
        return outT;
    }
}

internal sealed class StandardizingLayer : LibnnLayer
{
    readonly float[] _mean, _scale;
    public StandardizingLayer(float[] mean, float[] std, bool isStd = true)
    {
        _mean = [.. mean];
        _scale = new float[std.Length];
        for (var i = 0; i < std.Length; i++) _scale[i] = isStd ? 1f / std[i] : std[i];
    }

    public Tensor3D Forward(Tensor3D x)
    {
        var outT = Tensor3D.Allocate(x.C, x.T, x.F);
        int f = x.F, total = x.C * x.T;
        for (var row = 0; row < total; row++)
        {
            var src = x.Data.AsSpan(row * f, f);
            var dst = outT.Data.AsSpan(row * f, f);
            for (var fi = 0; fi < f; fi++) dst[fi] = (src[fi] - _mean[fi]) * _scale[fi];
        }
        return outT;
    }
}

internal sealed class ConvolutionLayer : LibnnLayer
{
    readonly float[] _weights, _bias;
    readonly int _outCh, _kT, _inCh, _padMode, _stride, _delay, _histLen;
    float[]? _history; int _histC, _histF;

    public ConvolutionLayer(float[] weights, float[] bias, int outCh, int kT, int inCh, int padMode, int stride, int delay)
    {
        _weights = weights; _bias = bias; _outCh = outCh; _kT = kT; _inCh = inCh;
        _padMode = padMode; _stride = stride; _delay = delay;
        _histLen = padMode != 0 ? kT - stride : 0;
    }

    public override void Reset() => _history = null;

    public Tensor3D Forward(Tensor3D x)
    {
        int c = x.C, t = x.T, f = x.F;
        int bufT = _histLen + t;
        var buf = new float[c * bufT * f];
        if (_histLen > 0)
        {
            if (_history == null || _histC != c || _histF != f) { _history = new float[c * _histLen * f]; _histC = c; _histF = f; }
            for (var ch = 0; ch < c; ch++)
            {
                _history.AsSpan(ch * _histLen * f, _histLen * f).CopyTo(buf.AsSpan(ch * bufT * f, _histLen * f));
                x.Data.AsSpan(ch * t * f, t * f).CopyTo(buf.AsSpan((ch * bufT + _histLen) * f, t * f));
                buf.AsSpan((ch * bufT + bufT - _histLen) * f, _histLen * f).CopyTo(_history.AsSpan(ch * _histLen * f, _histLen * f));
            }
        }
        else
        {
            x.Data.CopyTo(buf, 0);
        }

        int tOut = (bufT - _kT) / _stride + 1;
        var outT = Tensor3D.Allocate(c, tOut, _outCh);
        int patchLen = _kT * _inCh;
        for (var ch = 0; ch < c; ch++)
        {
            var chBuf = buf.AsSpan(ch * bufT * f);
            for (var ti = 0; ti < tOut; ti++)
            {
                var patch = chBuf.Slice(ti * _stride * f, patchLen);
                var dst = outT.Slice(ch, ti);
                for (var oc = 0; oc < _outCh; oc++)
                {
                    var w = _weights.AsSpan(oc * patchLen, patchLen);
                    float sum = _bias[oc];
                    for (var k = 0; k < patchLen; k++) sum += patch[k] * w[k];
                    dst[oc] = sum;
                }
            }
        }
        return outT;
    }
}

internal sealed class CReLULayer : LibnnLayer
{
    public Tensor3D Forward(Tensor3D x)
    {
        int c = x.C, t = x.T, f = x.F;
        var outT = Tensor3D.Allocate(c, t, 2 * f);
        int total = c * t;
        for (var row = 0; row < total; row++)
        {
            var src = x.Data.AsSpan(row * f, f);
            var dst = outT.Data.AsSpan(row * 2 * f, 2 * f);
            for (var fi = 0; fi < f; fi++)
            {
                float v = src[fi];
                dst[fi] = v > 0f ? v : 0f;
                dst[f + fi] = v < 0f ? -v : 0f;
            }
        }
        return outT;
    }
}

internal sealed class ResDelayLayer(int sourceTag, int delay) : LibnnLayer
{
    public int SourceTag { get; } = sourceTag;
    public int Delay { get; } = delay;
    float[]? _fifo; int _fifoC, _fifoF;

    public override void Reset() => _fifo = null;

    public Tensor3D Forward(Tensor3D x)
    {
        if (Delay <= 0) return new(x.C, x.T, x.F, [.. x.Data]);
        int c = x.C, t = x.T, f = x.F;
        if (_fifo == null || _fifoC != c || _fifoF != f) { _fifo = new float[c * Delay * f]; _fifoC = c; _fifoF = f; }
        var outT = Tensor3D.Allocate(c, t, f);
        int bufT = Delay + t;
        var buf = new float[bufT * f];
        for (var ch = 0; ch < c; ch++)
        {
            _fifo.AsSpan(ch * Delay * f, Delay * f).CopyTo(buf.AsSpan(0, Delay * f));
            x.Data.AsSpan(ch * t * f, t * f).CopyTo(buf.AsSpan(Delay * f, t * f));
            buf.AsSpan(0, t * f).CopyTo(outT.Data.AsSpan(ch * t * f, t * f));
            buf.AsSpan((bufT - Delay) * f, Delay * f).CopyTo(_fifo.AsSpan(ch * Delay * f, Delay * f));
        }
        return outT;
    }
}

internal sealed class LinearRegressionLayer(int tagA, int tagB, float[] weights, float[] bias, int s0, int s2) : LibnnLayer
{
    public int TagA { get; } = tagA;
    public int TagB { get; } = tagB;

    public (Tensor3D A, Tensor3D Proj) Forward(Tensor3D xA, Tensor3D xB)
    {
        var proj = Tensor3D.Allocate(xB.C, xB.T, s0);
        int rows = xB.C * xB.T;
        for (var r = 0; r < rows; r++)
        {
            var src = xB.Data.AsSpan(r * xB.F, s2);
            var dst = proj.Data.AsSpan(r * s0, s0);
            for (var o = 0; o < s0; o++)
            {
                var w = weights.AsSpan(o * s2, s2);
                float sum = bias[o];
                for (var i = 0; i < s2; i++) sum += src[i] * w[i];
                dst[o] = sum;
            }
        }
        return (xA, proj);
    }
}

internal sealed class EltWiseLayer : LibnnLayer
{
    public Tensor3D Forward(Tensor3D a, Tensor3D b)
    {
        int c = a.C, t = Math.Min(a.T, b.T), f = a.F;
        var outT = Tensor3D.Allocate(c, t, f);
        for (var ch = 0; ch < c; ch++)
            for (var ti = 0; ti < t; ti++)
            {
                var sa = a.ReadSlice(ch, ti);
                var sb = b.ReadSlice(ch, ti);
                var dst = outT.Slice(ch, ti);
                for (var fi = 0; fi < f; fi++) dst[fi] = sa[fi] + sb[fi];
            }
        return outT;
    }
}

internal sealed class SequentialModel
{
    public IReadOnlyList<LibnnLayer> Layers { get; }
    public uint DeclaredSlots { get; }

    SequentialModel(List<LibnnLayer> layers, uint declaredSlots) { Layers = layers; DeclaredSlots = declaredSlots; }

    public static SequentialModel FromBytes(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < 6 || blob[0] != (byte)'v' || blob[1] != 2)
            throw new InvalidDataException("Invalid v0x02 SequentialModel header.");
        uint declaredSlots = BinaryPrimitives.ReadUInt32LittleEndian(blob[2..]);
        int pos = 6;
        var layers = new List<LibnnLayer>();

        static float[] ReadF32(ReadOnlySpan<byte> b, ref int p, int count)
        {
            var arr = new float[count];
            for (var i = 0; i < count; i++) { arr[i] = BinaryPrimitives.ReadSingleLittleEndian(b.Slice(p, 4)); p += 4; }
            return arr;
        }

        while (pos < blob.Length)
        {
            byte op = blob[pos++];
            if (op == 0) break;
            switch (op)
            {
                case 1:
                {
                    ushort ws0 = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    ushort ws1 = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    ushort ws2 = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    byte padMode = blob[pos++];
                    ushort stride = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    int delay = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(pos, 4)); pos += 4;
                    sbyte weightShift = (sbyte)blob[pos++];
                    uint payloadBytes = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(pos, 4)); pos += 4;
                    pos++; // q_flag1
                    var bias = ReadF32(blob, ref pos, ws0);
                    pos++; // q_flag2
                    int nWeights = (int)payloadBytes - ws0 * 4 - 2;
                    if (nWeights != ws0 * ws1 * ws2) throw new InvalidDataException("Conv weight count mismatch.");
                    float scale = weightShift >= 0 ? (1 << weightShift) : 1f / (1 << (-weightShift));
                    var weights = new float[nWeights];
                    for (var i = 0; i < nWeights; i++) weights[i] = (sbyte)blob[pos + i] * scale;
                    pos += nWeights;
                    layers.Add(new ConvolutionLayer(weights, bias, ws0, ws1, ws2, padMode, stride, delay));
                    break;
                }
                case 5:
                {
                    ushort dim = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    var mean = ReadF32(blob, ref pos, dim);
                    var std = ReadF32(blob, ref pos, dim);
                    layers.Add(new StandardizingLayer(mean, std, isStd: true));
                    break;
                }
                case 7:
                {
                    ushort tagId = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    if (layers.Count > 0) layers[^1].Tag = tagId;
                    break;
                }
                case 9:
                {
                    float param = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(pos, 4)); pos += 4;
                    layers.Add(new DeltaLayer(param));
                    break;
                }
                case 11:
                    layers.Add(new CReLULayer());
                    break;
                case 13:
                {
                    ushort tagA = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    ushort tagB = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    pos += 4; // lr_flag
                    short s0 = BinaryPrimitives.ReadInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    short s1 = BinaryPrimitives.ReadInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    short s2 = BinaryPrimitives.ReadInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    var bias = ReadF32(blob, ref pos, s0);
                    var weights = ReadF32(blob, ref pos, s0 * s1 * s2);
                    layers.Add(new LinearRegressionLayer(tagA, tagB, weights, bias, s0, s2));
                    layers.Add(new EltWiseLayer());
                    break;
                }
                case 14:
                {
                    ushort tagId = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(pos, 2)); pos += 2;
                    int delay = BinaryPrimitives.ReadInt32LittleEndian(blob.Slice(pos, 4)); pos += 4;
                    layers.Add(new ResDelayLayer(tagId, delay));
                    break;
                }
                default:
                    throw new InvalidDataException($"Unsupported SequentialModel opcode {op}");
            }
        }
        return new(layers, declaredSlots);
    }

    public void Reset() { foreach (var l in Layers) l.Reset(); }

    public Tensor3D Process(Tensor3D x)
    {
        Tensor3D cur = x;
        (Tensor3D A, Tensor3D Proj)? pair = null;
        var tagged = new Dictionary<int, Tensor3D>();
        foreach (var lyr in Layers)
        {
            switch (lyr)
            {
                case ResDelayLayer r: cur = r.Forward(tagged[r.SourceTag]); break;
                case LinearRegressionLayer lr: pair = lr.Forward(tagged[lr.TagA], tagged[lr.TagB]); break;
                case EltWiseLayer ew: cur = ew.Forward(pair!.Value.A, pair.Value.Proj); pair = null; break;
                case DeltaLayer d: cur = d.Forward(cur); break;
                case StandardizingLayer s: cur = s.Forward(cur); break;
                case ConvolutionLayer c: cur = c.Forward(cur); break;
                case CReLULayer cr: cur = cr.Forward(cur); break;
            }
            if (lyr.Tag >= 0 && pair == null) tagged[lyr.Tag] = cur;
        }
        return cur;
    }
}

internal sealed record DsxParamContainer(
    byte AiMode,
    IReadOnlyList<SequentialModel> EnvModels,
    int EnvDelay,
    float EnvParam0, float EnvParam1, float EnvFloorDb,
    SequentialModel? HighPowModel,
    int HighPowDelay,
    float HpOffsetDb, float HpParam1, float HpFloorDb, float HpParam3)
{
    public static DsxParamContainer Load(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 0x202) throw new InvalidDataException("dsx_param_file.bin too small.");
        byte aiMode = data[0x200];
        byte envFlag = data[0x201];
        int numEnv = envFlag != 0 ? 8 : 1;
        int pos = 0x202;
        var envModels = new List<SequentialModel>(8);
        for (var i = 0; i < numEnv; i++)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
            envModels.Add(SequentialModel.FromBytes(data.AsSpan(pos, len)));
            pos += len;
        }
        if (numEnv == 1) for (var i = 1; i < 8; i++) envModels.Add(envModels[0]);

        int envDelay = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
        float e1 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)); pos += 4;
        float e2 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)); pos += 4;
        float e3 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)); pos += 4;

        SequentialModel? hpModel = null;
        int hpDelay = 0;
        float h1 = -9f, h2 = 0f, h3 = -120f, h4 = 0f;
        if (aiMode is 2 or 3 && pos + 4 <= data.Length)
        {
            int hpLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
            hpModel = SequentialModel.FromBytes(data.AsSpan(pos, hpLen));
            pos += hpLen;
            hpDelay = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)); pos += 4;
            h1 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)); pos += 4;
            h2 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)); pos += 4;
            h3 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4)); pos += 4;
            h4 = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos, 4));
        }

        return new(aiMode, envModels, envDelay, e1, e2, e3, hpModel, hpDelay, h1, h2, h3, h4);
    }
}
