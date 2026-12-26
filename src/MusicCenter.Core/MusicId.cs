using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
namespace MusicCenter.Core;

public enum MusicIdError { Offline, NotConfigured, Refused, RateLimited, ServerError, TooManyTracks }

/// <summary>Why a lookup could not be done. "Nothing found" is an empty result, not an exception.</summary>
public sealed class MusicIdException(MusicIdError reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public MusicIdError Reason { get; } = reason;
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>A song as the service knows it; empty strings and zeros mean the service did not say.</summary>
public sealed record RecognizedTrack
{
    /// <summary>"mb:&lt;recording id&gt;" or "gn:&lt;id&gt;".</summary>
    public string MusicId { get; init; } = "";
    public string Title { get; init; } = ""; public string Artist { get; init; } = "";
    public string Album { get; init; } = ""; public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = ""; public string Composer { get; init; } = "";
    public int Year { get; init; }
    public int TrackNo { get; init; } public int TrackCount { get; init; }
    public int DiscNo { get; init; } public int DiscCount { get; init; }
    /// <summary>Seconds.</summary>
    public double Duration { get; init; }
    /// <summary>0..1, how well it fits the file asked about.</summary>
    public double Score { get; init; }
    /// <summary>Good enough to apply without asking.</summary>
    public bool Confident => Score >= MusicIdMatch.Confident;
    /// <summary>Image addresses for <see cref="IMusicIdService.FetchCoverAsync"/>, best first.</summary>
    public IReadOnlyList<string> Covers { get; init; } = [];
}

/// <summary>Which album track a file is; Index and Suggested are positions in Tracks, -1 = none.</summary>
public sealed record TrackMatch(string FileId, int Index, int Suggested, double Score);

/// <summary>A candidate album with the assignment of the files asked about.</summary>
public sealed record RecognizedAlbum
{
    public string Id { get; init; } = ""; public string Title { get; init; } = ""; public string Artist { get; init; } = "";
    public string Genre { get; init; } = ""; public int Year { get; init; }
    public string Country { get; init; } = ""; public string Format { get; init; } = "";
    public IReadOnlyList<RecognizedTrack> Tracks { get; init; } = [];
    public IReadOnlyList<TrackMatch> Matches { get; init; } = [];
    public double Score { get; init; }
    public bool Confident => Score >= MusicIdMatch.Confident;
    public IReadOnlyList<string> Covers { get; init; } = [];

    public bool HasMatched => Matches.Any(m => m.Index >= 0);
    public RecognizedTrack? For(string fileId) => Matches.FirstOrDefault(m => m.FileId == fileId) is { Index: >= 0 } m ? Tracks[m.Index] : null;
    /// <summary>The user's own choice of track for a file, null to clear. Two files may share a track, as in the original.</summary>
    public RecognizedAlbum Reassign(string fileId, int? index)
    {
        if (index is { } i && (i < 0 || i >= Tracks.Count)) throw new ArgumentOutOfRangeException(nameof(index));
        return this with { Matches = [.. Matches.Select(m => m.FileId == fileId ? m with { Index = index ?? -1 } : m)] };
    }
    /// <summary>Files to update: a manual lookup leaves unmatched files alone, a background lookup marks them as looked up.</summary>
    public IEnumerable<(string FileId, RecognizedTrack? Track)> ToCommit(bool overwrite) =>
        Matches.Where(m => !overwrite || m.Index >= 0).Select(m => (m.FileId, m.Index >= 0 ? Tracks[m.Index] : null));
}

/// <summary>What to write to the file, and the recognition fields to set on the library track.</summary>
public sealed record MusicIdUpdate(TagEdit Edit, string? MusicId, int MusicIdState)
{
    public bool HasEdit => Edit != new TagEdit();

    /// <summary>
    /// Overwrite takes everything the service knows; otherwise only empty fields are filled, a title equal to the file name
    /// counting as empty, and nothing that belongs to another album or another place on it than the file keeps. Values the service does not have never erase anything. Null <paramref name="found"/> = looked up, no match.
    /// </summary>
    public static MusicIdUpdate Create(Track now, RecognizedTrack? found, bool overwrite, bool songInfo, bool coverArt, byte[]? cover = null)
    {
        if (found == null) return new(new TagEdit(), null, -1);
        string? S(string old, string v) => !songInfo || v == "" || v == old || !overwrite && old != "" ? null : v;
        int? N(int old, int v) => !songInfo || v <= 0 || v == old || !overwrite && old > 0 ? null : v;
        // The song may have been found on another edition than the one in the tags; its numbers, year and cover would not fit there.
        var album = overwrite || now.Album == "" || MusicIdMatch.Similarity(now.Album, found.Album) >= .8;
        var place = overwrite || album && (now.TrackNo <= 0 || now.TrackNo == found.TrackNo) && (now.DiscNo <= 0 || now.DiscNo == found.DiscNo);
        // "Disc 3 of 2" is worse than no count.
        int? discs = songInfo && overwrite && found.DiscCount <= 0 && now.DiscCount > 0 && found.DiscNo > now.DiscCount ? 0 : place ? N(now.DiscCount, found.DiscCount) : null;
        var title = now.Title == Path.GetFileNameWithoutExtension(now.Path) ? "" : now.Title;
        return new(new TagEdit
        {
            Title = S(title, found.Title) is { } t && t != now.Title ? t : null, Artist = S(now.Artist, found.Artist), AlbumArtist = album ? S(now.AlbumArtist, found.AlbumArtist) : null,
            Album = S(now.Album, found.Album), Genre = S(now.Genre, found.Genre), Composer = S(now.Composer, found.Composer), Year = album ? N(now.Year, found.Year) : null,
            TrackNo = place ? N(now.TrackNo, found.TrackNo) : null, TrackCount = place ? N(now.TrackCount, found.TrackCount) : null, DiscNo = place ? N(now.DiscNo, found.DiscNo) : null, DiscCount = discs,
            Cover = coverArt && cover is { Length: > 0 } && (overwrite || now.Cover == null && album) ? cover : null,
        }, songInfo && found.MusicId != "" ? found.MusicId : now.MusicId, 1);
    }
}

/// <summary>CD table of contents in frames (1/75 s), counted from the lead-in, so the first track normally starts at 150.</summary>
public sealed record DiscToc(int FirstTrack, IReadOnlyList<int> Offsets, int LeadOut)
{
    public int LastTrack => FirstTrack + Offsets.Count - 1;
    public double Seconds(int i) => ((i + 1 < Offsets.Count ? Offsets[i + 1] : LeadOut) - Offsets[i]) / 75.0;
    /// <summary>"first last leadout offset...", as MusicBrainz takes it.</summary>
    public string Text => string.Join(' ', new[] { FirstTrack, LastTrack, LeadOut }.Concat(Offsets));

    /// <summary>MusicBrainz disc id: SHA-1 over the TOC in hexadecimal, in their base64 variant.</summary>
    public string DiscId
    {
        get
        {
            Check();
            var s = new StringBuilder().Append(FirstTrack.ToString("X2")).Append(LastTrack.ToString("X2")).Append(LeadOut.ToString("X8"));
            for (var n = 1; n <= 99; n++) s.Append((n >= FirstTrack && n <= LastTrack ? Offsets[n - FirstTrack] : 0).ToString("X8"));
            return Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(s.ToString()))).Replace('+', '.').Replace('/', '_').Replace('=', '-');
        }
    }
    internal void Check()
    {
        if (Offsets.Count == 0 || FirstTrack < 1 || LastTrack > 99 || Offsets[0] < 0) throw new ArgumentException("not an audio CD table of contents");
        for (var i = 0; i < Offsets.Count; i++) if (Seconds(i) <= 0) throw new ArgumentException("not an audio CD table of contents");
    }

    /// <summary>Approximation from track lengths when the drive does not give its TOC; good for the fuzzy lookup only.</summary>
    public static DiscToc FromDurations(IEnumerable<double> seconds)
    {
        var at = 150; var o = new List<int>();
        foreach (var s in seconds) { o.Add(at); at += Math.Max(1, (int)Math.Round(s * 75)); }
        return new(1, o, at);
    }

    /// <summary>The .TOC.plist macOS shows at the root of a mounted audio CD. Null when it is not one.</summary>
    public static DiscToc? FromAppleToc(string xml)
    {
        try
        {
            using var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 1 << 20 });
            static XElement? Get(XElement d, string k) => d.Elements("key").FirstOrDefault(e => e.Value == k)?.ElementsAfterSelf().FirstOrDefault();
            static int Num(XElement d, string k) => (int?)Get(d, k) ?? 0;
            var sessions = Get(XDocument.Load(r).Root!.Element("dict")!, "Sessions")!.Elements("dict").OrderBy(s => Num(s, "Session Number")).ToList();
            // Point holds the track number; 0xA0 and up describe the session itself. An enhanced CD keeps its data in a second session.
            var audio = sessions.Select(s => (Out: Num(s, "Leadout Block"), Tracks: Get(s, "Track Array")!.Elements("dict")
                .Where(t => Get(t, "Data")?.Name.LocalName != "true" && Num(t, "Point") is >= 1 and <= 99).Select(t => (No: Num(t, "Point"), At: Num(t, "Start Block"))).OrderBy(t => t.No).ToList())).First(s => s.Tracks.Count > 0);
            var lead = audio.Tracks[0].At < 150 ? 150 : 0;
            var toc = new DiscToc(audio.Tracks[0].No, [.. audio.Tracks.Select(t => t.At + lead)], audio.Out + lead); toc.Check(); return toc;
        }
        catch (Exception e) when (e is XmlException or NullReferenceException or InvalidOperationException or FormatException or OverflowException or ArgumentException) { return null; }
    }
}

