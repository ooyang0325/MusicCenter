using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace MusicCenter.Core;

public sealed record LyricWord(double Time, string Text);
public sealed record LyricLine(double Time, string Text, IReadOnlyList<LyricWord>? Words = null);
public sealed record LyricsDocument(bool Synced, IReadOnlyList<LyricLine> Lines, string Source);

/// <summary>Reads embedded LRC / plain lyrics from audio tags (FLAC/Vorbis, ID3v2 USLT/SYLT, MP4, WMA, APE, DSF) and sidecar .lrc files.</summary>
public static partial class Lyrics
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex LineStampRx();

    [GeneratedRegex(@"<(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?>")]
    private static partial Regex WordStampRx();

    [GeneratedRegex(@"^\[offset:([+-]?\d+)\]$", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetRx();

    [GeneratedRegex(@"^\[[a-zA-Z]{2,}:.*\]$")]
    private static partial Regex MetaTagRx();

    public static LyricsDocument? ReadFromFile(string audioPath)
    {
        if (string.IsNullOrEmpty(audioPath) || !File.Exists(audioPath)) return null;

        // 1. Embedded tags inside the audio file (highest priority)
        var embedded = ReadEmbedded(audioPath);
        if (embedded != null && embedded.Lines.Count > 0) return embedded;

        // 2. Sidecar .lrc file next to the audio file (fallback)
        var lrcPath = Path.ChangeExtension(audioPath, ".lrc");
        if (File.Exists(lrcPath))
        {
            try
            {
                var raw = ReadTextAutoEncoding(lrcPath);
                var doc = Parse(raw, "lrc");
                if (doc.Lines.Count > 0) return doc;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return null;
    }

    public static LyricsDocument? ReadEmbedded(string audioPath)
    {
        var ext = Path.GetExtension(audioPath).ToLowerInvariant();
        if (ext is ".dff" or ".oma" or ".aa3" or ".aifc") return null;
        try
        {
            using var f = ext == ".alac"
                ? TagLib.File.Create(audioPath, "audio/mp4", TagLib.ReadStyle.Average)
                : TagLib.File.Create(audioPath);

            // Check ID3v2 SYLT (binary synchronized lyrics) first if present
            if (f.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3)
            {
                var sylt = id3.GetFrames<TagLib.Id3v2.SynchronisedLyricsFrame>().FirstOrDefault();
                if (sylt is { Text.Length: > 0 })
                {
                    var lines = new List<LyricLine>();
                    var cur = new StringBuilder();
                    double lineStart = 0;
                    var hasStart = false;
                    foreach (var item in sylt.Text)
                    {
                        var sec = sylt.Format == TagLib.Id3v2.TimestampFormat.AbsoluteMilliseconds ? item.Time / 1000.0 : item.Time;
                        var part = item.Text ?? "";
                        if (part.Contains('\n') || part.Contains('\r'))
                        {
                            var pieces = part.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                            if (!hasStart) { lineStart = sec; hasStart = true; }
                            cur.Append(pieces[0]);
                            var txt = cur.ToString().Trim();
                            if (txt.Length > 0) lines.Add(new LyricLine(lineStart, txt));
                            cur.Clear();
                            hasStart = false;
                            for (var k = 1; k < pieces.Length; k++)
                            {
                                var p = pieces[k].Trim();
                                if (k < pieces.Length - 1) { if (p.Length > 0) lines.Add(new LyricLine(sec, p)); }
                                else if (p.Length > 0) { lineStart = sec; hasStart = true; cur.Append(p); }
                            }
                        }
                        else
                        {
                            if (!hasStart) { lineStart = sec; hasStart = true; }
                            cur.Append(part);
                        }
                    }
                    if (cur.Length > 0) lines.Add(new LyricLine(lineStart, cur.ToString().Trim()));
                    if (lines.Count > 0) return new LyricsDocument(true, lines.OrderBy(x => x.Time).ToList(), "embedded-sylt");
                }
            }

            // Check FLAC / Ogg / Opus XiphComment fields (many taggers store LRC in SYNCEDLYRICS / LYRICS / UNSYNCEDLYRICS / LRC)
            if (f.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            {
                string? plainFallback = null;
                foreach (var field in new[] { "SYNCEDLYRICS", "LYRICS", "LRC", "UNSYNCEDLYRICS", "UNSYNCED LYRICS" })
                {
                    var vals = xiph.GetField(field);
                    if (vals == null || vals.Length == 0) continue;
                    var joined = string.Join("\n", vals.Where(v => !string.IsNullOrWhiteSpace(v)));
                    if (string.IsNullOrWhiteSpace(joined)) continue;
                    var parsed = Parse(joined, "embedded");
                    if (parsed.Synced && parsed.Lines.Count > 0) return parsed;
                    plainFallback ??= joined;
                }
                if (plainFallback != null)
                {
                    var p = Parse(plainFallback, "embedded");
                    if (p.Lines.Count > 0) return p;
                }
            }

            // Standard TagLib Lyrics property (covers ID3v2 USLT, MP4 ©lyr, WMA WM/Lyrics, APE LYRICS)
            var raw = f.Tag?.Lyrics;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var doc = Parse(Tags.Fix(raw), "embedded");
                if (doc.Lines.Count > 0) return doc;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return null;
    }

    public static LyricsDocument Parse(string raw, string source = "lrc")
    {
        if (string.IsNullOrWhiteSpace(raw)) return new LyricsDocument(false, [], source);
        var normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalized.Split('\n');
        double offsetSec = 0;
        var synced = new List<LyricLine>();

        foreach (var rawLine in rawLines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var offM = OffsetRx().Match(line);
            if (offM.Success && int.TryParse(offM.Groups[1].Value, out var ms))
            {
                offsetSec = ms / 1000.0;
                continue;
            }
            var matches = LineStampRx().Matches(line);
            if (matches.Count == 0) continue;

            var last = matches[^1];
            var body = line[(last.Index + last.Length)..].Trim();
            var (cleanText, words) = ParseWords(body, offsetSec);

            foreach (Match m in matches)
            {
                var ts = Math.Max(0, ToSeconds(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) - offsetSec);
                synced.Add(new LyricLine(ts, cleanText, words));
            }
        }

        if (synced.Count > 0)
        {
            // Keep non-empty lines, plus instrumental gap markers if timestamps exist
            var ordered = synced.OrderBy(x => x.Time).ToList();
            // Collapse consecutive empty instrumental markers
            var cleaned = new List<LyricLine>(ordered.Count);
            foreach (var l in ordered)
            {
                if (l.Text.Length == 0 && (cleaned.Count == 0 || cleaned[^1].Text.Length == 0)) continue;
                cleaned.Add(l);
            }
            while (cleaned.Count > 0 && cleaned[^1].Text.Length == 0) cleaned.RemoveAt(cleaned.Count - 1);
            return new LyricsDocument(true, cleaned, source);
        }

        // Plain unsynced lyrics fallback
        var plain = rawLines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !MetaTagRx().IsMatch(l))
            .Select(l => new LyricLine(-1, l))
            .ToList();
        return new LyricsDocument(false, plain, source);
    }

    static (string Text, IReadOnlyList<LyricWord>? Words) ParseWords(string body, double offsetSec)
    {
        var wm = WordStampRx().Matches(body);
        if (wm.Count == 0) return (body, null);
        var words = new List<LyricWord>(wm.Count);
        var full = new StringBuilder();
        for (var i = 0; i < wm.Count; i++)
        {
            var m = wm[i];
            var ts = Math.Max(0, ToSeconds(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) - offsetSec);
            var start = m.Index + m.Length;
            var end = i + 1 < wm.Count ? wm[i + 1].Index : body.Length;
            var seg = body[start..end];
            full.Append(seg);
            words.Add(new LyricWord(ts, seg));
        }
        return (full.ToString().Trim(), words);
    }

    static double ToSeconds(string minStr, string secStr, string fracStr)
    {
        var min = int.Parse(minStr, CultureInfo.InvariantCulture);
        var sec = int.Parse(secStr, CultureInfo.InvariantCulture);
        double frac = 0;
        if (fracStr.Length == 1) frac = int.Parse(fracStr, CultureInfo.InvariantCulture) / 10.0;
        else if (fracStr.Length == 2) frac = int.Parse(fracStr, CultureInfo.InvariantCulture) / 100.0;
        else if (fracStr.Length >= 3) frac = int.Parse(fracStr[..3], CultureInfo.InvariantCulture) / 1000.0;
        return min * 60.0 + sec + frac;
    }

    public static int ActiveIndex(IReadOnlyList<LyricLine> lines, double positionSec)
    {
        if (lines.Count == 0) return -1;
        int lo = 0, hi = lines.Count - 1, ans = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (lines[mid].Time <= positionSec + 0.08) { ans = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return ans;
    }

    static string ReadTextAutoEncoding(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Tags.AnsiEncoding().GetString(bytes); }
    }
}
