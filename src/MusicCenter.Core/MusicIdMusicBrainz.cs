using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace MusicCenter.Core;

/// <summary>MusicBrainz for names, Cover Art Archive for images, and AcoustID for audio fingerprints when the user has a key.</summary>
public sealed class MusicBrainzService : IMusicIdService
{
    const string Api = "https://musicbrainz.org/ws/2/", Caa = "https://coverartarchive.org/";
    const string RecordingInc = "artist-credits+releases+release-groups+media+genres+aliases+work-rels+work-level-rels+artist-rels";
    const string ReleaseInc = "recordings+artist-credits+aliases+release-groups+genres+discids+recording-level-rels+work-rels+work-level-rels+artist-rels+release-rels";
    const int MaxJson = 24 << 20;

    readonly MusicIdHttp _http; readonly RateGate _mb, _aid; readonly string _key, _user; readonly Func<string, CancellationToken, string?> _fingerprint; volatile string? _deaf, _partial; volatile bool _keyBad;

    /// <param name="cacheDir">Answers are kept here, bounded in size and age.</param>
    /// <param name="acoustIdKey">The user's own application key; "" = no fingerprint lookup.</param>
    /// <param name="acoustIdUser">The user's own user key, which AcoustID demands from 2027.</param>
    /// <param name="handler">For tests; the default handler goes to the network.</param>
    /// <param name="gate">Leave out, like acoustIdGate: the shared gate is what keeps the application at one request a second.</param>
    public MusicBrainzService(string cacheDir, string acoustIdKey = "", string acoustIdUser = "", HttpMessageHandler? handler = null, RateGate? gate = null, Func<string, CancellationToken, string?>? fingerprint = null, TimeSpan? timeout = null, RateGate? acoustIdGate = null)
    { _http = new(cacheDir, handler, timeout); _mb = gate ?? RateGate.MusicBrainz; _aid = acoustIdGate ?? gate ?? RateGate.AcoustId; _key = acoustIdKey.Trim(); _user = acoustIdUser.Trim(); _fingerprint = fingerprint ?? Fingerprint.Compute; }

    public string Id => "musicbrainz";
    public string? Warning => _deaf != null && _partial != null ? _deaf + "\n" + _partial : _deaf ?? _partial;
    void Begin() { _partial = null; if (!_keyBad) _deaf = null; }
    public void ClearCache() => _http.ClearCache();
    public void Dispose() => _http.Dispose();
    public Task<byte[]?> FetchCoverAsync(IEnumerable<string> urls, CancellationToken ct = default) => _http.Cover(urls, ct);

    // ---- songs

    public async Task<IReadOnlyList<RecognizedTrack>> IdentifyTrackAsync(Track track, string language, CancellationToken ct = default)
    {
        Begin(); var lang = new Lang(language); var ask = new Partial(); var (clue, _) = await Listen(track, new(), ct).ConfigureAwait(false);
        var found = new Dictionary<string, RecognizedTrack>(); var detailed = new HashSet<string>(); var order = new Dictionary<string, double>();
        void Add(MbRecording r)
        {
            var t = Pick(r, clue, lang); var s = MusicIdMatch.Score(clue, t); found[r.Id] = t with { Score = s };
            // Remixes, quad mixes and live takes carry the same title; the version people own is the one on many official releases.
            order["mb:" + r.Id] = s + .03 * Math.Min(1, Math.Log10(1 + r.Releases.Count) / 2) + (r.Releases.Any(x => x.Status == "Official") ? .01 : 0) + (clue.TrackNo > 0 && t.TrackNo == clue.TrackNo ? .01 : 0);
        }

        foreach (var (id, _) in clue.Heard.OrderByDescending(h => h.Value).Take(5))
            if (await ask.Try(() => Recording(id, ct)).ConfigureAwait(false) is { } r) { detailed.Add(id); Add(r with { Id = id }); }

        if (clue.Title != "" && !found.Values.Any(t => t.Confident))
            foreach (var q in Queries(clue))
            {
                MbSearch hits; try { hits = await Search(q, ct).ConfigureAwait(false); } catch (MusicIdException e) when (found.Count > 0) { ask.Note(e); break; }
                foreach (var r in hits.Recordings) if (!detailed.Contains(r.Id)) Add(r);
                if (found.Values.Any(t => t.Confident)) break;
            }

        // The same song under the same names is one choice, however many recordings the database has.
        var best = found.Values.Where(t => t.Score >= .35).OrderByDescending(t => order[t.MusicId]).DistinctBy(t => (MusicIdMatch.Key(t.Title), MusicIdMatch.Key(t.Artist), MusicIdMatch.Key(t.Album))).Take(10).ToList();
        // Genre, composer and localised names come only with the full record.
        for (var i = 0; i < Math.Min(3, best.Count); i++)
            if (!detailed.Contains(best[i].MusicId[3..]) && await ask.Try(() => Recording(best[i].MusicId[3..], ct)).ConfigureAwait(false) is { } r)
                best[i] = best[i] with { Title = lang.Alias(r.Aliases, best[i].Title), Artist = lang.Credit(r.ArtistCredit) is { Length: > 0 } a ? a : best[i].Artist, Genre = Genre(r.Genres, r.Releases.FirstOrDefault(x => best[i].Covers.Any(c => c.Contains(x.Id)))?.ReleaseGroup?.Genres), Composer = Composer(r, lang) };
        var all = ask.End(best, "MusicBrainz", out var w); _partial = w; return all;
    }

