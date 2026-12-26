using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
namespace MusicCenter.Core;

/// <summary>
/// The public Gracenote Web API with the user's own client id. It knows text and tables of contents, not audio fingerprints, and gives no track lengths.
/// Written from the documented message shapes; never run against the live service.
/// </summary>
public sealed partial class GracenoteService(string clientId, string userId, string cacheDir, Action<string>? saveUserId = null, HttpMessageHandler? handler = null, RateGate? gate = null) : IMusicIdService
{
    readonly MusicIdHttp _http = new(cacheDir, handler); readonly RateGate _gate = gate ?? RateGate.Gracenote; readonly SemaphoreSlim _register = new(1, 1); readonly string _client = clientId.Trim(); string _user = userId.Trim(); volatile string? _partial;

    public string Id => "gracenote";
    public string? Warning => _partial;
    public void ClearCache() => _http.ClearCache();
    public void Dispose() => _http.Dispose();
    public Task<byte[]?> FetchCoverAsync(IEnumerable<string> urls, CancellationToken ct = default) => _http.Cover(urls, ct);

    // The digits become part of the host name, so nothing else may get through.
    [GeneratedRegex(@"^([0-9]{1,12})-[A-Za-z0-9]{8,64}\z", RegexOptions.CultureInvariant)] private static partial Regex ClientId();

    public async Task<IReadOnlyList<RecognizedTrack>> IdentifyTrackAsync(Track track, string language, CancellationToken ct = default)
    {
        _partial = null; var ask = new Partial(); var c = MusicIdClue.From(track); await User(ct).ConfigureAwait(false); if (c.Title == "") return [];
        var found = new List<RecognizedTrack>();
        foreach (var album in (string[])[c.Album, ""])
        {
            if (found.Any(t => t.Confident) || album == "" && found.Count > 0 && c.Album == "") break;
            foreach (var a in await ask.Try<List<Hit>>(async () => await Search(c.Artist, album, c.Title, language, ct).ConfigureAwait(false)).ConfigureAwait(false) ?? [])
                if (((a.Matched > 0 ? a.Album.Tracks.FirstOrDefault(x => x.TrackNo == a.Matched) : null) ?? a.Album.Tracks.MaxBy(x => MusicIdMatch.Score(c, x))) is { } t) found.Add(t with { Score = MusicIdMatch.Score(c, t) });
        }
        var best = ask.End<RecognizedTrack>([.. found.Where(t => t.Score >= .35).OrderByDescending(t => t.Score).DistinctBy(t => (MusicIdMatch.Key(t.Title), MusicIdMatch.Key(t.Artist), MusicIdMatch.Key(t.Album))).Take(10)], "Gracenote", out var w); _partial = w; return best;
    }

    public async Task<IReadOnlyList<RecognizedAlbum>> IdentifyAlbumAsync(IReadOnlyList<Track> tracks, string language, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        MusicIdServices.CheckCount(tracks.Count); _partial = null; var ask = new Partial(); await User(ct).ConfigureAwait(false); if (tracks.Count == 0) return [];
        var files = tracks.Select(MusicIdClue.From).ToList(); var (album, artist, _) = MusicIdMatch.About(files); var votes = new Dictionary<string, double>();
        if (album != "")
            foreach (var a in await Search(artist, album, "", language, ct).ConfigureAwait(false))
                votes[a.Album.Id] = files.Count * (.6 * MusicIdMatch.Similarity(album, a.Album.Title) + (artist == "" ? 0 : .3 * MusicIdMatch.Similarity(artist, a.Album.Artist))) + (a.Count > 0 ? .3 * Math.Min(a.Count, files.Count) / Math.Max(a.Count, files.Count) : 0);
        if (votes.Count == 0)
            foreach (var c in MusicIdMatch.Samples(files, 3))
                foreach (var a in await Search(c.Artist, "", c.Title, language, ct).ConfigureAwait(false)) votes[a.Album.Id] = votes.GetValueOrDefault(a.Album.Id) + 1;
        var r = new List<RecognizedAlbum>(); var ids = votes.OrderByDescending(v => v.Value).Take(5).Select(v => v.Key).ToList();
        for (var i = 0; i < ids.Count; i++)
        {
            foreach (var a in await ask.Try<List<Hit>>(async () => await Query("ALBUM_FETCH", language, ct, new XElement("GN_ID", ids[i][3..]), Option("SELECT_EXTENDED", "COVER"), Option("COVER_SIZE", "LARGE,XLARGE,MEDIUM")).ConfigureAwait(false)).ConfigureAwait(false) ?? [])
                if (MusicIdMatch.Fit(files, a.Album) is { HasMatched: true } fit) r.Add(fit);
            progress?.Report((i + 1.0) / ids.Count);
        }
        var best = ask.End<RecognizedAlbum>([.. r.OrderByDescending(a => a.Score)], "Gracenote", out var w); _partial = w; return best;
    }

