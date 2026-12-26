using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
namespace MusicCenter.Core;

/// <summary>A Walkman (or any player) mounted as a disk, with a MUSIC folder.</summary>
public sealed class Device
{
    public required string Root { get; init; }
    public required string Name { get; init; }
    public required bool IsWalkman { get; init; }
    public string MusicDir => Existing(Root, "MUSIC");
    public long Free { get { try { return new DriveInfo(Root).AvailableFreeSpace; } catch { return 0; } } }
    public long Total { get { try { return new DriveInfo(Root).TotalSize; } catch { return 0; } } }

    /// <summary>Linux is case-sensitive but FAT names vary: reuse a folder that differs only in case.</summary>
    internal static string Existing(string dir, string name)
    {
        try { foreach (var d in Directory.EnumerateDirectories(dir)) if (string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase)) return d; }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Path.Combine(dir, name);
    }

    public static IEnumerable<string> MountPoints()
    {
        IEnumerable<string> l = [];
        try
        {
            if (OperatingSystem.IsMacOS()) l = Directory.GetDirectories("/Volumes").Where(d => new DirectoryInfo(d).LinkTarget == null);
            else if (OperatingSystem.IsLinux()) l = new[] { "/media", "/run/media" }.Where(Directory.Exists).SelectMany(Directory.GetDirectories).SelectMany(d => { try { return Directory.GetDirectories(d).Append(d); } catch { return [d]; } });
            else l = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady).Select(d => d.RootDirectory.FullName);
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        return l.ToList();
    }

    public static Device? Detect(string root)
    {
        try
        {
            var cap = Directory.EnumerateFiles(root).FirstOrDefault(f => Path.GetFileName(f).Equals("default-capability.xml", StringComparison.OrdinalIgnoreCase));
            var label = Path.GetFileName(root.TrimEnd('/', '\\')); if (label == "") label = root;
            if (cap == null) return null;
            string? model = null;
            try
            {
                var x = XDocument.Load(cap);
                model = x.Descendants().Where(e => e.Name.LocalName is "model" or "modelName" or "productName").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0)
                    ?? x.Descendants().Attributes().FirstOrDefault(a => a.Name.LocalName is "model" or "modelName")?.Value;
            }
            catch (System.Xml.XmlException) { }
            return new Device { Root = root, Name = string.IsNullOrEmpty(model) ? label : model, IsWalkman = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Any folder the user picks, for players without a capability file.</summary>
    public static Device Manual(string root) => Detect(root) ?? new Device { Root = root, Name = Path.GetFileName(root.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : root, IsWalkman = false };

    /// <summary>A player's memory and its card carry the same model name; the drive tells them apart.</summary>
    public static List<Device> DetectAll()
    {
        var l = MountPoints().Select(Detect).OfType<Device>().ToList();
        return l.Select(d => l.Count(x => x.Name == d.Name) == 1 ? d : new Device { Root = d.Root, IsWalkman = d.IsWalkman, Name = $"{d.Name} ({(Path.GetFileName(d.Root.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : d.Root.TrimEnd('/', '\\'))})" }).ToList();
    }

    public IReadOnlyList<Track> ReadTracks(CoverCache covers, CancellationToken ct = default) =>
        ReadTracks(covers, null, null, ct);

    public IReadOnlyList<Track> ReadTracks(CoverCache covers, Action<IReadOnlyList<Track>>? onBatch, string? cachePath = null, CancellationToken ct = default)
    {
        var cached = new Dictionary<string, Track>(AppPaths.Comparer);
        if (cachePath != null && File.Exists(cachePath))
        {
            try
            {
                using var s = File.OpenRead(cachePath);
                if (JsonSerializer.Deserialize(s, LibraryJson.Default.ListTrack) is { } list)
                    foreach (var t in list) cached[AppPaths.Normalize(t.Path)] = t;
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }

        var all = new List<Track>();
        var batch = new List<Track>();
        var sw = Stopwatch.StartNew();
        // One reader: players are slow at parallel access, so stream files and emit batches progressively.
        foreach (var file in Library.Scan(MusicDir))
        {
            ct.ThrowIfCancellationRequested();
            Track? t = null;
            try
            {
                var norm = AppPaths.Normalize(file);
                if (cached.TryGetValue(norm, out var c))
                {
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length == c.Size && Math.Abs((fi.LastWriteTimeUtc - c.Modified).TotalSeconds) < 2
                        && (c.Cover == null || File.Exists(covers.PathOf(c.Cover)!)))
                        t = c;
                }
                t ??= Tags.Read(file, covers);
            }
            catch (IOException) { }
            if (t == null) continue;
            all.Add(t);
            batch.Add(t);
            if (batch.Count >= 25 || sw.ElapsedMilliseconds >= 200)
            {
                onBatch?.Invoke(batch.ToArray());
                batch.Clear();
                sw.Restart();
            }
        }
        if (batch.Count > 0) onBatch?.Invoke(batch.ToArray());

        if (cachePath != null)
        {
            try { AppPaths.WriteAtomic(cachePath, s => JsonSerializer.Serialize(s, all, LibraryJson.Default.ListTrack)); }
            catch (IOException) { }
        }
        return all;
    }

    public string DestinationFor(Track t, string ext)
    {
        var artist = Existing(MusicDir, AppPaths.Sanitize(t.AlbumArtist != "" ? t.AlbumArtist : t.Artist != "" ? t.Artist : "Unknown Artist"));
        var album = Existing(artist, AppPaths.Sanitize(t.Album != "" ? t.Album : "Unknown Album"));
        var no = t.TrackNo > 0 ? (t.DiscNo > 1 || t.DiscCount > 1 ? $"{Math.Max(1, t.DiscNo)}-" : "") + $"{t.TrackNo:00}-" : "";
        return Path.Combine(album, no + AppPaths.Sanitize(t.DisplayTitle) + ext);
    }

    /// <summary>Check whether this track is already present on the device for the configured transfer format.</summary>
    public bool HasTrack(Track t, TargetFormat? format)
    {
        var f = format;
        if (f != null && Path.GetExtension(t.Path).Equals(Converter.Extension(f.Value), StringComparison.OrdinalIgnoreCase) && !(t.IsHiRes && f is TargetFormat.Mp3 or TargetFormat.Aac)) f = null;
        var ext = f == null ? Path.GetExtension(t.Path).ToLowerInvariant() : Converter.Extension(f.Value);
        return File.Exists(DestinationFor(t, ext));
    }

    public sealed record TransferResult(int Copied, int Skipped, List<(Track Track, string Error)> Failed);

    /// <summary>Copy tracks (converting if asked). A file that is already there and not older is skipped.</summary>
    public TransferResult Transfer(IReadOnlyList<Track> tracks, TargetFormat? format, int bitrate, CoverCache covers, IProgress<(int Done, int Total, string Name)>? progress = null, CancellationToken ct = default, string? playlist = null, ToneStore? tone = null)
    {
        int copied = 0, skipped = 0; var failed = new List<(Track, string)>(); var written = new List<(string, Track?)>(); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tracks.Count; i++)
        {
            ct.ThrowIfCancellationRequested(); var t = tracks[i]; progress?.Report((i, tracks.Count, t.DisplayTitle));
            string? tmp = null;
            try
            {
                var f = format; if (f != null && Path.GetExtension(t.Path).Equals(Converter.Extension(f.Value), StringComparison.OrdinalIgnoreCase) && !(t.IsHiRes && f is TargetFormat.Mp3 or TargetFormat.Aac)) f = null;
                var ext = f == null ? Path.GetExtension(t.Path).ToLowerInvariant() : Converter.Extension(f.Value);
                var dest = DestinationFor(t, ext);
                // Two different songs can share a name within this batch.
                for (var k = 2; !used.Add(dest); k++) dest = Path.Combine(Path.GetDirectoryName(dest)!, Path.GetFileNameWithoutExtension(DestinationFor(t, ext)) + $" ({k})" + ext);
                var src = new FileInfo(t.Path); if (!src.Exists) throw new FileNotFoundException("File not found", t.Path);
                // Data kept beside the library is put into the copy; files that hold it are copied as they are.
                var smfmf = f == null && tone != null && SmfmfTag.CanWrite(dest) ? tone.Read(t.Id) : null;
                var have = new FileInfo(dest);
                // FAT keeps times to two seconds.
                if (have.Exists && have.LastWriteTimeUtc >= src.LastWriteTimeUtc.AddSeconds(-3) && (f != null || have.Length == src.Length || smfmf != null && SmfmfTag.Read(dest) != null)) { skipped++; written.Add((dest, t)); continue; }
                var need = f is TargetFormat.Mp3 or TargetFormat.Aac ? (long)(t.Duration * bitrate * 125) : src.Length;
                if (Free < need + (1 << 20)) throw new IOException("Not enough space on the device");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (f == null)
                {
                    tmp = dest + ".part" + ext; File.Copy(t.Path, tmp, true); File.SetAttributes(tmp, FileAttributes.Normal);
                    if (smfmf != null) SmfmfTag.Write(tmp, smfmf);
                    File.SetLastWriteTimeUtc(tmp, src.LastWriteTimeUtc); File.Move(tmp, dest, true); tmp = null;
                }
                else Converter.Convert(t, dest, f.Value, bitrate, covers, ct, tone);
                copied++; written.Add((dest, t));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { failed.Add((t, e.Message)); }
            finally { if (tmp != null) try { File.Delete(tmp); } catch { } }
        }
        if (playlist != null && written.Count > 0) { Directory.CreateDirectory(MusicDir); PlaylistFile.Write(Path.Combine(MusicDir, AppPaths.Sanitize(playlist) + ".m3u8"), written); }
        progress?.Report((tracks.Count, tracks.Count, "")); return new TransferResult(copied, skipped, failed);
    }

    public sealed record DeviceToneResult(int Analysed, int AlreadyDone, int Unsupported, int Failed, string? LastError);

    /// <summary>
    /// Scan all audio files on this device (or a selected subset) and run 12 TONE ANALYSIS
    /// on every supported file that does not yet have embedded SMFMF tone data.
    /// </summary>
    public DeviceToneResult AnalyzeMissingTone(ToneTables tables, IReadOnlyList<string>? files = null, IProgress<(int Done, int Total, string Name)>? progress = null, CancellationToken ct = default)
    {
        var list = files ?? Library.Scan(MusicDir).ToList();
        int analysed = 0, already = 0, unsupported = 0, failed = 0;
        string? lastErr = null;
        for (var i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = list[i];
            var name = Path.GetFileNameWithoutExtension(file);
            progress?.Report((i, list.Count, name));
            if (!SmfmfTag.CanWrite(file)) { unsupported++; continue; }
            try
            {
                if (SmfmfTag.Read(file) is { } existing && Smfmf.HasTone(existing)) { already++; continue; }
                var data = ToneAnalyzer.Analyze(file, tables, ct);
                SmfmfTag.Write(file, data);
                analysed++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { failed++; lastErr = $"{name}: {e.Message}"; }
        }
        progress?.Report((list.Count, list.Count, ""));
        return new DeviceToneResult(analysed, already, unsupported, failed, lastErr);
    }

    public void Delete(IEnumerable<Track> tracks)
    {
        var music = Path.GetFullPath(MusicDir);
        foreach (var t in tracks)
        {
            var p = Path.GetFullPath(t.Path);
            if (!p.StartsWith(music + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Not on this device: " + p);
            File.Delete(p);
            for (var d = Path.GetDirectoryName(p); d != null && d.Length > music.Length && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d)) Directory.Delete(d);
        }
    }
}
