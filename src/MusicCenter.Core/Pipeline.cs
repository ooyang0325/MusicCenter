using System.Buffers;
namespace MusicCenter.Core;

/// <summary>
/// Decodes ahead on its own thread and hands samples to the audio callback.
/// Knows nothing about devices, so it can be tested by calling <see cref="Read"/>.
/// </summary>
public sealed class Pipeline : IDisposable
{
    const int BlockFloats = 8192;
    sealed class Block { public float[] Data = null!; public int Len, Pos; public long StartFrame; public AudioSource Src = null!; public bool End; }

    readonly object _gate = new();
    readonly object _dsdLock = new();
    bool _dsdEnded;
    readonly Queue<Block> _q = new();
    readonly SemaphoreSlim _work = new(0);
    readonly Thread _thread;
    readonly HashSet<AudioSource> _live = [];
    AudioSource? _dec; bool _needNext, _acked = true; long _decFrame; int _gen, _queued, _limit;
    AudioSource? _heard; long _heardFrame;
    double? _seek; volatile bool _stop;
    float _gain = 1, _target = 1;
    double _crossfadeSec;
    long _fadePos, _fadeTotal;
    AudioSource? _fadeNext;
    readonly Queue<Block> _qFade = new();

    float[] _readFloatBuf = [];
    double[] _readDoubleBuf = [];
    readonly double[] _sdmPcmBuf = new double[512];
    readonly int[] _sdmDopBuf = new int[65536];
    int _sdmDopPos, _sdmDopLen;
    readonly byte[] _sdmDsdL = new byte[65536];
    readonly byte[] _sdmDsdR = new byte[65536];
    int _sdmDsdPos, _sdmDsdLen;

    public DspEngine Dsp { get; } = new();
    public Equalizer Eq { get; } = new();
    public Normalizer Normalizer { get; } = new();
    public double CrossfadeSeconds { get => _crossfadeSec; set => _crossfadeSec = Math.Clamp(value, 0, 12); }
    /// <summary>Asked for the following track once the current one is fully decoded. Null, or a source with another rate, ends the stream.</summary>
    public Func<AudioSource, AudioSource?>? GetNext;
    /// <summary>Raised on a pool thread when the audible track changes without a gap.</summary>
    public event Action<AudioSource>? Advanced;
    /// <summary>Raised on a pool thread when the last sample has been consumed.</summary>
    public event Action<AudioSource?>? Ended;

    public Pipeline() { _thread = new Thread(Run) { IsBackground = true, Name = "decode", Priority = ThreadPriority.AboveNormal }; _thread.Start(); }

    public double Volume { get => _target; set => _target = (float)Math.Clamp(value, 0, 1); }
    public double Position { get { lock (_gate) return _seek ?? (_heard == null ? 0 : (double)_heardFrame / _heard.Rate); } }
    public AudioSource? Current { get { lock (_gate) return _heard; } }

    public void Start(AudioSource src, double at = 0)
    {
        lock (_gate)
        {
            Flush(); DropOthers(null);
            _live.Add(src); _heard = src; _needNext = false; _acked = true; _heardFrame = 0; _decFrame = 0; _dsdEnded = false;
            _sdmDopPos = _sdmDopLen = 0; _sdmDsdPos = _sdmDsdLen = 0;
            Dsp.Configure(src.Rate, src.IsDop || src.IsNativeDsd);
            if (src.IsNativeDsd)
            {
                _dec = null; _seek = null;
                if (at > 0) { try { src.Seek(at); } catch { } _heardFrame = (long)(at * src.Rate); }
            }
            else
            {
                _dec = src;
                _limit = Math.Max(4, src.Rate * 2 / BlockFloats); // about one second
                _seek = at > 0 ? at : null;
                Eq.Configure(src.Rate);
                Normalizer.Configure(src.Rate);
            }
            _fadePos = 0; _fadeTotal = 0; _fadeNext = null;
        }
        _work.Release();
    }