    static IEnumerable<string> Queries(MusicIdClue c)
    {
        static string Q(string s) => '"' + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + '"';
        static string Words(string s) => MusicIdMatch.Fold(MusicIdMatch.Bare(s)); // folded text has no query syntax left in it
        var artist = c.Artist == "" ? "" : " AND artist:" + Q(c.Artist);
        if (c.Album != "") yield return $"recording:{Q(c.Title)}{artist} AND release:{Q(c.Album)}";
        if (artist != "" || c.Album == "") yield return $"recording:{Q(c.Title)}{artist}";
        if (Words(c.Title) is not { Length: > 0 } t) yield break;
        var ms = (long)(c.Duration * 1000);
        yield return $"recording:({t})" + (Words(c.Artist) is { Length: > 0 } a ? $" AND artist:({a})" : ms > 0 ? $" AND dur:[{Math.Max(0, ms - 10000)} TO {ms + 10000}]" : "");
    }

    /// <summary>The recording on the release that suits the file best: the album in the tags, else an official album rather than a compilation, the earliest first.</summary>
    static RecognizedTrack Pick(MbRecording r, MusicIdClue c, Lang lang)
    {
        double Suits(MbRelease x)
        {
            var at = x.Media.FirstOrDefault(m => m.List.Count > 0); var type = x.ReleaseGroup;
            return (c.Album == "" ? 0 : MusicIdMatch.Similarity(c.Album, x.Title)) + (x.Status is "Official" or null ? .2 : 0) + (type?.PrimaryType == "Album" ? .1 : 0) - (type?.SecondaryTypes is { Count: > 0 } ? .15 : 0)
                - (x.Media.Count > 2 || at?.Position > 2 ? .15 : 0) + (LikeFiles(x) ? .05 : 0) + (at == null ? 0 : (c.TrackNo > 0 && No(at) == c.TrackNo ? .15 : 0) + (at.List[0].Length is { } ms && c.Duration > 0 ? .1 * MusicIdMatch.Near(ms / 1000, c.Duration) : 0));
        }
        var rel = r.Releases.OrderByDescending(Suits)
            .ThenBy(x => Year(x.Date) is > 0 and var y ? y : 9999).ThenBy(x => x.Date ?? "9", StringComparer.Ordinal).FirstOrDefault();
        var m = rel?.Media.FirstOrDefault(x => x.List.Count > 0); var t = m?.List[0];
        return new()
        {
            MusicId = "mb:" + r.Id, Title = lang.Alias(r.Aliases, t?.Title ?? r.Title ?? ""), Artist = lang.Credit(r.ArtistCredit), Album = lang.Alias(rel?.Aliases, rel?.Title ?? ""),
            AlbumArtist = lang.Credit(rel?.ArtistCredit ?? r.ArtistCredit), Genre = Genre(r.Genres, rel?.ReleaseGroup?.Genres), Composer = Composer(r, lang),
            Year = Year(rel?.Date) is > 0 and var y ? y : Year(r.FirstReleaseDate), Duration = new[] { t?.Length, r.Length }.Where(x => x > 0).Select(x => x!.Value / 1000).OrderBy(x => Math.Abs(x - c.Duration)).FirstOrDefault(),
            TrackNo = m == null ? 0 : No(m), TrackCount = m?.TrackCount ?? 0,
            DiscNo = m?.Position ?? 0, DiscCount = Discs(rel), Covers = rel == null ? [] : Covers(rel),
        };
    }

