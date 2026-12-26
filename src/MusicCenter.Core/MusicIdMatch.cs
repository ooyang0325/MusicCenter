using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace MusicCenter.Core;

/// <summary>What is known about a file before the lookup. Only these words and numbers may be sent; the path stays here.</summary>
public sealed partial record MusicIdClue(string FileId, string Title, string Artist, string AlbumArtist, string Album, int TrackNo, int DiscNo, int Year, double Duration)
{
    /// <summary>Recording id to confidence, from the audio fingerprint.</summary>
    public IReadOnlyDictionary<string, double> Heard { get; init; } = new Dictionary<string, double>();

    static readonly HashSet<string> Unknown = new(StringComparer.OrdinalIgnoreCase)
    { "unknown", "unknown artist", "unknown album", "unknown title", "various artists", "various", "va", "untitled", "不明", "不明なアーティスト", "不明なアルバム", "未知", "未知藝人", "未知艺人", "未知的藝人", "未知專輯", "未知专辑", "未知演出者" };
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    { "music", "my music", "music center", "itunes", "itunes media", "downloads", "download", "desktop", "documents", "temp", "tmp", "new folder", "audio", "songs", "mp3", "flac", "wav", "hi-res", "users", "home", "user", "media", "public", "shared", "音樂", "音乐", "ミュージック", "下載", "下载", "桌面", "新增資料夾" };

