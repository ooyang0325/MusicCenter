using System.Text.Json.Serialization;
namespace MusicCenter.Core;

public sealed class Track
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string TitleSort { get; set; } = "";
    public string Artist { get; set; } = "";
    public string ArtistSort { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string AlbumArtistSort { get; set; } = "";
    public string Album { get; set; } = "";
    public string AlbumSort { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Composer { get; set; } = "";
    /// <summary>Per-track EQ preset override: null/empty = follow global, "__off__" = off, or preset name.</summary>
    public string? EqPreset { get; set; }
    public int Year { get; set; }
    public int TrackNo { get; set; }
    public int TrackCount { get; set; }
    public int DiscNo { get; set; }
    public int DiscCount { get; set; }
    /// <summary>Seconds.</summary>
    public double Duration { get; set; }
    public int SampleRate { get; set; }
    public int BitDepth { get; set; }
    /// <summary>kbps.</summary>
    public int Bitrate { get; set; }
    public int Channels { get; set; }
    public string Codec { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public DateTime Added { get; set; }
    public int PlayCount { get; set; }
    public DateTime? LastPlayed { get; set; }
    /// <summary>0 = unrated, 1..5 stars.</summary>
    public int Rating { get; set; }
    /// <summary>File name in the cover cache.</summary>
    public string? Cover { get; set; }
    /// <summary>Identity from music recognition, e.g. "mb:&lt;recording id&gt;".</summary>
    public string? MusicId { get; set; }
    /// <summary>0 = not looked up, 1 = matched, -1 = looked up, no match.</summary>
    public int MusicIdState { get; set; }
    /// <summary>12 TONE ANALYSIS: 0 = not analysed, 1 = SMFMF data present, -1 = cannot be analysed (too short, too long, unreadable).</summary>
    public int ToneState { get; set; }
    public double? LoudnessLufs { get; set; }
    public double? TruePeakDbfs { get; set; }

    [JsonIgnore] public bool IsHiRes => SampleRate > 48000 || BitDepth > 16;
    [JsonIgnore] public string DisplayTitle => Title.Length > 0 ? Title : System.IO.Path.GetFileNameWithoutExtension(Path);
    [JsonIgnore] public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
}

public sealed class Playlist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public List<string> TrackIds { get; set; } = [];
    public string? SourcePath { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
}

public sealed class Album
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public required bool IsCompilation { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    public string? Cover => Tracks.FirstOrDefault(t => t.Cover != null)?.Cover;
    public int Year => Tracks.Max(t => t.Year);
    public bool IsHiRes => Tracks.All(t => t.IsHiRes);
    public DateTime Added => Tracks.Max(t => t.Added);
}

public sealed class Artist
{
    public required string Name { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    public required IReadOnlyList<Album> Albums { get; init; }
    public string? Cover => Tracks.FirstOrDefault(t => t.Cover != null)?.Cover;
}

public enum RepeatMode { Off, One, All }

public sealed class EqPreset
{
    public string Name { get; set; } = "";
    public float Pregain { get; set; }
    public float[] Bands { get; set; } = new float[10];
}

public sealed class Settings
{
    public string Theme { get; set; } = "system";
    public string TextSize { get; set; } = "M";
    public string ListSpacing { get; set; } = "standard";
    public string ArtistGrouping { get; set; } = "album";
    public string Language { get; set; } = "";
    public double Volume { get; set; } = 0.7;
    public bool Muted { get; set; }
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; }
    public string? OutputDevice { get; set; }
    public string OutputMode { get; set; } = "shared";
    public string DsdMode { get; set; } = "auto";
    public bool EqEnabled { get; set; }
    public string EqPreset { get; set; } = "Flat";
    public float EqPregain { get; set; }
    public float[] EqBands { get; set; } = new float[10];
    public List<EqPreset> UserPresets { get; set; } = [];
    public List<string> WatchedFolders { get; set; } = [];
    public bool CopyToLibrary { get; set; }
    public string LibraryFolder { get; set; } = "";
    public string TransferFormat { get; set; } = "original";
    public int TransferBitrate { get; set; } = 256;
    public string LastView { get; set; } = "songs";
    public bool AlbumListView { get; set; }
    public bool ArtistListView { get; set; }
    public List<string> SongColumns { get; set; } = [];
    public Dictionary<string, double> SongColumnWidths { get; set; } = [];
    public List<string> Queue { get; set; } = [];
    public int QueueIndex { get; set; } = -1;
    /// <summary>Look up and analyse new songs in the background. Off until the user turns it on.</summary>
    public bool AutoFetch { get; set; }
    public bool FetchSongInfo { get; set; } = true;
    public bool FetchCoverArt { get; set; } = true;
    public bool FetchTone { get; set; } = true;
    /// <summary>"musicbrainz" or "gracenote".</summary>
    public string RecognitionService { get; set; } = "musicbrainz";
    /// <summary>The user's own AcoustID application key; without it audio fingerprints are not looked up.</summary>
    public string AcoustIdKey { get; set; } = "";
    /// <summary>The user's own Gracenote Web API client id (12345-ABCDEF...), and the user id it registered.</summary>
    public string GracenoteClientId { get; set; } = "";
    public string GracenoteUserId { get; set; } = "";
    public bool DseeEnabled { get; set; }
    public int DseeOutputRate { get; set; } = 96000;
    public string DseeWeightsDir { get; set; } = "";
    public bool NormalizerEnabled { get; set; }
    public DspSettings Dsp { get; set; } = new();
    public double CrossfadeSeconds { get; set; }
    /// <summary>"all" (continue to next album/playlist) or "selected" (stop at end of current list).</summary>
    public string PlaybackRange { get; set; } = "selected";
    public bool DlnaEnabled { get; set; }
    public string DlnaName { get; set; } = "";
    public int DlnaPort { get; set; } = 8290;
    /// <summary>MMLib11.dll of the user's Music Center for PC; "" = look for an installation on this computer.</summary>
    public string ToneLibrary { get; set; } = "";
    /// <summary>ISO 639-1, "" = UI language.</summary>
    public string RecognitionLanguage { get; set; } = "";
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 830;
}

public sealed class LibraryData
{
    public int Version { get; set; } = 1;
    public List<Track> Tracks { get; set; } = [];
    public List<Playlist> Playlists { get; set; } = [];
    /// <summary>Files the user removed; watched folders must not bring them back.</summary>
    public List<string> Removed { get; set; } = [];
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(LibraryData))]
[JsonSerializable(typeof(List<Track>))]
internal partial class LibraryJson : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal partial class SettingsJson : JsonSerializerContext;
