using System.IO.Compression;
using System.Net;
using System.Text;
namespace MusicCenter.Tests;

/// <summary>Music recognition against canned answers; nothing here touches the network.</summary>
public class MusicIdTests
{
    // Printed by AcoustID.NET, an independent port of Chromaprint, for the signal in S.
    const string Reference = "AQAAS8siScoUSfgvNJ8YTM4y_LiG6IfecMhixVwxpVmO_MSPpyxCmdmFOketHM2VB6dH_MGjHRfDYx_EbdyCu1RxuXhzcGZSws2EWYqQOOmRB39w5YWb6HiH97gRMd-hKnpCnHYh6cmHPAt2XL-IJwuS0A_S9Ad5Fr9kPHbwRXBTSZjFB0mTbEdsHU9wJZoDN9mH2_iNH293PMd--C34Y8d1PM1yfE-EKWF2aFPaBpe547inCQAUQVQYjJwTBgHgCACQSEABsQYIyZQFCAlphDeGEUCcB0QIxAABAjqhKEUMGseIAMgKKJQkQQBljADGPA";
    static short S(int i, int rate) { var f = 110 * Math.Pow(2, i / (rate / 4) * 7 % 36 / 12.0); return (short)Math.Round(9000 * Math.Sin(2 * Math.PI * f * i / rate) + 5000 * Math.Sin(3 * Math.PI * f * i / rate)); }

