using System.Text;
namespace MusicCenter.Tests;
public class LibraryTests : IDisposable
{
    readonly Temp _d = new(); public void Dispose() => _d.Dispose();

    [Fact] public void ParallelImportsSharingOneCoverAllSucceed()
    {
        for (var round = 0; round < 20; round++)
        {
            using var d = new Temp(); var cc = new CoverCache(d.Dir); var img = new byte[200000]; new Random(round).NextBytes(img);
            var names = new System.Collections.Concurrent.ConcurrentBag<string?>(); Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ => names.Add(cc.Store(img)));
            Assert.Single(names.Distinct()); Assert.NotNull(names.First()); Assert.Single(Directory.GetFiles(d.Dir));
        }
    }
    static void Tag(string p, string title, string artist, string album, string aa = "", int no = 0, int disc = 0) => Tags.Write(p, new TagEdit { Title = title, Artist = artist, Album = album, AlbumArtist = aa, TrackNo = no, DiscNo = disc });

    [Theory] [InlineData("src.wav")] [InlineData("t.mp3")] [InlineData("aac.m4a")] [InlineData("alac.m4a")] [InlineData("hr.flac")] [InlineData("t.wma")] [InlineData("a16.aiff")] [InlineData("t.dsf")]
    public void TagsRoundTrip(string f)
    {
        var p = _d.Fx(f, "x/" + f); var pic = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        Tags.Write(p, new TagEdit { Title = "夜に駆ける", Artist = "甲; 乙", Album = "專輯", AlbumArtist = "群星", Genre = "J-Pop", Composer = "作曲", Year = 2020, TrackNo = 3, TrackCount = 12, DiscNo = 1, DiscCount = 2, Cover = pic });
        var c = new CoverCache(_d.Dir); var t = Tags.Read(p, c)!;
        Assert.Equal(("夜に駆ける", "甲; 乙", "專輯", "群星", "J-Pop", 2020, 3, 1), (t.Title, t.Artist, t.Album, t.AlbumArtist, t.Genre, t.Year, t.TrackNo, t.DiscNo)); Assert.NotNull(t.Cover);
        using var s = AudioSource.Open(p); Assert.True(s.Read(new float[8192]) > 0); Assert.Single(Directory.GetFiles(_d["x"]));
    }

    [Fact] public void RepairsMislabelledBig5()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); var bad = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("周杰倫"));
        Assert.Equal("周杰倫", Tags.Fix(bad)); Assert.Equal("周杰倫", Tags.Fix(Encoding.Latin1.GetString(Encoding.GetEncoding(950).GetBytes("周杰倫")))); Assert.Equal("Björk", Tags.Fix("Björk")); Assert.Equal("Café del Mar", Tags.Fix("Café del Mar")); Assert.Equal("稻香", Tags.Fix("稻香"));
    }

    [Fact] public async Task ImportsSkipsAndPersists()
    {
        _d.Fx("t.mp3", "m/a/1.mp3"); _d.Fx("src.wav", "m/a/2.wav"); _d.Fx("t.mp3", "m/.hidden/3.mp3"); _d.Fx("t.mp3", "m/a/._1.mp3"); File.WriteAllText(_d["m/a/bad.mp3"], "junk"); File.WriteAllText(_d["m/n.txt"], "x");
        var l = _d.Lib(); var r = await l.Import([_d["m"]], Temp.Post); Assert.Equal((2, 0, 1), (r.Added, r.Skipped, r.Failed));
        r = await l.Import([_d["m"]], Temp.Post); Assert.Equal((0, 2), (r.Added, r.Skipped));
        l.Tracks[0].Rating = 4; l.CreatePlaylist("P", l.Tracks); l.Save(); var k = _d.Lib(); Assert.Equal(2, k.Tracks.Count); Assert.Equal(4, k.Tracks[0].Rating); Assert.Equal(2, k.TracksOf(k.Playlists[0]).Count);
    }

    [Fact] public async Task WatchedFolderDoesNotResurrectRemovedTracks()
    {
        _d.Fx("t.mp3", "m/1.mp3"); var l = _d.Lib(); await l.Import([_d["m"]], Temp.Post, fromWatch: true); l.CreatePlaylist("P", l.Tracks); l.Remove([l.Tracks[0]]); Assert.True(File.Exists(_d["m/1.mp3"])); Assert.Empty(l.Playlists[0].TrackIds); l.Save();
        l = _d.Lib(); Assert.Equal(0, (await l.Import([_d["m"]], Temp.Post, fromWatch: true)).Added); Assert.Equal(1, (await l.Import([_d["m"]], Temp.Post)).Added);
    }

    [Fact] public async Task CopiesIntoLibraryWithoutOverwriting()
    {
        foreach (var x in new[] { "x", "y" }) Tag(_d.Fx("t.mp3", $"m/{x}/s.mp3"), "A/B:C?", "AC/DC", "Al.", no: 3);
        var l = _d.Lib(); l.Settings.CopyToLibrary = true; l.Settings.LibraryFolder = _d["lib"]; await l.Import([_d["m"]], Temp.Post);
        var f = Directory.GetFiles(_d["lib"], "*", SearchOption.AllDirectories).Order().ToArray(); Assert.Equal(2, f.Length); Assert.All(l.Tracks, t => Assert.StartsWith(_d["lib"], t.Path));
        Assert.Contains(Path.Combine(_d["lib"], "AC_DC", "Al", "03-A_B_C_.mp3"), f); Assert.True(File.Exists(_d["m/x/s.mp3"]));
    }

    [Fact] public void GroupsAlbums()
    {
        Track T(string dir, string title, string artist, string album, string aa = "", int d = 0, int n = 0) => new() { Path = Path.Combine(_d.Dir, dir, title), Title = title, Artist = artist, Album = album, AlbumArtist = aa, DiscNo = d, TrackNo = n };
        var a = Library.BuildAlbums([T("1", "b", "X", "Same", d: 2, n: 1), T("1", "a", "X", "Same", d: 1, n: 9), T("2", "c", "Y", "Same"), T("3", "d", "P", "Mix"), T("3", "e", "Q", "Mix"), T("4", "f", "Z feat W", "Solo", "Z"), T("5", "g", "Z", "Solo", "z")]);
        Assert.Equal(4, a.Count); Assert.Equal(["a", "b"], a.Single(x => x.Artist == "X").Tracks.Select(t => t.Title)); Assert.True(a.Single(x => x.Title == "Mix").IsCompilation); Assert.Equal(2, a.Single(x => x.Title == "Solo").Tracks.Count);
    }

    [Fact] public void SearchIgnoresCaseWidthAndAccents()
    {
        var t = new Track { Title = "Ｈｅｌｌｏ Café", Artist = "周杰倫" }; Assert.True(Library.Matches(t, ["hello", "cafe"])); Assert.True(Library.Matches(t, ["杰倫"])); Assert.False(Library.Matches(t, ["hello", "nope"]));
    }

    [Fact] public async Task PlaylistsRoundTripAndImport()
    {
        _d.Fx("t.mp3", "m/歌 1.mp3"); _d.Fx("src.wav", "m/sub/2.wav"); PlaylistFile.Write(_d["m/我的.m3u8"], [(_d["m/歌 1.mp3"], new Track { Title = "x", Artist = "y", Duration = 3 }), (_d["m/sub/2.wav"], null)]);
        Assert.Contains("\nsub/2.wav", File.ReadAllText(_d["m/我的.m3u8"])); Assert.Equal([_d["m/歌 1.mp3"], _d["m/sub/2.wav"]], PlaylistFile.Read(_d["m/我的.m3u8"]));
        var l = _d.Lib(); var r = await l.Import([_d["m/我的.m3u8"]], Temp.Post); Assert.Equal((2, 1), (r.Added, r.Playlists)); Assert.Equal("我的", l.Playlists[0].Title);
        await l.Import([_d["m/我的.m3u8"]], Temp.Post); Assert.Single(l.Playlists);
    }

    [Fact] public void DamagedLibraryIsKept()
    {
        Directory.CreateDirectory(_d["app"]); File.WriteAllText(_d["app/library.json"], "{broken"); var l = _d.Lib(); Assert.NotNull(l.LoadWarning); Assert.Equal("{broken", File.ReadAllText(l.LoadWarning!));
    }

    [Fact] public async Task ImportsWindowsDatabase()
    {
        _d.Fx("t.mp3", "mac/Artist/a b.mp3"); _d.Fx("src.wav", "mac/B/2.wav"); Directory.CreateDirectory(_d["db"]);
        File.WriteAllLines(_d["db/tracks.db"], [
            """{"_id":"1","title":"old","file":{"uri":"file:///C:/Users/me/Music/Artist/a%20b.mp3"},"playCount":1}""",
            """{"_id":"1","title":"Kept","file":{"uri":"file:///C:/Users/me/Music/Artist/a%20b.mp3"},"playCount":12,"lastPlayDate":{"$$date":1700000000000},"rating":{"mode":"manual","manual":4}}""",
            """{"_id":"2","title":"T2","file":{"uri":"C:\\Users\\me\\Music\\B\\2.wav"},"playCount":0}""", """{"_id":"3","file":{"uri":"file:///C:/Users/me/Music/gone.mp3"}}""", """{"_id":"4","file":{"uri":"file:///D:/x.mp3"}}""", """{"$$deleted":true,"_id":"4"}""", "{torn"]);
        File.WriteAllLines(_d["db/playlists.db"], ["""{"_id":"p","title":"最愛","_trackIds":["2","1","3"]}"""]);
        Assert.Equal(@"C:\Users\me\Music\", LegacyImport.CommonRoot(_d["db"])); var l = _d.Lib();
        for (var i = 0; i < 2; i++) { var r = await LegacyImport.Run(l, LegacyImport.FindDb(_d.Dir)!, @"C:\Users\me\Music\", _d["mac"], Temp.Post); Assert.Equal((2, 1), (r.Tracks, r.Missing)); }
        Assert.Equal(2, l.Tracks.Count); var t = l.FindPath(_d["mac/Artist/a b.mp3"])!; Assert.Equal((12, 4, 2023), (t.PlayCount, t.Rating, t.LastPlayed!.Value.Year)); Assert.Equal(t.Id, l.TracksOf(Assert.Single(l.Playlists))[1].Id);
    }

    [Fact] public void WalkmanTransfer()
    {
        Directory.CreateDirectory(_d["wm/Music"]); File.WriteAllText(_d["wm/default-capability.xml"], "<c><model>NW-A105</model></c>"); var c = new CoverCache(_d["c"]); Directory.CreateDirectory(_d["c"]);
        var w = Device.Detect(_d["wm"])!; Assert.Equal("NW-A105", w.Name); Assert.True(w.IsWalkman); Assert.Null(Device.Detect(_d["c"]));
        var a = _d.Fx("t.mp3", "m/1.mp3"); Tag(a, "One", "AC/DC", "Al", no: 1); var b = _d.Fx("hr.wav", "m/2.wav"); Tag(b, "Two", "AC/DC", "Al", no: 2); var g = new Track { Path = _d["none.mp3"], Title = "Gone" };
        var ts = new[] { Tags.Read(a, c)!, Tags.Read(b, c)!, g }; var r = w.Transfer(ts, TargetFormat.Flac, 0, c, playlist: "清單");
        Assert.Equal((2, 0, 1), (r.Copied, r.Skipped, r.Failed.Count)); Assert.Equal(["01-One.flac", "02-Two.flac"], Directory.GetFiles(Path.Combine(w.MusicDir, "AC_DC", "Al")).Select(Path.GetFileName).Order());
        Assert.Equal(2, PlaylistFile.Read(Path.Combine(w.MusicDir, "清單.m3u8")).Count(File.Exists)); r = w.Transfer(ts[..2], TargetFormat.Flac, 0, c); Assert.Equal((0, 2), (r.Copied, r.Skipped));
        r = w.Transfer(ts[..1], null, 0, c); Assert.Equal(1, r.Copied); var on = w.ReadTracks(c); Assert.Equal(3, on.Count);
        Assert.Throws<InvalidOperationException>(() => w.Delete([ts[0]])); Assert.True(File.Exists(a)); w.Delete(on); Assert.False(Directory.Exists(Path.Combine(w.MusicDir, "AC_DC")));
    }

    [Fact] public async Task WatchFires()
    {
        Directory.CreateDirectory(_d["w"]); var hit = new TaskCompletionSource(); using var w = new FolderWatch(() => hit.TrySetResult()); w.Set([_d["w"]]); _d.Fx("t.mp3", "w/x.mp3"); await hit.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
