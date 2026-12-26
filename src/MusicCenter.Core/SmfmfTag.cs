using System.Buffers.Binary;
using System.Text;
namespace MusicCenter.Core;

/// <summary>
/// SMFMF data inside music files, where Walkman players and Music Center look for it.
/// Only the bytes around the tag change; every other tag and the audio are copied as they are.
/// </summary>
public static class SmfmfTag
{
    const int MaxTag = 1 << 28;

    /// <summary>WAV, APE, Ogg, ADTS and DFF have no place for the data in the original either.</summary>
    public static bool CanWrite(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".flac" or ".m4a" or ".mp4" or ".3gp" or ".alac" or ".wma" or ".aif" or ".aiff" or ".aifc" or ".dsf" or ".oma" or ".aa3";

    /// <summary>The data in a file, or null.</summary>
    public static byte[]? Read(string path)
    {
        if (!CanWrite(path)) return null;
        try { using var s = File.OpenRead(path); return Locate(s, Path.GetExtension(path).ToLowerInvariant()).Data; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException or OverflowException) { return null; }
    }

    /// <summary>Embed (null = remove). Works on a copy and replaces the file at the end, so a failure never damages it.</summary>
    /// <exception cref="NotSupportedException">The file type or this particular file cannot hold the data.</exception>
    public static void Write(string path, byte[]? data)
    {
        if (!CanWrite(path)) throw new NotSupportedException(Path.GetExtension(path));
        if (data != null && Smfmf.Read(data).Count == 0) throw new InvalidDataException("Not SMFMF data");
        var tmp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "." + Guid.NewGuid().ToString("N") + Path.GetExtension(path));
        try
        {
            using (var s = File.OpenRead(path))
            {
                Spot f; try { f = Locate(s, Path.GetExtension(path).ToLowerInvariant()); } catch (InvalidDataException e) { throw new NotSupportedException(e.Message, e); }
                if (data == null && f.Data == null) return;
                using var o = File.Create(tmp); long at = 0;
                foreach (var p in f.Edit(data).OrderBy(p => p.At)) { Copy(s, o, at, p.At); o.Write(p.New); at = p.At + p.Old; }
                Copy(s, o, at, s.Length); o.Flush(true);
            }
            // In a damaged file (a cut-off AIFF, for example) the data may end up where no reader finds it.
            if (data != null && Read(tmp)?.AsSpan().SequenceEqual(data) != true) throw new NotSupportedException("The data cannot be found again in this file");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, File.GetUnixFileMode(path));
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Replace <paramref name="Old"/> bytes at <paramref name="At"/>.</summary>
    readonly record struct Patch(long At, long Old, byte[] New);
    sealed record Spot(byte[]? Data, Func<byte[]?, IEnumerable<Patch>> Edit);

    static Spot Locate(Stream s, string ext) => ext switch
    {
        ".mp3" => Leading(s, "ID3"), ".oma" or ".aa3" => Leading(s, "ea3"), ".flac" => Flac(s), ".dsf" => Dsf(s), ".wma" => Asf(s),
        ".aif" or ".aiff" or ".aifc" => Aiff(s), _ => Mp4(s)
    };

    static void Copy(Stream s, Stream o, long from, long to)
    {
        s.Position = from; var b = new byte[1 << 17];
        while (from < to) { var n = s.Read(b, 0, (int)Math.Min(b.Length, to - from)); if (n == 0) throw new EndOfStreamException(); o.Write(b, 0, n); from += n; }
    }
    static byte[] Bytes(Stream s, long at, long n)
    {
        if (n < 0 || n > MaxTag || at < 0 || at + n > s.Length) throw new InvalidDataException("Damaged file structure");
        var b = new byte[n]; s.Position = at; s.ReadExactly(b); return b;
    }
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b[at..]);
    static byte[] U32(long v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, checked((uint)v)); return b; }
    static byte[] U64L(long v) { var b = new byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, v); return b; }
    static string Id(ReadOnlySpan<byte> b, int at = 0) => Encoding.Latin1.GetString(b.Slice(at, 4));

    // ---- ID3v2 (and Sony's "ea3" copy of it) ----

    /// <summary>A tag kept as raw frames, so that everything this program does not know survives unchanged.</summary>
    sealed class Id3
    {
        public string Magic = "ID3"; public int Version = 3; public int Length; public List<(string Id, byte[] Raw, int Head)> Frames = []; int _flags;

        public static int SizeOf(ReadOnlySpan<byte> h, string magic)
        {
            if (h.Length < 10 || Encoding.Latin1.GetString(h[..3]) != magic || h[3] is < 2 or > 4 || (h[6] | h[7] | h[8] | h[9]) >= 128) return 0;
            return 10 + (h[6] << 21 | h[7] << 14 | h[8] << 7 | h[9]) + (h[3] == 4 && (h[5] & 0x10) != 0 ? 10 : 0);
        }
        public static Id3 Parse(byte[] b, string magic)
        {
            var t = new Id3 { Magic = magic, Version = b[3], Length = b.Length, _flags = b[5] }; var end = SizeOf(b, magic); if (end == 0 || end > b.Length) throw new InvalidDataException("Damaged ID3 tag");
            if (t.Version == 4 && (t._flags & 0x10) != 0) end -= 10;
            var body = b[10..end];
            // Before 2.4 "unsynchronisation" covers the whole tag; undo it and store the tag plain.
            if (t.Version < 4 && (t._flags & 0x80) != 0) body = Sync(body);
            if (t.Version == 2 && (t._flags & 0x40) != 0) throw new InvalidDataException("Compressed ID3 tag");
            var p = 0;
            if (t.Version > 2 && (t._flags & 0x40) != 0) { if (body.Length < 4) throw new InvalidDataException("Damaged ID3 tag"); p = (int)(t.Version == 4 ? Safe(body, 0) : U32(body, 0) + 4); }
            if (Walk(body, p, t.Version, true) is { } f1) t.Frames = f1;
            else
            {
                t.Frames = Walk(body, p, t.Version, false) ?? throw new InvalidDataException("Damaged ID3 tag");
                // One tag must not mix both kinds of size.
                if (t.Version == 4) foreach (var f in t.Frames) Safe(f.Raw.Length - f.Head).CopyTo(f.Raw, 4);
            }
            // In 2.4 it is a property of each frame, which some writers only announce in the header.
            if (t.Version == 4 && (t._flags & 0x80) != 0) foreach (var f in t.Frames) f.Raw[9] |= 2;
            return t;
        }
        static byte[] Safe(int n) => [(byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127)];
        static uint Safe(ReadOnlySpan<byte> b, int at) => (uint)(b[at] << 21 | b[at + 1] << 14 | b[at + 2] << 7 | b[at + 3]);
        /// <summary>Some programs write plain sizes in 2.4 tags; the caller tries both.</summary>
        static List<(string, byte[], int)>? Walk(byte[] b, int p, int version, bool strict)
        {
            var r = new List<(string, byte[], int)>(); int idLen = version == 2 ? 3 : 4, head = version == 2 ? 6 : 10;
            while (p < b.Length)
            {
                if (b[p] == 0) return r; // padding
                if (p + head > b.Length) return null;
                for (var i = 0; i < idLen; i++) if (!(b[p + i] is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or (byte)' ')) return null;
                if (version == 4 && strict && (b[p + 4] | b[p + 5] | b[p + 6] | b[p + 7]) >= 128) return null;
                long n = version == 2 ? b[p + 3] << 16 | b[p + 4] << 8 | b[p + 5] : version == 4 && strict ? Safe(b, p + 4) : U32(b, p + 4);
                if (p + head + n > b.Length) return null;
                r.Add((Encoding.Latin1.GetString(b, p, idLen), b[p..(p + head + (int)n)], head)); p += head + (int)n;
            }
            return r;
        }
        static byte[] Sync(ReadOnlySpan<byte> b) { var r = new List<byte>(b.Length); for (var i = 0; i < b.Length; i++) { r.Add(b[i]); if (b[i] == 0xFF && i + 1 < b.Length && b[i + 1] == 0) i++; } return [.. r]; }

        /// <summary>The object of a GEOB frame described as USR_SMFMF.</summary>
        byte[]? Object((string Id, byte[] Raw, int Head) f)
        {
            if (f.Id is not ("GEOB" or "GEO")) return null;
            var d = f.Raw[f.Head..];
            if (Version == 4) { if ((f.Raw[9] & 0x0C) != 0) return null; if ((f.Raw[9] & 2) != 0) d = Sync(d); if ((f.Raw[9] & 1) != 0 && d.Length > 4) d = d[4..]; }
            else if (Version == 3 && (f.Raw[9] & 0xC0) != 0) return null;
            if (d.Length < 4 || d[0] > 3) return null;
            var wide = d[0] is 1 or 2; var p = Array.IndexOf(d, (byte)0, 1) + 1; if (p == 0) return null; // MIME, always Latin-1
            string? Text()
            {
                var a = p; if (!wide) { while (p < d.Length && d[p] != 0) p++; if (p >= d.Length) return null; return Encoding.Latin1.GetString(d, a, p++ - a); }
                while (p + 1 < d.Length && (d[p] | d[p + 1]) != 0) p += 2;
                if (p + 1 >= d.Length) return null; p += 2;
                var be = d[0] == 2; if (p - 2 - a >= 2 && d[a] == 0xFE && d[a + 1] == 0xFF) { be = true; a += 2; } else if (p - 2 - a >= 2 && d[a] == 0xFF && d[a + 1] == 0xFE) { be = false; a += 2; }
                return (be ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(d, a, p - 2 - a);
            }
            return Text() != null /* file name */ && Text() == "USR_SMFMF" ? d[p..] : null;
        }
        public byte[]? Data => Frames.Select(Object).FirstOrDefault(d => d != null);

        public byte[] Build(byte[]? data)
        {
            var had = Data != null; Frames.RemoveAll(f => Object(f) != null);
            if (data != null)
            {
                byte[] body = [0, .. "application/SMFMF\0\0USR_SMFMF\0"u8, .. data]; var n = body.Length;
                byte[] head = Version switch
                {
                    2 => [.. "GEO"u8, (byte)(n >> 16), (byte)(n >> 8), (byte)n],
                    4 => [.. "GEOB"u8, .. Safe(n), 0, 0],
                    _ => [.. "GEOB"u8, .. U32(n), 0, 0]
                };
                Frames.Add((Version == 2 ? "GEO" : "GEOB", [.. head, .. body], head.Length));
            }
            // Padding absorbs the change if it can; otherwise the original's amount is added.
            var used = Frames.Sum(f => f.Raw.Length); var size = Length >= 10 + used && (had || data != null) ? Length - 10 : used + 0xFF6;
            var o = new byte[10 + size]; Encoding.Latin1.GetBytes(Magic, o); o[3] = (byte)Version; o[5] = (byte)(_flags & 0x20); // no extended header, footer or unsynchronisation
            for (var i = 0; i < 4; i++) o[6 + i] = (byte)(size >> 21 - 7 * i & 127);
            var p = 10; foreach (var f in Frames) { f.Raw.CopyTo(o, p); p += f.Raw.Length; }
            return o;
        }
    }

    static Spot Leading(Stream s, string magic)
    {
        var n = Id3.SizeOf(s.Length < 10 ? [] : Bytes(s, 0, 10), magic); if (n == 0 && magic == "ea3") throw new InvalidDataException("No ea3 tag");
        var t = n == 0 ? new Id3() : Id3.Parse(Bytes(s, 0, n), magic); return new(t.Data, d => [new(0, n, t.Build(d))]);
    }

    static Spot Dsf(Stream s)
    {
        var h = Bytes(s, 0, 28); if (Id(h) != "DSD ") throw new InvalidDataException("Not DSF");
        var at = BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(20)); var n = 0;
        if (at == 0) at = s.Length; else { n = Id3.SizeOf(Bytes(s, at, 10), "ID3"); if (n == 0) throw new InvalidDataException("Damaged DSF tag"); }
        var t = n == 0 ? new Id3() : Id3.Parse(Bytes(s, at, n), "ID3");
        return new(t.Data, d => { var b = t.Build(d); return [new(12, 16, [.. U64L(s.Length - n + b.Length), .. U64L(at)]), new(at, n, b)]; });
    }

    static Spot Aiff(Stream s)
    {
        var h = Bytes(s, 0, 12); if (Id(h) != "FORM" || Id(h, 8) is not ("AIFF" or "AIFC")) throw new InvalidDataException("Not AIFF");
        long p = 12, end = Math.Min(s.Length, 8 + (long)U32(h, 4)), at = -1, size = 0;
        // TagLib appends the tag without counting it in the FORM size; take it from there too.
        while (p + 8 <= (p < end ? end : s.Length)) { var c = Bytes(s, p, 8); if (p >= end && Id(c) != "ID3 ") break; size = U32(c, 4); if (Id(c) is "ID3 ") { at = p; break; } p += 8 + size + (size & 1); }
        var old = at < 0 ? 0 : Math.Min(8 + size + (size & 1), s.Length - at); var b = at < 0 ? [] : Bytes(s, at + 8, Math.Min(size, s.Length - at - 8));
        var t = Id3.SizeOf(b, "ID3") == 0 ? new Id3() : Id3.Parse(b[..Id3.SizeOf(b, "ID3")], "ID3");
        return new(t.Data, d =>
        {
            var n = t.Build(d); var odd = (end & 1) == 1 && at < 0 ? new byte[1] : []; byte[] chunk = [.. odd, .. "ID3 "u8, .. U32(n.Length), .. n, .. new byte[n.Length & 1]];
            return [new(4, 4, U32((at >= end ? at - 8 : at < 0 ? end - 8 : U32(h, 4) - old) + chunk.Length)), new(at < 0 ? end : at, old, chunk)];
        });
    }

    // ---- FLAC ----

    static Spot Flac(Stream s)
    {
        long p = Id3.SizeOf(Bytes(s, 0, 10), "ID3"); if (Id(Bytes(s, p, 4)) != "fLaC") throw new InvalidDataException("Not FLAC");
        p += 4; long at = -1, lastAt = 0, lastEnd = 0; int old = 0, lastType = 0; byte[]? data = null; bool isLast = false, end = false;
        while (!end)
        {
            var h = Bytes(s, p, 4); int type = h[0] & 127, n = h[1] << 16 | h[2] << 8 | h[3]; end = h[0] >> 7 == 1;
            if (at < 0 && type == 2 && n >= 4 && Id(Bytes(s, p + 4, 4)) == "SMFM") { at = p; old = 4 + n; data = Bytes(s, p + 8, n - 4); isLast = end; }
            (lastAt, lastType) = (p, type); p += 4 + n; lastEnd = p;
        }
        byte[] Block(byte[] d, bool last) { var n = d.Length + 4; if (n >= 1 << 24) throw new NotSupportedException("Too large for FLAC"); return [(byte)(2 | (last ? 128 : 0)), (byte)(n >> 16), (byte)(n >> 8), (byte)n, .. "SMFM"u8, .. d]; }
        return new(data, d =>
        {
            if (at >= 0 && d != null) return [new(at, old, Block(d, isLast))];
            // Without room for a flag change elsewhere, an emptied last block stays as padding of length 0.
            if (at >= 0) return [new(at, old, isLast ? [129, 0, 0, 0] : [])];
            if (lastType == 1) return [new(lastAt, 0, Block(d!, false))];
            return [new(lastAt, 1, [(byte)lastType]), new(lastEnd, 0, Block(d!, true))];
        });
    }

    // ---- WMA ----

    static readonly byte[] AsfHeader = new Guid("75B22630-668E-11CF-A6D9-00AA0062CE6C").ToByteArray(), AsfExtension = new Guid("5FBF03B5-A92E-11CF-8EE3-00C00C205365").ToByteArray(),
        AsfLibrary = new Guid("44231C94-9498-49D1-A141-1D134E457054").ToByteArray(), AsfFile = new Guid("8CABDCA1-A947-11CF-8EE4-00C00C205365").ToByteArray();
    static readonly byte[] SmfmfName = Encoding.Unicode.GetBytes("SMFMF\0");

    static IEnumerable<(int At, int Size)> AsfObjects(byte[] b, int p, int end)
    {
        while (p + 24 <= end) { var n = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(p + 16)); if (n < 24 || n > end - p) throw new InvalidDataException("Damaged WMA header"); yield return (p, (int)n); p += (int)n; }
    }

    static Spot Asf(Stream s)
    {
        var top = Bytes(s, 0, 30); if (!top.AsSpan(0, 16).SequenceEqual(AsfHeader)) throw new InvalidDataException("Not WMA");
        var b = Bytes(s, 0, BinaryPrimitives.ReadInt64LittleEndian(top.AsSpan(16))); var objects = AsfObjects(b, 30, b.Length).ToList();
        (int At, int Size) Find(IEnumerable<(int At, int Size)> l, byte[] id) => l.FirstOrDefault(o => b.AsSpan(o.At, 16).SequenceEqual(id));
        var ext = Find(objects, AsfExtension); if (ext.Size is > 0 and < 46) throw new InvalidDataException("Damaged WMA header");
        var lib = ext.Size == 0 ? default : Find(AsfObjects(b, ext.At + 46, ext.At + ext.Size), AsfLibrary);
        var records = new List<byte[]>(); byte[]? data = null;
        if (lib.Size > 0)
            for (int p = lib.At + 26, n = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(lib.At + 24)), end = lib.At + lib.Size; n > 0; n--)
            {
                if (p + 12 > end) throw new InvalidDataException("Damaged WMA header");
                int name = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p + 4)); long len = 12L + name + BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p + 8)); if (p + len > end) throw new InvalidDataException("Damaged WMA header");
                var r = b[p..(p + (int)len)]; p += (int)len;
                if (r.AsSpan(12, name).SequenceEqual(SmfmfName)) data ??= r[(12 + name)..]; else records.Add(r);
            }
        return new(data, d =>
        {
            if (d != null) { var h = new byte[12]; h[4] = 12; h[6] = 1; BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(8), d.Length); records.Add([.. h, .. SmfmfName, .. d]); }
            var body = records.SelectMany(r => r).ToArray(); byte[] library = [.. AsfLibrary, .. U64L(26 + body.Length), (byte)records.Count, (byte)(records.Count >> 8), .. body];
            var file = Find(objects, AsfFile); var delta = 0; var o = new List<Patch>();
            if (ext.Size == 0)
            {
                byte[] x = [.. AsfExtension, .. U64L(46 + library.Length), .. new Guid("ABD3D211-A9BA-11CF-8EE6-00C00C205365").ToByteArray(), 6, 0, .. U64L(library.Length)[..4], .. library]; delta = x.Length;
                o.Add(new(24, 4, U64L(BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(24)) + 1)[..4])); o.Add(new(b.Length, 0, x));
            }
            else
            {
                delta = library.Length - lib.Size; o.Add(new(ext.At + 16, 8, U64L(ext.Size + delta))); o.Add(new(ext.At + 42, 4, U64L(ext.Size - 46 + delta)[..4]));
                o.Add(new(lib.Size > 0 ? lib.At : ext.At + ext.Size, lib.Size, library));
            }
            o.Add(new(16, 8, U64L(b.Length + (long)delta)));
            if (file.Size >= 48 && BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(file.At + 40)) == s.Length) o.Add(new(file.At + 40, 8, U64L(s.Length + delta)));
            return o;
        });
    }

    // ---- MP4 ----

    readonly record struct Box(string Id, long At, int Head, long Size) { public long Body => At + Head; public long End => At + Size; }

    static IEnumerable<Box> Boxes(Stream s, long p, long end)
    {
        while (p + 8 <= end)
        {
            var h = Bytes(s, p, Math.Min(16, end - p)); long n = U32(h, 0); var head = 8;
            if (n == 1 && h.Length == 16) { n = BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(8)); head = 16; } else if (n == 0) n = end - p;
            if (n < head || n > end - p) throw new InvalidDataException("Damaged MP4 structure");
            yield return new(Id(h, 4), p, head, n); p += n;
        }
    }

    static Spot Mp4(Stream s)
    {
        var top = Boxes(s, 0, s.Length).ToList(); var moov = top.FirstOrDefault(b => b.Id == "moov"); if (moov.Size == 0) throw new InvalidDataException("Not MP4");
        var meta = Boxes(s, moov.Body, moov.End).FirstOrDefault(b => b.Id == "meta"); var foreign = false; Box id32 = default; var t = new Id3(); var n = 0;
        if (meta.Size > 0)
            foreach (var b in Boxes(s, meta.Body + 4, meta.End))
            {
                if (b.Id == "hdlr") foreign = b.Size < b.Head + 12 || Id(Bytes(s, b.Body + 8, 4)) != "ID32";
                if (b.Id != "ID32" || b.Size < b.Head + 16) continue;
                var x = Bytes(s, b.Body + 6, b.Size - b.Head - 6); var len = Id3.SizeOf(x, "ID3"); if (len == 0 || len > x.Length) continue;
                var y = Id3.Parse(x[..len], "ID3"); if (id32.Size > 0 && y.Data == null) continue; (id32, t, n) = (b, y, len); if (t.Data != null) break;
            }
        return new(t.Data, d =>
        {
            if (foreign) throw new NotSupportedException("The file has another kind of metadata where SMFMF belongs");
            if (top.Any(b => b.Id == "moof")) throw new NotSupportedException("Fragmented MP4");
            var tag = t.Build(d); static byte[] Wrap(string id, params byte[][] parts) { var body = parts.SelectMany(x => x).ToArray(); return [.. U32(8 + body.Length), .. Encoding.Latin1.GetBytes(id), .. body]; }
            var box = Wrap("ID32", new byte[4], id32.Size > 0 ? Bytes(s, id32.Body + 4, 2) : [0x15, 0xC7], tag);
            var o = new List<Patch>(); long delta;
            if (id32.Size > 0) { delta = box.Length - id32.Size; o.Add(new(id32.At, id32.Size, box)); Grow(meta); }
            else if (meta.Size > 0) { delta = box.Length; o.Add(new(meta.End, 0, box)); Grow(meta); }
            else { var x = Wrap("meta", new byte[4], Wrap("hdlr", new byte[8], "ID32"u8.ToArray(), new byte[13]), box); delta = x.Length; o.Add(new(moov.End, 0, x)); }
            Grow(moov);
            if (delta != 0) foreach (var table in Tables(s, moov)) Shift(table);
            return o;

            void Grow(Box b) => o.Add(b.Head == 16 ? new(b.At + 8, 8, U64(b.Size + delta)) : new(b.At, 4, U32(b.Size + delta)));
            // Sample positions are absolute: those behind the header move with it.
            void Shift(Box b)
            {
                var x = Bytes(s, b.Body, b.Size - b.Head); var w = b.Id == "co64" ? 8 : 4; var c = U32(x, 4); if (8 + c * (long)w > x.Length) throw new InvalidDataException("Damaged MP4 structure");
                for (int i = 0, p = 8; i < c; i++, p += w)
                {
                    var v = w == 8 ? BinaryPrimitives.ReadInt64BigEndian(x.AsSpan(p)) : U32(x, p); if (v < moov.End) continue;
                    if (w == 8) BinaryPrimitives.WriteInt64BigEndian(x.AsSpan(p), v + delta); else U32(v + delta).CopyTo(x, p);
                }
                o.Add(new(b.Body, x.Length, x));
            }
        });
        static byte[] U64(long v) { var b = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); return b; }
        static IEnumerable<Box> Tables(Stream s, Box b) => Boxes(s, b.Body, b.End).ToList().SelectMany(c => c.Id is "stco" or "co64" ? [c] : c.Id is "trak" or "mdia" or "minf" or "stbl" ? Tables(s, c) : []);
    }
}
