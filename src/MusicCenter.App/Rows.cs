using System.ComponentModel;
using Avalonia.Media;
using MusicCenter.Core;
namespace MusicCenter.App;

public sealed class NavItem { public string Key { get; init; } = ""; public string Text { get; init; } = ""; public Geometry? Icon { get; init; } public bool IsHeader { get; init; } public object? Data { get; init; } }

public sealed class TrackRow(Track t, int no, Action<Track> rated) : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs CurrentArgs = new(nameof(IsCurrent)), RatingArgs = new(nameof(Rating));
    public Track T => t; public int No => no;
    public string Title => t.DisplayTitle; public string Artist => t.Artist == "" ? L.T("unknownartist") : t.Artist; public string Album => t.Album == "" ? L.T("unknownalbum") : t.Album;
    public string Length => Fmt.Time(t.Duration);
    public string Format => Fmt.Format(t);
    public int Rating { get => t.Rating; set { if (t.Rating == value) return; t.Rating = value; rated(t); PropertyChanged?.Invoke(this, RatingArgs); } }
    bool _cur; public bool IsCurrent { get => _cur; set { if (_cur == value) return; _cur = value; PropertyChanged?.Invoke(this, CurrentArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class Tile { public string Title { get; init; } = ""; public string Sub { get; init; } = ""; public string? Cover { get; init; } public Page Target { get; init; } = null!; public double Width { get; init; } public double Side => Width - 16; public double Radius { get; init; } = 12; }
public sealed class TileRow { public IReadOnlyList<Tile> Items { get; init; } = []; }
public sealed class AlbumRow(Album a, int no) : INotifyPropertyChanged
{
    static readonly PropertyChangedEventArgs ExpArgs = new(nameof(IsExpanded));
    public Album A => a; public int No => no;
    public string Title => a.Title == "" ? L.T("unknownalbum") : a.Title;
    public string Artist => a.IsCompilation ? L.T("various") : a.Artist == "" ? L.T("unknownartist") : a.Artist;
    public string Info => (a.Year > 0 ? $"{a.Year} · " : "") + L.F("nsongs", a.Tracks.Count);
    bool _exp; public bool IsExpanded { get => _exp; set { if (_exp == value) return; _exp = value; PropertyChanged?.Invoke(this, ExpArgs); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed class ArtistRow(Artist ar, int no)
{
    public Artist Ar => ar; public int No => no;
    public string Name => ar.Name == "" ? L.T("unknownartist") : ar.Name;
    public string Info => $"{L.F("nalbums", ar.Albums.Count)} · {L.F("nsongs", ar.Tracks.Count)}";
    public string Length => Fmt.Time(ar.Tracks.Sum(t => t.Duration));
}
public sealed class SubTrackRow(Album album, Track t, int no)
{
    public Album Album => album; public Track T => t; public int No => no;
    public string Title => t.DisplayTitle;
    public string Artist => t.Artist == "" ? L.T("unknownartist") : t.Artist;
    public string Format => Fmt.Format(t);
    public string Length => Fmt.Time(t.Duration);
}
public sealed record Page(string Kind, string Arg = "");

public static class Fmt
{
    public static string Time(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(s))); return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}"; }
    public static string Size(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0.0} MB" : $"{b / 1024.0:0} KB";
    public static string Rate(int hz) => hz >= 1000000 ? $"{hz / 1e6:0.0} MHz" : $"{hz / 1000.0:0.#} kHz";
    public static string Format(Track t) => t.BitDepth > 1 ? $"{t.Codec} {t.BitDepth}/{t.SampleRate / 1000.0:0.#}" : t.Codec == "DSD" ? $"DSD {Rate(t.SampleRate)}" : $"{t.Codec} {t.Bitrate}k";
}
