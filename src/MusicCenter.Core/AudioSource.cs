using SoundFlow.Codecs.FFMpeg;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Structs;
namespace MusicCenter.Core;

/// <summary>A decoded file as interleaved stereo float at <see cref="Rate"/>.</summary>
public sealed class AudioSource : IDisposable
{
    static readonly FFmpegCodecFactory Factory = new();
    /// <summary>DSD decodes to 352.8 kHz PCM, beyond what most outputs take.</summary>
    public const int MaxRate = 192000;

    readonly string _path; Stream? _stream; ISoundDecoder? _dec;
    readonly DsdStream? _dsd;
    readonly byte[] _dsdCh0 = [], _dsdCh1 = [];
    byte _dopMarker = 0x05;
    readonly int _ch; readonly Decimator? _down;
    readonly DseeUltimatePipeline? _dsee;
    const int DseeCore = 24000, DseeCtx = 2048, DseeFade = 128;
    float[] _dseeRing = [], _dseeOut = [], _dseeTail = [];
    int _dseePos, _dseeLen, _dseeRingFrames;
    bool _dseeEof, _dseeHasTail;
    SincResampler? _sinc;
    PcmResampler? _pcmResampler;
    float[] _prInFloat = [];
    double[] _prInDouble = [], _prOut = [];
    int _prPos, _prLen;
    bool _prEof;
    readonly float[] _raw; float[] _st = [];
    public int Rate { get; }
    public int NativeRate { get; }
    public int BitDepth { get; }
    public double Duration { get; }
    public bool DseeActive => _dsee != null;
    public ResamplerFilter ActiveResamplerFilter { get; private set; } = ResamplerFilter.Sinc;
    public bool IsDop { get; }
    public bool IsNativeDsd { get; }
    public bool DopIsS24 { get; set; }
    public object? Tag { get; init; }

    AudioSource(string path, int maxRate, DseeUltimatePipeline? dsee = null, DsdTransport dsdTransport = DsdTransport.Pcm, int bitDepth = 0, int? targetRate = null, ResamplerFilter resamplerFilter = ResamplerFilter.Sinc)
    {
        _path = path;
        if (dsdTransport != DsdTransport.Pcm && DsdStream.TryOpen(path) is { } dsd)
        {
            _dsd = dsd;
            NativeRate = dsd.SampleRate;
            BitDepth = 1;
            _ch = dsd.Channels;
            Duration = dsd.Duration;
            _raw = [];
            if (dsdTransport == DsdTransport.Native)
            {
                IsNativeDsd = true;
                Rate = dsd.SampleRate;
            }
            else
            {
                IsDop = true;
                Rate = dsd.SampleRate / 16;
                _dsdCh0 = new byte[8192];
                _dsdCh1 = new byte[8192];
            }
            return;
        }
        (_stream, _dec, var fmt) = OpenDecoder(path);
        NativeRate = fmt.SampleRate; _ch = Math.Max(1, _dec.Channels);
        if (dsee != null && NativeRate <= 48000)
        {
            _dsee = dsee;
            Rate = dsee.OutputRate;
            BitDepth = 24;
            int ratio = Math.Max(1, Rate / 48000);
            _dseeRing = new float[(DseeCtx + DseeCore + DseeCtx) * 2];
            _dseeOut = new float[(DseeCore + DseeFade) * ratio * 2];
            _dseeTail = new float[DseeFade * ratio * 2];
            _dseeRingFrames = DseeCtx; // zero-padded left context for the very first block
            if (NativeRate != 48000) _sinc = new SincResampler(NativeRate, 48000);
        }
        else
        {
            if (targetRate is { } tr && tr > 0 && tr != NativeRate)
            {
                if (resamplerFilter != ResamplerFilter.Sinc)
                {
                    _pcmResampler = new PcmResampler(NativeRate, tr, resamplerFilter);
                    Rate = tr;
                    ActiveResamplerFilter = resamplerFilter;
                    _prInFloat = new float[4096];
                    _prInDouble = new double[4096];
                    _prOut = new double[_pcmResampler.EstimateOutputSamples(4096)];
                }
                else if (NativeRate > tr && NativeRate % tr == 0) { _down = new Decimator(NativeRate / tr); Rate = tr; }
                else { _sinc = new SincResampler(NativeRate, tr); Rate = tr; }
            }
            else
            {
                // The codec cannot resample. Halving (thirding, ...) is all that is needed to get under the limit.
                var f = 1; while (NativeRate / f > maxRate || NativeRate % f != 0) f++;
                Rate = NativeRate / f;
                if (f > 1)
                {
                    if (resamplerFilter != ResamplerFilter.Sinc)
                    {
                        _pcmResampler = new PcmResampler(NativeRate, Rate, resamplerFilter);
                        ActiveResamplerFilter = resamplerFilter;
                        _prInFloat = new float[4096];
                        _prInDouble = new double[4096];
                        _prOut = new double[_pcmResampler.EstimateOutputSamples(4096)];
                    }
                    else
                    {
                        _down = new Decimator(f);
                    }
                }
            }
            BitDepth = bitDepth > 0 ? bitDepth : 24;
        }
        _raw = new float[4096 * _ch];
        Duration = _dec.Length > 0 ? (double)_dec.Length / _ch / NativeRate : 0;
    }