    public void Stop() { lock (_gate) { Flush(); DropOthers(null); _dec = _heard = null; _needNext = false; _seek = null; _dsdEnded = false; _sdmDopPos = _sdmDopLen = 0; _sdmDsdPos = _sdmDsdLen = 0; } }

    public void Seek(double seconds)
    {
        seconds = Math.Max(0, seconds);
        AudioSource? directDsd;
        lock (_gate) { directDsd = _heard is { IsNativeDsd: true } or { IsDop: true } ? _heard : null; }
        if (directDsd != null)
        {
            lock (_dsdLock)
            {
                try { directDsd.Seek(seconds); } catch { }
                lock (_gate) { if (_heard == directDsd) { _heardFrame = (long)(seconds * directDsd.Rate); _dsdEnded = false; } }
            }
            return;
        }
        lock (_gate)
        {
            if (_heard == null) return;
            Flush(); DropOthers(_heard);
            _dec = _heard; _needNext = false; _seek = seconds;
            _sdmDopPos = _sdmDopLen = 0; _sdmDsdPos = _sdmDsdLen = 0;
        }
        _work.Release();
    }

    public int ReadNativeDsd(Span<byte> ch0, Span<byte> ch1)
    {
        lock (_dsdLock)
        {
            AudioSource? src;
            lock (_gate) src = _heard;
            if (src == null) return 0;
            if (!src.IsNativeDsd)
            {
                if (src.IsDop || !Dsp.SdmEnabled) return 0;
                int want = Math.Min(ch0.Length, ch1.Length);
                if (want <= 0) return 0;
                int written = 0;
                while (written < want)
                {
                    if (_sdmDsdPos < _sdmDsdLen)
                    {
                        int avail = Math.Min(want - written, _sdmDsdLen - _sdmDsdPos);
                        _sdmDsdL.AsSpan(_sdmDsdPos, avail).CopyTo(ch0.Slice(written, avail));
                        _sdmDsdR.AsSpan(_sdmDsdPos, avail).CopyTo(ch1.Slice(written, avail));
                        _sdmDsdPos += avail;
                        written += avail;
                        continue;
                    }
                    int pcmGot = ReadDouble(_sdmPcmBuf);
                    if (pcmGot <= 0) break;
                    _sdmDsdPos = 0;
                    _sdmDsdLen = Dsp.Sdm.ProcessToNativeDsd(_sdmPcmBuf.AsSpan(0, pcmGot), _sdmDsdL, _sdmDsdR, Dsp.Clipping);
                    if (_sdmDsdLen <= 0) break;
                }
                return written;
            }
            int got = src.ReadNativeDsd(ch0, ch1);
            lock (_gate)
            {
                if (_heard != src) return 0;
                if (got > 0) { _heardFrame += got * 8L; return got; }
                if (!_dsdEnded) { _dsdEnded = true; ThreadPool.QueueUserWorkItem(_ => Ended?.Invoke(src)); }
                return 0;
            }
        }
    }

    /// <summary>Stops background float decoding for DoP when a native integer output pulls via <see cref="ReadDopInt32"/>.</summary>
    internal void EnableDirectDop()
    {
        AudioSource? src;
        double pos;
        lock (_gate)
        {
            src = _heard;
            pos = src != null && src.Rate > 0 ? (double)_heardFrame / src.Rate : 0;
            Flush();
            _dec = null;
            _needNext = false;
            _seek = null;
        }
        if (src?.IsDop == true)
        {
            lock (_dsdLock) { try { src.Seek(pos); } catch { } }
        }
    }