    // [0-9], not \d: \d takes the digits of every script, which int.Parse does not. File names pass through Digits first.
    [GeneratedRegex(@"^\s*(track|audio\s*track|audiotrack|トラック|曲目|音軌|音轨)?\s*([0-9]{1,3})\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Placeholder();
    [GeneratedRegex(@"^\s*(?:([0-9]{1,2})\s*[-.－．]\s*(?=[0-9]))?([0-9]{1,3})(\s*[-._)－．、）]\s*|\s+)(?=(\S))", RegexOptions.CultureInvariant)] private static partial Regex Number();
    [GeneratedRegex(@"^(?:cd|disc|disk|ディスク)\s*[-_.]?\s*([0-9]{1,2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DiscFolder();
    [GeneratedRegex(@"[\[(（【][^\])）】]*[\])）】]", RegexOptions.CultureInvariant)] internal static partial Regex Brackets();

    static string Known(string s) => Unknown.Contains(s.Trim()) ? "" : s.Trim();

    static string Digits(string s) => string.Concat(s.Select(c => char.IsDigit(c) ? (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)) : c));

    /// <summary>"Track 07" names nothing. A bare "22" may be a title, unless it is the track number or nothing else is known.</summary>
    static bool Nameless(string title, int no, bool tagged) => Placeholder().Match(Digits(title)) is { Success: true } m && (m.Groups[1].Success || !tagged || m.Groups[2].Value is ['0', _] || int.Parse(m.Groups[2].Value) == no);

    /// <summary>A number at the start of a file name is a track number, not part of a title such as "99 Luftballons", "19-2000" or "7-Eleven".</summary>
    static bool IsNumber(Match m, int no, bool tagged)
    {
        string n = m.Groups[2].Value, gap = m.Groups[3].Value;
        return n[0] == '0' || int.Parse(n) == no || gap.Trim() != "" && (gap.Any(char.IsWhiteSpace) || !tagged && !char.IsDigit(m.Groups[4].Value[0]));
    }

    public static MusicIdClue From(Track t)
    {
        var path = MusicIdMatch.Whole(t.Path); var stem = Path.GetFileNameWithoutExtension(path); var given = MusicIdMatch.Whole(t.Title); string artist = Known(MusicIdMatch.Whole(t.Artist)), album = Known(MusicIdMatch.Whole(t.Album)), folderArtist = "";
        int no = t.TrackNo, disc = t.DiscNo; var tagged = artist != "" || album != ""; var title = Nameless(given, no, tagged) ? "" : Known(given); var names = Names(path);
        if (title == "" || given == stem)
        {
            title = Digits(stem).Replace('_', ' ').Trim();
            if (Number().Match(title) is { Success: true } m && IsNumber(m, t.TrackNo, tagged))
            { if (no == 0) no = int.Parse(m.Groups[2].Value); if (disc == 0 && m.Groups[1].Success) disc = int.Parse(m.Groups[1].Value); title = title[m.Length..]; }
            var parts = title.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (artist == "" && parts.Length >= 2) { artist = IsPersonal(parts[0], names) ? "" : Known(parts[0]); title = parts[^1]; }
            else if (parts.Length == 2 && MusicIdMatch.Similarity(parts[0], artist) > .8) title = parts[1];
            if (Nameless(title, no, artist != "" || album != "") || !tagged && IsPersonal(title, names)) title = "";
        }
        if (album == "")
        {
            var dir = Path.GetDirectoryName(path) ?? ""; var name = Path.GetFileName(dir);
            if (DiscFolder().Match(Digits(name)) is { Success: true } d) { if (disc == 0) disc = int.Parse(d.Groups[1].Value); name = Path.GetFileName(Path.GetDirectoryName(dir) ?? ""); }
            name = Brackets().Replace(name.Replace('_', ' '), " ").Trim();
            string Safe(string s) => Generic.Contains(s) || IsPersonal(s, names) ? "" : Known(s);
            var parts = name.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            album = Safe(parts.Length >= 2 ? parts[^1] : name); if (parts.Length >= 2) folderArtist = Safe(parts[0]);
        }
        return new(t.Id, Cut(title), Cut(artist != "" ? artist : folderArtist), Cut(Known(MusicIdMatch.Whole(t.AlbumArtist)) is { Length: > 0 } aa ? aa : folderArtist), Cut(album), no, disc, t.Year, t.Duration);
    }
    static string Cut(string s) => s.Length <= 200 ? s : s[..(char.IsHighSurrogate(s[199]) ? 199 : 200)];

    /// <summary>Account names, folded: this user's, and the owner of the profile folder the file lies in, which may be a backup of another machine.</summary>
    static List<string> Names(string path)
    {
        var dirs = path.Split('/', '\\'); var at = Array.FindIndex(dirs, d => d.ToLowerInvariant() is "users" or "home" or "documents and settings"); // the last part is the file itself
        return [.. new[] { Environment.UserName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), at >= 0 && at + 2 < dirs.Length ? dirs[at + 1] : "" }
            .Where(n => !Generic.Contains(n)).Select(n => MusicIdMatch.Fold(MusicIdMatch.Whole(n))).Where(n => n != "").Distinct()];
    }
    /// <summary>A folder or file named after the account says who the user is, not what the music is. Short names count as whole words only: "al" is in "Balance".</summary>
    static bool IsPersonal(string s, List<string> names)
    {
        var f = " " + MusicIdMatch.Fold(s) + " ";
        return s.Contains('@') || names.Any(n => f.Contains($" {n} ") || f.Contains($" {n}s ") || (n.Length >= 5 || MusicIdMatch.Han(n)) && f.Contains(n));
    }
}

/// <summary>Text similarity, optimal file-to-track assignment, and album ranking.</summary>
public static class MusicIdMatch
{
    /// <summary>From here on a result is good enough for the background lookup.</summary>
    public const double Confident = .75;
    /// <summary>Below this a file does not count as the track.</summary>
    public const double Pair = .5;

    /// <summary>Lower case, no accents or punctuation, one space between words.</summary>
    public static string Fold(string s)
    {
        var o = new StringBuilder();
        foreach (var c in Whole(s).Replace("&", " and ").Normalize(NormalizationForm.FormKD))
        {
            if (c is >= '\u0300' and <= '\u036F' or '\'' or '’') continue; // Latin accents only: Japanese voicing marks change the word
            if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) o.Append(char.ToLowerInvariant(c));
            else if (o.Length > 0 && o[^1] != ' ') o.Append(' ');
        }
        return o.ToString().Trim().Normalize(NormalizationForm.FormC);
    }
    /// <summary>Without unpaired surrogates, which damaged tags hold and Normalize and XML refuse.</summary>
    internal static string Whole(string s)
    {
        bool Lone(int i) => char.IsHighSurrogate(s[i]) ? i + 1 == s.Length || !char.IsLowSurrogate(s[i + 1]) : char.IsLowSurrogate(s[i]) && (i == 0 || !char.IsHighSurrogate(s[i - 1]));
        return s.Any(char.IsSurrogate) ? string.Concat(s.Where((_, i) => !Lone(i))) : s;
    }
    /// <summary>What to compare names by: folded, but names of symbols only, such as "÷" or "!!!", as they are.</summary>
    internal static string Key(string s) => Fold(s) is { Length: > 0 } f ? f : Whole(s).Trim().Normalize(NormalizationForm.FormKC);
    internal static string Bare(string s) => MusicIdClue.Brackets().Replace(s, " ").Trim() is { Length: > 0 } b ? b : s;

    /// <summary>0..1; remarks in brackets such as "(Remastered)" cost little.</summary>
    public static double Similarity(string a, string b)
    {
        static double Ratio(string x, string y)
        {
            if (x == y) return x == "" ? 0 : 1; if (x == "" || y == "") return 0;
            var row = Enumerable.Range(0, y.Length + 1).ToArray();
            for (var i = 1; i <= x.Length; i++)
                for (int j = 1, diag = row[0]++; j <= y.Length; j++) { var c = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diag + (x[i - 1] == y[j - 1] ? 0 : 1)); diag = row[j]; row[j] = c; }
            return 1 - (double)row[^1] / Math.Max(x.Length, y.Length);
        }
        var full = Ratio(Key(a), Key(b));
        return full == 1 ? 1 : Math.Max(full, .95 * Ratio(Key(Bare(a)), Key(Bare(b))));
    }