    /// <summary>A recording's answer lists only the disc the song is on; the number of discs is known when those listed hold every track. 0 = unknown.</summary>
    static int Discs(MbRelease? r) => r?.TrackCount is > 0 and var n && r.Media.Sum(m => m.TrackCount) == n ? r.Media.Count : 0;

    static int No(MbMedium m) => m.List[0] is var t && t.Position is { } p ? p : m.TrackOffset is { } off ? off + 1 : int.TryParse(t.Number, out var n) ? n : 0;

    // ---- albums

    public async Task<IReadOnlyList<RecognizedAlbum>> IdentifyAlbumAsync(IReadOnlyList<Track> tracks, string language, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        MusicIdServices.CheckCount(tracks.Count); Begin(); if (tracks.Count == 0) return [];
        var lang = new Lang(language); Partial ask = new(), ears = new(2); var files = new List<MusicIdClue>(); var votes = new Dictionary<string, double>(); var hints = new Dictionary<string, MbRelease>();
        void Vote(MbRelease r, double v) { votes[r.Id] = votes.GetValueOrDefault(r.Id) + v; hints.TryAdd(r.Id, r); }
        foreach (var t in tracks)
        {
            var (c, releases) = await Listen(t, ears, ct).ConfigureAwait(false); files.Add(c);
            foreach (var (id, score) in releases) votes[id] = votes.GetValueOrDefault(id) + score;
            progress?.Report(.6 * files.Count / tracks.Count);
        }
        var (album, artist, year) = MusicIdMatch.About(files);

        if (album != "")
        {
            static string Q(string s) => '"' + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + '"';
            var strict = await ask.Try(() => SearchReleases($"release:{Q(album)}" + (artist != "" ? $" AND artist:{Q(artist)}" : ""), ct)).ConfigureAwait(false) ?? [];
            if (strict.Count == 0 && MusicIdMatch.Fold(MusicIdMatch.Bare(album)) is { Length: > 0 } words)
                strict = await ask.Try(() => SearchReleases($"release:({words})" + (MusicIdMatch.Fold(artist) is { Length: > 0 } a ? $" AND artist:({a})" : ""), ct)).ConfigureAwait(false) ?? [];
            foreach (var r in strict)
                Vote(r, Math.Max(1, files.Count) * (.6 * MusicIdMatch.Similarity(album, r.Title) + (artist == "" ? 0 : .3 * MusicIdMatch.Similarity(artist, lang.Credit(r.ArtistCredit)))
                    + .3 * Closeness(files.Count, r.TrackCount ?? r.Media.Sum(m => m.TrackCount)) + (year > 0 && Year(r.Date) == year ? .1 : 0) + (r.Status is "Official" or null ? .05 : 0) + (lang.Speaks(r) ? .05 : 0) + (LikeFiles(r) ? .05 : 0)));
        }
        progress?.Report(.7);
        if (votes.Count == 0 || votes.Values.Max() < .7 * files.Count)
            foreach (var c in MusicIdMatch.Samples(files, 3))
                foreach (var r in (await ask.Try<MbSearch>(async () => await Search(Queries(c with { Album = "" }).First(), ct).ConfigureAwait(false)).ConfigureAwait(false))?.Recordings ?? [])
                {
                    var fit = MusicIdMatch.Score(c, Pick(r, c, lang)); if (fit < .5) continue;
                    foreach (var rel in r.Releases) Vote(rel, fit * files.Count / 3 * (rel.Status is "Official" or null ? 1 : .8) + .2 * Closeness(files.Count, rel.TrackCount ?? 0));
                }
        progress?.Report(.8);
        var ids = votes.OrderByDescending(v => v.Value).ThenBy(v => hints.GetValueOrDefault(v.Key)?.Date is { Length: > 0 } d ? d : "9", StringComparer.Ordinal).Select(v => v.Key).Take(6).ToList();
        return await Rank(ids, files, lang, null, year, ask, p => progress?.Report(.8 + .2 * p), ct).ConfigureAwait(false);
    }
    /// <summary>Music files come from CDs and downloads far more often than from tapes and vinyl.</summary>
    static bool LikeFiles(MbRelease r) => r.Media.Count > 0 && r.Media.All(m => m.Format is "Digital Media" || m.Format?.EndsWith("CD") == true);
    static double Closeness(int files, int tracks) => tracks <= 0 ? .5 : (double)Math.Min(files, tracks) / Math.Max(files, tracks);

