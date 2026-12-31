using System.Text.Json;
namespace MusicCenter.Core;

public sealed record ImportResult(int Added, int Skipped, int Failed, int Playlists);

/// <summary>The music library. Mutations happen on one thread; scanning runs elsewhere and hands results back.</summary>
public sealed class Library
{
    readonly AppPaths _paths; readonly LibraryData _data; readonly CoverCache _covers;
    readonly Dictionary<string, Track> _byId = []; readonly Dictionary<string, Track> _byPath = new(AppPaths.Comparer);
    readonly HashSet<string> _removed;
    IReadOnlyList<Album>? _albums; IReadOnlyList<Artist>? _artists;

    public Settings Settings { get; }
    public CoverCache Covers => _covers;
    /// <summary>12 TONE ANALYSIS data of files that cannot hold it themselves.</summary>
    public ToneStore Tone { get; }
    public string Root => _paths.Root;
    public AppPaths Paths => _paths;
    public string? LoadWarning { get; }
    public event Action? Changed;
    public bool Dirty { get; private set; }

    public Library(AppPaths paths, Func<byte[], byte[]?>? shrink = null)
    {
        _paths = paths; _covers = new CoverCache(paths.Covers, shrink); Tone = new ToneStore(Path.Combine(paths.Root, "smfmf"));
        (_data, var w1) = Load(paths.Library, LibraryJson.Default.LibraryData, () => new LibraryData());
        (Settings, var w2) = Load(paths.Settings, SettingsJson.Default.Settings, () => new Settings());
        LoadWarning = w1 ?? w2;
        if (Settings.EqBands.Length != 10) Settings.EqBands = new float[10];
        if (Settings.LibraryFolder == "") Settings.LibraryFolder = AppPaths.DefaultMusicFolder();
        foreach (var t in _data.Tracks) { _byId[t.Id] = t; _byPath[AppPaths.Normalize(t.Path)] = t; }
        _removed = new HashSet<string>(_data.Removed, AppPaths.Comparer);
    }

