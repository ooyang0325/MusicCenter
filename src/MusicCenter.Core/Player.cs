namespace MusicCenter.Core;

/// <summary>Play queue, transport and play order. All public members are for one (UI) thread; <paramref name="post"/> marshals back to it.</summary>
public sealed class Player : IDisposable
{
    readonly IAudioOutput _out; readonly Action<Action> _post;
    public Pipeline Pipe { get; } = new();
    readonly List<Track> _queue = [];
    readonly object _orderLock = new();
    List<int> _order = []; int _pos = -1;
    readonly Random _rnd;
    int _session;

    public Player(IAudioOutput output, Action<Action> post, int? seed = null)
    {
        _out = output; _post = post; _rnd = seed is { } s ? new Random(s) : new Random();
        Pipe.GetNext = OpenNext;
        Pipe.Advanced += s => _post(() => OnAdvanced(s));
        Pipe.Ended += s => _post(() => OnEnded(s));
    }

    public IReadOnlyList<Track> Queue => _queue;
    public int Index => _pos >= 0 && _pos < _order.Count ? _order[_pos] : -1;
    public Track? Current => Index >= 0 ? _queue[Index] : null;
    public bool Playing { get; private set; }
    public bool Loaded { get; private set; }
    public RepeatMode Repeat { get; private set; }
    public bool Shuffle { get; private set; }
    public string? Device { get; private set; }
    public AudioOutputMode OutputMode => _out.Mode;
    public DsdMode DsdMode => _out.DsdMode;
    public OutputTelemetry? OutputTelemetry => _out.Telemetry;
    public DspSettings DspSettings { get; private set; } = new();

    public void ApplyDspSettings(DspSettings cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        DspSettings = cfg;
        Pipe.Dsp.ApplySettings(cfg);
        Pipe.Normalizer.Enabled = cfg.LoudnessMode == LoudnessMode.DynamicRms;
    }
    public string? ActiveDsdKind => Pipe.Current switch { { IsNativeDsd: true } => "DSD Native", { IsDop: true } => "DoP", _ => null };
    public bool DseeActive => Pipe.Current?.DseeActive == true;
    public Func<Track, DseeUltimatePipeline?>? DseeFactory { get; set; }
    public Func<Track, int, DseeUltimatePipeline?>? DseeFactoryAtRate { get; set; }
    DseeUltimatePipeline? CreateDseeAtRate(Track t, int rate) => DseeFactoryAtRate?.Invoke(t, rate) ?? DseeFactory?.Invoke(t);
    /// <summary>Optional continuation provider for "All Range" playback when the current queue finishes.</summary>
    public Func<Track?, IReadOnlyList<Track>?>? GetNextList { get; set; }
    public double Position => Loaded ? Pipe.Position : _resumeAt;
    double _resumeAt;

    public event Action? Changed;          // current track or play state
    public event Action? QueueChanged;
    public event Action<Track>? Played;    // counted as a play
    public event Action<Track, string>? Failed;

    public void Play(IEnumerable<Track> tracks, int index, bool start = true)
    {
        lock (_orderLock) { _queue.Clear(); _queue.AddRange(tracks); BuildOrder(_queue.Count == 0 ? -1 : Math.Clamp(index, 0, _queue.Count - 1)); }
        QueueChanged?.Invoke();
        Unload();
        if (start && _queue.Count > 0) Load(1); else Changed?.Invoke();
    }

    void BuildOrder(int first)
    {
        _order = Enumerable.Range(0, _queue.Count).ToList();
        if (!Shuffle) { _pos = first; return; }
        if (first >= 0) _order.RemoveAt(first);
        for (var i = _order.Count - 1; i > 0; i--) { var j = _rnd.Next(i + 1); (_order[i], _order[j]) = (_order[j], _order[i]); }
        if (first >= 0) { _order.Insert(0, first); _pos = 0; } else _pos = -1;
    }

