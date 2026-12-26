namespace MusicCenter.Tests;
/// <summary>What recognition and 12 TONE ANALYSIS leave in files, in the library and on the player.</summary>
public class TrackInfoTests : IDisposable
{
    readonly Temp _d = new(); public void Dispose() => _d.Dispose();
    static readonly byte[] Data = Smfmf.Write([new("STBF", Enumerable.Range(0, 36).Select(i => (byte)i).ToArray())]);
    static readonly RecognizedTrack Found = new() { MusicId = "mb:1", Title = "New", Artist = "A", Album = "B", Year = 1999, TrackNo = 4 };
    async Task<(Library, Track)> One(string fx, string to) { var l = _d.Lib(); await l.Import([_d.Fx(fx, to)], Temp.Post); return (l, l.Tracks.Single()); }

    [Fact] public async Task OverwriteReplacesAndFillKeeps()
    {
        var (l, t) = await One("t.mp3", "m/x.mp3"); l.Edit(t, new TagEdit { Title = "Old", Artist = "", Album = "", Year = 0, TrackNo = 0 });
        TrackInfo.Apply(l, t, Found, false, true, true); Assert.Equal(("Old", "A", 1999, "mb:1", 1), (t.Title, t.Artist, t.Year, t.MusicId, t.MusicIdState));
        TrackInfo.Apply(l, t, Found, true, true, true); Assert.Equal("New", t.Title); Assert.Equal("New", Tags.Read(t.Path, l.Covers)!.Title);
        l.Save(); Assert.Equal(1, _d.Lib().Tracks[0].MusicIdState);
        TrackInfo.Apply(l, t, null, false, true, true); Assert.Equal((-1, "New"), (t.MusicIdState, t.Title));
    }

    [Theory] [InlineData("t.mp3", true)] [InlineData("hr.flac", true)] [InlineData("alac.m4a", true)] [InlineData("src.wav", false)]
    public async Task DataGoesToThePlayerAndSurvivesTagEdits(string fx, bool inFile)
    {
        var (l, t) = await One(fx, "m/" + fx); Assert.Equal(0, t.ToneState); Assert.Equal(inFile, l.Tone.Save(t, Data)); Assert.Equal(!inFile, l.Tone.Has(t.Id));
        l.Edit(t, new TagEdit { Title = "Edited" }); Assert.Equal(Data, l.Tone.Find(t));
        Directory.CreateDirectory(_d["dev/MUSIC"]); var dev = Device.Manual(_d["dev"]);
        var r = dev.Transfer([t], null, 0, l.Covers, tone: l.Tone); Assert.Empty(r.Failed); Assert.Equal(1, r.Copied);
        Assert.Equal(inFile ? Data : null, SmfmfTag.Read(Library.Scan(dev.MusicDir).Single())); Assert.Equal(1, dev.Transfer([t], null, 0, l.Covers, tone: l.Tone).Skipped);
        // A format with room for the data gets it, wherever it was kept.
        r = dev.Transfer([t], TargetFormat.Flac, 0, l.Covers, tone: l.Tone); Assert.Empty(r.Failed); Assert.Equal(Data, SmfmfTag.Read(Library.Scan(dev.MusicDir).Single(f => f.EndsWith(".flac"))));
        l.Remove([t]); Assert.False(l.Tone.Has(t.Id));
    }

    [Fact] public async Task DataKeptBesideAReadOnlyFileIsPutIntoTheCopyOnce()
    {
        var (l, t) = await One("t.mp3", "m/x.mp3"); l.Tone.Write(t.Id, Data); Directory.CreateDirectory(_d["dev/MUSIC"]); var dev = Device.Manual(_d["dev"]);
        Assert.Equal(1, dev.Transfer([t], null, 0, l.Covers, tone: l.Tone).Copied); Assert.Equal(Data, SmfmfTag.Read(Library.Scan(dev.MusicDir).Single())); Assert.Null(SmfmfTag.Read(t.Path));
        Assert.Equal(1, dev.Transfer([t], null, 0, l.Covers, tone: l.Tone).Skipped);
    }

    [Fact] public async Task ImportRecognisesFilesAnalysedElsewhere()
    {
        var p = _d.Fx("t.mp3", "m/x.mp3"); SmfmfTag.Write(p, Data); var l = _d.Lib(); await l.Import([p], Temp.Post); Assert.Equal(1, l.Tracks[0].ToneState);
    }

    [InstalledFact] public async Task ShortSongsAreMarkedAndMissingFilesAreNot()
    {
        var (l, t) = await One("t.mp3", "m/x.mp3"); var tables = ToneTables.Load(InstalledFactAttribute.Dll!);
        Assert.False(TrackInfo.Analyze(l, t, tables)); Assert.Equal(-1, t.ToneState); t.ToneState = 0; File.Delete(t.Path);
        Assert.Throws<FileNotFoundException>(() => TrackInfo.Analyze(l, t, tables)); Assert.Equal(0, t.ToneState);
        var w = _d.Wav("m/long.wav", 44100, 44100 * 40, i => (short)(8000 * Math.Sin(i * .05) * (i % 22050 < 9000 ? 1 : .2))); await l.Import([w], Temp.Post); var s = l.FindPath(w)!;
        Assert.True(TrackInfo.Analyze(l, s, tables)); Assert.Equal(1, s.ToneState); Assert.True(Smfmf.HasTone(l.Tone.Find(s)!));
    }

    [Fact] public void CdTitlesComeFromTheLookup()
    {
        foreach (var i in new[] { 1, 2 }) _d.Fx("a16.aiff", $"cd/{i} Audio Track.aiff");
        var info = new RecognizedAlbum { Title = "B", Tracks = [Found with { Title = "One" }, Found with { Title = "Two", Artist = "C" }], Matches = [new("1", 0, 0, 1), new("2", 1, 1, 1)] };
        var f = CdImport.Rip(_d["cd"], "B", "A", _d["lib"], info: info); var t = f.Select(x => Tags.Read(x, new CoverCache(_d.Dir))!).ToList();
        Assert.Equal([("One", "A", 1), ("Two", "C", 2)], t.Select(x => (x.Title, x.Artist, x.TrackNo)));
    }
}