/// <summary>Identifies songs, albums and discs. Results are ranked best first; empty = nothing found.</summary>
public interface IMusicIdService : IDisposable
{
    string Id { get; }
    /// <summary>Something the user should know although the lookup went on, e.g. a rejected AcoustID key or a server that failed halfway.</summary>
    string? Warning { get; }
    Task<IReadOnlyList<RecognizedTrack>> IdentifyTrackAsync(Track track, string language, CancellationToken ct = default);
    Task<IReadOnlyList<RecognizedAlbum>> IdentifyAlbumAsync(IReadOnlyList<Track> tracks, string language, IProgress<double>? progress = null, CancellationToken ct = default);
    /// <summary>FileId of the matches is the track number on the disc.</summary>
    Task<IReadOnlyList<RecognizedAlbum>> IdentifyDiscAsync(DiscToc toc, string language, CancellationToken ct = default);
    /// <summary>First usable JPEG or PNG among the addresses, or null.</summary>
    Task<byte[]?> FetchCoverAsync(IEnumerable<string> urls, CancellationToken ct = default);
    void ClearCache();
}

public static class MusicIdServices
{
    public const int MaxAlbumTracks = 99;

    /// <summary>The service chosen in the settings. AcoustIdKey may hold "application-key user-key"; AcoustID wants both from 2027.</summary>
    public static IMusicIdService Create(Settings s, string cacheDir, Action<string>? saveGracenoteUser = null, HttpMessageHandler? handler = null)
    {
        if (s.RecognitionService == "gracenote") return new GracenoteService(s.GracenoteClientId, s.GracenoteUserId, cacheDir, saveGracenoteUser, handler);
        var k = s.AcoustIdKey.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return new MusicBrainzService(cacheDir, k.ElementAtOrDefault(0) ?? "", k.ElementAtOrDefault(1) ?? "", handler);
    }

    /// <summary>RecognitionLanguage, or the UI language when that is empty.</summary>
    public static string Language(Settings s) => s.RecognitionLanguage != "" ? s.RecognitionLanguage : s.Language != "" ? s.Language : CultureInfo.CurrentUICulture.Name;

    internal static void CheckCount(int n) { if (n > MaxAlbumTracks) throw new MusicIdException(MusicIdError.TooManyTracks, $"An album lookup takes at most {MaxAlbumTracks} songs."); }
}
