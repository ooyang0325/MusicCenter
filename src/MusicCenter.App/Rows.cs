using System.ComponentModel;
using Avalonia.Media;
using MusicCenter.Core;
namespace MusicCenter.App;

public sealed class NavItem { public string Key { get; init; } = ""; public string Text { get; init; } = ""; public Geometry? Icon { get; init; } public bool IsHeader { get; init; } public object? Data { get; init; } }

public sealed class SongColumnsModel : INotifyPropertyChanged
{
    public static readonly string[] AllOptional = ["hr", "artist", "album", "rating", "format", "length", "size", "genre", "year", "plays"];
    public static readonly string[] DefaultVisible = ["hr", "artist", "album", "rating", "format", "length", "size"];
    static readonly Dictionary<string, double> DefaultWidths = new()
    {
        ["title"] = 240, ["hr"] = 52, ["artist"] = 160, ["album"] = 160, ["rating"] = 92,
        ["format"] = 110, ["length"] = 64, ["size"] = 80, ["genre"] = 110, ["year"] = 64, ["plays"] = 68
    };

    readonly HashSet<string> _vis = new(DefaultVisible);
    readonly Dictionary<string, double> _w = new(DefaultWidths);

    public void Load(Settings s)
    {
        _vis.Clear();
        foreach (var c in s.SongColumns.Count > 0 ? (IEnumerable<string>)s.SongColumns : DefaultVisible) _vis.Add(c);
        foreach (var (k, v) in DefaultWidths) _w[k] = s.SongColumnWidths.TryGetValue(k, out var cw) && cw >= 40 ? cw : v;
        NotifyAll();
    }
    public void Save(Settings s)
    {
        s.SongColumns = AllOptional.Where(_vis.Contains).ToList();
        s.SongColumnWidths = new Dictionary<string, double>(_w);
    }
    public bool IsVisible(string k) => _vis.Contains(k);
    public void SetVisible(string k, bool on) { if (on) _vis.Add(k); else _vis.Remove(k); NotifyAll(); }
    public double GetWidth(string k) => _w.GetValueOrDefault(k, 100);
    public void AdjustWidth(string k, double delta)
    {
        var min = k == "title" ? 120 : k == "rating" ? 88 : 44;
        _w[k] = Math.Clamp(GetWidth(k) + delta, min, 800);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(WidthProp(k)));
    }
    public void ResetWidths() { foreach (var (k, v) in DefaultWidths) _w[k] = v; NotifyAll(); }
    static string WidthProp(string k) => k switch { "title" => nameof(TitleW), "hr" => nameof(HrW), "artist" => nameof(ArtistW), "album" => nameof(AlbumW), "rating" => nameof(RatingW), "format" => nameof(FormatW), "length" => nameof(LengthW), "size" => nameof(SizeW), "genre" => nameof(GenreW), "year" => nameof(YearW), "plays" => nameof(PlaysW), _ => "" };
    public void NotifyDisplayChanged() => NotifyAll();
    void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));

    public double TitleW => _w["title"]; public double HrW => _w["hr"]; public double ArtistW => _w["artist"]; public double AlbumW => _w["album"];
    public double RatingW => _w["rating"]; public double FormatW => _w["format"]; public double LengthW => _w["length"]; public double SizeW => _w["size"];
    public double GenreW => _w["genre"]; public double YearW => _w["year"]; public double PlaysW => _w["plays"];

    public bool ShowHr => _vis.Contains("hr"); public bool ShowArtist => _vis.Contains("artist"); public bool ShowAlbum => _vis.Contains("album");
    public bool ShowRating => _vis.Contains("rating"); public bool ShowFormat => _vis.Contains("format"); public bool ShowLength => _vis.Contains("length");
    public bool ShowSize => _vis.Contains("size"); public bool ShowGenre => _vis.Contains("genre"); public bool ShowYear => _vis.Contains("year"); public bool ShowPlays => _vis.Contains("plays");

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class TrackRow(Track t, int no, Action<Track> rated, SongColumnsModel cols) : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs CurrentArgs = new(nameof(IsCurrent)), RatingArgs = new(nameof(Rating));
    public Track T => t; public int No => no; public SongColumnsModel Cols => cols;
    public string Title => t.DisplayTitle; public string Artist => t.Artist == "" ? L.T("unknownartist") : t.Artist; public string Album => t.Album == "" ? L.T("unknownalbum") : t.Album;
    public string Length => Fmt.Time(t.Duration);
    public string Format => Fmt.Format(t);
    public string FileSize => Fmt.Size(t.Size);
    public string Genre => t.Genre;
    public string Year => t.Year > 0 ? t.Year.ToString() : "";
    public string Plays => t.PlayCount > 0 ? t.PlayCount.ToString() : "";
    public int Rating { get => t.Rating; set { if (t.Rating == value) return; t.Rating = value; rated(t); PropertyChanged?.Invoke(this, RatingArgs); } }
    bool _cur; public bool IsCurrent { get => _cur; set { if (_cur == value) return; _cur = value; PropertyChanged?.Invoke(this, CurrentArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class Tile : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs SelArgs = new(nameof(IsSelected)), PlayArgs = new(nameof(IsPlaying));
    public string Title { get; init; } = ""; public string Sub { get; init; } = ""; public string? Cover { get; init; } public Page Target { get; init; } = null!;
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public double Width { get; init; } public double BoxWidth => Math.Max(64, Width - 8); public double Side => Math.Max(40, BoxWidth - 16); public double Radius { get; init; } = 12;
    bool _sel; public bool IsSelected { get => _sel; set { if (_sel == value) return; _sel = value; PropertyChanged?.Invoke(this, SelArgs); } }
    bool _play; public bool IsPlaying { get => _play; set { if (_play == value) return; _play = value; PropertyChanged?.Invoke(this, PlayArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class TileRow { public IReadOnlyList<Tile> Items { get; init; } = []; }
public sealed class AlbumRow(Album a, int no) : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs ExpArgs = new(nameof(IsExpanded)), CurArgs = new(nameof(IsCurrent));
    public Album A => a; public int No => no;
    public string Title => a.Title == "" ? L.T("unknownalbum") : a.Title;
    public string Artist => a.IsCompilation ? L.T("various") : a.Artist == "" ? L.T("unknownartist") : a.Artist;
    public string Info => (a.Year > 0 ? $"{a.Year} · " : "") + L.F("nsongs", a.Tracks.Count);
    bool _exp; public bool IsExpanded { get => _exp; set { if (_exp == value) return; _exp = value; PropertyChanged?.Invoke(this, ExpArgs); } }
    bool _cur; public bool IsCurrent { get => _cur; set { if (_cur == value) return; _cur = value; PropertyChanged?.Invoke(this, CurArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class ArtistRow(Artist ar, int no) : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs CurArgs = new(nameof(IsCurrent));
    public Artist Ar => ar; public int No => no;
    public string Name => ar.Name == "" ? L.T("unknownartist") : ar.Name;
    public string Info => $"{L.F("nalbums", ar.Albums.Count)} · {L.F("nsongs", ar.Tracks.Count)}";
    public string Length => Fmt.Time(ar.Tracks.Sum(t => t.Duration));
    bool _cur; public bool IsCurrent { get => _cur; set { if (_cur == value) return; _cur = value; PropertyChanged?.Invoke(this, CurArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class SubTrackRow(Album album, Track t, int no) : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs CurArgs = new(nameof(IsCurrent));
    public Album Album => album; public Track T => t; public int No => no;
    public string Title => t.DisplayTitle;
    public string Artist => t.Artist == "" ? L.T("unknownartist") : t.Artist;
    public string Format => Fmt.Format(t);
    public string Length => Fmt.Time(t.Duration);
    bool _cur; public bool IsCurrent { get => _cur; set { if (_cur == value) return; _cur = value; PropertyChanged?.Invoke(this, CurArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed record Page(string Kind, string Arg = "");

public static class Fmt
{
    public static string Time(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(s))); return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}"; }
    public static string Size(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0.0} MB" : $"{b / 1024.0:0} KB";
    public static string Rate(int hz) => hz >= 1000000 ? $"{hz / 1e6:0.0} MHz" : $"{hz / 1000.0:0.#} kHz";
    public static string Format(Track t) => t.BitDepth > 1 ? $"{t.Codec} {t.BitDepth}/{t.SampleRate / 1000.0:0.#}" : t.Codec == "DSD" ? $"DSD {Rate(t.SampleRate)}" : $"{t.Codec} {t.Bitrate}k";
}