    public async Task<IReadOnlyList<RecognizedAlbum>> IdentifyDiscAsync(DiscToc toc, string language, CancellationToken ct = default)
    {
        toc.Check(); await User(ct).ConfigureAwait(false);
        var hits = await Query("ALBUM_TOC", language, ct, new XElement("TOC", new XElement("OFFSETS", string.Join(' ', toc.Offsets.Append(toc.LeadOut)))), Option("SELECT_EXTENDED", "COVER")).ConfigureAwait(false);
        var r = new List<RecognizedAlbum>();
        foreach (var h in hits.Take(5))
        {
            var a = h.Album; if (a.Tracks.Count < toc.Offsets.Count) a = (await Query("ALBUM_FETCH", language, ct, new XElement("GN_ID", a.Id[3..]), Option("SELECT_EXTENDED", "COVER")).ConfigureAwait(false)).FirstOrDefault().Album ?? a;
            r.Add(a with
            {
                Score = a.Tracks.Count == toc.Offsets.Count ? 1 - .02 * r.Count : .5,
                Matches = [.. toc.Offsets.Select((_, i) => { var no = toc.FirstTrack + i; var at = a.Tracks.ToList().FindIndex(t => t.TrackNo == no); return new TrackMatch(no.ToString(CultureInfo.InvariantCulture), at, at, at < 0 ? 0 : 1); })],
            });
        }
        return r;
    }