    public int ReadDopInt32(Span<int> outInterleaved)
    {
        lock (_dsdLock)
        {
            AudioSource? src;
            lock (_gate) src = _heard;
            if (src == null) return 0;
            if (!src.IsDop)
            {
                if (src.IsNativeDsd || !Dsp.SdmEnabled) return 0;
                int want = outInterleaved.Length & ~1;
                if (want <= 0) return 0;
                int written = 0;
                while (written < want)
                {
                    if (_sdmDopPos < _sdmDopLen)
                    {
                        int avail = Math.Min(want - written, _sdmDopLen - _sdmDopPos) & ~1;
                        if (avail <= 0) break;
                        _sdmDopBuf.AsSpan(_sdmDopPos, avail).CopyTo(outInterleaved.Slice(written, avail));
                        _sdmDopPos += avail;
                        written += avail;
                        continue;
                    }
                    int pcmGot = ReadDouble(_sdmPcmBuf);
                    if (pcmGot <= 0) break;
                    _sdmDopPos = 0;
                    _sdmDopLen = Dsp.Sdm.ProcessToDopInt32(_sdmPcmBuf.AsSpan(0, pcmGot), _sdmDopBuf, Dsp.Clipping);
                    if (_sdmDopLen <= 0) break;
                }
                return written;
            }
            int got = src.ReadDopInt32(outInterleaved);
            lock (_gate)
            {
                if (_heard != src) return 0;
                if (got > 0) { _heardFrame += got / 2; return got; }
                if (!_dsdEnded) { _dsdEnded = true; ThreadPool.QueueUserWorkItem(_ => Ended?.Invoke(src)); }
                return 0;
            }
        }
    }

    /// <summary>The owner has handled <see cref="Advanced"/>, so asking it for the following track is safe again.</summary>
    public void Acknowledge() { lock (_gate) _acked = true; _work.Release(); }

    /// <summary>The play order changed: forget a following track that was already decoded.</summary>
    public void InvalidateNext()
    {
        lock (_gate)
        {
            if (_heard == null || (_dec == _heard && !_needNext)) return;
            var keep = _q.Where(b => b.Src == _heard && !b.End).ToArray();
            foreach (var b in _q) if (Array.IndexOf(keep, b) < 0) Recycle(b);
            _q.Clear(); foreach (var b in keep) _q.Enqueue(b);
            _queued = _q.Count; _gen++; DropOthers(_heard); _dec = null; _needNext = true;
        }
        _work.Release();
    }

    void Flush() { foreach (var b in _q) Recycle(b); _q.Clear(); foreach (var b in _qFade) Recycle(b); _qFade.Clear(); _queued = 0; _gen++; _fadeNext = null; _fadePos = 0; _fadeTotal = 0; }
    static void Recycle(Block b) { if (b.Data != null) ArrayPool<float>.Shared.Return(b.Data); }
    void DropOthers(AudioSource? keep)
    {
        foreach (var s in _live.Where(s => s != keep).ToArray()) { _live.Remove(s); lock (_dead) _dead.Add(s); }
    }
    // Sources are disposed on the decode thread only, so a decoder is never freed while in use.
    readonly List<AudioSource> _dead = [];

