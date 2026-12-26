using System.Text;
namespace MusicCenter.Core;

public static class PlaylistFile
{
    public static bool IsPlaylist(string p) => Path.GetExtension(p).ToLowerInvariant() is ".m3u" or ".m3u8";

    public static List<string> Read(string path)
    {
        var raw = File.ReadAllBytes(path); string text;
        if (raw.AsSpan().StartsWith(Encoding.UTF8.Preamble)) text = Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        else if (raw.AsSpan().StartsWith(Encoding.Unicode.Preamble)) text = Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        else if (raw.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) text = Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
        else
            try { text = new UTF8Encoding(false, true).GetString(raw); }
            catch (DecoderFallbackException) { text = Tags.AnsiEncoding().GetString(raw); }
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!; var list = new List<string>();
        foreach (var l in text.Split('\n'))
        {
            var s = l.Trim(); if (s.Length == 0 || s[0] == '#') continue;
            if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(s, UriKind.Absolute, out var u)) s = u.LocalPath;
            else if (s.Contains("://")) continue;
            if (Path.DirectorySeparatorChar == '/') s = s.Replace('\\', '/');
            try { list.Add(Path.GetFullPath(s, dir)); } catch (ArgumentException) { }
        }
        return list;
    }

    /// <summary>UTF-8 M3U8, with paths relative to the playlist when they share a volume.</summary>
    public static void Write(string path, IEnumerable<(string File, Track? Track)> items, bool forwardSlash = true)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var sb = new StringBuilder("#EXTM3U\n");
        foreach (var (file, t) in items)
        {
            if (t != null) sb.Append($"#EXTINF:{(int)Math.Round(t.Duration)},{(t.Artist != "" ? t.Artist + " - " : "")}{t.DisplayTitle}".ReplaceLineEndings(" ")).Append('\n');
            var rel = Path.GetRelativePath(dir, file);
            sb.Append(forwardSlash ? rel.Replace('\\', '/') : rel).Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