    Task<List<Hit>> Search(string artist, string album, string title, string language, CancellationToken ct) => Query("ALBUM_SEARCH", language, ct,
        Text("ARTIST", artist), Text("ALBUM_TITLE", album), Text("TRACK_TITLE", title), new XElement("RANGE", new XElement("START", 1), new XElement("END", 10)), Option("SELECT_EXTENDED", "COVER"));
    static XElement? Text(string type, string v) => v == "" ? null : new("TEXT", new XAttribute("TYPE", type), Clean(v));
    static XElement Option(string name, string v) => new("OPTION", new XElement("PARAMETER", name), new XElement("VALUE", v));
    static string Clean(string v) => new([.. MusicIdMatch.Whole(v).Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))]);

    /// <summary>An album in an answer, the track number that matched, and how many tracks it really has: a search lists only the matching one.</summary>
    readonly record struct Hit(RecognizedAlbum Album, int Matched, int Count);

    async Task<List<Hit>> Query(string cmd, string language, CancellationToken ct, params XElement?[] what)
    {
        var user = await User(ct).ConfigureAwait(false); var lang = Language(language); var q = new XElement("QUERY", new XAttribute("CMD", cmd), what);
        return await Post(() => new XElement("QUERIES", new XElement("AUTH", new XElement("CLIENT", _client), new XElement("USER", user)), new XElement("LANG", lang), q),
            $"gracenote {lang} {q.ToString(SaveOptions.DisableFormatting)}", r => r == null ? [] : r.Elements("ALBUM").Select(Album).ToList(), ct).ConfigureAwait(false) ?? [];
    }

    async Task<string> User(CancellationToken ct)
    {
        if (!ClientId().IsMatch(_client)) throw new MusicIdException(MusicIdError.NotConfigured, _client == "" ? "Gracenote needs your own Web API client id." : "The Gracenote client id is not of the form 12345-ABCDEF...");
        if (_user != "") return _user;
        await _register.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_user != "") return _user;
            var u = await Post(() => new XElement("QUERIES", new XElement("QUERY", new XAttribute("CMD", "REGISTER"), new XElement("CLIENT", _client))), null, r => r?.Element("USER")?.Value.Trim() ?? "", ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(u)) throw new MusicIdException(MusicIdError.Refused, "Gracenote did not register this client id.");
            _user = u; saveUserId?.Invoke(u); return u;
        }
        finally { _register.Release(); }
    }

    /// <summary>One query; <paramref name="read"/> gets null for NO_MATCH.</summary>
    Task<T?> Post<T>(Func<XElement> xml, string? key, Func<XElement?, T> read, CancellationToken ct) where T : class
    {
        var url = $"https://c{ClientId().Match(_client).Groups[1].Value}.web.cddbp.net/webapi/xml/1.0/";
        return _http.Get(() => new(HttpMethod.Post, url) { Content = new StringContent(xml().ToString(SaveOptions.DisableFormatting), System.Text.Encoding.UTF8, "text/xml") }, key, 8 << 20, _gate, b =>
        {
            using var x = XmlReader.Create(new MemoryStream(b), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(x).Root!; var r = root.Name == "RESPONSE" ? root : root.Element("RESPONSE") ?? throw new InvalidDataException("no RESPONSE");
            return (string?)r.Attribute("STATUS") switch
            {
                "OK" => read(r), "NO_MATCH" => read(null),
                _ => throw new MusicIdException(MusicIdError.Refused, "Gracenote: " + ((root.Element("MESSAGE") ?? r.Element("MESSAGE"))?.Value.Trim() is { Length: > 0 and <= 200 } m && !m.Contains(_client) ? m : "the query was refused")),
            };
        }, ct);
    }

    static Hit Album(XElement a)
    {
        static string S(XElement e, string n) => e.Element(n)?.Value.Trim() ?? ""; static int N(XElement e, string n) => int.TryParse(S(e, n), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        static string Genre(XElement e) => e.Elements("GENRE").OrderBy(g => int.TryParse((string?)g.Attribute("ORD"), out var o) ? o : 0).FirstOrDefault()?.Value.Trim() ?? "";
        string title = S(a, "TITLE"), artist = S(a, "ARTIST"), genre = Genre(a), date = S(a, "DATE"); var year = date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), out var y) ? y : 0;
        var covers = a.Elements("URL").Where(u => (string?)u.Attribute("TYPE") == "COVERART").Select(u => u.Value.Trim()).Where(u => u != "").ToList();
        var rows = a.Elements("TRACK").ToList(); var count = N(a, "TRACK_COUNT") is > 0 and var c ? c : a.Element("MATCHED_TRACK_NUM") == null ? rows.Count : 0;
        return new(new()
        {
            Id = "gn:" + S(a, "GN_ID"), Title = title, Artist = artist, Genre = genre, Year = year, Covers = covers,
            Tracks = [.. rows.Select((t, i) => new RecognizedTrack
            {
                MusicId = "gn:" + S(t, "GN_ID"), Title = S(t, "TITLE"), Artist = S(t, "ARTIST") is { Length: > 0 } ta ? ta : artist, Album = title, AlbumArtist = artist, Year = year,
                Genre = Genre(t) is { Length: > 0 } g ? g : genre, TrackNo = N(t, "TRACK_NUM") is > 0 and var n ? n : i + 1, TrackCount = count, Covers = covers,
            })],
        }, N(a, "MATCHED_TRACK_NUM"), count);
    }

    /// <summary>Gracenote's own three-letter codes.</summary>
    static string Language(string l)
    {
        l = l.Replace('_', '-').ToLowerInvariant();
        return l.Split('-')[0] switch
        {
            "ja" => "jpn", "ko" => "kor", "de" => "ger", "fr" => "fre", "es" => "spa", "it" => "ita", "nl" => "dut", "pt" => "por", "ru" => "rus", "pl" => "pol", "sv" => "swe", "tr" => "tur", "cs" => "cze", "hu" => "hun", "el" => "gre", "th" => "tha",
            "zh" => l == "zh" || l.EndsWith("cn") || l.EndsWith("sg") || l.Contains("hans") ? "qtd" : "qtb", _ => "eng",
        };
    }
}
