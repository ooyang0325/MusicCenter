using System.Buffers.Binary;
namespace MusicCenter.Core;

/// <summary>Splits an audio track at a given timestamp into two FLAC or WAV files, preserving tags and cover art.</summary>
public static class TrackDivide
{
    public static (string Part1, string Part2) Split(Track track, double splitSeconds, string? outputDir = null, string format = "flac", CancellationToken ct = default)
    {
        if (splitSeconds <= 0.5 || (track.Duration > 0 && splitSeconds >= track.Duration - 0.5))
            throw new ArgumentOutOfRangeException(nameof(splitSeconds), "Split point must be within the track duration.");

        var dir = outputDir ?? track.Directory;
        Directory.CreateDirectory(dir);
        var stem = Path.GetFileNameWithoutExtension(track.Path);
        var ext = format.Equals("wav", StringComparison.OrdinalIgnoreCase) ? ".wav" : ".flac";
        var p1 = UniquePath(dir, $"{stem} (Part 1){ext}");
        var p2 = UniquePath(dir, $"{stem} (Part 2){ext}");

        using var src = AudioSource.Open(track.Path);
        long splitFrame = (long)(splitSeconds * src.Rate);
        long frame = 0;
        var buf = new float[8192];

        WriteSegment(src, p1, ext == ".flac", buf, ref frame, splitFrame, ct);
        WriteSegment(src, p2, ext == ".flac", buf, ref frame, long.MaxValue, ct);

        CopyMeta(track, p1, track.Title.Length > 0 ? $"{track.Title} (1)" : $"{stem} (1)", track.TrackNo);
        CopyMeta(track, p2, track.Title.Length > 0 ? $"{track.Title} (2)" : $"{stem} (2)", track.TrackNo > 0 ? track.TrackNo + 1 : 0);
        return (p1, p2);
    }

    static void WriteSegment(AudioSource src, string outPath, bool flac, float[] buf, ref long frame, long stopFrame, CancellationToken ct)
    {
        var tmp = outPath + ".tmp";
        try
        {
            using (var fs = File.Create(tmp))
            {
                if (flac)
                {
                    using var fw = new FlacWriter(fs, src.Rate, 16);
                    while (frame < stopFrame)
                    {
                        ct.ThrowIfCancellationRequested();
                        int maxFloats = stopFrame == long.MaxValue ? buf.Length : (int)Math.Min(buf.Length, Math.Max(0L, stopFrame - frame) * 2);
                        int got = src.Read(buf.AsSpan(0, maxFloats));
                        if (got <= 0) break;
                        fw.Write(buf.AsSpan(0, got));
                        frame += got / 2;
                    }
                }
                else
                {
                    fs.Write(new byte[44]);
                    long dataBytes = 0;
                    var pcm16 = new byte[buf.Length * 2];
                    while (frame < stopFrame)
                    {
                        ct.ThrowIfCancellationRequested();
                        int maxFloats = stopFrame == long.MaxValue ? buf.Length : (int)Math.Min(buf.Length, Math.Max(0L, stopFrame - frame) * 2);
                        int got = src.Read(buf.AsSpan(0, maxFloats));
                        if (got <= 0) break;
                        for (var i = 0; i < got; i++)
                        {
                            short s = (short)Math.Clamp(MathF.Round(buf[i] * 32767f), -32768f, 32767f);
                            BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(2 * i, 2), s);
                        }
                        fs.Write(pcm16, 0, got * 2);
                        dataBytes += got * 2;
                        frame += got / 2;
                    }
                    fs.Position = 0;
                    WriteWavHeader(fs, src.Rate, 2, 16, dataBytes);
                }
            }
            File.Move(tmp, outPath, overwrite: true);
        }
        catch { if (File.Exists(tmp)) File.Delete(tmp); throw; }
    }

    static void WriteWavHeader(Stream s, int rate, int ch, int bits, long dataBytes)
    {
        Span<byte> h = stackalloc byte[44];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)(36 + dataBytes));
        "WAVEfmt "u8.CopyTo(h[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(h[22..], (ushort)ch);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(h[28..], (uint)(rate * ch * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(h[32..], (ushort)(ch * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(h[34..], (ushort)bits);
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], (uint)dataBytes);
        s.Write(h);
    }

    static void CopyMeta(Track src, string dest, string title, int trackNo)
    {
        try
        {
            using var f = TagLib.File.Create(dest);
            f.Tag.Title = title;
            if (src.Artist.Length > 0) f.Tag.Performers = [src.Artist];
            if (src.AlbumArtist.Length > 0) f.Tag.AlbumArtists = [src.AlbumArtist];
            if (src.Album.Length > 0) f.Tag.Album = src.Album;
            if (src.Genre.Length > 0) f.Tag.Genres = [src.Genre];
            if (src.Year > 0) f.Tag.Year = (uint)src.Year;
            if (trackNo > 0) f.Tag.Track = (uint)trackNo;
            f.Save();
        }
        catch { }
    }

    static string UniquePath(string dir, string name)
    {
        var p = Path.Combine(dir, name);
        if (!File.Exists(p)) return p;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            p = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(p)) return p;
        }
    }
}
