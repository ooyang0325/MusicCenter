using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
namespace MusicCenter.Core;

public sealed class CoverCache(string dir, Func<byte[], byte[]?>? shrink = null)
{
    public string? Store(byte[]? data)
    {
        if (data is null || data.Length < 16) return null;
        var name = Convert.ToHexStringLower(SHA1.HashData(data)) + ".jpg";
        var path = Path.Combine(dir, name);
        if (File.Exists(path)) return name;
        byte[]? small;
        try { small = shrink == null ? data : shrink(data); } catch { small = null; }
        if (small == null) return null;
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(tmp, small); File.Move(tmp, path, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Songs of one album are read in parallel; whoever stored the shared cover first wins.
            try { File.Delete(tmp); } catch { }
            if (!File.Exists(path)) return null; // a missing cover must not cost the song
        }
        return name;
    }
    public string? PathOf(string? name) => name == null ? null : Path.Combine(dir, name);
}

public sealed record TagEdit
{
    public string? Title { get; init; } public string? TitleSort { get; init; }
    public string? Artist { get; init; } public string? ArtistSort { get; init; }
    public string? AlbumArtist { get; init; } public string? AlbumArtistSort { get; init; }
    public string? Album { get; init; } public string? AlbumSort { get; init; }
    public string? Genre { get; init; } public string? Composer { get; init; }
    public string? Conductor { get; init; } public string? Publisher { get; init; }
    public string? Copyright { get; init; } public string? Isrc { get; init; }
    public string? Comment { get; init; }
    public int? Year { get; init; } public int? TrackNo { get; init; } public int? TrackCount { get; init; }
    public int? DiscNo { get; init; } public int? DiscCount { get; init; }
    public byte[]? Cover { get; init; }
}

public sealed record ExtraTags(
    string TitleSort, string ArtistSort, string AlbumSort, string AlbumArtistSort,
    string Conductor, string Publisher, string Copyright, string Isrc, string Comment,
    byte[]? CoverBytes);