    /// <summary>An unreadable file is set aside, never overwritten.</summary>
    static (T, string?) Load<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> ti, Func<T> make) where T : class
    {
        if (!File.Exists(path)) return (make(), null);
        try { using var s = File.OpenRead(path); return (JsonSerializer.Deserialize(s, ti) ?? make(), null); }
        catch (JsonException)
        {
            var bad = AppPaths.Unique(path + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            File.Move(path, bad); return (make(), bad);
        }
    }

    public IReadOnlyList<Track> Tracks => _data.Tracks;
    public IReadOnlyList<Playlist> Playlists => _data.Playlists;
    public Track? Find(string id) => _byId.GetValueOrDefault(id);
    public Track? FindPath(string path) => _byPath.GetValueOrDefault(AppPaths.Normalize(path));
    public IReadOnlyList<Track> TracksOf(Playlist p) => p.TrackIds.Select(Find).OfType<Track>().ToList();

    public void Touch(bool structure = true) { if (structure) { _albums = null; _artists = null; } Dirty = true; Changed?.Invoke(); }
    public void MarkDirty() => Dirty = true;

    public void Save()
    {
        _data.Removed = [.. _removed];
        AppPaths.WriteAtomic(_paths.Library, s => JsonSerializer.Serialize(s, _data, LibraryJson.Default.LibraryData));
        SaveSettings(); Dirty = false;
    }
    public void SaveSettings() => AppPaths.WriteAtomic(_paths.Settings, s => JsonSerializer.Serialize(s, Settings, SettingsJson.Default.Settings));

    // ---- views ----
    public IReadOnlyList<Album> Albums => _albums ??= BuildAlbums(_data.Tracks);
    public IReadOnlyList<Artist> Artists => _artists ??= BuildArtists();

    public static IReadOnlyList<Album> BuildAlbums(IEnumerable<Track> tracks)
    {
        // Effective album artist: the tag; else the single artist in the folder; else it is a compilation.
        var groups = new Dictionary<string, (string title, string artist, bool comp, List<Track> list)>();
        void Add(string title, string artist, bool comp, IEnumerable<Track> l, string extra = "")
        {
            var key = $"{title.ToLowerInvariant()}\u0001{artist.ToLowerInvariant()}\u0001{extra}";
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = (title, artist, comp, []);
            g.list.AddRange(l);
        }
        foreach (var g in tracks.GroupBy(t => (Album: t.Album.ToLowerInvariant(), Dir: t.AlbumArtist == "" ? t.Directory : "", Aa: t.AlbumArtist.ToLowerInvariant())))
        {
            var f = g.First();
            if (f.AlbumArtist != "") { Add(f.Album, f.AlbumArtist, false, g); continue; }
            if (f.Album == "") { foreach (var a in g.GroupBy(t => t.Artist.ToLowerInvariant())) Add("", a.First().Artist, false, a); continue; }
            var artists = g.Select(t => t.Artist.ToLowerInvariant()).Distinct().Count();
            if (artists == 1) Add(f.Album, f.Artist, false, g); else Add(f.Album, "", true, g, g.Key.Dir);
        }
        return groups.Select(g => new Album
        {
            Key = g.Key, Title = g.Value.title, Artist = g.Value.artist, IsCompilation = g.Value.comp,
            Tracks = g.Value.list.OrderBy(t => t.DiscNo).ThenBy(t => t.TrackNo).ThenBy(t => t.Path, StringComparer.CurrentCultureIgnoreCase).ToList()
        }).OrderBy(a => a.Title == "").ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    IReadOnlyList<Artist> BuildArtists()
    {
        var byAlbumArtist = !string.Equals(Settings.ArtistGrouping, "song", StringComparison.OrdinalIgnoreCase);
        var map = new Dictionary<string, (string name, List<Track> tracks, List<Album> albums)>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var al in Albums)
            foreach (var t in al.Tracks)
            {
                List<string> names;
                if (byAlbumArtist)
                {
                    var primary = t.AlbumArtist != "" ? t.AlbumArtist : al.Artist != "" ? al.Artist : t.Artist;
                    names = primary.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                }
                else
                {
                    names = t.Artist.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (al.Artist != "" && names.Count > 0 && !names.Contains(al.Artist, StringComparer.CurrentCultureIgnoreCase)) names.Add(al.Artist);
                }
                if (names.Count == 0) names.Add("");
                foreach (var n in names.Distinct(StringComparer.CurrentCultureIgnoreCase))
                {
                    if (!map.TryGetValue(n, out var e)) map[n] = e = (n, [], []);
                    e.tracks.Add(t); if (e.albums.Count == 0 || e.albums[^1] != al) e.albums.Add(al);
                }
            }
        return map.Values.OrderBy(a => a.name == "").ThenBy(a => a.name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new Artist { Name = a.name, Tracks = a.tracks, Albums = a.albums }).ToList();
    }

    public static bool Matches(Track t, string[] words) => words.All(w =>
        Has(t.Title, w) || Has(t.Artist, w) || Has(t.Album, w) || Has(t.AlbumArtist, w) || Has(t.Composer, w) || Has(t.Genre, w));
    static bool Has(string s, string w) => System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(s, w,
        System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace | System.Globalization.CompareOptions.IgnoreWidth | System.Globalization.CompareOptions.IgnoreKanaType) >= 0;

    // ---- import ----
    public static IEnumerable<string> Scan(string root)
    {
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop(); string[] files, dirs;
            try { files = Directory.GetFiles(d); dirs = Directory.GetDirectories(d); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
            // "._x" files are macOS resource forks on FAT volumes, not music.
            foreach (var f in files) if (Tags.Extensions.Contains(Path.GetExtension(f)) && !Path.GetFileName(f).StartsWith('.')) yield return f;
            foreach (var s in dirs.OrderByDescending(x => x, StringComparer.CurrentCultureIgnoreCase))
            {
                var a = new DirectoryInfo(s);
                if (a.Name.StartsWith('.') || a.LinkTarget != null || (a.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                stack.Push(s);
            }
        }
    }

    /// <summary>Read files on worker threads, then add them through <paramref name="post"/> (the owner thread).</summary>
    public async Task<ImportResult> Import(IEnumerable<string> paths, Func<Action, Task> post, IProgress<(int Done, int Total)>? progress = null, bool fromWatch = false, CancellationToken ct = default)
    {
        var copy = Settings.CopyToLibrary && !fromWatch; var libDir = Settings.LibraryFolder;
        var lists = new List<string>(); var files = new List<string>();
        await Task.Run(() =>
        {
            foreach (var p in paths)
            {
                if (Directory.Exists(p)) files.AddRange(Scan(p));
                else if (PlaylistFile.IsPlaylist(p)) { lists.Add(p); }
                else if (Tags.Extensions.Contains(Path.GetExtension(p)) && File.Exists(p)) files.Add(p);
            }
            foreach (var l in lists) files.AddRange(PlaylistFile.Read(l).Where(f => File.Exists(f) && Tags.Extensions.Contains(Path.GetExtension(f))));
        }, ct);
        List<string> todo = []; int skipped = 0;
        await post(() =>
        {
            var seen = new HashSet<string>(AppPaths.Comparer);
            foreach (var f in files)
            {
                var n = AppPaths.Normalize(f);
                if (!seen.Add(n)) continue;
                if (_byPath.ContainsKey(n) || (fromWatch && _removed.Contains(n))) skipped++; else todo.Add(f);
            }
        });
        var moved = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(AppPaths.Comparer);
        var pending = new System.Collections.Concurrent.ConcurrentQueue<Track>();
        int done = 0, added = 0, failed = 0, pl = 0, flushing = 0;
        long lastFlush = System.Diagnostics.Stopwatch.GetTimestamp();
        async Task FlushPending(bool force)
        {
            if (Interlocked.Exchange(ref flushing, 1) != 0) return;
            try
            {
                if (!force && pending.Count < 40 && System.Diagnostics.Stopwatch.GetTimestamp() - Interlocked.Read(ref lastFlush) < System.Diagnostics.Stopwatch.Frequency / 3) return;
                List<Track> batch = [];
                while (pending.TryDequeue(out var t)) batch.Add(t);
                if (batch.Count == 0) return;
                Interlocked.Exchange(ref lastFlush, System.Diagnostics.Stopwatch.GetTimestamp());
                await post(() =>
                {
                    int nAdded = 0;
                    foreach (var t in batch)
                    {
                        var n = AppPaths.Normalize(t.Path);
                        if (!_byPath.TryAdd(n, t)) continue;
                        _data.Tracks.Add(t); _byId[t.Id] = t; _removed.Remove(n); nAdded++;
                    }
                    added += nAdded;
                    if (nAdded > 0) Touch();
                });
            }
            finally { Volatile.Write(ref flushing, 0); }
        }
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, todo.Count), new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct }, async (i, _) =>
            {
                Track? t = null;
                try
                {
                    t = Tags.Read(todo[i], _covers);
                    if (t != null && copy) { var from = t.Path; CopyIn(t, libDir); moved[AppPaths.Normalize(from)] = t.Path; }
                    if (t != null && HasTone(t.Path)) t.ToneState = 1; // analysed before, here or by Music Center for PC
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (t != null) pending.Enqueue(t); else Interlocked.Increment(ref failed);
                progress?.Report((Interlocked.Increment(ref done), todo.Count));
                if (pending.Count >= 40 || System.Diagnostics.Stopwatch.GetTimestamp() - Interlocked.Read(ref lastFlush) >= System.Diagnostics.Stopwatch.Frequency / 3)
                    await FlushPending(false);
            });
        }
        catch (OperationCanceledException) { } // keep what was read
        await FlushPending(true);
        await post(() =>
        {
            int nAdded = 0;
            while (pending.TryDequeue(out var t))
            {
                var n = AppPaths.Normalize(t.Path);
                if (!_byPath.TryAdd(n, t)) continue;
                _data.Tracks.Add(t); _byId[t.Id] = t; _removed.Remove(n); nAdded++;
            }
            added += nAdded;
            foreach (var l in lists)
            {
                var ids = PlaylistFile.Read(l).Select(f => FindPath(moved.GetValueOrDefault(AppPaths.Normalize(f), f))?.Id).OfType<string>().ToList();
                if (ids.Count == 0) continue;
                var old = _data.Playlists.FirstOrDefault(p => p.SourcePath != null && AppPaths.Comparer.Equals(p.SourcePath, l));
                if (old != null) old.TrackIds = ids;
                else _data.Playlists.Add(new Playlist { Title = Path.GetFileNameWithoutExtension(l), SourcePath = l, TrackIds = ids });
                pl++;
            }
            if (nAdded > 0 || pl > 0) Touch();
        });
        return new ImportResult(added, skipped, ct.IsCancellationRequested ? 0 : failed, pl);
    }

    static bool HasTone(string path) { try { return SmfmfTag.Read(path) is { } d && Smfmf.HasTone(d); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; } }

    static readonly object CopyLock = new();
    void CopyIn(Track t, string libDir)
    {
        if (AppPaths.Normalize(t.Path).StartsWith(AppPaths.Normalize(libDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        var dir = Path.Combine(libDir, AppPaths.Sanitize(t.AlbumArtist != "" ? t.AlbumArtist : t.Artist != "" ? t.Artist : "Unknown Artist"), AppPaths.Sanitize(t.Album != "" ? t.Album : "Unknown Album"));
        Directory.CreateDirectory(dir);
        var name = (t.TrackNo > 0 ? $"{t.TrackNo:00}-" : "") + AppPaths.Sanitize(t.DisplayTitle) + Path.GetExtension(t.Path).ToLowerInvariant();
        string to;
        lock (CopyLock) { to = AppPaths.Unique(Path.Combine(dir, name)); File.Create(to).Dispose(); }
        try { File.Copy(t.Path, to, true); } catch { File.Delete(to); throw; }
        t.Path = to;
    }

    /// <summary>Remove from the library. Returns files that could not be deleted when <paramref name="deleteFiles"/> is set.</summary>
    public List<string> Remove(IReadOnlyCollection<Track> tracks, Action<string>? deleteFile = null)
    {
        var failed = new List<string>(); var gone = new HashSet<string>();
        foreach (var t in tracks)
        {
            if (deleteFile != null) try { if (File.Exists(t.Path)) deleteFile(t.Path); } catch (Exception) { failed.Add(t.Path); continue; }
            var n = AppPaths.Normalize(t.Path);
            gone.Add(t.Id); if (Tone.Has(t.Id)) try { Tone.Delete(t.Id); } catch (IOException) { }
            _byId.Remove(t.Id); _byPath.Remove(n); if (deleteFile == null) _removed.Add(n);
        }
        _data.Tracks.RemoveAll(t => gone.Contains(t.Id));
        foreach (var p in _data.Playlists) p.TrackIds.RemoveAll(gone.Contains);
        Touch(); return failed;
    }

    /// <summary>Write tags to the file, then refresh the entry from it.</summary>
    public void Edit(Track t, TagEdit e)
    {
        Tags.Write(t.Path, e);
        Refresh(t);
    }
    public bool Refresh(Track t)
    {
        var n = Tags.Read(t.Path, _covers); if (n == null) return false;
        t.Title = n.Title; t.TitleSort = n.TitleSort; t.Artist = n.Artist; t.ArtistSort = n.ArtistSort; t.AlbumArtist = n.AlbumArtist; t.AlbumArtistSort = n.AlbumArtistSort; t.Album = n.Album; t.AlbumSort = n.AlbumSort; t.Genre = n.Genre; t.Composer = n.Composer; t.Year = n.Year;
        t.TrackNo = n.TrackNo; t.TrackCount = n.TrackCount; t.DiscNo = n.DiscNo; t.DiscCount = n.DiscCount; t.Cover = n.Cover; t.Size = n.Size; t.Modified = n.Modified;
        t.Duration = n.Duration; t.SampleRate = n.SampleRate; t.BitDepth = n.BitDepth; t.Bitrate = n.Bitrate; t.Codec = n.Codec; t.Channels = n.Channels;
        return true;
    }

    /// <summary>Return tracks whose backing file no longer exists on disk.</summary>
    public List<Track> FindMissingFiles() => _data.Tracks.Where(t => !File.Exists(t.Path)).ToList();

    /// <summary>Point a track to a moved file on disk.</summary>
    public bool Relocate(Track t, string newPath)
    {
        if (!File.Exists(newPath)) return false;
        var normNew = AppPaths.Normalize(newPath);
        if (_byPath.TryGetValue(normNew, out var other) && other != t) return false;
        _byPath.Remove(AppPaths.Normalize(t.Path));
        t.Path = newPath;
        _byPath[normNew] = t;
        _removed.Remove(normNew);
        Refresh(t);
        Touch();
        return true;
    }

    /// <summary>Scan a folder and automatically reconnect missing tracks by file name.</summary>
    public int RelocateFromFolder(IReadOnlyList<Track> missing, string folder)
    {
        if (missing.Count == 0 || !Directory.Exists(folder)) return 0;
        var byName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Scan(folder))
        {
            var name = Path.GetFileName(f);
            if (!byName.TryGetValue(name, out var list)) byName[name] = list = [];
            list.Add(f);
        }
        var fixedCount = 0;
        foreach (var t in missing)
        {
            var name = Path.GetFileName(t.Path);
            if (!byName.TryGetValue(name, out var candidates)) continue;
            var parent = Path.GetFileName(Path.GetDirectoryName(t.Path) ?? "");
            var best = candidates.FirstOrDefault(c => string.Equals(Path.GetFileName(Path.GetDirectoryName(c) ?? ""), parent, StringComparison.OrdinalIgnoreCase) && !_byPath.ContainsKey(AppPaths.Normalize(c)))
                ?? candidates.FirstOrDefault(c => !_byPath.ContainsKey(AppPaths.Normalize(c)));
            if (best != null && Relocate(t, best)) fixedCount++;
        }
        return fixedCount;
    }

    // ---- playlists ----
    public Playlist CreatePlaylist(string title, IEnumerable<Track>? tracks = null)
    {
        var p = new Playlist { Title = UniqueTitle(title), TrackIds = tracks?.Select(t => t.Id).ToList() ?? [] };
        _data.Playlists.Add(p); Touch(false); return p;
    }
    string UniqueTitle(string t) { if (_data.Playlists.All(p => p.Title != t)) return t; for (var i = 2; ; i++) if (_data.Playlists.All(p => p.Title != $"{t} {i}")) return $"{t} {i}"; }
    public void DeletePlaylist(Playlist p) { _data.Playlists.Remove(p); Touch(false); }
    public void AddToPlaylist(Playlist p, IEnumerable<Track> t) { p.TrackIds.AddRange(t.Select(x => x.Id)); Touch(false); }

    // ---- adding records from another library ----
    internal void Adopt(Track t) { if (_byPath.TryAdd(AppPaths.Normalize(t.Path), t)) { _data.Tracks.Add(t); _byId[t.Id] = t; } }
    internal void Adopt(Playlist p) => _data.Playlists.Add(p);

    // ---- loudness analysis ----
    public void AnalyzeLoudness(IReadOnlyList<Track> tracks, Action<int, int>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        int total = tracks.Count;
        int done = 0;
        bool updated = false;

        foreach (var t in tracks)
        {
            ct.ThrowIfCancellationRequested();
            if (!t.LoudnessLufs.HasValue && EbuR128Analyzer.AnalyzeFile(t.Path) is { } res)
            {
                t.LoudnessLufs = res.IntegratedLufs;
                t.TruePeakDbfs = res.TruePeakDbfs;
                updated = true;
            }
            progress?.Invoke(++done, total);
        }

        if (updated)
        {
            Dirty = true;
            Save();
        }
    }
}