    public async Task<IReadOnlyList<RecognizedAlbum>> IdentifyDiscAsync(DiscToc toc, string language, CancellationToken ct = default)
    {
        Begin(); var id = toc.DiscId;
        var d = await _http.Get(() => new(HttpMethod.Get, $"{Api}discid/{id}?toc={toc.Text.Replace(' ', '+')}&cdstubs=no&fmt=json"), "disc " + id + " " + toc.Text, MaxJson, _mb, b => Parse(b, MbJson.Default.MbDisc), ct).ConfigureAwait(false);
        if (d == null) return [];
        var lang = new Lang(language);
        var files = toc.Offsets.Select((_, i) => new MusicIdClue((toc.FirstTrack + i).ToString(CultureInfo.InvariantCulture), "", "", "", "", toc.FirstTrack + i, 0, 0, toc.Seconds(i))).ToList();
        var ids = d.Releases.OrderByDescending(lang.Speaks).ThenByDescending(r => r.Status == "Official").Select(r => r.Id).Take(5).ToList();
        return await Rank(ids, files, lang, toc, 0, new(), _ => { }, ct).ConfigureAwait(false);
    }

    async Task<IReadOnlyList<RecognizedAlbum>> Rank(List<string> ids, List<MusicIdClue> files, Lang lang, DiscToc? toc, int year, Partial ask, Action<double> progress, CancellationToken ct)
    {
        var all = new List<(RecognizedAlbum Album, double Order)>(); var n = 0;
        foreach (var id in ids)
        {
            var r = await ask.Try(() => Release(id, ct)).ConfigureAwait(false); progress((double)++n / ids.Count); if (r == null) continue;
            // Names in the wanted language are often a "pseudo-release" of their own, holding nothing but the translated track list.
            MbRelease? local = null;
            if (!lang.Speaks(r) && r.Relations.FirstOrDefault(x => x is { Type: "transl-tracklisting", Release.Id.Length: > 0 } && lang.Speaks(x.Release)) is { } rel) local = await ask.Try(() => Release(rel.Release!.Id, ct)).ConfigureAwait(false);
            var exact = false; List<MbMedium> media = [.. r.Media.Where(m => m.Format is not ("DVD" or "DVD-Video" or "Blu-ray" or "VHS" or "LaserDisc") && m.Tracks.Count > 0)];
            if (toc != null)
            {
                var disc = toc.DiscId; var m = media.FirstOrDefault(x => x.Discs.Any(y => y.Id == disc)); exact = m != null;
                m ??= media.Where(x => x.Tracks.Count == files.Count).MinBy(x => x.Tracks.Select((t, i) => Math.Abs((t.Length ?? 0) / 1000.0 - files[i].Duration)).Sum());
                if (m == null) continue; media = [m];
            }
            var a = MusicIdMatch.Fit(files, Convert(r, local, media, lang)); if (!a.HasMatched) continue;
            if (exact) a = a with { Score = 1 };
            // Editions of one album differ in little else; this only settles ties.
            all.Add((a, a.Score + (lang.Speaks(r) || local != null ? .01 : 0) + (year > 0 && Year(r.Date) == year ? .01 : 0) + (r.Status == "Official" ? .005 : 0) + (LikeFiles(r) ? .005 : 0) + (r.CoverArtArchive?.Front == true ? .005 : 0)));
        }
        var found = ask.End<RecognizedAlbum>([.. all.OrderByDescending(x => x.Order).Select(x => x.Album)], "MusicBrainz", out var w); _partial = w; return found;
    }

