using System.Text.Json;
namespace MusicCenter.Core;

/// <summary>Reads the NeDB files (JSON lines) of the Windows Music Center for PC.</summary>
public static class LegacyImport
{
    public sealed record Result(int Tracks, int Playlists, int Missing);

    public static string? FindDb(string folder)
    {
        foreach (var d in new[] { folder, Path.Combine(folder, "db"), Path.Combine(folder, "Music Center", "db"), Path.Combine(folder, "Sony", "Music Center", "db") })
            if (File.Exists(Path.Combine(d, "tracks.db"))) return d;
        return null;
    }

    /// <summary>NeDB appends: the last line for an id wins, and $$deleted removes it.</summary>
    static Dictionary<string, JsonElement> Read(string file)
    {
        var map = new Dictionary<string, JsonElement>(); if (!File.Exists(file)) return map;
        foreach (var line in File.ReadLines(file))
        {
            if (line.Length < 2) continue;
            JsonElement e; try { using var d = JsonDocument.Parse(line); e = d.RootElement.Clone(); } catch (JsonException) { continue; }
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("_id", out var idp)) continue;
            var id = idp.ToString();
            if (e.TryGetProperty("$$deleted", out var del) && del.ValueKind == JsonValueKind.True) map.Remove(id); else map[id] = e;
        }
        return map;
    }
    static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var n)) return null; e = n; }
        return e;
    }
    static string Str(JsonElement e, params string[] p) => Get(e, p) is { ValueKind: JsonValueKind.String } v ? v.GetString()! : "";
    static double Num(JsonElement e, params string[] p) => Get(e, p) is { } v ? v.ValueKind == JsonValueKind.Number ? v.GetDouble() : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0 : 0;
    static List<string> Ids(JsonElement e, string p) => Get(e, p) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(x => x.ToString()).ToList() : [];
    static DateTime? Date(JsonElement e, string p)
    {
        if (Get(e, p) is not { } v) return null;
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("$$date", out var d)) v = d;
        if (v.ValueKind == JsonValueKind.Number) return DateTimeOffset.FromUnixTimeMilliseconds((long)v.GetDouble()).UtcDateTime;
        return v.ValueKind == JsonValueKind.String && DateTime.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
    }

    public static string UriToPath(string uri)
    {
        if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = uri[5..]; var unc = rest.StartsWith("//") && !rest.StartsWith("///");
            var p = Uri.UnescapeDataString(rest.TrimStart('/'));
            return (unc ? @"\\" : "") + p.Replace('/', '\\');
        }
        return uri;
    }

    /// <summary>The longest folder shared by all paths: what the user maps to a folder on this computer.</summary>
    public static string CommonRoot(string dbFolder)
    {
        string? c = null;
        foreach (var t in Read(Path.Combine(dbFolder, "tracks.db")).Values)
        {
            var p = UriToPath(Str(t, "file", "uri")); var i = p.LastIndexOf('\\'); if (i < 0) continue;
            var d = p[..(i + 1)];
            if (c == null) { c = d; continue; }
            while (c.Length > 0 && !d.StartsWith(c, StringComparison.OrdinalIgnoreCase)) { var k = c.TrimEnd('\\').LastIndexOf('\\'); c = k < 0 ? "" : c[..(k + 1)]; }
        }
        return c ?? "";
    }

    /// <summary>Bring over play counts, ratings, dates and playlists. Files are re-read; ones not found are counted as missing.</summary>
    public static async Task<Result> Run(Library lib, string dbFolder, string oldRoot, string newRoot, Func<Action, Task> post, IProgress<(int, int)>? progress = null)
    {
        var tracks = Read(Path.Combine(dbFolder, "tracks.db")); var lists = Read(Path.Combine(dbFolder, "playlists.db"));
        string Map(string old)
        {
            if (oldRoot.Length > 0 && old.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(newRoot, old[oldRoot.Length..].TrimStart('\\').Replace('\\', Path.DirectorySeparatorChar));
            return Path.DirectorySeparatorChar == '/' ? old.Replace('\\', '/') : old;
        }
        var found = new System.Collections.Concurrent.ConcurrentDictionary<string, Track>(); int missing = 0, done = 0;
        await Parallel.ForEachAsync(tracks, new ParallelOptions { MaxDegreeOfParallelism = 8 }, (kv, _) =>
        {
            var e = kv.Value; var path = Map(UriToPath(Str(e, "file", "uri")));
            Track? t = null; try { t = File.Exists(path) ? Tags.Read(path, lib.Covers) : null; } catch (IOException) { }
            if (t == null) Interlocked.Increment(ref missing);
            else
            {
                t.PlayCount = (int)Num(e, "playCount"); t.LastPlayed = Date(e, "lastPlayDate"); t.Added = Date(e, "createdAt") ?? t.Added;
                var r = Num(e, "rating", "manual"); if (r <= 0) r = Num(e, "rating"); t.Rating = (int)Math.Clamp(r, 0, 5);
                // Titles corrected only in the old library, for files whose own tag is empty.
                if (t.Title == Path.GetFileNameWithoutExtension(path) && Str(e, "title") != "") t.Title = Str(e, "title");
                found[kv.Key] = t;
            }
            progress?.Report((Interlocked.Increment(ref done), tracks.Count)); return ValueTask.CompletedTask;
        });
        var pl = 0;
        await post(() =>
        {
            var ids = new Dictionary<string, string>();
            foreach (var (old, t) in found)
            {
                if (lib.FindPath(t.Path) is { } have)
                {
                    have.PlayCount = Math.Max(have.PlayCount, t.PlayCount); if (have.Rating == 0) have.Rating = t.Rating;
                    if (t.LastPlayed > (have.LastPlayed ?? DateTime.MinValue)) have.LastPlayed = t.LastPlayed;
                    ids[old] = have.Id;
                }
                else { lib.Adopt(t); ids[old] = t.Id; }
            }
            foreach (var p in lists.Values)
            {
                var l = Ids(p, "_trackIds").Select(i => ids.GetValueOrDefault(i)).OfType<string>().ToList(); var title = Str(p, "title");
                if (l.Count == 0 || lib.Playlists.Any(x => x.Title == title && x.TrackIds.SequenceEqual(l))) continue;
                lib.Adopt(new Playlist { Title = title, TrackIds = l }); pl++;
            }
            lib.Touch();
        });
        return new Result(found.Count, pl, missing);
    }
}
