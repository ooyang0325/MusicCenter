using System.Buffers.Binary;
using System.Text;
namespace MusicCenter.Core;

public sealed record SmfmfBlock(string Id, byte[] Data, string Owner = "STAE", string Creator = "MMLW", ushort Version = Smfmf.Version)
{
    /// <summary>The two bytes before the version; always 1, 0 so far.</summary>
    public ushort Format { get; init; } = 0x100;
}

/// <summary>SMFMF, the big-endian block format Walkman players read their 12 TONE ANALYSIS (SensMe) data from.</summary>
public static class Smfmf
{
    public const ushort Version = 0x8000;
    static readonly string[] Required = ["GBPM", "STBF", "STSA", "STMO", "STHF", "STMM"];

    /// <summary>Empty if the data is damaged; up to 19 trailing bytes are ignored.</summary>
    public static IReadOnlyList<SmfmfBlock> Read(ReadOnlySpan<byte> b)
    {
        var r = new List<SmfmfBlock>();
        while (b.Length >= 20)
        {
            var n = BinaryPrimitives.ReadUInt32BigEndian(b[16..]); if (n > b.Length - 20) return [];
            string S(int at, ReadOnlySpan<byte> x) => Encoding.Latin1.GetString(x.Slice(at, 4));
            r.Add(new(S(0, b), b.Slice(20, (int)n).ToArray(), S(4, b), S(8, b), BinaryPrimitives.ReadUInt16BigEndian(b[14..])) { Format = BinaryPrimitives.ReadUInt16BigEndian(b[12..]) });
            b = b[(20 + (int)n)..];
        }
        return r;
    }

    public static byte[] Write(IEnumerable<SmfmfBlock> blocks)
    {
        var m = new MemoryStream(); Span<byte> h = stackalloc byte[20];
        foreach (var b in blocks)
        {
            Encoding.Latin1.GetBytes(b.Id + b.Owner + b.Creator, h); BinaryPrimitives.WriteUInt16BigEndian(h[12..], b.Format); BinaryPrimitives.WriteUInt16BigEndian(h[14..], b.Version);
            BinaryPrimitives.WriteInt32BigEndian(h[16..], b.Data.Length); m.Write(h); m.Write(b.Data);
        }
        return m.ToArray();
    }

    public static bool HasTone(ReadOnlySpan<byte> data) => Read(data).Any(b => b.Id == "STBF");

    /// <summary>True if the track should be analysed again: data missing, damaged or of an older version. A track found too short is final.</summary>
    public static bool IsUpdatable(ReadOnlySpan<byte> data)
    {
        var all = Read(data); if (all.Count == 0) return true;
        var mine = all.Where(b => Required.Contains(b.Id) && (b.Id == "STBF" || b.Owner == "STAE")).ToList();
        if (mine.Any(b => b.Version < Version)) return true;
        // Of several, the last STBF counts. The original looks only at the low byte of the size.
        if (mine.LastOrDefault(b => b.Id == "STBF" && (b.Data.Length & 255) == 36) is { } bf && bf.Data.Take(36).All(x => x == 255)) return false;
        return Required.Any(id => !mine.Exists(b => b.Id == id));
    }

    /// <summary>Block by block the higher version wins, the first file on a tie. Fails if either side is unreadable.</summary>
    public static byte[] Merge(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var a = Read(first).ToList(); var b = Read(second); var n = a.Count; if (a.Count == 0 || b.Count == 0) throw new InvalidDataException("Not SMFMF data");
        foreach (var x in b)
        {
            var i = a.FindIndex(0, n, y => y.Id == x.Id); // not among blocks added here: repeated ones are all kept
            if (i < 0 || a[i].Owner != x.Owner && x.Id != "STBF") a.Add(x); else if (x.Version > a[i].Version) a[i] = x;
        }
        return Write(a);
    }

    /// <summary>A new analysis plus the blocks of others (lyrics, for example) that the file already had.</summary>
    public static byte[] Replace(ReadOnlySpan<byte> old, ReadOnlySpan<byte> fresh)
    {
        var a = Read(fresh); var keys = a.Select(b => (b.Id, b.Owner, b.Version)).ToHashSet();
        return Write([.. a, .. Read(old).Where(b => !keys.Contains((b.Id, b.Owner, b.Version)))]);
    }

    /// <summary>Only the 12 TONE ANALYSIS blocks, for older players that take nothing else.</summary>
    public static byte[] ToneOnly(ReadOnlySpan<byte> data) => Write(Read(data).Where(b => b.Id is "GBPM" or "GVNM" or "STBF" or "STSA" or "STMO" or "STHF" or "STNM" or "STMM"));
}