    static RecognizedAlbum Convert(MbRelease r, MbRelease? local, List<MbMedium> media, Lang lang)
    {
        string title = lang.Alias(r.Aliases, local?.Title ?? r.Title ?? ""), artist = lang.Credit(local?.ArtistCredit is { Count: > 0 } lc ? lc : r.ArtistCredit); var year = Year(r.Date) is > 0 and var y ? y : Year(r.ReleaseGroup?.FirstReleaseDate);
        var covers = Covers(r); var tracks = new List<RecognizedTrack>(); var genre = Genre(r.Genres, r.ReleaseGroup?.Genres);
        foreach (var m in media)
        {
            // Translated titles count only when the two track lists have the same shape.
            var other = local?.Media.FirstOrDefault(x => x.Position == m.Position && x.Tracks.Count == m.Tracks.Count);
            for (var i = 0; i < m.Tracks.Count; i++)
            {
                var t = m.Tracks[i]; var o = other?.Tracks[i]; var rec = t.Recording;
                tracks.Add(new()
                {
                    MusicId = (rec?.Id is { Length: > 0 } ri ? ri : t.Id) is { Length: > 0 } mi ? "mb:" + mi : "", Title = o?.Title ?? lang.Alias(rec?.Aliases, t.Title ?? rec?.Title ?? ""), Artist = lang.Credit(o?.ArtistCredit is { Count: > 0 } oc ? oc : t.ArtistCredit is { Count: > 0 } tc ? tc : rec?.ArtistCredit ?? r.ArtistCredit),
                    Album = title, AlbumArtist = artist, Year = year, Genre = genre != "" ? genre : Genre(rec?.Genres, null), Composer = rec == null ? "" : Composer(rec, lang),
                    TrackNo = t.Position ?? i + 1, TrackCount = m.TrackCount > 0 ? m.TrackCount : m.Tracks.Count, DiscNo = m.Position ?? 1, DiscCount = r.Media.Count, Duration = (t.Length ?? rec?.Length ?? 0) / 1000.0, Covers = covers,
                });
            }
        }
        var format = string.Join(" + ", r.Media.Where(m => m.Format != null).GroupBy(m => m.Format).Select(g => g.Count() > 1 ? $"{g.Count()}×{g.Key}" : g.Key));
        return new() { Id = "mb:" + r.Id, Title = title, Artist = artist, Year = year, Country = r.Country ?? "", Format = format, Genre = genre, Tracks = tracks, Covers = covers };
    }

    static List<string> Covers(MbRelease r)
    {
        var o = new List<string>();
        if (r.CoverArtArchive?.Front != false) foreach (var size in (int[])[1200, 500]) o.Add($"{Caa}release/{r.Id}/front-{size}");
        if (r.ReleaseGroup?.Id is { Length: > 0 } g) o.Add($"{Caa}release-group/{g}/front-500");
        return o;
    }

    static int Year(string? date) => date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : 0;

    static string Genre(List<MbGenre>? own, List<MbGenre>? fallback)
    {
        var g = (own is { Count: > 0 } ? own : fallback)?.Where(x => x.Name is { Length: > 0 }).OrderByDescending(x => x.Count).ThenBy(x => x.Name, StringComparer.Ordinal).FirstOrDefault()?.Name;
        return g == null ? "" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(g);
    }
    /// <summary>MusicBrainz says "writer" where the record does not tell words from music, as on most pop songs.</summary>
    static string Composer(MbRecording r, Lang lang)
    {
        string By(string role) => string.Join("; ", r.Relations.Where(x => x.Work != null).SelectMany(x => x.Work!.Relations).Where(x => x.Type == role && x.Artist != null).Select(x => lang.Name(x.Artist!)).Where(s => s != "").Distinct());
        return By("composer") is { Length: > 0 } c ? c : By("writer");
    }