public static class Tags
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    { ".oma", ".aa3", ".wma", ".wav", ".aiff", ".aif", ".aifc", ".mp3", ".m4a", ".3gp", ".mp4", ".dsf", ".dff", ".ape", ".alac", ".flac", ".aac", ".ogg", ".opus" };

    static readonly string[] CoverNames = ["cover", "folder", "front", "albumart"];

    public static Track? Read(string path, CoverCache covers)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length == 0) return null;
        var t = new Track { Path = path, Size = fi.Length, Modified = fi.LastWriteTimeUtc, Added = DateTime.UtcNow };
        var ext = fi.Extension.ToLowerInvariant();
        byte[]? pic = null;
        try
        {
            if (ext == ".dff") ReadDff(path, t);
            else if (ext is ".oma" or ".aa3" or ".aifc") ProbeWithDecoder(path, t);
            else
            {
                using var f = Open(path);
                var g = f.Tag; var p = f.Properties;
                t.Title = Fix(g.Title); t.TitleSort = Fix(g.TitleSort);
                t.Artist = Join(f, g.Performers); t.ArtistSort = Join(f, g.PerformersSort);
                t.AlbumArtist = Join(f, g.AlbumArtists); t.AlbumArtistSort = Join(f, g.AlbumArtistsSort);
                t.Album = Fix(g.Album); t.AlbumSort = Fix(g.AlbumSort);
                t.Genre = Join(f, g.Genres); t.Composer = Join(f, g.Composers);
                t.Year = (int)g.Year; t.TrackNo = (int)g.Track; t.TrackCount = (int)g.TrackCount; t.DiscNo = (int)g.Disc; t.DiscCount = (int)g.DiscCount;
                if (p != null)
                {
                    t.Duration = p.Duration.TotalSeconds; t.SampleRate = p.AudioSampleRate; t.BitDepth = p.BitsPerSample;
                    t.Bitrate = p.AudioBitrate; t.Channels = p.AudioChannels;
                }
                pic = g.Pictures.FirstOrDefault(x => x.Type == TagLib.PictureType.FrontCover)?.Data?.Data ?? g.Pictures.FirstOrDefault(x => x.Data?.Count > 0)?.Data?.Data;
                t.Codec = CodecName(ext, p);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { t.Duration = 0; }
        // Lossy codecs have no meaningful bit depth; keep them out of Hi-Res.
        if (t.Codec is "MP3" or "AAC" or "WMA" or "Vorbis" or "Opus" or "ATRAC") t.BitDepth = 0;
        if (t.Codec.StartsWith("DSD")) t.BitDepth = 1;
        if (t.Duration <= 0 || t.SampleRate <= 0) { try { ProbeWithDecoder(path, t); } catch { return null; } }
        if (t.Codec == "") t.Codec = ext.TrimStart('.').ToUpperInvariant();
        if (t.Bitrate <= 0 && t.Duration > 0) t.Bitrate = (int)(t.Size * 8 / t.Duration / 1000);

        if (t.Title == "") t.Title = Path.GetFileNameWithoutExtension(path);
        if (t.Artist == "") t.Artist = t.AlbumArtist;
        t.Cover = covers.Store(pic) ?? covers.Store(FolderCover(fi.DirectoryName!));
        return t;
    }

    static TagLib.File Open(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".alac" => TagLib.File.Create(path, "audio/mp4", TagLib.ReadStyle.Average),
            _ => TagLib.File.Create(path)
        };
    }

    static string CodecName(string ext, TagLib.Properties? p)
    {
        var d = p?.Description ?? "";
        return ext switch
        {
            ".mp3" => "MP3", ".flac" => "FLAC", ".wma" => "WMA", ".wav" => "WAV", ".aiff" or ".aif" or ".aifc" => "AIFF", ".ape" => "APE",
            ".dsf" => "DSD", ".aac" => "AAC", ".alac" => "ALAC", ".opus" => "Opus", ".ogg" => "Vorbis",
            ".m4a" or ".mp4" or ".3gp" => d.Contains("alac", StringComparison.OrdinalIgnoreCase) ? "ALAC" : "AAC",
            _ => ""
        };
    }

    static byte[]? FolderCover(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var e = Path.GetExtension(f).ToLowerInvariant();
                if (e is ".jpg" or ".jpeg" or ".png" && CoverNames.Contains(Path.GetFileNameWithoutExtension(f).ToLowerInvariant())) return File.ReadAllBytes(f);
            }
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>TagLib splits ID3v2.3 names at "/", which breaks AC/DC. Put those back together.</summary>
    static string Join(TagLib.File f, string[]? a) => a == null ? "" :
        string.Join((f.TagTypes & TagLib.TagTypes.Id3v2) != 0 && f.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag { Version: < 4 } ? "/" : "; ", a.Select(Fix).Where(x => x.Length > 0));

    /// <summary>
    /// Old ID3v1/v2.3 tags often hold Big5 or Shift-JIS bytes labelled Latin-1.
    /// Re-decode only when every char is a Latin-1 byte and the bytes form valid double-byte text.
    /// </summary>
    public static string Fix(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Trim('\0', ' ', '\r', '\n', '\t');
        if (!s.Any(c => c >= 0x80) || s.Any(c => c > 0xFF)) return s;
        // Genuine accented Latin text has isolated high characters; double-byte text has them in runs.
        int high = s.Count(c => c >= 0x80), letters = s.Count(c => c < 0x80 && char.IsLetter(c));
        if (high < 4 || high < letters) return s;
        var raw = Encoding.Latin1.GetBytes(s);
        foreach (var cp in AnsiCandidates())
            try
            {
                var r = Encoding.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(raw);
                if (r.All(c => c < 0x80 || c is >= '\u3000' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7A3' or >= '\uFF00')) return r;
            }
            catch (DecoderFallbackException) { }
        return s;
    }

    static int[]? _cps;
    static int[] AnsiCandidates()
    {
        if (_cps != null) return _cps;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var lang = System.Globalization.CultureInfo.CurrentUICulture.Name;
        return _cps = lang.StartsWith("ja") ? [65001, 932, 950, 936] : lang is "zh-CN" or "zh-SG" ? [65001, 936, 950, 932] : lang.StartsWith("ko") ? [65001, 949, 932, 950] : [65001, 950, 932, 936];
    }
    public static Encoding AnsiEncoding() => Encoding.GetEncoding(AnsiCandidates()[1]);

    static void ProbeWithDecoder(string path, Track t)
    {
        using var d = AudioSource.Open(path);
        t.Duration = d.Duration; t.SampleRate = d.NativeRate; t.Channels = 2;
        if (t.Codec == "" && Path.GetExtension(path).ToLowerInvariant() is ".aifc" or ".aiff" or ".aif") t.Codec = "AIFF";
        if (t.Codec == "" && Path.GetExtension(path).ToLowerInvariant() is ".oma" or ".aa3") t.Codec = "ATRAC";
    }

    static void ReadDff(string path, Track t)
    {
        using var s = File.OpenRead(path); using var r = new BinaryReader(s);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "FRM8") throw new InvalidDataException("not DSDIFF");
        s.Position = 16;
        long data = 0; int rate = 0, ch = 0;
        void Walk(long end, bool inProp)
        {
            while (s.Position + 12 <= end)
            {
                var id = Encoding.ASCII.GetString(r.ReadBytes(4)); var len = (long)BinaryPrimitives.ReadUInt64BigEndian(r.ReadBytes(8));
                var start = s.Position; if (len < 0 || len > s.Length) return;
                if (id == "PROP") { s.Position += 4; Walk(start + len, true); }
                else if (inProp && id == "FS  ") rate = (int)BinaryPrimitives.ReadUInt32BigEndian(r.ReadBytes(4));
                else if (inProp && id == "CHNL") ch = BinaryPrimitives.ReadUInt16BigEndian(r.ReadBytes(2));
                else if (id == "DSD ") data = len;
                s.Position = start + len + (len & 1);
            }
        }
        Walk(s.Length, false);
        t.Codec = "DSD"; t.SampleRate = rate; t.Channels = ch; t.BitDepth = 1;
        if (rate > 0 && ch > 0 && data > 0) { t.Duration = data * 8.0 / ch / rate; t.Bitrate = rate * ch / 1000; }
    }

    public static ExtraTags ReadExtra(string path)
    {
        try
        {
            using var f = Open(path);
            var g = f.Tag;
            var pic = g.Pictures.FirstOrDefault(x => x.Type == TagLib.PictureType.FrontCover)?.Data?.Data
                ?? g.Pictures.FirstOrDefault(x => x.Data?.Count > 0)?.Data?.Data;
            return new(
                Fix(g.TitleSort), Join(f, g.PerformersSort), Fix(g.AlbumSort), Join(f, g.AlbumArtistsSort),
                Fix(g.Conductor), Fix(g.Publisher), Fix(g.Copyright), Fix(g.ISRC), Fix(g.Comment),
                pic);
        }
        catch { return new("", "", "", "", "", "", "", "", "", null); }
    }

    public static bool CanWrite(string path) => Path.GetExtension(path).ToLowerInvariant() is not (".dff" or ".oma" or ".aa3" or ".aac" or ".aifc");

    /// <summary>Write tags to a copy first so a failure never damages the original.</summary>
    public static void Write(string path, TagEdit e)
    {
        if (!CanWrite(path)) throw new NotSupportedException(Path.GetExtension(path));
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N") + Path.GetExtension(path));
        File.Copy(path, tmp);
        try
        {
            using (var f = Open(tmp))
            {
                var g = f.Tag;
                // ID3 keeps one string: TagLib would join several with "/" and lose where one name ends.
                var id3 = f.GetTag(TagLib.TagTypes.Id3v2) != null;
                string[] Split(string v) => id3 ? (v.Trim() == "" ? [] : [v.Trim()]) : v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (e.Title != null) g.Title = e.Title;
                if (e.TitleSort != null) g.TitleSort = e.TitleSort;
                if (e.Artist != null) g.Performers = Split(e.Artist);
                if (e.ArtistSort != null) g.PerformersSort = Split(e.ArtistSort);
                if (e.AlbumArtist != null) g.AlbumArtists = Split(e.AlbumArtist);
                if (e.AlbumArtistSort != null) g.AlbumArtistsSort = Split(e.AlbumArtistSort);
                if (e.Album != null) g.Album = e.Album;
                if (e.AlbumSort != null) g.AlbumSort = e.AlbumSort;
                if (e.Genre != null) g.Genres = Split(e.Genre);
                if (e.Composer != null) g.Composers = Split(e.Composer);
                if (e.Conductor != null) g.Conductor = e.Conductor;
                if (e.Publisher != null) g.Publisher = e.Publisher;
                if (e.Copyright != null) g.Copyright = e.Copyright;
                if (e.Isrc != null) g.ISRC = e.Isrc;
                if (e.Comment != null) g.Comment = e.Comment;
                if (e.Year is { } y) g.Year = (uint)Math.Max(0, y);
                if (e.TrackNo is { } n) g.Track = (uint)Math.Max(0, n);
                if (e.TrackCount is { } tc) g.TrackCount = (uint)Math.Max(0, tc);
                if (e.DiscNo is { } dn) g.Disc = (uint)Math.Max(0, dn);
                if (e.DiscCount is { } dc) g.DiscCount = (uint)Math.Max(0, dc);
                if (e.Cover != null) g.Pictures = e.Cover.Length == 0 ? [] : [new TagLib.Picture(new TagLib.ByteVector(e.Cover)) { Type = TagLib.PictureType.FrontCover }];
                f.Save();
            }
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