    void Run()
    {
        while (!_stop)
        {
            AudioSource[] dead; lock (_dead) { dead = [.. _dead]; _dead.Clear(); }
            foreach (var d in dead) d.Dispose();

            AudioSource? src; int gen; double? seek; bool next; AudioSource? heard; bool full; AudioSource? fadeSrc; bool needFade;
            lock (_gate)
            {
                src = _dec; gen = _gen; seek = _seek; next = _needNext && _acked; heard = _heard; full = _queued >= _limit;
                fadeSrc = _fadeNext;
                needFade = _crossfadeSec > 0 && fadeSrc == null && src != null && src == heard && !heard.IsDop && !heard.IsNativeDsd && _acked && src.Duration > _crossfadeSec * 2 + 1 && _decFrame >= (long)((src.Duration - _crossfadeSec) * src.Rate);
            }
            if ((src == null && !next && fadeSrc == null) || (full && seek == null && !needFade)) { _work.Wait(full ? 200 : 1000); continue; }

            if (needFade)
            {
                AudioSource? n = null;
                try { n = GetNext?.Invoke(heard!); } catch { }
                lock (_gate)
                {
                    if (gen != _gen || _heard != heard) { if (n != null) lock (_dead) _dead.Add(n); continue; }
                    if (n != null && n.Rate == heard!.Rate) { _live.Add(n); _fadeNext = n; _fadeTotal = Math.Max(1, (long)(_crossfadeSec * n.Rate)); _fadePos = 0; }
                    else if (n != null) lock (_dead) _dead.Add(n);
                }
                continue;
            }

            if (next)
            {
                AudioSource? n = null;
                if (fadeSrc != null)
                {
                    lock (_gate)
                    {
                        if (gen != _gen || _heard != heard) continue;
                        _needNext = false;
                        while (_qFade.Count > 0) { _q.Enqueue(_qFade.Dequeue()); _queued++; }
                        _dec = _fadeNext; _decFrame = _fadePos; _fadeNext = null; _fadeTotal = 0; _fadePos = 0;
                    }
                    continue;
                }
                try { n = GetNext?.Invoke(heard!); } catch { }
                lock (_gate)
                {
                    if (gen != _gen || _heard != heard) { if (n != null) lock (_dead) _dead.Add(n); continue; }
                    _needNext = false;
                    if (n != null && n.Rate == heard!.Rate && n.IsDop == heard.IsDop && !n.IsNativeDsd) { _live.Add(n); _dec = n; _decFrame = 0; }
                    else { if (n != null) lock (_dead) _dead.Add(n); _q.Enqueue(new Block { End = true, Src = heard! }); _queued++; }
                }
                continue;
            }

            if (seek is { } to)
            {
                try { src!.Seek(to); } catch { }
                lock (_gate) { if (gen != _gen) continue; _seek = null; _decFrame = _heardFrame = (long)(to * src!.Rate); }
            }
            var data = ArrayPool<float>.Shared.Rent(BlockFloats); int got = 0;
            try { while (got < BlockFloats) { var n = src!.Read(data.AsSpan(got, BlockFloats - got)); if (n <= 0) break; got += n; } } catch { }
            lock (_gate)
            {
                if (gen != _gen) { ArrayPool<float>.Shared.Return(data); continue; }
                if (got > 0) { _q.Enqueue(new Block { Data = data, Len = got, StartFrame = _decFrame, Src = src! }); _queued++; _decFrame += got / 2; }
                else ArrayPool<float>.Shared.Return(data);
                if (got < BlockFloats)
                {
                    _dec = null; _needNext = true;
                    // Let a queued track finish before looking further ahead than one track.
                    if (_heard != src) _needNext = false;
                }
            }
            if (fadeSrc != null && _qFade.Count < _limit)
            {
                var fdata = ArrayPool<float>.Shared.Rent(BlockFloats); int fgot = 0;
                try { while (fgot < BlockFloats) { var fn = fadeSrc.Read(fdata.AsSpan(fgot, BlockFloats - fgot)); if (fn <= 0) break; fgot += fn; } } catch { }
                lock (_gate)
                {
                    if (gen != _gen || _fadeNext != fadeSrc) ArrayPool<float>.Shared.Return(fdata);
                    else if (fgot > 0) { _qFade.Enqueue(new Block { Data = fdata, Len = fgot, StartFrame = _fadePos, Src = fadeSrc }); _fadePos += fgot / 2; }
                    else ArrayPool<float>.Shared.Return(fdata);
                }
            }
        }
        lock (_gate) { Flush(); DropOthers(null); }
        foreach (var d in _dead) d.Dispose();
    }