    // ---- requests

    static T Parse<T>(byte[] b, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => JsonSerializer.Deserialize(b, type) ?? throw new JsonException("empty");
    Task<T?> Mb<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct) where T : class => _http.Get(() => new(HttpMethod.Get, Api + path), "mb " + path, MaxJson, _mb, b => Parse(b, type) is var r && r is MbRecording { Id: "" } or MbRelease { Id: "" } ? throw new JsonException("no id") : r, ct);
    Task<MbRecording?> Recording(string id, CancellationToken ct) => Mb($"recording/{Uri.EscapeDataString(id)}?inc={RecordingInc}&fmt=json", MbJson.Default.MbRecording, ct);
    Task<MbRelease?> Release(string id, CancellationToken ct) => Mb($"release/{Uri.EscapeDataString(id)}?inc={ReleaseInc}&fmt=json", MbJson.Default.MbRelease, ct);
    async Task<MbSearch> Search(string q, CancellationToken ct) => await Mb($"recording?query={Uri.EscapeDataString(q)}&limit=25&fmt=json", MbJson.Default.MbSearch, ct).ConfigureAwait(false) ?? new();
    async Task<List<MbRelease>?> SearchReleases(string q, CancellationToken ct) => (await Mb($"release?query={Uri.EscapeDataString(q)}&limit=25&fmt=json", MbJson.Default.MbSearch, ct).ConfigureAwait(false))?.Releases ?? [];

    /// <summary>What the file sounds like, when the user has an AcoustID key. A failure here only costs precision: the text search goes on, and Warning says why.</summary>
    async Task<(MusicIdClue Clue, List<(string Release, double Score)> Releases)> Listen(Track t, Partial ears, CancellationToken ct)
    {
        var clue = MusicIdClue.From(t); if (_key == "" || _keyBad || ears.Stop) return (clue, []);
        var fp = await Task.Run(() => _fingerprint(t.Path, ct), ct).ConfigureAwait(false); if (fp == null || t.Duration < 1) return (clue, []);
        var length = ((int)t.Duration).ToString(CultureInfo.InvariantCulture); const string meta = "recordings releaseids";
        try
        {
            var a = await _http.Get(() =>
            {
                var form = $"format=json&client={Uri.EscapeDataString(_key)}{(_user == "" ? "" : "&user=" + Uri.EscapeDataString(_user))}&duration={length}&meta={Uri.EscapeDataString(meta)}&fingerprint={fp}";
                return new(HttpMethod.Post, "https://api.acoustid.org/v2/lookup") { Content = MusicIdHttp.Gzip(Encoding.ASCII.GetBytes(form), "application/x-www-form-urlencoded") };
            }, $"acoustid {length} {meta} {fp}", MaxJson, _aid, b => { var r = Parse(b, AidJson.Default.AidAnswer); return r.Status == "ok" ? r : throw Refusal(r.Error); }, ct).ConfigureAwait(false);
            var heard = new Dictionary<string, double>(); var releases = new Dictionary<string, double>();
            foreach (var r in a?.Results ?? [])
                foreach (var rec in r.Recordings)
                {
                    heard[rec.Id] = Math.Max(heard.GetValueOrDefault(rec.Id), r.Score);
                    foreach (var x in rec.Releases) releases[x.Id] = Math.Max(releases.GetValueOrDefault(x.Id), r.Score);
                }
            return (clue with { Heard = heard }, [.. releases.Select(x => (x.Key, x.Value))]);
        }
        catch (MusicIdException e) { if (e.Reason == MusicIdError.NotConfigured) _keyBad = true; if (e.Reason != MusicIdError.Refused) ears.Note(e); _deaf = "AcoustID: " + e.Message; return (clue, []); }
    }
    static MusicIdException Refusal(AidError? e) => new(e?.Code switch { 4 or 6 or 21 => MusicIdError.NotConfigured, 14 => MusicIdError.RateLimited, 5 => MusicIdError.ServerError, _ => MusicIdError.Refused },
        e?.Code == 21 ? "a user key is needed as well as the application key" : e?.Message is { Length: > 0 and <= 200 } m ? m : "the lookup was refused");
}

