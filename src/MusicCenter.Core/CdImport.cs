namespace MusicCenter.Core;

/// <summary>macOS mounts an audio CD as a folder of AIFF files with a hidden .TOC.plist.</summary>
public static class CdImport
{
    public static string? Find() => Device.MountPoints().FirstOrDefault(d => File.Exists(Path.Combine(d, ".TOC.plist")));
    /// <summary>The disc's table of contents, for looking it up; null when it cannot be read.</summary>
    public static DiscToc? Toc(string root) { try { return DiscToc.FromAppleToc(File.ReadAllText(Path.Combine(root, ".TOC.plist"))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    public static List<string> TracksOn(string root) => Directory.EnumerateFiles(root).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".aiff" or ".aif" or ".aifc" && !Path.GetFileName(f).StartsWith('.')).OrderBy(Number).ToList();
    static int Number(string f) => int.TryParse(new string(Path.GetFileName(f).TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 999;

    public static List<string> Rip(string root, string album, string artist, string libFolder, IProgress<(int, int, string)>? progress = null, CancellationToken ct = default, RecognizedAlbum? info = null, CoverCache? covers = null, string? cover = null)
    {
        var files = TracksOn(root); var res = new List<string>();
        var dir = Path.Combine(libFolder, AppPaths.Sanitize(artist == "" ? "Unknown Artist" : artist), AppPaths.Sanitize(album == "" ? "Unknown Album" : album));
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested(); var title = Path.GetFileNameWithoutExtension(files[i]).TrimStart("0123456789".ToCharArray()).Trim(' ', '-', '.'); if (title is "" or "Audio Track") title = $"Track {i + 1:00}";
            var k = info?.For((Number(files[i]) is var no && no < 999 ? no : i + 1).ToString()); if (k is { Title: not "" }) title = k.Title;
            progress?.Report((i, files.Count, title));
            var t = new Track { Path = files[i], Title = title, Artist = artist, AlbumArtist = artist, Album = album, TrackNo = i + 1, TrackCount = files.Count, SampleRate = 44100, BitDepth = 16, Cover = cover };
            if (k != null) { if (k.Artist != "") t.Artist = k.Artist; t.Genre = k.Genre; t.Composer = k.Composer; t.Year = k.Year; t.DiscNo = k.DiscNo; t.DiscCount = k.DiscCount; }
            var dest = AppPaths.Unique(Path.Combine(dir, $"{i + 1:00}-{AppPaths.Sanitize(title)}.flac")); Converter.Convert(t, dest, TargetFormat.Flac, 0, covers, ct); res.Add(dest);
        }
        return res;
    }
}