    static (Stream, ISoundDecoder, AudioFormat) OpenDecoder(string path)
    {
        // A read error inside a native callback must not unwind through FFmpeg.
        var s = new SafeStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17));
        try
        {
            var d = Factory.TryCreateDecoder(s, out var fmt, new AudioFormat { Channels = 2, SampleRate = 48000, Format = SampleFormat.F32 });
            return d == null || fmt.SampleRate <= 0 ? throw new InvalidDataException("Unsupported audio file: " + Path.GetFileName(path)) : (s, d, fmt);
        }
        catch { s.Dispose(); throw; }
    }

    public static AudioSource Open(string path, object? tag = null, int maxRate = MaxRate, DseeUltimatePipeline? dsee = null, DsdTransport dsdTransport = DsdTransport.Pcm, int bitDepth = 0, int? targetRate = null, ResamplerFilter resamplerFilter = ResamplerFilter.Sinc) => new(path, maxRate, dsee, dsdTransport, bitDepth, targetRate, resamplerFilter) { Tag = tag };

    public int ReadNativeDsd(Span<byte> ch0, Span<byte> ch1) => _dsd?.ReadMsbBytes(ch0, ch1) ?? 0;

    public int ReadDopInt32(Span<int> outInterleaved)
    {
        if (!IsDop || _dsd == null) return 0;
        int frames = Math.Min(outInterleaved.Length / 2, _dsdCh0.Length / 2);
        if (frames <= 0) return 0;
        int bytes = _dsd.ReadMsbBytes(_dsdCh0.AsSpan(0, frames * 2), _dsdCh1.AsSpan(0, frames * 2));
        return bytes < 2 ? 0 : DsdStream.PackDopInt32(_dsdCh0.AsSpan(0, bytes & ~1), _dsdCh1.AsSpan(0, bytes & ~1), outInterleaved, ref _dopMarker);
    }

    int ReadStereo(Span<float> o)
    {
        // The decoder keeps whole packets, so ask for whole frames only.
        var g = _dec!.Decode(_raw.AsSpan(0, Math.Min(_raw.Length, o.Length / 2 * _ch))); var n = g / _ch;
        if (_ch == 2) _raw.AsSpan(0, n * 2).CopyTo(o);
        else if (_ch == 1) for (var i = 0; i < n; i++) o[2 * i] = o[2 * i + 1] = _raw[i];
        else for (var i = 0; i < n; i++) // FL FR FC LFE + surrounds alternating left/right
        {
            var x = _raw.AsSpan(i * _ch, _ch); float l = x[0], r = x[1], w = 1;
            if (_ch == 4) { l += .707f * x[2]; r += .707f * x[3]; w += .707f; }
            else { l += .707f * x[2]; r += .707f * x[2]; w += .707f; for (var c = 4; c < _ch; c++) if ((c & 1) == 0) { l += .707f * x[c]; w += .707f; } else r += .707f * x[c]; }
            o[2 * i] = l / w; o[2 * i + 1] = r / w;
        }
        return n * 2;
    }

    /// <summary>Returns floats written (even); 0 at the end.</summary>
    public int Read(Span<float> buffer)
    {
        if (IsDop && _dsd != null)
        {
            int frames = Math.Min(buffer.Length / 2, _dsdCh0.Length / 2);
            if (frames <= 0) return 0;
            int bytes = _dsd.ReadMsbBytes(_dsdCh0.AsSpan(0, frames * 2), _dsdCh1.AsSpan(0, frames * 2));
            return bytes < 2 ? 0 : DsdStream.PackDopFloat(_dsdCh0.AsSpan(0, bytes & ~1), _dsdCh1.AsSpan(0, bytes & ~1), buffer, ref _dopMarker, DopIsS24);
        }
        if (_dsee != null) return ReadDsee(buffer);
        if (_pcmResampler != null) return ReadPcmResampler(buffer);
        if (_sinc != null) return _sinc.Read(buffer, ReadStereo) * 2;
        if (_down == null) return ReadStereo(buffer);
        if (_st.Length == 0) _st = new float[8192];
        while (true)
        {
            var n = _down.Pull(buffer); if (n > 0) return n;
            var g = ReadStereo(_st); if (g > 0) _down.Push(_st.AsSpan(0, g)); else if (!_down.Finish()) return 0;
        }
    }

    int ReadPcmResampler(Span<float> buffer)
    {
        while (_prPos >= _prLen)
        {
            if (_prEof) return 0;
            int got = ReadStereo(_prInFloat);
            if (got <= 0) { _prEof = true; return 0; }
            for (int i = 0; i < got; i++) _prInDouble[i] = _prInFloat[i];
            int need = _pcmResampler!.EstimateOutputSamples(got);
            if (_prOut.Length < need) _prOut = new double[need];
            _prLen = _pcmResampler.Process(_prInDouble.AsSpan(0, got), _prOut);
            _prPos = 0;
        }
        int n = Math.Min(buffer.Length & ~1, _prLen - _prPos);
        for (int i = 0; i < n; i++) buffer[i] = (float)_prOut[_prPos + i];
        _prPos += n;
        return n;
    }

    int Fill48kFrames(Span<float> dstInterleaved)
    {
        if (_sinc == null)
        {
            int got = 0;
            while (got < dstInterleaved.Length)
            {
                int g = ReadStereo(dstInterleaved[got..]);
                if (g <= 0) { _dseeEof = true; break; }
                got += g;
            }
            return got / 2;
        }
        return _sinc.Read(dstInterleaved, s =>
        {
            int g = ReadStereo(s);
            if (g <= 0) _dseeEof = true;
            return g;
        });
    }

    int ReadDsee(Span<float> buffer)
    {
        int ratio = Math.Max(1, Rate / 48000);
        while (_dseePos >= _dseeLen)
        {
            if (!_dseeEof && _dseeRingFrames < DseeCtx + DseeCore + DseeCtx)
            {
                int needFloats = ((DseeCtx + DseeCore + DseeCtx) - _dseeRingFrames) * 2;
                int gotFrames = Fill48kFrames(_dseeRing.AsSpan(_dseeRingFrames * 2, needFloats));
                _dseeRingFrames += gotFrames;
            }

            int availCore = _dseeRingFrames - DseeCtx;
            if (availCore <= 0) return 0;

            int coreTake = Math.Min(DseeCore, availCore);
            int rightCtx = Math.Min(DseeCtx, _dseeRingFrames - DseeCtx - coreTake);
            int totalInFrames = DseeCtx + coreTake + rightCtx;
            var processed = _dsee!.ProcessInterleaved48k(_dseeRing.AsSpan(0, totalInFrames * 2));

            int outStart = DseeCtx * ratio;
            int outCoreFrames = coreTake * ratio;
            int outAvail = processed.Length / 2 - outStart;
            int copyFrames = Math.Min(outCoreFrames, Math.Max(0, outAvail));
            if (copyFrames <= 0) return 0;

            int copyFloats = copyFrames * 2;
            processed.AsSpan(outStart * 2, copyFloats).CopyTo(_dseeOut);

            int fadeFrames = Math.Min(DseeFade * ratio, copyFrames);
            if (_dseeHasTail)
            {
                for (var i = 0; i < fadeFrames; i++)
                {
                    float w = 0.5f * (1f - MathF.Cos(MathF.PI * i / fadeFrames));
                    _dseeOut[2 * i] = _dseeTail[2 * i] * (1f - w) + _dseeOut[2 * i] * w;
                    _dseeOut[2 * i + 1] = _dseeTail[2 * i + 1] * (1f - w) + _dseeOut[2 * i + 1] * w;
                }
            }

            int tailStart = (outStart + copyFrames) * 2;
            int tailFloats = _dseeTail.Length;
            if (tailStart + tailFloats <= processed.Length)
            {
                processed.AsSpan(tailStart, tailFloats).CopyTo(_dseeTail);
                _dseeHasTail = true;
            }
            else
            {
                _dseeHasTail = false;
            }

            // Slide ring left by coreTake frames so the next block keeps DseeCtx left context + right lookahead.
            int keepFrames = _dseeRingFrames - coreTake;
            if (keepFrames > 0)
                Array.Copy(_dseeRing, coreTake * 2, _dseeRing, 0, keepFrames * 2);
            _dseeRingFrames = Math.Max(0, keepFrames);

            _dseePos = 0;
            _dseeLen = copyFloats;
        }
        int n = Math.Min(buffer.Length & ~1, _dseeLen - _dseePos);
        _dseeOut.AsSpan(_dseePos, n).CopyTo(buffer);
        _dseePos += n;
        return n;
    }

    /// <summary>
    /// Near the start this is exact (reopen and skip). Further in, the codec resumes at the packet
    /// after the target, a few hundredths of a second late, because it drops the one it lands on.
    /// </summary>
    public void Seek(double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (_dsd != null) { _dsd.Seek(seconds); _dopMarker = 0x05; return; }
        _dseePos = _dseeLen = 0; _dseeEof = false; _dseeHasTail = false; _sinc?.Reset();
        _pcmResampler?.Reset(); _prPos = _prLen = 0; _prEof = false;
        if (_dsee != null) { Array.Clear(_dseeRing); _dseeRingFrames = DseeCtx; }
        if (seconds < 3)
        {
            _dec!.Dispose(); _stream!.Dispose(); (_stream, _dec, _) = OpenDecoder(_path); _down?.Reset();
            var skip = (long)(seconds * Rate) * 2; var b = new float[8192];
            while (skip > 0) { var g = Read(b.AsSpan(0, (int)Math.Min(b.Length, skip))); if (g == 0) break; skip -= g; }
            return;
        }
        _down?.Reset(); _dec!.Seek((int)Math.Min((long)(seconds * NativeRate) * _ch, int.MaxValue / _ch * _ch));
    }

    public void Dispose() { _dsd?.Dispose(); _dec?.Dispose(); _stream?.Dispose(); }

    /// <summary>32-tap, 64-phase Kaiser-sinc resampler for alias-free streaming conversion to 48 kHz.</summary>
    sealed class SincResampler
    {
        const int Wing = 16, Taps = Wing * 2, Phases = 64;
        readonly double _step;
        readonly float[][] _table = new float[Phases][];
        readonly float[] _in = new float[16384 * 2];
        int _inFrames;
        double _pos;
        bool _eof;

        public SincResampler(int inRate, int outRate)
        {
            _step = (double)inRate / outRate;
            double cutoff = 0.45 * Math.Min(1.0, (double)outRate / inRate);
            const double beta = 8.0;
            static double I0(double x) { double s = 1, t = 1; for (var k = 1; k < 32; k++) { t *= x * 0.5 / k; s += t * t; } return s; }
            double i0Beta = I0(beta);
            for (var p = 0; p < Phases; p++)
            {
                double frac = (double)p / Phases;
                var h = new float[Taps];
                double sum = 0;
                for (var j = 0; j < Taps; j++)
                {
                    double x = j - Wing - frac;
                    double sinc = Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(2.0 * Math.PI * cutoff * x) / (2.0 * Math.PI * cutoff * x);
                    double r = x / Wing;
                    double w = Math.Abs(r) >= 1.0 ? 0.0 : I0(beta * Math.Sqrt(1.0 - r * r)) / i0Beta;
                    double v = 2.0 * cutoff * sinc * w;
                    h[j] = (float)v;
                    sum += v;
                }
                for (var j = 0; j < Taps; j++) h[j] /= (float)sum;
                _table[p] = h;
            }
            Reset();
        }

        public void Reset() { Array.Clear(_in); _inFrames = Wing; _pos = Wing; _eof = false; }

        public int Read(Span<float> dst, Func<Span<float>, int> pull)
        {
            int outFrames = dst.Length / 2, written = 0;
            while (written < outFrames)
            {
                if (!_eof && _inFrames - (int)_pos < Wing + 4)
                {
                    int keepFrom = Math.Max(0, (int)_pos - Wing);
                    int keep = _inFrames - keepFrom;
                    if (keepFrom > 0 && keep > 0) Array.Copy(_in, keepFrom * 2, _in, 0, keep * 2);
                    _inFrames = Math.Max(0, keep);
                    _pos -= keepFrom;
                    while (_inFrames < _in.Length / 2)
                    {
                        int g = pull(_in.AsSpan(_inFrames * 2));
                        if (g <= 0) { _eof = true; break; }
                        _inFrames += g / 2;
                    }
                }
                if (_pos >= _inFrames - (_eof ? 0 : Wing + 1)) break;
                int ip = (int)_pos;
                int phase = Math.Clamp((int)Math.Round((_pos - ip) * Phases), 0, Phases - 1);
                var h = _table[phase];
                float l = 0, r = 0;
                for (var j = 0; j < Taps; j++)
                {
                    int idx = ip - Wing + j;
                    if ((uint)idx < (uint)_inFrames)
                    {
                        l += _in[2 * idx] * h[j];
                        r += _in[2 * idx + 1] * h[j];
                    }
                }
                dst[2 * written] = l;
                dst[2 * written + 1] = r;
                written++;
                _pos += _step;
            }
            return written;
        }
    }

    /// <summary>Linear-phase low-pass and keep one frame in <paramref name="f"/>.</summary>
    sealed class Decimator
    {
        readonly int _f, _half; readonly float[] _h; float[][] _x = [new float[32768], new float[32768]]; int _n, _pos; bool _done;
        public Decimator(int f)
        {
            _f = f; _half = 48 * f; _h = new float[2 * _half + 1]; double sum = 0, c = .46 / f;
            static double I0(double x) { double s = 1, t = 1; for (var k = 1; k < 40; k++) { t *= x / (2 * k) * (x / (2 * k)); s += t; } return s; }
            for (var i = -_half; i <= _half; i++) { var v = (i == 0 ? 2 * c : Math.Sin(2 * Math.PI * c * i) / (Math.PI * i)) * I0(9 * Math.Sqrt(1 - (double)i * i / ((double)_half * _half))) / I0(9); _h[i + _half] = (float)v; sum += v; }
            for (var i = 0; i < _h.Length; i++) _h[i] /= (float)sum;
            Reset();
        }
        public void Reset() { _n = _half; _pos = 0; _done = false; foreach (var x in _x) Array.Clear(x); }
        public void Push(ReadOnlySpan<float> s)
        {
            var n = s.Length / 2; Room(n);
            for (var i = 0; i < n; i++) { _x[0][_n + i] = s[2 * i]; _x[1][_n + i] = s[2 * i + 1]; }
            _n += n;
        }
        void Room(int n)
        {
            if (_pos > 0) { foreach (var x in _x) Array.Copy(x, _pos, x, 0, _n - _pos); _n -= _pos; _pos = 0; }
            if (_n + n > _x[0].Length) for (var c = 0; c < 2; c++) Array.Resize(ref _x[c], (_n + n) * 2);
        }
        public bool Finish() { if (_done) return false; _done = true; Room(_half); foreach (var x in _x) Array.Clear(x, _n, _half); _n += _half; return true; }
        public int Pull(Span<float> o)
        {
            var w = 0;
            for (; w + 1 < o.Length && _pos + _h.Length <= _n; w += 2, _pos += _f) for (var c = 0; c < 2; c++) o[w + c] = Dot(_h, _x[c].AsSpan(_pos, _h.Length));
            return w;
        }
        static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            var va = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(a); var vb = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(b);
            var s = System.Numerics.Vector<float>.Zero; for (var i = 0; i < va.Length; i++) s += va[i] * vb[i];
            var r = System.Numerics.Vector.Sum(s); for (var i = va.Length * System.Numerics.Vector<float>.Count; i < a.Length; i++) r += a[i] * b[i]; return r;
        }
    }

    sealed class SafeStream(Stream inner) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override long Length { get; } = inner.Length;
        public override long Position { get => inner.Position; set => Seek(value, SeekOrigin.Begin); }
        public override int Read(byte[] b, int o, int c) => Read(b.AsSpan(o, c));
        public override int Read(Span<byte> b) { try { return inner.Read(b); } catch (Exception) { return 0; } }
        public override long Seek(long o, SeekOrigin w) { try { return inner.Seek(o, w); } catch (Exception) { return -1; } }
        public override void Flush() { }
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        protected override void Dispose(bool d) { if (d) inner.Dispose(); }
    }
}