    int ReadRawPcmFloat(Span<float> output, out bool isDop)
    {
        var filled = 0; var wake = false; isDop = false;
        lock (_gate)
        {
            isDop = _heard?.IsDop == true;
            while (filled < output.Length && _q.TryPeek(out var b))
            {
                if (b.Src != _heard)
                {
                    var old = _heard; _heard = b.Src; _heardFrame = 0;
                    if (old != null && _live.Remove(old)) lock (_dead) _dead.Add(old);
                    if (_dec == null) _needNext = true; // a very short track was already fully decoded
                    var s = b.Src; _acked = false; ThreadPool.QueueUserWorkItem(_ => Advanced?.Invoke(s)); wake = true;
                }
                if (b.End) { _q.Dequeue(); _queued--; var s = _heard; ThreadPool.QueueUserWorkItem(_ => Ended?.Invoke(s)); break; }
                var n = Math.Min(output.Length - filled, b.Len - b.Pos);
                b.Data.AsSpan(b.Pos, n).CopyTo(output[filled..]);
                if (_fadeTotal > 0 && b.Src == _heard && _heard.Duration > _crossfadeSec)
                {
                    long fadeStart = Math.Max(0, (long)((_heard.Duration - _crossfadeSec) * _heard.Rate));
                    for (var i = 0; i + 1 < n; i += 2)
                    {
                        long curFrame = b.StartFrame + (b.Pos + i) / 2;
                        if (curFrame >= fadeStart && _qFade.TryPeek(out var fb))
                        {
                            double t = Math.Clamp((double)(curFrame - fadeStart) / _fadeTotal, 0, 1);
                            float gOut = (float)Math.Cos(t * Math.PI * 0.5), gIn = (float)Math.Sin(t * Math.PI * 0.5);
                            float inL = fb.Data[fb.Pos++], inR = fb.Data[fb.Pos++];
                            output[filled + i] = output[filled + i] * gOut + inL * gIn;
                            output[filled + i + 1] = output[filled + i + 1] * gOut + inR * gIn;
                            if (fb.Pos >= fb.Len) { _qFade.Dequeue(); Recycle(fb); wake = true; }
                        }
                    }
                }
                b.Pos += n; filled += n; _heardFrame = b.StartFrame + b.Pos / 2;
                if (b.Pos >= b.Len) { _q.Dequeue(); _queued--; Recycle(b); wake = true; }
            }
        }
        if (wake) _work.Release();
        output[filled..].Clear();
        if (isDop) return filled;
        var got = output[..filled];
        Eq.Process(got);
        Normalizer.Process(got);
        return filled;
    }

    /// <summary>Audio callback in 64-bit double. Fills with silence when data is late; returns the samples that were real audio.</summary>
    public int ReadDouble(Span<double> output)
    {
        if (_readFloatBuf.Length < output.Length) _readFloatBuf = new float[output.Length];
        var fSpan = _readFloatBuf.AsSpan(0, output.Length);
        int filled = ReadRawPcmFloat(fSpan, out bool isDop);
        for (int i = 0; i < filled; i++) output[i] = fSpan[i];
        output[filled..].Clear();
        if (isDop || filled == 0) return filled;
        Dsp.ProcessDouble(output[..filled], _target, applyDitherInPlace: false);
        _gain = _target;
        return filled;
    }

    /// <summary>Audio callback. Fills with silence when data is late; returns the floats that were real audio.</summary>
    public int Read(Span<float> output)
    {
        int filled = ReadRawPcmFloat(output, out bool isDop);
        if (isDop) return filled;
        if (Dsp.HasActivePcmDsp && filled > 0)
        {
            if (_readDoubleBuf.Length < filled) _readDoubleBuf = new double[filled];
            var dSpan = _readDoubleBuf.AsSpan(0, filled);
            for (int i = 0; i < filled; i++) dSpan[i] = output[i];
            var cfg = Dsp.CurrentSettings;
            bool dither = cfg.Dither != DitherType.None || cfg.NoiseShaper != NoiseShaperType.None;
            Dsp.ProcessDouble(dSpan, _target, applyDitherInPlace: dither, targetBits: 24);
            _gain = _target;
            for (int i = 0; i < filled; i++) output[i] = (float)dSpan[i];
            return filled;
        }
        var got = output[..filled];
        // Ramp volume over the buffer so changes do not click.
        if (got.Length > 0)
        {
            float g = _gain, step = (_target - g) / (got.Length / 2);
            for (var i = 0; i + 1 < got.Length; i += 2) { g += step; got[i] *= g; got[i + 1] *= g; }
            _gain = _target;
        }
        return filled;
    }

    public void Dispose() { _stop = true; _work.Release(); _thread.Join(3000); }
}