/// <summary>Which names to prefer for the user's language.</summary>
sealed class Lang
{
    readonly string _two = "", _three = "", _script = ""; readonly string _full;
    public Lang(string language)
    {
        _full = language.Replace('_', '-');
        try { var c = CultureInfo.GetCultureInfo(_full); _two = c.TwoLetterISOLanguageName; _three = c.ThreeLetterISOLanguageName; } catch (CultureNotFoundException) { }
        if (_two == "zh") _script = _full.Contains("Hans", StringComparison.OrdinalIgnoreCase) || _full.EndsWith("CN", StringComparison.OrdinalIgnoreCase) || _full.EndsWith("SG", StringComparison.OrdinalIgnoreCase) || _full.Length == 2 ? "Hans" : "Hant";
    }
    public bool Speaks(MbRelease r) => _three != "" && r.TextRepresentation is { } t && t.Language == _three && (_script == "" || t.Script == null || t.Script == _script)
        && !(t.Script == "Latn" && _two is ("ja" or "ko" or "ru" or "uk" or "el" or "th")); // romanised, which is not what a reader of the language wants

    int Fits(string? locale)
    {
        if (string.IsNullOrEmpty(locale) || _two == "") return 0;
        var l = locale.Replace('_', '-'); if (l.Equals(_full, StringComparison.OrdinalIgnoreCase)) return 3;
        if (!l.Split('-')[0].Equals(_two, StringComparison.OrdinalIgnoreCase)) return 0;
        if (_script == "" || l.Length == 2) return 1;
        return (l.Contains("Hans") || l.EndsWith("CN") || l.EndsWith("SG") ? "Hans" : "Hant") == _script ? 2 : 0;
    }
    public string Alias(List<MbAlias>? aliases, string fallback) =>
        aliases?.Where(a => a is { Name.Length: > 0, Ended: not true } && a.Type is not ("Search hint" or "Legal name") && Fits(a.Locale) > 0).OrderByDescending(a => Fits(a.Locale)).ThenByDescending(a => a.Primary == true).FirstOrDefault()?.Name ?? fallback;
    public string Name(MbArtist a) => Alias(a.Aliases, a.Name ?? "");
    /// <summary>The artist as credited; a localised name replaces only the artist's normal name, not a name used for this one record.</summary>
    public string Credit(List<MbCredit>? c) => c == null ? "" : string.Concat(c.Select(x => (x.Artist != null && (x.Name == null || x.Name == x.Artist.Name) ? Name(x.Artist) : x.Name ?? "") + x.Joinphrase)).Trim();
}

/// <summary>What the setters below accept: an explicit null list is an empty one, and null items or items without an id are left out.</summary>
static class Json
{
    public static List<T> Some<T>(List<T>? v) where T : class => v?.FindAll(x => x != null) ?? [];
    public static List<T> Some<T>(List<T>? v, Func<T, string> id) where T : class => v?.FindAll(x => x != null && id(x) != "") ?? [];
}

