namespace MusicCenter.Tests;
public class PlayerTests : IDisposable
{
    readonly Temp _d = new(); readonly FakeOutput _o = new(); readonly Player _p; readonly List<Track> _t;
    public PlayerTests() { _p = new Player(_o, x => { lock (this) x(); }, 1); _t = Enumerable.Range(0, 5).Select(i => new Track { Title = $"{i}", Path = _d.Wav($"{i}.wav", 44100, 9000, _ => (short)(i + 1)) }).ToList(); _p.Pipe.Volume = 1; }
    public void Dispose() { _p.Dispose(); _d.Dispose(); }
    int Heard() => (int)Math.Round(_o.Pull(960)[^1] * 32768) - 1;

    [Fact] public void NextPreviousAndEnd()
    {
        _p.Play(_t, 3); Assert.Equal(3, Heard()); _p.Next(); Assert.Equal(4, Heard()); _p.Previous(); Assert.Equal(3, Heard());
        _p.Next(); _p.Next(); Assert.False(_p.Playing);
        _p.SetRepeat(RepeatMode.All); _p.JumpTo(4); _p.Next(); Assert.Equal(0, Heard());
    }
    [Fact] public void PreviousRestartsAfterOneSecond()
    {
        var l = _d.Wav("l.wav", 44100, 44100 * 3, _ => 9); _p.Play([_t[0], new Track { Path = l }], 1); _p.Seek(2); _o.Pull(960); _p.Previous();
        Assert.Equal(1, _p.Index); Assert.True(_p.Position < .1); _p.Previous(); Assert.Equal(0, _p.Index);
    }
    [Fact] public void RepeatOneLoops()
    {
        _p.SetRepeat(RepeatMode.One); _p.Play(_t, 2); var r = _o.Pull(9000 * 2 * 3); Assert.Equal(54000, r.Count); Assert.All(r.Skip(960), v => Assert.Equal(3, (int)Math.Round(v * 32768))); Assert.Equal(2, _p.Index);
    }
    [Fact] public void ShufflePlaysEachOnceStartingWithChosen()
    {
        _p.SetShuffle(true); _p.Play(_t, 3); var seen = new List<int> { _p.Index }; for (var i = 0; i < 4; i++) { _p.Next(); seen.Add(_p.Index); }
        Assert.Equal(3, seen[0]); Assert.Equal([0, 1, 2, 3, 4], seen.Order());
        var cur = _p.Index; _p.SetShuffle(false); Assert.Equal(cur, _p.Index);
    }
    [Fact] public void QueueChangeAfterDecodeAheadIsHonoured()
    {
        _p.Play([_t[0], _t[1]], 0); _o.Pull(960); Thread.Sleep(150); // track 1 is decoded by now
        _p.Enqueue([_t[4]], true); var r = _o.Pull(9000 * 2 * 3 - 960);
        Assert.Equal(9000 * 6 - 960, r.Count); int At(int f) => (int)Math.Round(r[f] * 32768) - 1;
        Assert.Equal(0, At(1000)); Assert.Equal(4, At(18000)); Assert.Equal(1, At(36000));
    }
    [Fact] public void MissingFilesAreSkipped()
    {
        var f = 0; _p.Failed += (_, _) => f++; _t[1].Path = "nope.wav"; _t[2].Path = "nope2.wav"; _p.Play(_t, 1); Assert.Equal(3, _p.Index); Assert.Equal(2, f);
        _p.Play([_t[1], _t[2]], 0); Assert.False(_p.Playing);
    }
    [Fact] public void MissingFileDuringGaplessIsSkipped()
    {
        _t[1].Path = "nope.wav"; _p.Play(_t, 0); _o.Pull(18000); Assert.True(Temp.Until(() => { _o.Pull(2, 5); return _p.Index >= 2; })); Assert.True(_p.Playing);
    }
    [Fact] public void RemovingPlayingTrackMovesOn()
    {
        _p.Play(_t, 1); _p.RemoveAt(0); Assert.Equal("1", _p.Current!.Title); _p.RemoveAt(0); Assert.Equal("2", _p.Current!.Title); Assert.Equal(2, Heard());
        _p.Remove(_t.Select(t => t.Id).ToHashSet()); Assert.Null(_p.Current); Assert.False(_p.Playing);
    }
    [Fact] public void PlaysAreCounted()
    {
        var c = new List<string>(); _p.Played += t => { lock (c) c.Add(t.Title); }; _p.Play(_t, 3); _o.Pull(36000); Assert.True(Temp.Until(() => { _o.Pull(2, 5); return c.Count == 2; })); Assert.Equal(["3", "4"], c);
    }
    [Fact] public void RandomOperationsNeverHangOrThrow()
    {
        var r = new Random(7); _p.Play(_t, 0); var stop = false; var audio = new Thread(() => { var b = new float[882]; while (!stop) { _o.Pipe!.Read(b); Thread.Sleep(0); } }); audio.Start();
        var w = System.Diagnostics.Stopwatch.StartNew();
        while (w.ElapsedMilliseconds < 5000) lock (this) switch (r.Next(9))
        { case 0: _p.Next(); break; case 1: _p.Previous(); break; case 2: _p.Seek(r.NextDouble() * .2); break; case 3: _p.SetShuffle(r.Next(2) == 0); break; case 4: _p.SetRepeat((RepeatMode)r.Next(3)); break; case 5: _p.Toggle(); break; case 6: _p.Enqueue([_t[r.Next(5)]], r.Next(2) == 0); break; case 7: if (_p.Queue.Count > 3) _p.RemoveAt(r.Next(_p.Queue.Count)); break; default: _p.JumpTo(r.Next(_p.Queue.Count)); break; }
        stop = true; audio.Join(); lock (this) { _p.SetRepeat(RepeatMode.Off); _p.SetShuffle(false); _p.Play(_t, 2); } Assert.Equal(2, Heard());
    }
}