    internal static bool Han(string s) => s.Any(c => c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7A3');
    /// <summary>One name in Latin letters and the other in kana, hanzi or hangul: comparing them says nothing.</summary>
    internal static bool OtherScript(string a, string b) => a != "" && b != "" && Han(a) != Han(b);

    /// <summary>1 up to 3 s apart, falling to 0 at 20 s.</summary>
    internal static double Near(double a, double b) => Math.Clamp(1 - (Math.Abs(a - b) - 3) / 17, 0, 1);

    /// <summary>Weighted mean of the parts that are known; a negative value marks an unknown part.</summary>
    static double Mean(params ReadOnlySpan<(double Value, double Weight)> parts)
    {
        double s = 0, w = 0; foreach (var (v, k) in parts) if (v >= 0) { s += v * k; w += k; }
        return w == 0 ? 0 : s / w;
    }
    static double Like(string a, string b) => a == "" || b == "" || OtherScript(a, b) ? -1 : Similarity(a, b);

    /// <summary>How well a song fits a file.</summary>
    public static double Score(MusicIdClue f, RecognizedTrack t)
    {
        double title = Like(f.Title, t.Title), artist = Like(f.Artist, t.Artist), album = Like(f.Album, t.Album), length = f.Duration <= 0 ? -1 : t.Duration > 0 ? Near(f.Duration, t.Duration) : .7; // an entry without a length is less certain
        var heard = Heard(f, t);
        var s = Mean((title, .5), (artist, .25), (length, .2), (album, .05));
        if (title is >= 0 and < .5) s *= .5;
        // Many songs share a title or a length; without the artist, the album or the sound it is a guess.
        if (Math.Max(artist, album) < .5) s = Math.Min(s, title < 0 ? .4 : .7);
        if (f.Duration > 0 && t.Duration > 0 && length == 0) s = Math.Min(s, .7); // the same song, but another recording of it
        return Math.Clamp(heard > 0 ? Math.Max(s, .8 * heard + .2 * s) : s, 0, 1);
    }

    static double Heard(MusicIdClue f, RecognizedTrack t) => t.MusicId.StartsWith("mb:") ? f.Heard.GetValueOrDefault(t.MusicId[3..]) : 0;
    static double PairScore(MusicIdClue f, RecognizedTrack t)
    {
        double title = Like(f.Title, t.Title), length = f.Duration > 0 && t.Duration > 0 ? Near(f.Duration, t.Duration) : -1;
        double no = f.TrackNo > 0 && t.TrackNo > 0 ? f.TrackNo == t.TrackNo && (f.DiscNo == 0 || t.DiscNo == 0 || f.DiscNo == t.DiscNo) ? 1 : 0 : -1;
        var s = title < 0 ? length < 0 ? .5 * Math.Max(0, no) : Mean((length, .6), (no, .4)) * (no < 0 ? .8 : 1) : Mean((title, .6), (length, .25), (no, .15));
        if (title is >= 0 and < .45) s *= .5;
        var heard = Heard(f, t);
        return heard > 0 ? Math.Max(s, .8 * heard + .2 * s) : s;
    }

    /// <summary>Maximum-weight assignment (Hungarian method): column for each row, -1 when none is left.</summary>
    public static int[] Assign(double[,] w)
    {
        int rows = w.GetLength(0), cols = w.GetLength(1), n = rows, m = Math.Max(rows, cols);
        double Cost(int i, int j) => j <= cols ? -w[i - 1, j - 1] : 0;
        double[] u = new double[n + 1], v = new double[m + 1]; int[] p = new int[m + 1], way = new int[m + 1];
        for (var i = 1; i <= n; i++)
        {
            p[0] = i; var j0 = 0; var min = new double[m + 1]; Array.Fill(min, double.PositiveInfinity); var used = new bool[m + 1];
            do
            {
                used[j0] = true; int i0 = p[j0], j1 = 0; var delta = double.PositiveInfinity;
                for (var j = 1; j <= m; j++)
                {
                    if (used[j]) continue;
                    var c = Cost(i0, j) - u[i0] - v[j]; if (c < min[j]) { min[j] = c; way[j] = j0; }
                    if (min[j] < delta) { delta = min[j]; j1 = j; }
                }
                for (var j = 0; j <= m; j++) if (used[j]) { u[p[j]] += delta; v[j] -= delta; } else min[j] -= delta;
                j0 = j1;
            } while (p[j0] != 0);
            do { var j1 = way[j0]; p[j0] = p[j1]; j0 = j1; } while (j0 != 0);
        }
        var r = new int[rows]; Array.Fill(r, -1);
        for (var j = 1; j <= cols; j++) if (p[j] > 0) r[p[j] - 1] = j - 1;
        return r;
    }

    /// <summary>Assign the files to the album's tracks and score it on titles, lengths, order, count and names.</summary>
    public static RecognizedAlbum Fit(IReadOnlyList<MusicIdClue> files, RecognizedAlbum a)
    {
        var w = new double[files.Count, a.Tracks.Count];
        for (var i = 0; i < files.Count; i++) for (var j = 0; j < a.Tracks.Count; j++) if (PairScore(files[i], a.Tracks[j]) is >= Pair and var s) w[i, j] = s;
        var to = Assign(w); double sum = 0; var discs = new HashSet<int>(); int matched = 0, ordered = 0, prev = -1, known = 0, timed = 0, close = 0, far = 0;
        for (var i = 0; i < to.Length; i++)
        {
            if (to[i] >= 0 && w[i, to[i]] == 0) to[i] = -1;
            if (to[i] < 0) continue;
            matched++; sum += w[i, to[i]]; discs.Add(a.Tracks[to[i]].DiscNo); if (to[i] > prev) ordered++; prev = to[i];
            var (f, t) = (files[i], a.Tracks[to[i]]); if (Like(f.Title, t.Title) >= .5 || Heard(f, t) > 0) known++;
            if (f.Duration > 0 && t.Duration > 0) { timed++; var d = Math.Abs(f.Duration - t.Duration); if (d <= 1.5) close++; else if (Near(f.Duration, t.Duration) == 0 && Heard(f, t) == 0) far++; }
        }
        var size = a.Tracks.Count(t => discs.Contains(t.DiscNo)); var c = About(files);
        var score = matched == 0 ? 0 : Mean((sum / files.Count, .65), ((double)Math.Min(files.Count, size) / Math.Max(files.Count, size), .12), ((double)ordered / matched, .03), (Like(c.Album, a.Title), .12), (Like(c.Artist, a.Artist), .08));
        // One or two songs that agree only in title and length are no proof of an album.
        if (Like(c.Album, a.Title) < .5 && Like(c.Artist, a.Artist) < .5 && matched < 3 && files.All(f => f.Heard.Count == 0)) score = Math.Min(score, .7);
        // Numbers and rough lengths fit many albums. Without a title, the sound or the artist only a whole disc of exact lengths will do.
        if (known * 2 < matched && Like(c.Artist, a.Artist) < .5 && !(matched >= 5 && matched == files.Count && matched == size && close == matched)) score = Math.Min(score, .7);
        if (far * 2 > timed) score = Math.Min(score, .7); // the same songs, but other recordings of them
        return a with { Score = score, Matches = [.. files.Select((f, i) => new TrackMatch(f.FileId, to[i], to[i], to[i] < 0 ? 0 : w[i, to[i]]))] };
    }

    /// <summary>The album and artist most files agree on; "" when they do not.</summary>
    internal static (string Album, string Artist, int Year) About(IReadOnlyList<MusicIdClue> files)
    {
        string Most(Func<MusicIdClue, string> f, double share) =>
            files.Select(f).Where(s => s != "").GroupBy(Key).OrderByDescending(g => g.Count()).FirstOrDefault() is { } g && g.Count() >= share * files.Count ? g.First() : "";
        var artist = Most(f => f.AlbumArtist, .5);
        return (Most(f => f.Album, .5), artist != "" ? artist : Most(f => f.Artist, .5), files.Select(f => f.Year).Where(y => y > 0).GroupBy(y => y).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? 0);
    }

    /// <summary>Songs to search by when the album name leads nowhere: known titles, spread over the album.</summary>
    internal static List<MusicIdClue> Samples(IReadOnlyList<MusicIdClue> files, int n)
    {
        var named = files.Where(f => f.Title != "").OrderByDescending(f => Fold(f.Title).Length > 5).ToList();
        return [.. Enumerable.Range(0, Math.Min(n, named.Count)).Select(i => named[i * named.Count / Math.Min(n, named.Count)])];
    }
}