    public void JumpTo(int queueIndex)
    {
        if (queueIndex < 0 || queueIndex >= _queue.Count) return;
        lock (_orderLock) { if (Shuffle) BuildOrder(queueIndex); else _pos = queueIndex; }
        Load(1);
    }

    /// <summary>Open the current track, skipping files that cannot be opened in the given direction.</summary>
    void Load(int dir, double at = 0)
    {
        for (var tries = 0; tries < _queue.Count; tries++)
        {
            var t = Current; if (t == null) break;
            _session++;
            DsdTransport[] transports = t.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase) && _out.Mode is AudioOutputMode.Exclusive or AudioOutputMode.Asio && _out.DsdMode != DsdMode.Pcm
                ? _out.DsdMode switch
                {
                    DsdMode.Native => [DsdTransport.Native],
                    DsdMode.Dop => [DsdTransport.Dop],
                    _ => _out.SupportsAutoDop(Device) ? [DsdTransport.Native, DsdTransport.Dop, DsdTransport.Pcm] : [DsdTransport.Native, DsdTransport.Pcm],
                }
                : [DsdTransport.Pcm];

            Exception? lastErr = null;
            foreach (var tr in transports)
            {
                AudioSource? src = null;
                try
                {
                    var dsee = tr == DsdTransport.Pcm ? DseeFactory?.Invoke(t) : null;
                    int? targetRate = null;
                    bool isDsdTrack = t.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase);
                    if (tr == DsdTransport.Pcm)
                    {
                        if (dsee == null && !isDsdTrack && DspSettings.ResamplerTarget != ResamplerTargetMode.Off && t.SampleRate > 0)
                        {
                            int bits = t.BitDepth > 0 ? t.BitDepth : 24;
                            int dacMax = _out.Mode == AudioOutputMode.Shared ? AudioSource.MaxRate : _out.NegotiateRate(Device, 384000, bits);
                            int resolved = PcmResampler.ResolveTargetRate(t.SampleRate, DspSettings.ResamplerTarget, DspSettings.ResamplerFixedRate, dacMax);
                            int best = _out.NegotiateRate(Device, resolved, bits);
                            if (best != t.SampleRate) targetRate = best;
                        }
                        else
                        {
                            var desired = dsee != null ? dsee.OutputRate : (isDsdTrack ? 176400 : (t.SampleRate > 0 ? Math.Min(t.SampleRate, AudioSource.MaxRate) : 0));
                            if (desired > 0)
                            {
                                var best = _out.NegotiateRate(Device, desired, dsee != null ? 24 : (t.BitDepth > 0 ? t.BitDepth : 24));
                                if (dsee != null && best != dsee.OutputRate)
                                    dsee = best is 48000 or 96000 or 192000 ? CreateDseeAtRate(t, best) : null;
                                if (dsee == null && best != desired) targetRate = best;
                            }
                        }
                    }

                    if ((DspSettings.LoudnessMode == LoudnessMode.EbuR128Track || DspSettings.LoudnessMode == LoudnessMode.EbuR128Album) && t.LoudnessLufs.HasValue)
                    {
                        double tpLinear = t.TruePeakDbfs.HasValue ? Math.Pow(10.0, t.TruePeakDbfs.Value / 20.0) : 0.0;
                        Pipe.Dsp.ReplayGainLinear = EbuR128Analyzer.ComputeReplayGainLinear(t.LoudnessLufs.Value, tpLinear, DspSettings.TargetLufs, DspSettings.PreventLoudnessClipping);
                    }
                    else
                    {
                        Pipe.Dsp.ReplayGainLinear = 1.0;
                    }

                    src = AudioSource.Open(t.Path, new Token(t, _session), AudioSource.MaxRate, dsee, tr, t.BitDepth, targetRate, DspSettings.ResamplerFilter);
                    Pipe.Start(src, at); src = null;
                    int outRate = Pipe.Current!.Rate;
                    if (tr == DsdTransport.Pcm && !isDsdTrack && DspSettings.SdmModulator != SdmModulatorType.Off && _out.Mode is AudioOutputMode.Exclusive or AudioOutputMode.Asio)
                    {
                        outRate = (_out.Mode == AudioOutputMode.Asio && _out.DsdMode is DsdMode.Auto or DsdMode.Native)
                            ? Pipe.Dsp.Sdm.ActualDsdRate
                            : Pipe.Dsp.Sdm.DopSampleRate;
                    }
                    _out.Open(Device, outRate, Pipe);
                    _out.Start();
                    Loaded = Playing = true; _resumeAt = 0;
                    Changed?.Invoke();
                    return;
                }
                catch (Exception e) { lastErr = e; src?.Dispose(); Pipe.Stop(); }
            }
            Failed?.Invoke(t, lastErr?.Message ?? "Playback failed.");
            lock (_orderLock) { var n = _pos + dir; if (n < 0 || n >= _order.Count) break; _pos = n; }
            at = 0;
        }
        Unload(); Changed?.Invoke();
    }
    sealed record Token(Track Track, int Session);

    void Unload() { _out.Pause(); Pipe.Stop(); Loaded = Playing = false; _resumeAt = 0; }

    public void Toggle()
    {
        if (!Loaded) { if (Current == null && _queue.Count > 0) lock (_orderLock) BuildOrder(0); if (Current != null) Load(1, _resumeAt); return; }
        if (Playing) _out.Pause(); else _out.Start();
        Playing = !Playing; Changed?.Invoke();
    }
    public void Stop() { Unload(); Changed?.Invoke(); }

    public void Next()
    {
        Track? last = null;
        var exhausted = false;
        lock (_orderLock)
        {
            if (_order.Count == 0) return;
            if (_pos + 1 < _order.Count) _pos++;
            else if (Repeat == RepeatMode.All) Wrap();
            else { last = Current; exhausted = true; }
        }
        if (exhausted)
        {
            if (GetNextList?.Invoke(last) is { Count: > 0 } nextList) { Play(nextList, 0, true); return; }
            Unload(); Changed?.Invoke(); return;
        }
        Load(1);
    }
    void Wrap() { if (Shuffle) { BuildOrder(-1); } _pos = 0; }

    public void Previous()
    {
        if (Loaded && Position > 1.0) { Seek(0); return; }
        lock (_orderLock) { if (_pos > 0) _pos--; else if (Repeat == RepeatMode.All && _order.Count > 0) _pos = _order.Count - 1; else if (_pos < 0) return; }
        Load(-1);
    }

    public void Seek(double s)
    {
        if (!Loaded) { _resumeAt = s; return; }
        // Dropping the handle within 0.4 s of the end counts as finishing the track, as in Music Center.
        if (Playing && Pipe.Current is { Duration: > 1 } c && s > c.Duration - .4) { Next(); return; }
        Pipe.Seek(s);
    }

    public void SetRepeat(RepeatMode r) { Repeat = r; Pipe.InvalidateNext(); Changed?.Invoke(); }
    public void SetShuffle(bool on)
    {
        lock (_orderLock) { var cur = Index; Shuffle = on; BuildOrder(cur); }
        Pipe.InvalidateNext(); Changed?.Invoke();
    }

    public IReadOnlyList<(string Name, bool Default)> Outputs() => _out.Devices();

    public void SetDevice(string? name)
    {
        if (Device == name) return;
        Device = name;
        if (!Loaded) return;
        var was = Playing;
        Load(1, Position);
        if (!was && Playing) { _out.Pause(); Playing = false; Changed?.Invoke(); }
    }

    public void SetOutputMode(AudioOutputMode mode)
    {
        if (_out.Mode == mode) return;
        _out.Mode = mode;
        Device = null;
        if (!Loaded) return;
        var was = Playing;
        Load(1, Position);
        if (!was && Playing) { _out.Pause(); Playing = false; Changed?.Invoke(); }
    }

    public void SetDsdMode(DsdMode mode)
    {
        if (_out.DsdMode == mode) return;
        _out.DsdMode = mode;
        if (!Loaded || Current?.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase) != true) return;
        var was = Playing;
        Load(1, Position);
        if (!was) { _out.Pause(); Playing = false; Changed?.Invoke(); }
    }

    public void Enqueue(IEnumerable<Track> tracks, bool next)
    {
        var add = tracks.ToList(); if (add.Count == 0) return;
        lock (_orderLock)
        {
            if (_queue.Count == 0) { _queue.AddRange(add); BuildOrder(0); }
            else if (next)
            {
                var at = Math.Max(0, Index) + 1;
                _queue.InsertRange(at, add);
                for (var i = 0; i < _order.Count; i++) if (_order[i] >= at) _order[i] += add.Count;
                _order.InsertRange(_pos + 1, Enumerable.Range(at, add.Count));
            }
            else { _order.AddRange(Enumerable.Range(_queue.Count, add.Count)); _queue.AddRange(add); }
        }
        Pipe.InvalidateNext(); QueueChanged?.Invoke();
    }

    public void RemoveAt(int q) => RemoveWhere((_, i) => i == q);
    /// <summary>Drop deleted tracks from the queue. Removing the playing one moves to what follows it.</summary>
    public void Remove(ISet<string> ids) => RemoveWhere((t, _) => ids.Contains(t.Id));
    void RemoveWhere(Func<Track, int, bool> match)
    {
        bool lost, was = Playing;
        lock (_orderLock)
        {
            var gone = new HashSet<int>(); for (var i = 0; i < _queue.Count; i++) if (match(_queue[i], i)) gone.Add(i);
            if (gone.Count == 0) return;
            var cur = Index; lost = gone.Contains(cur);
            var before = _order.Take(Math.Max(0, _pos)).Count(i => !gone.Contains(i));
            var map = new int[_queue.Count]; var n = 0; for (var i = 0; i < map.Length; i++) map[i] = gone.Contains(i) ? -1 : n++;
            _order = _order.Where(i => map[i] >= 0).Select(i => map[i]).ToList();
            for (var i = _queue.Count - 1; i >= 0; i--) if (gone.Contains(i)) _queue.RemoveAt(i);
            _pos = _pos < 0 ? -1 : before < _order.Count ? before : -1;
        }
        QueueChanged?.Invoke();
        if (!lost) { Pipe.InvalidateNext(); return; }
        Unload();
        if (was && Current != null) Load(1); else Changed?.Invoke();
    }

    // Decode thread.
    AudioSource? OpenNext(AudioSource cur)
    {
        Track? t;
        lock (_orderLock)
        {
            if (Repeat == RepeatMode.One) t = Current;
            else if (_pos + 1 < _order.Count) t = _queue[_order[_pos + 1]];
            else if (Repeat == RepeatMode.All && !Shuffle && _order.Count > 0) t = _queue[_order[0]];
            else t = null;
        }
        return t == null ? null : AudioSource.Open(t.Path, new Token(t, ((Token)cur.Tag!).Session), AudioSource.MaxRate, DseeFactory?.Invoke(t), cur.IsDop && t.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase) ? DsdTransport.Dop : DsdTransport.Pcm, t.BitDepth);
    }

    bool Stale(AudioSource? s) => !Loaded || s?.Tag is not Token t || t.Session != _session;

    void OnAdvanced(AudioSource s)
    {
        if (Stale(s)) return;
        if (Current is { } done) Played?.Invoke(done);
        lock (_orderLock) if (Repeat != RepeatMode.One) _pos = _pos + 1 < _order.Count ? _pos + 1 : 0;
        Pipe.Acknowledge(); Changed?.Invoke();
    }

    void OnEnded(AudioSource? s)
    {
        if (Stale(s)) return;
        if (Current is { } done) Played?.Invoke(done);
        if (Repeat == RepeatMode.One) Load(1); else Next();
    }

    public void Dispose() { _out.Pause(); _out.Dispose(); Pipe.Dispose(); }
}