// Plain setters: for init-only properties the generated reader drops the initial value of members missing from the JSON.
sealed record MbSearch { public List<MbRecording> Recordings { get; set => field = Json.Some(value, x => x.Id); } = []; public List<MbRelease> Releases { get; set => field = Json.Some(value, x => x.Id); } = []; }
sealed record MbDisc { public List<MbRelease> Releases { get; set => field = Json.Some(value, x => x.Id); } = []; }
sealed record MbRecording
{
    public string Id { get; set => field = value ?? ""; } = ""; public string? Title { get; set; } public double? Length { get; set; } public string? FirstReleaseDate { get; set; }
    public List<MbCredit>? ArtistCredit { get; set => field = value == null ? null : Json.Some(value); } public List<MbRelease> Releases { get; set => field = Json.Some(value, x => x.Id); } = []; public List<MbGenre>? Genres { get; set => field = value == null ? null : Json.Some(value); } public List<MbAlias>? Aliases { get; set => field = value == null ? null : Json.Some(value); } public List<MbRelation> Relations { get; set => field = Json.Some(value); } = [];
}
sealed record MbRelease
{
    public string Id { get; set => field = value ?? ""; } = ""; public string Title { get; set => field = value ?? ""; } = ""; public string? Status { get; set; } public string? Date { get; set; } public string? Country { get; set; } public int? TrackCount { get; set; }
    public List<MbCredit>? ArtistCredit { get; set => field = value == null ? null : Json.Some(value); } public MbGroup? ReleaseGroup { get; set; } public List<MbMedium> Media { get; set => field = Json.Some(value); } = []; public List<MbGenre>? Genres { get; set => field = value == null ? null : Json.Some(value); } public List<MbAlias>? Aliases { get; set => field = value == null ? null : Json.Some(value); }
    public List<MbRelation> Relations { get; set => field = Json.Some(value); } = []; public MbText? TextRepresentation { get; set; } public MbArt? CoverArtArchive { get; set; }
}
sealed record MbGroup { public string? Id { get; set; } public string? PrimaryType { get; set; } public List<string>? SecondaryTypes { get; set => field = value == null ? null : Json.Some(value); } public string? FirstReleaseDate { get; set; } public List<MbGenre>? Genres { get; set => field = value == null ? null : Json.Some(value); } }
sealed record MbMedium
{
    public int? Position { get; set; } public string? Format { get; set; } public int TrackCount { get; set; } public int? TrackOffset { get; set; }
    public List<MbTrack> Tracks { get; set => field = Json.Some(value); } = []; public List<MbTrack> Track { get; set => field = Json.Some(value); } = []; public List<MbDiscId> Discs { get; set => field = Json.Some(value); } = [];
    /// <summary>Search answers say "track" where lookups say "tracks".</summary>
    [JsonIgnore] public List<MbTrack> List => Tracks.Count > 0 ? Tracks : Track;
}
sealed record MbTrack { public string Id { get; set => field = value ?? ""; } = ""; public string? Number { get; set; } public int? Position { get; set; } public string? Title { get; set; } public double? Length { get; set; } public MbRecording? Recording { get; set; } public List<MbCredit>? ArtistCredit { get; set => field = value == null ? null : Json.Some(value); } }
sealed record MbDiscId { public string Id { get; set => field = value ?? ""; } = ""; }
sealed record MbCredit { public string? Name { get; set; } public string? Joinphrase { get; set; } public MbArtist? Artist { get; set; } }
sealed record MbArtist { public string? Name { get; set; } public List<MbAlias>? Aliases { get; set => field = value == null ? null : Json.Some(value); } }
sealed record MbAlias { public string? Name { get; set; } public string? Locale { get; set; } public string? Type { get; set; } public bool? Primary { get; set; } public bool? Ended { get; set; } }
sealed record MbGenre { public string? Name { get; set; } public int Count { get; set; } }
sealed record MbRelation { public string? Type { get; set; } public MbArtist? Artist { get; set; } public MbWork? Work { get; set; } public MbRelease? Release { get; set; } }
sealed record MbWork { public List<MbRelation> Relations { get; set => field = Json.Some(value); } = []; }
sealed record MbText { public string? Language { get; set; } public string? Script { get; set; } }
sealed record MbArt { public bool Front { get; set; } }

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.KebabCaseLower, RespectNullableAnnotations = false)]
[JsonSerializable(typeof(MbSearch)), JsonSerializable(typeof(MbDisc)), JsonSerializable(typeof(MbRecording)), JsonSerializable(typeof(MbRelease))]
partial class MbJson : JsonSerializerContext;

sealed record AidAnswer { public string? Status { get; set; } public AidError? Error { get; set; } public List<AidResult> Results { get; set => field = Json.Some(value); } = []; }
sealed record AidError { public int Code { get; set; } public string? Message { get; set; } }
sealed record AidResult { public double Score { get; set; } public List<AidRecording> Recordings { get; set => field = Json.Some(value, x => x.Id); } = []; }
sealed record AidRecording { public string Id { get; set => field = value ?? ""; } = ""; public List<AidRelease> Releases { get; set => field = Json.Some(value, x => x.Id); } = []; }
sealed record AidRelease { public string Id { get; set => field = value ?? ""; } = ""; }
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(AidAnswer))]
partial class AidJson : JsonSerializerContext;