    /// <summary>Delays pass at once and move the clock, so waiting can be measured without waiting.</summary>
    sealed class Clock : TimeProvider
    {
        long _t = 1_000_000_000; public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _t);
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period) { if (due > TimeSpan.Zero) Interlocked.Add(ref _t, due.Ticks); if (due != Timeout.InfiniteTimeSpan) ThreadPool.QueueUserWorkItem(_ => cb(state)); return new None(); }
        sealed class None : ITimer { public bool Change(TimeSpan a, TimeSpan b) => true; public void Dispose() { } public ValueTask DisposeAsync() => default; }
    }

    sealed class Web(Clock? clock = null) : HttpMessageHandler
    {
        public readonly List<(string Url, string Body, double At, HttpRequestMessage Msg)> Log = []; readonly List<(string Part, Func<HttpResponseMessage> Answer)> _on = [];
        public Web On(string part, Func<HttpResponseMessage> a) { _on.Add((part, a)); return this; }
        public Web On(string part, string body) => On(part, () => new(HttpStatusCode.OK) { Content = new StringContent(body) });
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); var body = "";
            if (q.Content != null)
            {
                var b = await q.Content.ReadAsByteArrayAsync(ct);
                if (q.Content.Headers.ContentEncoding.Contains("gzip")) { using var z = new GZipStream(new MemoryStream(b), CompressionMode.Decompress); using var m = new MemoryStream(); z.CopyTo(m); b = m.ToArray(); }
                body = Encoding.UTF8.GetString(b);
            }
            var url = Uri.UnescapeDataString(q.RequestUri!.AbsoluteUri); lock (Log) Log.Add((url, body, (clock?.GetTimestamp() ?? 0) / 1e7, q));
            foreach (var (p, a) in _on) if (url.Contains(p) || body.Contains(p)) return a();
            return new(HttpStatusCode.NotFound);
        }
        public string All => string.Join("\n", Log.Select(l => l.Url + " " + l.Body + " " + l.Msg.Headers));
    }

    static (MusicBrainzService S, Web W) Mb(Temp t, string key = "", string user = "", string? fp = "AQAAFP", string cache = "ids")
    { var c = new Clock(); var w = new Web(c); return (new(t[cache], key, user, w, new RateGate(TimeSpan.FromSeconds(1), c), (_, _) => fp, acoustIdGate: new RateGate(TimeSpan.FromSeconds(.4), c)), w); }
    static Track T(string title, string artist = "", string album = "", int no = 0, double d = 0, string path = "/home/x/Music/a.flac") => new() { Title = title, Artist = artist, Album = album, TrackNo = no, Duration = d, Path = path };
    static HttpResponseMessage Status(int code, int? retry = null) { var r = new HttpResponseMessage((HttpStatusCode)code); if (retry is { } s) r.Headers.RetryAfter = new(TimeSpan.FromSeconds(s)); return r; }
    static async Task<MusicIdException> Fails(MusicIdError why, Func<Task> f) { var e = await Assert.ThrowsAsync<MusicIdException>(f); Assert.Equal(why, e.Reason); return e; }

    static string Credit(string n) => $$"""[{"name":"{{n}}","joinphrase":"","artist":{"name":"{{n}}"} }]""";
    static string Release(string id, string title, string artist, (string Title, int Ms)[] tracks, string extra = "", string prefix = "") =>
        $$"""{"id":"{{id}}","title":"{{title}}","status":"Official","date":"1999-03-10","country":"JP","artist-credit":{{Credit(artist)}},"release-group":{"id":"g-{{id}}","primary-type":"Album","genres":[{"name":"j-pop","count":3}] },"cover-art-archive":{"front":true},{{extra}}"media":[{"position":1,"format":"CD","track-count":{{tracks.Length}},"tracks":[{{string.Join(",", tracks.Select((x, i) => $$"""{"id":"t{{i}}","position":{{i + 1}},"number":"{{i + 1}}","title":"{{x.Title}}","length":{{x.Ms}},"recording":{"id":"{{prefix}}r{{i + 1}}","title":"{{x.Title}}"} }"""))}}]}]}""";
    static readonly (string, int)[] Three = [("Alpha Song", 200000), ("Beta Song", 250000), ("Gamma Song", 180000)];
    static string Hits(string kind, params string[] items) => $$"""{"{{kind}}":[{{string.Join(",", items)}}]}""";
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    static HttpResponseMessage Bytes(byte[] b) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(b) };
    static HttpResponseMessage To(string url, int code = 302) { var r = Status(code); r.Headers.Location = new(url); return r; }

    // ---- fingerprint

    [Fact] public void Fingerprint_matches_an_independent_implementation() { var x = new short[44100 * 12]; for (var i = 0; i < x.Length; i++) x[i] = S(i, 44100); Assert.Equal(Reference, Fingerprint.Encode(Fingerprint.Raw(x, 44100))); }
    [Fact] public void Fingerprint_of_silence_is_the_published_one()
    {
        var fp = Fingerprint.Raw(new short[130 * 1024], 44100); // upstream test_api.cpp, Test2Silence*
        Assert.Equal([627964279u, 627964279u, 627964279u], fp); Assert.Equal("AQAAA0mUaEkSRZEGAA", Fingerprint.Encode(fp)); Assert.Equal("NwAAAkEA", Fingerprint.Encode([1, 0], 55));
    }
    [Fact] public void Fingerprint_reads_files_and_tolerates_bad_ones()
    {
        using var t = new Temp(); Assert.Equal(Reference, Fingerprint.Compute(t.Wav("a.wav", 44100, 44100 * 12, i => S(i, 44100))));
        Assert.Null(Fingerprint.Compute(t.Wav("s.wav", 44100, 4410, i => 0))); File.WriteAllText(t["bad.mp3"], "no audio"); Assert.Null(Fingerprint.Compute(t["bad.mp3"]));
        using var c = new CancellationTokenSource(); c.Cancel(); Assert.ThrowsAny<OperationCanceledException>(() => Fingerprint.Compute(t["a.wav"], c.Token));
    }

    // ---- applying a result

    static readonly RecognizedTrack Found = new() { MusicId = "mb:r", Title = "Real", Artist = "Band", Album = "LP", AlbumArtist = "Band", Genre = "", Composer = "C", Year = 1999, TrackNo = 2, TrackCount = 9, DiscNo = 1, DiscCount = 1 };
    [Fact] public void Overwrite_replaces_but_never_erases()
    {
        var u = MusicIdUpdate.Create(new() { Title = "x", Artist = "y", Genre = "Rock", Year = 1, Path = "/m/f.mp3", Cover = "c.jpg" }, Found, true, true, true, Jpeg);
        Assert.Equal(new TagEdit { Title = "Real", Artist = "Band", Album = "LP", AlbumArtist = "Band", Composer = "C", Year = 1999, TrackNo = 2, TrackCount = 9, DiscNo = 1, DiscCount = 1, Cover = Jpeg }, u.Edit);
        Assert.Null(u.Edit.Genre); Assert.Equal(("mb:r", 1), (u.MusicId, u.MusicIdState));
    }
    [Fact] public void Background_fills_only_empty_fields_and_a_file_name_is_an_empty_title()
    {
        var now = new Track { Title = "01 real", Artist = "Mine", Path = "/m/01 real.mp3", TrackNo = 7, Cover = "c.jpg" };
        var u = MusicIdUpdate.Create(now, Found, false, true, true, Jpeg);
        Assert.Equal("Real", u.Edit.Title); Assert.Null(u.Edit.Artist); Assert.Null(u.Edit.TrackNo); Assert.Null(u.Edit.Cover); Assert.Equal("LP", u.Edit.Album); Assert.Equal(1999, u.Edit.Year);
        now.Title = "My title"; now.Cover = null; u = MusicIdUpdate.Create(now, Found, false, true, true, Jpeg); Assert.Null(u.Edit.Title); Assert.Same(Jpeg, u.Edit.Cover);
    }
    [Fact] public void Flags_choose_what_is_written_and_no_match_is_remembered()
    {
        var now = new Track { Title = "x", Path = "/m/f.mp3", MusicId = "mb:old" };
        var c = MusicIdUpdate.Create(now, Found, true, false, true, Jpeg); Assert.Equal(new TagEdit { Cover = Jpeg }, c.Edit); Assert.Equal("mb:old", c.MusicId);
        Assert.Null(MusicIdUpdate.Create(now, Found, true, true, false, Jpeg).Edit.Cover); Assert.False(MusicIdUpdate.Create(now, Found, true, false, false).HasEdit);
        var n = MusicIdUpdate.Create(now, null, false, true, true); Assert.False(n.HasEdit); Assert.Equal((null, -1), (n.MusicId, n.MusicIdState));
    }

    // ---- matching

    [Fact] public void Assignment_is_optimal_not_greedy()
    {
        Assert.Equal([1, 0], MusicIdMatch.Assign(new[,] { { .9, .8 }, { .85, .1 } })); Assert.Equal([-1, 0, 1], MusicIdMatch.Assign(new[,] { { .1, .1 }, { .9, .2 }, { .2, .9 } })); Assert.Equal([2], MusicIdMatch.Assign(new[,] { { .1, .2, .3 } }));
        var rnd = new Random(1);
        for (var k = 0; k < 200; k++)
        {
            int n = rnd.Next(1, 6), m = rnd.Next(1, 6); var w = new double[n, m]; for (var i = 0; i < n; i++) for (var j = 0; j < m; j++) w[i, j] = rnd.NextDouble();
            double Best(int i, int used) { if (i == n) return 0; var b = n > m ? Best(i + 1, used) : 0; for (var j = 0; j < m; j++) if ((used >> j & 1) == 0) b = Math.Max(b, w[i, j] + Best(i + 1, used | 1 << j)); return b; }
            Assert.Equal(Best(0, 0), MusicIdMatch.Assign(w).Select((j, i) => j < 0 ? 0 : w[i, j]).Sum(), 9);
        }
    }
    [Theory, InlineData("Song (Remastered 2011)", "Song", .9), InlineData("Beyoncé", "BEYONCE", 1), InlineData("Rock & Roll", "Rock and Roll", 1), InlineData("Ｆｉｒｓｔ Love", "First Love", 1)]
    public void Similar_names(string a, string b, double min) { Assert.True(MusicIdMatch.Similarity(a, b) >= min); Assert.True(MusicIdMatch.Similarity(a, "Quite different words") < .5); Assert.Equal(0, MusicIdMatch.Similarity("", "")); }
    [Fact] public void Voicing_marks_are_letters() => Assert.True(MusicIdMatch.Similarity("か", "が") < 1);
    [Fact] public void File_names_give_clues_without_paths()
    {
        var c = MusicIdClue.From(T("03 - Some_Band - The Song", path: "/data/Some Band - Great Record (2001) [FLAC]/CD2/03 - Some_Band - The Song.flac"));
        Assert.Equal(("The Song", "Some Band", "Great Record", 3, 2), (c.Title, c.Artist, c.Album, c.TrackNo, c.DiscNo));
        Assert.Equal("99 Luftballons", MusicIdClue.From(T("99 Luftballons", path: "/m/Music/99 Luftballons.mp3")).Title);
        var p = MusicIdClue.From(T("Track 07", "Unknown Artist", path: Path.Combine(Path.GetTempPath(), Environment.UserName, "Track 07.wav"))); Assert.Equal(("", "", ""), (p.Title, p.Artist, p.Album));
        Assert.Equal("", MusicIdClue.From(T("a", path: "/x/Downloads/a.mp3")).Album);
    }

    // ---- songs

    [Fact] public async Task Song_by_text_picks_the_tagged_album_and_adds_details()
    {
        using var t = new Temp(); var (s, w) = Mb(t);
        w.On("recording?query", Hits("recordings",
            $$"""{"id":"r9","title":"Other","length":100000,"artist-credit":{{Credit("Nobody")}}}""",
            $$"""{"id":"r2","title":"Beta Song","length":250000,"artist-credit":{{Credit("Duo")}},"releases":[{"id":"hits","title":"Best Hits","status":"Official","date":"1990","release-group":{"id":"g1","primary-type":"Album","secondary-types":["Compilation"]},"media":[{"position":1,"track-count":20,"track-offset":11,"track":[{"number":"12","title":"Beta Song","length":250000}]}]},{"id":"lp","title":"The LP","status":"Official","date":"1999-03-10","track-count":3,"release-group":{"id":"g2","primary-type":"Album"},"media":[{"position":1,"track-count":3,"track-offset":1,"track":[{"number":"2","title":"Beta Song","length":250000}]}]}]}"""))
         .On("recording/r2?", $$"""{"id":"r2","title":"Beta Song","artist-credit":{{Credit("Duo")}},"genres":[{"name":"pop","count":1},{"name":"art rock","count":5}],"relations":[{"type":"performance","work":{"relations":[{"type":"lyricist","artist":{"name":"L"} },{"type":"composer","artist":{"name":"Maker"} }] } }] }""");
        var r = await s.IdentifyTrackAsync(T("Beta Song", "Duo", "The LP", 0, 251), "en"); var b = Assert.Single(r);
        Assert.True(b.Confident); Assert.Equal(("mb:r2", "Beta Song", "Duo", "The LP", "Art Rock", "Maker", 1999, 2, 3, 1, 1), (b.MusicId, b.Title, b.Artist, b.Album, b.Genre, b.Composer, b.Year, b.TrackNo, b.TrackCount, b.DiscNo, b.DiscCount));
        Assert.StartsWith("https://coverartarchive.org/release/lp/front", b.Covers[0]); Assert.Equal(2, w.Log.Count); Assert.Contains("MusicCenterNative/1.0", w.All);
    }
    [Fact] public async Task Among_equal_titles_the_common_official_version_wins()
    {
        using var t = new Temp(); var (s, w) = Mb(t); string Rec(string id, string status, int n, int off) => $$"""{"id":"{{id}}","title":"Beta Song","length":250000,"artist-credit":{{Credit("Duo")}},"releases":[{{string.Join(",", Enumerable.Range(0, n).Select(i => $$"""{"id":"{{id}}{{i}}","title":"The LP","status":"{{status}}","date":"{{1990 + i}}","media":[{"position":1,"track-count":9,"track-offset":{{off}},"track":[{"number":"1"}] }] }"""))}}] }""";
        w.On("recording?query", Hits("recordings", Rec("remix", "Bootleg", 1, 6), Rec("quad", "Official", 2, 1), Rec("album", "Official", 30, 1)));
        var b = Assert.Single(await s.IdentifyTrackAsync(T("Beta Song", "Duo", "The LP", 2, 250), "en")); Assert.Equal(("mb:album", 2, 1990), (b.MusicId, b.TrackNo, b.Year));
    }
    [Fact] public async Task Title_alone_is_never_applied_unasked()
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("recording?query", Hits("recordings", $$"""{"id":"r1","title":"Intro","length":60000,"artist-credit":{{Credit("Someone")}}}"""));
        var r = await s.IdentifyTrackAsync(T("Intro", d: 60), "en"); Assert.False(Assert.Single(r).Confident);
        Assert.Contains("dur:[50000 TO 70000]", w.All); Assert.DoesNotContain("/home", w.All); Assert.DoesNotContain("a.flac", w.All);
    }
    [Fact] public async Task Query_text_is_escaped()
    {
        using var t = new Temp(); var (s, w) = Mb(t); await s.IdentifyTrackAsync(T("He said \"no\" \\ AND (x:y)", "A\"B"), "en");
        Assert.Contains("recording:\"He said \\\"no\\\" \\\\ AND (x:y)\" AND artist:\"A\\\"B\"", w.Log[0].Url); Assert.Contains("recording:(he said no and) AND artist:(a b)", w.Log[1].Url);
    }
    [Fact] public async Task Fingerprint_identifies_a_song_without_tags()
    {
        using var t = new Temp(); var (s, w) = Mb(t, "MYKEY", "MYUSER");
        w.On("acoustid.org", """{"status":"ok","results":[{"id":"x","score":0.97,"recordings":[{"id":"r2","releases":[{"id":"lp"}]}]}]}""")
         .On("recording/r2?", $$"""{"id":"r2","title":"Beta Song","length":250000,"artist-credit":{{Credit("Duo")}},"releases":[]}""");
        var b = Assert.Single(await s.IdentifyTrackAsync(T("Track 02", d: 250.7), "en")); Assert.Equal("Beta Song", b.Title); Assert.True(b.Confident);
        var q = w.Log[0]; Assert.Equal("https://api.acoustid.org/v2/lookup", q.Url); Assert.Equal("format=json&client=MYKEY&user=MYUSER&duration=250&meta=recordings%20releaseids&fingerprint=AQAAFP", q.Body);
        foreach (var f in Directory.GetFiles(t["ids"])) { Assert.DoesNotContain("MYKEY", File.ReadAllText(f)); Assert.DoesNotContain("KEY", f); }
        Assert.Null(s.Warning);
    }
    [Fact] public async Task Rejected_key_is_reported_once_and_text_search_goes_on()
    {
        using var t = new Temp(); var (s, w) = Mb(t, "MYKEY");
        w.On("acoustid.org", () => new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"status":"error","error":{"code":21,"message":"user key required"}}""") })
         .On("recording?query", Hits("recordings", $$"""{"id":"r1","title":"Alpha Song","length":200000,"artist-credit":{{Credit("Duo")}}}"""));
        Assert.True((await s.IdentifyTrackAsync(T("Alpha Song", "Duo", d: 200), "en"))[0].Confident); Assert.Contains("user key", s.Warning);
        await s.IdentifyTrackAsync(T("Alpha Song", "Duo", d: 200), "en"); Assert.Single(w.Log, l => l.Url.Contains("acoustid"));
    }
    [Fact] public async Task Without_a_key_nothing_goes_to_AcoustID() { using var t = new Temp(); var (s, w) = Mb(t); await s.IdentifyTrackAsync(T("Alpha", d: 9), "en"); Assert.DoesNotContain("acoustid", w.All); }

    // ---- albums

    static Track[] Files() => [T("Gamma Song", "Duo", "The LP", 3, 180), T("Alpha Song (Live)", "Duo", "The LP", 1, 201), T("Something Else Entirely", "Duo", "The LP", 9, 77)];
    static Web Albums(Web w) => w.On("release?query", Hits("releases", $$"""{"id":"bad","title":"The LP","track-count":30,"artist-credit":{{Credit("Duo")}}}""", $$"""{"id":"lp","title":"The LP","track-count":3,"artist-credit":{{Credit("Duo")}}}"""))
        .On("release/lp?", Release("lp", "The LP", "Duo", Three)).On("release/bad?", Release("bad", "The LP", "Duo", [("Gamma Song", 90000), ("Noise", 1000)]));
    [Fact] public async Task Album_is_ranked_and_files_are_assigned()
    {
        using var t = new Temp(); var (s, w) = Mb(t); Albums(w); var f = Files(); var p = 0.0; var r = await s.IdentifyAlbumAsync(f, "en", new Sync(v => p = v));
        Assert.Equal(["mb:lp", "mb:bad"], r.Select(a => a.Id)); var a = r[0]; Assert.Equal([2, 0, -1], a.Matches.Select(m => m.Index)); Assert.Equal(1, p);
        Assert.Equal(("JP", "CD", 1999, "J-Pop"), (a.Country, a.Format, a.Year, a.Genre)); Assert.Equal((3, 3, "Duo"), (a.For(f[0].Id)!.TrackNo, a.For(f[0].Id)!.TrackCount, a.For(f[0].Id)!.AlbumArtist));
        Assert.Equal(2, a.ToCommit(true).Count()); Assert.Null(a.ToCommit(false).Single(x => x.FileId == f[2].Id).Track);
        var b = a.Reassign(f[2].Id, 1).Reassign(f[0].Id, null); Assert.Equal([-1, 0, 1], b.Matches.Select(m => m.Index)); Assert.Equal([2, 0, -1], b.Matches.Select(m => m.Suggested)); Assert.Equal([2, 0, -1], a.Matches.Select(m => m.Index));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Reassign(f[0].Id, 3)); Assert.False(b.Reassign(f[1].Id, null).Reassign(f[2].Id, null).HasMatched);
    }
    sealed class Sync(Action<double> a) : IProgress<double> { public void Report(double v) => a(v); }
    [Fact] public async Task Album_without_name_is_found_through_its_songs_or_sound()
    {
        using var t = new Temp(); var (s, w) = Mb(t); Albums(w).On("recording?query", Hits("recordings", $$"""{"id":"r1","title":"Alpha Song","length":200000,"artist-credit":{{Credit("Duo")}},"releases":[{"id":"lp","title":"The LP","status":"Official"}]}"""));
        Assert.Equal("mb:lp", (await s.IdentifyAlbumAsync([T("Alpha Song", "Duo", "", 1, 200), T("Beta Song", "Duo", "", 2, 250)], "en"))[0].Id); Assert.DoesNotContain(w.Log, l => l.Url.Contains("release?query"));
        var (h, x) = Mb(t, "K", cache: "b"); Albums(x).On("acoustid.org", """{"status":"ok","results":[{"score":0.9,"recordings":[{"id":"r3","releases":[{"id":"lp"}]}]}]}""");
        var a = (await h.IdentifyAlbumAsync([T("Track 5", d: 180, path: "/home/x/Music/Track 5.flac")], "en"))[0]; Assert.Equal(2, a.Matches[0].Index); Assert.True(a.Confident); Assert.DoesNotContain(x.Log, l => l.Url.Contains("query="));
    }
    [Fact] public async Task More_than_99_songs_are_refused_before_any_request()
    {
        using var t = new Temp(); var (s, w) = Mb(t); var many = Enumerable.Range(0, 100).Select(i => T("t" + i)).ToList(); await Fails(MusicIdError.TooManyTracks, () => s.IdentifyAlbumAsync(many, "en")); Assert.Empty(w.Log);
        using var g = new GracenoteService(Client, "u", t["g"], null, w); await Fails(MusicIdError.TooManyTracks, () => g.IdentifyAlbumAsync(many, "en")); await s.IdentifyAlbumAsync(many[..99], "en");
    }
    [Fact] public async Task Names_come_in_the_wanted_language()
    {
        using var t = new Temp(); var (s, w) = Mb(t);
        var ja = Release("lp", "初恋", "宇多田", [("一番", 200000), ("二番", 250000)], """ "text-representation":{"language":"jpn","script":"Jpan"},"relations":[{"type":"transl-tracklisting","direction":"forward","release":{"id":"en1","text-representation":{"language":"eng","script":"Latn"}}}],""")
            .Replace("\"artist\":{\"name\":\"宇多田\"}", """ "artist":{"name":"宇多田","aliases":[{"name":"Utada","locale":"en","primary":true,"type":"Artist name"},{"name":"宇多田光","locale":"zh_Hant","primary":true},{"name":"宇多田光S","locale":"zh_Hans","primary":true}]}""");
        w.On("release?query", Hits("releases", """{"id":"lp","title":"初恋"}""")).On("release/lp?", ja).On("release/en1?", Release("en1", "First Love", "宇多田", [("Number One", 0), ("Number Two", 0)]).Replace("\"artist\":{\"name\":\"宇多田\"}", """ "artist":{"name":"宇多田","aliases":[{"name":"Utada","locale":"en","primary":true}]}"""));
        Track[] f = [T("一番", "宇多田", "初恋", 1, 200), T("二番", "宇多田", "初恋", 2, 250)];
        var en = (await s.IdentifyAlbumAsync(f, "en"))[0]; Assert.Equal(("First Love", "Utada", "Number Two", "mb:r2"), (en.Title, en.Artist, en.Tracks[1].Title, en.Tracks[1].MusicId)); Assert.Equal([0, 1], en.Matches.Select(m => m.Index));
        var tw = (await s.IdentifyAlbumAsync(f, "zh-TW"))[0]; Assert.Equal(("初恋", "宇多田光", "二番"), (tw.Title, tw.Artist, tw.Tracks[1].Title));
        Assert.Equal("宇多田", (await s.IdentifyAlbumAsync(f, "ja"))[0].Artist);
    }

    // ---- discs

    static readonly DiscToc Toc = new(1, [150, 15363, 32314, 46592, 63414, 80489], 95462);
    [Fact] public async Task Disc_is_found_by_its_table_of_contents()
    {
        Assert.Equal("49HHV7Eb8UKF3aQiNmu1GR8vKTY-", Toc.DiscId); // the documentation's example; the answers are recorded from the live service
        using var t = new Temp(); var (s, w) = Mb(t); w.On("/discid/", File.ReadAllText(Temp.F("musicid_disc.json"))).On("/release/", File.ReadAllText(Temp.F("musicid_release.json")));
        var a = (await s.IdentifyDiscAsync(Toc, "en"))[0]; Assert.Equal(1, a.Score); Assert.Equal("Ettella Diamant", a.Title); Assert.Equal(["1", "2", "3", "4", "5", "6"], a.Matches.Select(m => m.FileId)); Assert.Equal([0, 1, 2, 3, 4, 5], a.Matches.Select(m => m.Index)); Assert.Equal("Nicotine", a.For("2")!.Title);
        Assert.Contains("discid/49HHV7Eb8UKF3aQiNmu1GR8vKTY-?toc=1+6+95462+150+15363+32314+46592+63414+80489&", w.Log[0].Url);
        var near = await s.IdentifyDiscAsync(DiscToc.FromDurations(Enumerable.Range(0, 6).Select(i => Toc.Seconds(i) + .3)), "en"); Assert.True(near[0].Confident); Assert.Equal(6, near[0].Matches.Count(m => m.Index >= 0));
        await Assert.ThrowsAsync<ArgumentException>(() => s.IdentifyDiscAsync(new(1, [150, 100], 200), "en"));
    }
    [Fact] public void Mac_toc_leaves_out_the_data_session()
    {
        static string Tr(int p, int at, bool data = false) => $"<dict><key>Data</key><{(data ? "true" : "false")}/><key>Point</key><integer>{p}</integer><key>Start Block</key><integer>{at}</integer></dict>";
        static string Se(int n, int lead, string tr) => $"<dict><key>Leadout Block</key><integer>{lead}</integer><key>Session Number</key><integer>{n}</integer><key>Track Array</key><array>{tr}</array></dict>";
        var x = $"""<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd"><plist version="1.0"><dict><key>Sessions</key><array>{Se(1, 40000, Tr(1, 150) + Tr(2, 20000))}{Se(2, 90000, Tr(3, 51400, true))}</array></dict></plist>""";
        var toc = DiscToc.FromAppleToc(x)!; Assert.Equal("1 2 40000 150 20000", toc.Text); Assert.Equal("1 2 40150 150 20150", DiscToc.FromAppleToc(x.Replace("<integer>150<", "<integer>0<"))!.Text);
        Assert.Null(DiscToc.FromAppleToc("<plist><dict/></plist>")); Assert.Null(DiscToc.FromAppleToc("rubbish"));
    }

    // ---- transport

    [Fact] public async Task One_request_a_second_with_retries_and_Retry_After()
    {
        using var t = new Temp(); var (s, w) = Mb(t); var n = 0;
        w.On("recording?query", () => ++n == 1 ? Status(503, 7) : n == 2 ? Status(429) : new(HttpStatusCode.OK) { Content = new StringContent("{}") });
        await Task.WhenAll(s.IdentifyTrackAsync(T("Alpha", "X"), "en"), s.IdentifyTrackAsync(T("Beta", "X"), "en")); var at = w.Log.Select(l => l.At).ToList();
        Assert.True(at.Count >= 4); for (var i = 1; i < at.Count; i++) Assert.True(at[i] - at[i - 1] >= .999, $"{at[i] - at[i - 1]}"); Assert.True(at[1] - at[0] >= 6.999);
    }
    [Fact] public async Task All_instances_share_one_request_a_second()
    {
        using var t = new Temp(); var w = new Web().On("query", "{}"); var sw = System.Diagnostics.Stopwatch.StartNew(); // real clock, default gate
        using var a = new MusicBrainzService(t["a"], handler: w); using var b = new MusicBrainzService(t["b"], handler: w);
        await Task.WhenAll(a.IdentifyTrackAsync(T("99"), "en"), a.IdentifyDiscAsync(Toc, "en"), b.IdentifyDiscAsync(Toc, "en")); Assert.True(w.Log.Count >= 2); Assert.True(sw.Elapsed.TotalSeconds >= w.Log.Count - 1);
    }
    [Fact] public async Task Failures_have_reasons()
    {
        using var t = new Temp(); async Task Try(MusicIdError why, Func<HttpResponseMessage> a, int calls) { var (s, w) = Mb(t); w.On("query", a); await Fails(why, () => s.IdentifyTrackAsync(T("A", "B"), "en")); Assert.Equal(calls, w.Log.Count); }
        await Try(MusicIdError.RateLimited, () => Status(503, 2), 3); await Try(MusicIdError.RateLimited, () => Status(503, 900), 1); await Try(MusicIdError.ServerError, () => Status(503), 3); await Try(MusicIdError.ServerError, () => Status(500), 3);
        await Try(MusicIdError.Refused, () => Status(403), 1); await Try(MusicIdError.Offline, () => throw new HttpRequestException("dns"), 1); await Try(MusicIdError.ServerError, () => new(HttpStatusCode.OK) { Content = new StringContent("<html>log in to the hotel wifi") }, 1);
        Assert.Empty(Directory.Exists(t["ids"]) ? Directory.GetFiles(t["ids"]) : []); // a failure must not be cached
    }
    [Fact] public async Task Slow_server_times_out_and_cancel_is_cancel()
    {
        using var t = new Temp(); using var s = new MusicBrainzService(t["c"], handler: new Slow(), gate: new RateGate(TimeSpan.Zero), timeout: TimeSpan.FromMilliseconds(50)); await Fails(MusicIdError.Offline, () => s.IdentifyTrackAsync(T("A"), "en"));
        using var u = new MusicBrainzService(t["c"], handler: new Slow(), gate: new RateGate(TimeSpan.Zero)); using var c = new CancellationTokenSource(50); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => u.IdentifyTrackAsync(T("A"), "en", c.Token));
    }
    sealed class Slow : HttpMessageHandler { protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken ct) { await Task.Delay(30000, ct); return new(); } }
    [Fact] public async Task Answers_are_cached_bounded_and_cleared()
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("query", "{}"); await s.IdentifyTrackAsync(T("A", "B"), "en"); var n = w.Log.Count; await s.IdentifyTrackAsync(T("A", "B"), "en"); Assert.Equal(n, w.Log.Count);
        foreach (var f in Directory.GetFiles(t["ids"])) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-31)); await s.IdentifyTrackAsync(T("A", "B"), "en"); Assert.Equal(2 * n, w.Log.Count);
        File.WriteAllText(t["ids/keep.txt"], ""); s.ClearCache(); Assert.Equal([t["ids/keep.txt"]], Directory.GetFiles(t["ids"]));
    }
    [Fact] public async Task Covers_follow_https_redirects_only_and_must_be_images()
    {
        using var t = new Temp(); var (s, w) = Mb(t); var ok = true;
        w.On("a/front", () => To("http://img.example/x.jpg")).On("https://img.example/x.jpg", () => Bytes(Jpeg)).On("b/front", () => To("ftp://img.example/x.jpg")).On("c/front", "<html>").On("d/front", () => To("https://caa.example/d/front"))
         .On("big", () => { var r = Bytes(Jpeg); r.Content.Headers.ContentLength = 16 << 20; return r; }).On("png", () => Bytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9])).On("/down", () => ok ? throw new HttpRequestException("x") : Status(404));
        Assert.Equal(Jpeg, await s.FetchCoverAsync(["https://caa.example/none", "https://caa.example/c/front", "https://caa.example/a/front"])); Assert.All(w.Log, l => Assert.StartsWith("https://", l.Url));
        Assert.Equal(9, (await s.FetchCoverAsync(["https://caa.example/png"]))!.Length); Assert.Null(await s.FetchCoverAsync(["https://caa.example/none", "not a url"]));
        await Fails(MusicIdError.Refused, () => s.FetchCoverAsync(["https://caa.example/b/front"])); await Fails(MusicIdError.Refused, () => s.FetchCoverAsync(["https://caa.example/d/front"])); await Fails(MusicIdError.ServerError, () => s.FetchCoverAsync(["https://caa.example/big"])); await Fails(MusicIdError.Offline, () => s.FetchCoverAsync(["https://caa.example/down"]));
    }

    // ---- Gracenote (documented message shapes; the client id is made up)

    const string Client = "12345-0123456789ABCDEF0123456789ABCDEF";
    const string GnAlbum = """<RESPONSES><RESPONSE STATUS="OK"><ALBUM ORD="1"><GN_ID>777-A</GN_ID><ARTIST>Duo</ARTIST><TITLE>The LP</TITLE><PKG_LANG>ENG</PKG_LANG><DATE>1999</DATE><GENRE NUM="1" ID="2">Pop &amp; Soul</GENRE>{0}<TRACK_COUNT>3</TRACK_COUNT>{1}<URL TYPE="COVERART" SIZE="LARGE" WIDTH="450" HEIGHT="450">http://img.example/c.jpg</URL></ALBUM></RESPONSE></RESPONSES>""";
    static string GnTrack(int n, string title) => $"<TRACK><TRACK_NUM>{n}</TRACK_NUM><GN_ID>777-{n}</GN_ID><TITLE>{title}</TITLE></TRACK>";
    static Web Gn(Web w) => w.On("CMD=\"REGISTER\"", """<RESPONSES><RESPONSE STATUS="OK"><USER>USERID</USER></RESPONSE></RESPONSES>""").On("CMD=\"ALBUM_FETCH\"", string.Format(GnAlbum, "", GnTrack(1, "Alpha Song") + GnTrack(2, "Beta Song") + GnTrack(3, "Gamma Song")))
        .On("CMD=\"ALBUM_SEARCH\"", string.Format(GnAlbum, "<MATCHED_TRACK_NUM>2</MATCHED_TRACK_NUM>", GnTrack(2, "Beta Song"))).On("CMD=\"ALBUM_TOC\"", string.Format(GnAlbum, "", ""));
    static GracenoteService Gs(Temp t, Web w, string user = "", Action<string>? save = null) => new(Client, user, t["gn"], save, w, new RateGate(TimeSpan.Zero, new Clock()));
    [Fact] public async Task Gracenote_registers_once_then_searches_and_fetches()
    {
        using var t = new Temp(); var w = Gn(new Web()); var saved = ""; using var s = Gs(t, w, save: u => saved += u);
        var a = Assert.Single(await s.IdentifyAlbumAsync([T("Gamma Song", "Duo", "The LP", 3), T("Alpha <Song>", "Duo", "The LP", 1)], "zh-TW")); Assert.Equal("USERID", saved); Assert.Equal([2, 0], a.Matches.Select(m => m.Index)); Assert.Equal(("gn:777-A", "Pop & Soul", 1999), (a.Id, a.Genre, a.Year));
        var b = Assert.Single(await s.IdentifyTrackAsync(T("Beta Song", "Duo", "The LP"), "ja")); Assert.Equal(("gn:777-2", 2, 3, "The LP"), (b.MusicId, b.TrackNo, b.TrackCount, b.Album)); Assert.True(b.Confident);
        Assert.Single(w.Log, l => l.Body.Contains("REGISTER")); Assert.All(w.Log, l => Assert.Equal("https://c12345.web.cddbp.net/webapi/xml/1.0/", l.Url)); Assert.Contains("<LANG>qtb</LANG>", w.All); Assert.Contains("<LANG>jpn</LANG>", w.All); Assert.Contains("<TEXT TYPE=\"ALBUM_TITLE\">The LP</TEXT>", w.All);
        w.On("img.example", () => Bytes(Jpeg)); Assert.Equal(Jpeg, await s.FetchCoverAsync(a.Covers)); Assert.Equal("https://img.example/c.jpg", w.Log[^1].Url);
    }
    [Fact] public async Task Gracenote_disc()
    {
        using var t = new Temp(); var w = Gn(new Web()); using var s = Gs(t, w, "U"); var a = Assert.Single(await s.IdentifyDiscAsync(new(1, [150, 15000, 30000], 45000), "en"));
        Assert.Contains("<TOC><OFFSETS>150 15000 30000 45000</OFFSETS></TOC>", w.Log[0].Body); Assert.Equal("Beta Song", a.For("2")!.Title); Assert.Equal(1, a.Score); Assert.DoesNotContain("REGISTER", w.All);
    }
    [Fact] public async Task Gracenote_errors()
    {
        using var t = new Temp(); foreach (var bad in new[] { "", "abc", "evil.example/-0123456789", "12345-" }) { var w = new Web(); using var s = new GracenoteService(bad, "", t["gn"], null, w); await Fails(MusicIdError.NotConfigured, () => s.IdentifyTrackAsync(T("A"), "en")); Assert.Empty(w.Log); }
        async Task Try(MusicIdError why, string xml) { using var s = Gs(t, new Web().On("web.cddbp.net", xml), "U"); var e = await Fails(why, () => s.IdentifyTrackAsync(T("A"), "en")); Assert.DoesNotContain(Client, e.Message); }
        await Try(MusicIdError.Refused, $"""<RESPONSES><MESSAGE>[01] Invalid client {Client}</MESSAGE><RESPONSE STATUS="ERROR"/></RESPONSES>"""); await Try(MusicIdError.ServerError, """<!DOCTYPE r [<!ENTITY a "b">]><RESPONSES><RESPONSE STATUS="OK">&a;</RESPONSE></RESPONSES>"""); await Try(MusicIdError.ServerError, "<html><p>");
        using var n = Gs(t, new Web().On("web.cddbp.net", """<RESPONSES><RESPONSE STATUS="NO_MATCH"/></RESPONSES>"""), "U"); Assert.Empty(await n.IdentifyTrackAsync(T("Z"), "en"));
        await Assert.ThrowsAsync<MusicIdException>(() => Gs(t, new Web().On("web.cddbp.net", () => To("https://elsewhere.example/")), "U").IdentifyTrackAsync(T("Q"), "en"));
    }
    [Fact] public void Settings_choose_the_service()
    {
        using var t = new Temp(); Assert.IsType<MusicBrainzService>(MusicIdServices.Create(new(), t["x"])); Assert.IsType<GracenoteService>(MusicIdServices.Create(new() { RecognitionService = "gracenote" }, t["x"]));
        Assert.Equal("ja", MusicIdServices.Language(new() { RecognitionLanguage = "ja", Language = "en" })); Assert.Equal("en", MusicIdServices.Language(new() { Language = "en" }));
    }

    // ---- regressions

    static string Rec(string id, string title, string artist, int ms, string releases = "") => $$"""{"id":"{{id}}","title":"{{title}}","length":{{ms}},"artist-credit":{{Credit(artist)}},"releases":[{{releases}}]}""";
    static HttpResponseMessage BadGzip() => new(HttpStatusCode.OK) { Content = new StreamContent(new GZipStream(new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), CompressionMode.Decompress)) };

    [Theory, InlineData("\"track-count\":30,", 17, 0), InlineData("\"track-count\":17,", 17, 1), InlineData("", 17, 0)]
    public async Task Disc_count_is_unknown_when_the_answer_lists_only_the_disc_of_the_song(string whole, int here, int discs)
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("recording?query", Hits("recordings", Rec("r1", "Blackbird", "Four", 138000, $$"""{"id":"white","title":"White",{{whole}}"media":[{"position":1,"track-count":{{here}},"track-offset":10,"track":[{"number":"11"}]}]}""")));
        var b = Assert.Single(await s.IdentifyTrackAsync(T("Blackbird", "Four", "White", 11, 138), "en")); Assert.Equal((1, discs, 11, 17), (b.DiscNo, b.DiscCount, b.TrackNo, b.TrackCount));
        if (discs == 0) Assert.Null(MusicIdUpdate.Create(new() { Path = "/m/a.mp3", DiscNo = 1, DiscCount = 2 }, b, true, true, false).Edit.DiscCount);
        if (discs == 0) Assert.Equal(0, MusicIdUpdate.Create(new() { Path = "/m/a.mp3", DiscNo = 1, DiscCount = 1 }, b with { DiscNo = 2 }, true, true, false).Edit.DiscCount); // never "disc 2 of 1"
    }
    [Theory, InlineData("０１　初恋"), InlineData("０１ - 初恋"), InlineData("０１－初恋"), InlineData("٠١ - 初恋")]
    public void Digits_of_other_scripts_are_numbers(string name)
    {
        var c = MusicIdClue.From(T(name, path: $"/m/Alb/CD１/{name}.flac")); Assert.Equal(("初恋", "Alb", 1, 1), (c.Title, c.Album, c.TrackNo, c.DiscNo));
        Assert.Equal("", MusicIdClue.From(T("トラック　０７", path: "/m/Alb/トラック　０７.flac")).Title);
    }
    [Theory, InlineData(3600), InlineData(99999999), InlineData(int.MaxValue)] public async Task Long_Retry_After_fails_at_once_for_everyone_and_ends(int retry)
    {
        using var t = new Temp(); var c = new Clock(); var gate = new RateGate(TimeSpan.FromSeconds(1), c); var w = new Web(c); var busy = true; w.On("query", () => busy ? Status(429, retry) : new(HttpStatusCode.OK) { Content = new StringContent("{}") });
        using var a = new MusicBrainzService(t["a"], handler: w, gate: gate); using var b = new MusicBrainzService(t["b"], handler: w, gate: gate);
        await Fails(MusicIdError.RateLimited, () => a.IdentifyTrackAsync(T("A", "B"), "en")); busy = false; var e = await Fails(MusicIdError.RateLimited, () => b.IdentifyTrackAsync(T("C", "D"), "en"));
        Assert.Single(w.Log); Assert.InRange(e.RetryAfter!.Value.TotalSeconds, 3500, 86400); await Task.Delay(TimeSpan.FromDays(1), c); await b.IdentifyTrackAsync(T("C", "D"), "en"); Assert.True(w.Log.Count > 1);
    }
    [Theory, InlineData(429, 3600, 1), InlineData(0, 0, 1), InlineData(403, 0, 3)] public async Task Unreachable_AcoustID_is_asked_once_per_album(int code, int retry, int asked)
    {
        using var t = new Temp(); var (s, w) = Mb(t, "K"); Albums(w).On("acoustid.org", () => code == 0 ? throw new HttpRequestException("down") : Status(code, retry > 0 ? retry : null));
        Assert.Equal("mb:lp", (await s.IdentifyAlbumAsync(Files(), "en"))[0].Id); Assert.Equal(asked, w.Log.Count(l => l.Url.Contains("acoustid"))); Assert.Contains("AcoustID", s.Warning);
    }
    [Fact] public async Task AcoustID_warning_survives_a_later_success_and_ends_with_the_next_lookup()
    {
        using var t = new Temp(); var (s, w) = Mb(t, "K"); var n = 0; Albums(w).On("acoustid.org", () => ++n == 1 ? BadGzip() : new(HttpStatusCode.OK) { Content = new StringContent("""{"status":"ok","results":[]}""") });
        Assert.NotEmpty(await s.IdentifyAlbumAsync(Files(), "en")); Assert.Contains("AcoustID", s.Warning); Assert.Equal(3, n); await s.IdentifyAlbumAsync(Files(), "en"); Assert.Null(s.Warning);
    }
    [Fact] public async Task A_failed_detail_request_keeps_the_song()
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("recording?query", Hits("recordings", Rec("r1", "Alpha Song", "Duo", 200000))).On("recording/r1?", () => Status(502));
        Assert.True(Assert.Single(await s.IdentifyTrackAsync(T("Alpha Song", "Duo", d: 200), "en")).Confident); Assert.Contains("MusicBrainz", s.Warning);
    }
    [Fact] public async Task A_failed_second_search_keeps_the_first_unless_it_was_useless()
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("release:", Hits("recordings", Rec("r1", "Alpha Song", "Trio", 200000))).On("query", () => Status(502)); Assert.False(Assert.Single(await s.IdentifyTrackAsync(T("Alpha Song", "Duo", "LP", d: 200), "en")).Confident);
        var (u, x) = Mb(t, cache: "u"); x.On("release:", Hits("recordings", Rec("r1", "Something", "Trio", 10000))).On("query", () => Status(502)); await Fails(MusicIdError.ServerError, () => u.IdentifyTrackAsync(T("Alpha Song", "Duo", "LP", d: 200), "en"));
    }
    [Fact] public async Task A_failed_edition_keeps_the_others()
    {
        using var t = new Temp(); foreach (var bad in new[] { "bad", "lp" })
        {
            var (s, w) = Mb(t, cache: bad); w.On($"release/{bad}?", () => Status(502)); Albums(w); Assert.Equal(bad == "bad" ? "mb:lp" : "mb:bad", Assert.Single(await s.IdentifyAlbumAsync(Files(), "en")).Id); Assert.Contains("MusicBrainz", s.Warning);
        }
        var (n, x) = Mb(t, cache: "n"); x.On("release/", () => Status(502)); Albums(x); await Fails(MusicIdError.ServerError, () => n.IdentifyAlbumAsync(Files(), "en"));
    }
    [Theory, InlineData(500), InlineData(502), InlineData(504)] public async Task A_passing_server_error_is_retried(int code)
    {
        using var t = new Temp(); var (s, w) = Mb(t); var n = 0; w.On("recording?query", () => ++n == 1 ? Status(code) : new(HttpStatusCode.OK) { Content = new StringContent(Hits("recordings", Rec("r1", "Alpha Song", "Duo", 200000))) });
        Assert.Single(await s.IdentifyTrackAsync(T("Alpha Song", "Duo", d: 200), "en"));
    }
    [Theory]
    [InlineData("22", "Taylor Swift", "Red", 0, "22", "22", 0)] [InlineData("22", "Taylor Swift", "Red", 6, "22", "22", 6)] [InlineData("7", "Prince", "", 0, "06 - 7", "7", 0)]
    [InlineData("19-2000", "Gorillaz", "Gorillaz", 0, "19-2000", "19-2000", 0)] [InlineData("1-800-273-8255", "Logic", "Everybody", 10, "1-800-273-8255", "1-800-273-8255", 10)] [InlineData("19-2000", "", "", 0, "19-2000", "19-2000", 0)]
    [InlineData("7-Eleven", "Band", "LP", 0, "7-Eleven", "7-Eleven", 0)] [InlineData("12-Song", "", "", 0, "12-Song", "Song", 12)] [InlineData("1-05 Song", "", "", 0, "1-05 Song", "Song", 5)] [InlineData("12. Song", "Band", "LP", 0, "12. Song", "Song", 12)] [InlineData("05-Song", "Band", "LP", 0, "05-Song", "Song", 5)]
    [InlineData("6", "Band", "LP", 6, "6", "", 6)] [InlineData("06", "Band", "LP", 0, "06", "", 0)] [InlineData("6", "", "", 0, "6", "", 0)] [InlineData("Track 6", "Band", "LP", 2, "x/Track 6", "", 2)]
    public void Numbers_that_are_titles_stay(string title, string artist, string album, int no, string file, string want, int wantNo)
    { var c = MusicIdClue.From(T(title, artist, album, no, path: $"/m/Alb/{file}.mp3")); Assert.Equal((want, wantNo), (c.Title, c.TrackNo)); }
    [Fact] public async Task A_far_off_length_is_not_applied_unasked()
    {
        using var t = new Temp(); var (s, w) = Mb(t, "K"); w.On("query", Hits("recordings", Rec("r1", "Song", "Band", 420000, """{"id":"live","title":"Live in Tokyo"}""")));
        Assert.False(Assert.Single(await s.IdentifyTrackAsync(T("Song", "Band", d: 240), "en")).Confident); Assert.True(Assert.Single(await s.IdentifyTrackAsync(T("Song", "Band", d: 419), "en")).Confident);
        var studio = Album(3, 0) with { Tracks = [.. Album(3, 0).Tracks.Select(x => x with { Duration = x.Duration + 60 })] }; Assert.False(MusicIdMatch.Fit(Clues(3, "Song", "Band"), studio).Confident);
    }
    static RecognizedAlbum Album(int n, double off) => new() { Title = "Greatest Hits", Artist = "Band", Tracks = [.. Enumerable.Range(1, n).Select(i => new RecognizedTrack { MusicId = "mb:" + i, Title = "Song " + (char)('A' + i), TrackNo = i, DiscNo = 1, Duration = 100 + 31 * i + off })] };
    static MusicIdClue[] Clues(int n, string title = "", string artist = "") => [.. Enumerable.Range(1, n).Select(i => new MusicIdClue(i + "", title == "" ? "" : title + " " + (char)('A' + i), artist, "", "Greatest Hits", i, 0, 0, 100 + 31 * i))];
    [Fact] public void Untitled_files_need_more_than_numbers_and_rough_lengths()
    {
        foreach (var off in new[] { 0, 5, 9 }) Assert.False(MusicIdMatch.Fit(Clues(3), Album(3, off)).Confident);
        Assert.False(MusicIdMatch.Fit(Clues(8), Album(8, 5)).Confident); Assert.True(MusicIdMatch.Fit(Clues(8), Album(8, 1)).Confident); Assert.False(MusicIdMatch.Fit(Clues(6), Album(8, 0)).Confident);
        Assert.True(MusicIdMatch.Fit(Clues(3, artist: "Band"), Album(3, 1)).Confident); Assert.True(MusicIdMatch.Fit(Clues(3, "Song"), Album(3, 5)).Confident);
        Assert.True(MusicIdMatch.Fit([.. Clues(3).Select(c => c with { Heard = new Dictionary<string, double> { [c.FileId] = .9 } })], Album(3, 5)).Confident);
    }
    [Theory, InlineData("writer", "writer", "John; Paul"), InlineData("composer", "writer", "John"), InlineData("lyricist", "writer", "Paul"), InlineData("lyricist", "lyricist", "")] public async Task Writers_count_as_composers_when_there_is_none(string a, string b, string want)
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("recording?query", Hits("recordings", Rec("r1", "Blackbird", "Four", 138000)))
            .On("recording/r1?", $$"""{"id":"r1","title":"Blackbird","relations":[{"type":"performance","work":{"relations":[{"type":"{{a}}","artist":{"name":"John"} },{"type":"{{b}}","artist":{"name":"Paul"} }] } }] }""");
        Assert.Equal(want, Assert.Single(await s.IdentifyTrackAsync(T("Blackbird", "Four", d: 138), "en")).Composer);
    }
    [Fact] public async Task Broken_or_cut_surrogates_do_no_harm()
    {
        using var t = new Temp(); var c = MusicIdClue.From(T(new string('a', 199) + "😀b")); Assert.Equal(new string('a', 199), c.Title); Assert.Equal("Song 😀", MusicIdClue.From(T("Song 😀")).Title); Assert.Equal("song", MusicIdMatch.Fold("Song\udc00"));
        foreach (var x in new[] { "Song \ud83d", "\ude00Song", new string('a', 199) + "😀" })
        {
            var (s, _) = Mb(t); await s.IdentifyTrackAsync(T(x, x), "en"); await s.IdentifyAlbumAsync([T(x, x, x)], "en"); var w = Gn(new Web()); using var g = Gs(t, w, "U"); await g.IdentifyTrackAsync(T(x, x), "en"); await g.IdentifyAlbumAsync([T(x, x, x)], "en");
        }
    }
    [Fact] public async Task Damaged_transfers_have_reasons()
    {
        using var t = new Temp(); var (s, w) = Mb(t, "K"); w.On("acoustid.org", BadGzip).On("recording?query", Hits("recordings", Rec("r1", "Alpha Song", "Duo", 200000))).On("/to", () => { var r = Status(302); r.Headers.Location = new("//", UriKind.RelativeOrAbsolute); return r; }).On("/zip", BadGzip);
        Assert.Single(await s.IdentifyTrackAsync(T("Alpha Song", "Duo", d: 200), "en")); Assert.Contains("AcoustID", s.Warning);
        await Fails(MusicIdError.ServerError, () => s.FetchCoverAsync(["https://caa.example/to"])); await Fails(MusicIdError.ServerError, () => s.FetchCoverAsync(["https://caa.example/zip"]));
        var (u, x) = Mb(t, cache: "u"); x.On("query", BadGzip); await Fails(MusicIdError.ServerError, () => u.IdentifyTrackAsync(T("A", "B"), "en"));
    }
    [Theory]
    [InlineData("""{"recordings":null}""")] [InlineData("""{"recordings":[null]}""")] [InlineData("""{"recordings":[{"id":null,"title":"Alpha Song"}]}""")] [InlineData("""{"recordings":[{"title":"Alpha Song"}]}""")]
    [InlineData("""{"recordings":[{"id":"r","title":"Alpha Song","releases":null,"relations":null,"artist-credit":[null],"genres":[null],"aliases":[null]}]}""")] [InlineData("""{"recordings":[{"id":"r","title":null,"releases":[null,{"id":null},{"id":"x","title":null,"media":null}]}]}""")]
    [InlineData("""{"recordings":[{"id":"r","title":"Alpha Song","releases":[{"id":"x","title":"LP","media":[null,{"track":null},{"tracks":[null]}]}]}]}""")] [InlineData("""{"recordings":[{"id":"r","title":"Alpha Song","relations":[null,{"work":{"relations":null}},{"work":{"relations":[null]}}]}]}""")]
    public async Task Nulls_in_an_answer_do_no_harm(string json)
    {
        using var t = new Temp(); var (s, w) = Mb(t); w.On("recording?query", json).On("recording/r?", json[15..^2]);
        for (var i = 0; i < 2; i++) { var r = await s.IdentifyTrackAsync(T("Alpha Song", "Duo", "LP", d: 200), "en"); Assert.All(r, x => Assert.Equal("mb:r", x.MusicId)); await s.IdentifyAlbumAsync([T("Alpha Song", "Duo", d: 200)], "en"); }
    }
    [Fact] public async Task Nulls_in_releases_and_AcoustID_answers_do_no_harm()
    {
        using var t = new Temp(); foreach (var a in new[] { """{"status":"ok","results":null}""", """{"status":"ok","results":[null,{"score":1,"recordings":null}]}""", """{"status":"ok","results":[{"score":1,"recordings":[null,{"id":null},{"id":"r1","releases":null},{"id":"r1","releases":[null,{"id":null}]}]}]}""" })
        { var (s, w) = Mb(t, "K", cache: "a" + a.Length); Albums(w).On("acoustid.org", a); Assert.NotEmpty(await s.IdentifyAlbumAsync(Files(), "en")); Assert.Null(s.Warning); }
        var (u, x) = Mb(t); x.On("release?query", Hits("releases", "null", """{"id":null}""", """{"id":"lp","title":"The LP"}""", """{"id":"none","title":"The LP"}"""))
            .On("release/lp?", """{"id":"lp","title":null,"relations":[null,{"type":"transl-tracklisting","release":{"id":null}}],"media":[null,{"position":1,"discs":[null],"tracks":[null,{"id":null,"title":"Alpha Song","length":200000,"recording":{"id":null}}]}]}""").On("release/none?", """{"title":"no id"}""");
        var b = Assert.Single(await u.IdentifyAlbumAsync(Files(), "de")); Assert.Equal("", b.Tracks[0].MusicId); Assert.Contains("MusicBrainz", u.Warning); var n = x.Log.Count; await u.IdentifyAlbumAsync(Files(), "de"); Assert.Equal(n + 1, x.Log.Count); // the answer without an id was not cached
    }
    [Fact] public void Account_names_do_not_leave_the_machine()
    {
        var me = Environment.UserName; void No(string path, string name = "s", string artist = "") { var c = MusicIdClue.From(T(name, artist, path: path)); var all = $"{c.Title}|{c.Artist}|{c.AlbumArtist}|{c.Album}"; Assert.DoesNotContain(me, all, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("alice", all, StringComparison.OrdinalIgnoreCase); }
        No($"/m/{me}'s Music/s.flac"); No($"/m/{me} - Mix/s.flac"); No($"/m/Mix - {me}/CD1/s.flac"); No($"/m/x/{me} - Song.flac", $"{me} - Song"); No($"/m/x/{me}s demo.flac", $"{me}s demo"); No($"/m/{me.ToUpperInvariant()}_backup/s.flac");
        No("/backup/Users/alice.smith/s.flac"); No("/backup/home/alice/CD2/s.flac"); No("/backup/Users/alice/Music/alice - Mix/s.flac"); No("/backup/Users/alice/Music/Alice's party/s.flac");
        Assert.Equal("Mix", MusicIdClue.From(T("s", path: $"/m/{me} - Mix/s.flac")).Album); Assert.Equal("Abbey Road", MusicIdClue.From(T("s", path: "/home/al/Music/Abbey Road/s.flac")).Album); Assert.Equal("Balance", MusicIdClue.From(T("s", path: "/home/al/Music/Balance/s.flac")).Album);
    }
    [Theory, InlineData("★"), InlineData("÷"), InlineData("!!!"), InlineData("+")] public async Task Names_made_of_symbols_are_names(string x)
    {
        Assert.Equal(1, MusicIdMatch.Similarity(x, x)); Assert.Equal(0, MusicIdMatch.Similarity(x, "?")); Assert.True(MusicIdMatch.Similarity(x, x + " (Deluxe)") > .9); Assert.Equal(0, MusicIdMatch.Similarity(x, ""));
        using var t = new Temp(); var (s, w) = Mb(t); w.On("query", Hits("recordings", Rec("r1", x, "David", 598000), Rec("r2", "?", "David", 598000))); Assert.Equal("mb:r1", (await s.IdentifyTrackAsync(T(x, "David", d: 598), "en"))[0].MusicId);
    }
    [Fact] public void Filling_gaps_does_not_mix_two_editions()
    {
        var f = Found with { Genre = "Rock", TrackCount = 10, Year = 1970 }; TagEdit Fill(Track n) { n.Path = "/m/f.mp3"; n.Title = "Mine"; n.Artist = "Band"; return MusicIdUpdate.Create(n, f, false, true, true, Jpeg).Edit; }
        Assert.Equal(new TagEdit { Genre = "Rock", Composer = "C" }, Fill(new() { Album = "Hits", TrackNo = 14 }));
        Assert.Equal(new TagEdit { Genre = "Rock", Composer = "C", AlbumArtist = "Band", Year = 1970, Cover = Jpeg }, Fill(new() { Album = "LP (Deluxe)", TrackNo = 14 }));
        Assert.Equal(new TagEdit { Genre = "Rock", Composer = "C", AlbumArtist = "Band", Year = 1970, Cover = Jpeg, TrackCount = 10, DiscNo = 1, DiscCount = 1 }, Fill(new() { Album = "LP", TrackNo = 2 }));
        Assert.Null(Fill(new() { Album = "LP", DiscNo = 2 }).DiscCount); Assert.Equal(10, MusicIdUpdate.Create(new() { Album = "Hits", TrackNo = 14, Path = "/m/f.mp3" }, f, true, true, true).Edit.TrackCount);
    }
}
