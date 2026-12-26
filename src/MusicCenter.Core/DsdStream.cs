using System.Buffers.Binary;
using System.Text;
namespace MusicCenter.Core;

public enum DsdMode { Auto, Native, Dop, Pcm }
public enum DsdTransport { Pcm, Dop, Native }

/// <summary>
/// Reads raw 1-bit DSD bytes (MSB-first per byte) from uncompressed .dsf and .dff (DSDIFF) files.
/// </summary>
public sealed class DsdStream : IDisposable
{
    static readonly byte[] BitRev = CreateBitRev();
    static byte[] CreateBitRev()
    {
        var t = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            int b = i, r = 0;
            for (var k = 0; k < 8; k++) { r = (r << 1) | (b & 1); b >>= 1; }
            t[i] = (byte)r;
        }
        return t;
    }

    readonly FileStream _fs;
    readonly bool _isDsf;
    readonly long _dataOffset;
    readonly int _blockSize; // DSF block size per channel (typically 4096)
    readonly byte[] _scratch;
    long _bytePosPerCh;

    public int SampleRate { get; }
    public int Channels { get; }
    public long TotalBytesPerCh { get; }
    public double Duration => SampleRate > 0 ? TotalBytesPerCh * 8.0 / SampleRate : 0;

    DsdStream(FileStream fs, bool isDsf, int rate, int ch, long dataOffset, long totalBytesPerCh, int blockSize)
    {
        _fs = fs; _isDsf = isDsf; SampleRate = rate; Channels = ch;
        _dataOffset = dataOffset; TotalBytesPerCh = totalBytesPerCh; _blockSize = blockSize;
        _scratch = new byte[Math.Max(8192, blockSize * Math.Max(2, ch))];
        _fs.Position = _dataOffset;
    }

    public static DsdStream? TryOpen(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".dsf" or ".dff")) return null;
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        try
        {
            var res = ext == ".dsf" ? OpenDsf(fs) : OpenDff(fs);
            if (res == null) fs.Dispose();
            return res;
        }
        catch { fs.Dispose(); return null; }
    }

    static DsdStream? OpenDsf(FileStream fs)
    {
        using var r = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "DSD ") return null;
        long dsdSize = r.ReadInt64();
        if (dsdSize < 28) return null;
        fs.Position = dsdSize;
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "fmt ") return null;
        long fmtSize = r.ReadInt64();
        int version = r.ReadInt32();
        int formatId = r.ReadInt32();
        if (version != 1 || formatId != 0) return null; // only raw DSD
        r.ReadInt32(); // channel type
        int ch = r.ReadInt32();
        int rate = r.ReadInt32();
        int bits = r.ReadInt32();
        long sampleCount = r.ReadInt64();
        int blockSize = r.ReadInt32();
        if (ch is < 1 or > 2 || rate <= 0 || bits != 1 || blockSize <= 0) return null;
        fs.Position = dsdSize + fmtSize;
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "data") return null;
        long dataChunkSize = r.ReadInt64();
        long dataOffset = fs.Position;
        long totalBytesPerCh = Math.Min((sampleCount + 7) / 8, Math.Max(0, dataChunkSize - 12) / ch);
        return new DsdStream(fs, true, rate, ch, dataOffset, totalBytesPerCh, blockSize);
    }

    static DsdStream? OpenDff(FileStream fs)
    {
        using var r = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
        static ulong U64(BinaryReader br) => BinaryPrimitives.ReadUInt64BigEndian(br.ReadBytes(8));
        static uint U32(BinaryReader br) => BinaryPrimitives.ReadUInt32BigEndian(br.ReadBytes(4));
        static ushort U16(BinaryReader br) => BinaryPrimitives.ReadUInt16BigEndian(br.ReadBytes(2));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "FRM8") return null;
        U64(r);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "DSD ") return null;

        int rate = 0, ch = 0; long dataOffset = 0, dataLen = 0; bool compressed = false;
        while (fs.Position + 12 <= fs.Length)
        {
            var id = Encoding.ASCII.GetString(r.ReadBytes(4));
            var len = (long)U64(r);
            var next = fs.Position + len + (len & 1);
            if (id == "PROP" && len >= 4 && Encoding.ASCII.GetString(r.ReadBytes(4)) == "SND ")
            {
                while (fs.Position + 12 <= next)
                {
                    var sid = Encoding.ASCII.GetString(r.ReadBytes(4));
                    var slen = (long)U64(r);
                    var snext = fs.Position + slen + (slen & 1);
                    if (sid == "FS  " && slen >= 4) rate = (int)U32(r);
                    else if (sid == "CHNL" && slen >= 2) ch = U16(r);
                    else if (sid == "CMPR" && slen >= 4) compressed = Encoding.ASCII.GetString(r.ReadBytes(4)) != "DSD ";
                    fs.Position = snext;
                }
            }
            else if (id == "DSD ")
            {
                dataOffset = fs.Position;
                dataLen = len;
                break;
            }
            fs.Position = next;
        }
        if (compressed || ch is < 1 or > 2 || rate <= 0 || dataOffset == 0) return null;
        return new DsdStream(fs, false, rate, ch, dataOffset, dataLen / ch, 0);
    }

    /// <summary>
    /// Reads up to <paramref name="ch0"/>.Length DSD bytes per channel (MSB-first).
    /// Returns bytes per channel actually read.
    /// </summary>
    public int ReadMsbBytes(Span<byte> ch0, Span<byte> ch1)
    {
        int want = Math.Min(ch0.Length, ch1.Length);
        long avail = TotalBytesPerCh - _bytePosPerCh;
        if (want <= 0 || avail <= 0) return 0;
        if (want > avail) want = (int)avail;

        if (!_isDsf)
        {
            int totalBytes = want * Channels;
            var buf = totalBytes <= _scratch.Length ? _scratch.AsSpan(0, totalBytes) : new byte[totalBytes];
            int got = ReadExact(buf);
            int frames = got / Channels;
            if (Channels == 1)
            {
                buf[..frames].CopyTo(ch0);
                buf[..frames].CopyTo(ch1);
            }
            else
            {
                for (var i = 0; i < frames; i++)
                {
                    ch0[i] = buf[2 * i];
                    ch1[i] = buf[2 * i + 1];
                }
            }
            _bytePosPerCh += frames;
            return frames;
        }

        // DSF: blocks of _blockSize bytes per channel, LSB-first bits.
        int written = 0;
        while (written < want)
        {
            long blockIdx = _bytePosPerCh / _blockSize;
            int inBlock = (int)(_bytePosPerCh % _blockSize);
            int take = Math.Min(want - written, _blockSize - inBlock);
            long blockStart = _dataOffset + blockIdx * _blockSize * Channels;

            _fs.Position = blockStart + inBlock;
            var s0 = _scratch.AsSpan(0, take);
            int g0 = ReadExact(s0);
            if (g0 == 0) break;
            for (var i = 0; i < g0; i++) ch0[written + i] = BitRev[s0[i]];

            if (Channels == 1)
            {
                ch0.Slice(written, g0).CopyTo(ch1.Slice(written, g0));
            }
            else
            {
                _fs.Position = blockStart + _blockSize + inBlock;
                var s1 = _scratch.AsSpan(0, g0);
                int g1 = ReadExact(s1);
                int g = Math.Min(g0, g1);
                for (var i = 0; i < g; i++) ch1[written + i] = BitRev[s1[i]];
                g0 = g;
            }
            written += g0;
            _bytePosPerCh += g0;
            if (g0 < take) break;
        }
        return written;
    }

    int ReadExact(Span<byte> dst)
    {
        int total = 0;
        while (total < dst.Length)
        {
            int n = _fs.Read(dst[total..]);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    public void Seek(double seconds)
    {
        long target = Math.Clamp((long)(Math.Max(0, seconds) * SampleRate / 8.0), 0, TotalBytesPerCh);
        // Align to even byte boundary for DoP (2 bytes = 16 bits per DoP frame).
        _bytePosPerCh = target & ~1L;
        if (!_isDsf) _fs.Position = _dataOffset + _bytePosPerCh * Channels;
    }

    /// <summary>
    /// Packs MSB-first DSD bytes (2 bytes per channel per DoP frame) into IEEE 754 float32
    /// pre-compensated for SoundFlow's DeviceBufferHelper scaling (2147483647 for S32, 8388607 for S24),
    /// ensuring 0 bit errors in the 24-bit DoP word across all 131,072 patterns.
    /// </summary>
    public static int PackDopFloat(ReadOnlySpan<byte> ch0, ReadOnlySpan<byte> ch1, Span<float> outInterleaved, ref byte marker, bool isS24 = false)
    {
        int frames = Math.Min(Math.Min(ch0.Length, ch1.Length) / 2, outInterleaved.Length / 2);
        const double inv = 1.0 / 8388607.0;
        for (var i = 0; i < frames; i++)
        {
            int m = marker << 16;
            int s0 = m | (ch0[2 * i] << 8) | ch0[2 * i + 1];
            int s1 = m | (ch1[2 * i] << 8) | ch1[2 * i + 1];
            if ((s0 & 0x00800000) != 0) s0 |= unchecked((int)0xFF000000);
            if ((s1 & 0x00800000) != 0) s1 |= unchecked((int)0xFF000000);
            double a0 = isS24 && s0 < 0 ? -0.5 : 0.5;
            double a1 = isS24 && s1 < 0 ? -0.5 : 0.5;
            outInterleaved[2 * i] = (float)((s0 + a0) * inv);
            outInterleaved[2 * i + 1] = (float)((s1 + a1) * inv);
            marker = marker == 0x05 ? (byte)0xFA : (byte)0x05;
        }
        return frames * 2;
    }

    /// <summary>Packs MSB-first DSD bytes directly into 32-bit signed DoP integers (bits 31..8) for ASIO.</summary>
    public static int PackDopInt32(ReadOnlySpan<byte> ch0, ReadOnlySpan<byte> ch1, Span<int> outInterleaved, ref byte marker)
    {
        int frames = Math.Min(Math.Min(ch0.Length, ch1.Length) / 2, outInterleaved.Length / 2);
        for (var i = 0; i < frames; i++)
        {
            int m = marker << 24;
            outInterleaved[2 * i] = m | (ch0[2 * i] << 16) | (ch0[2 * i + 1] << 8);
            outInterleaved[2 * i + 1] = m | (ch1[2 * i] << 16) | (ch1[2 * i + 1] << 8);
            marker = marker == 0x05 ? (byte)0xFA : (byte)0x05;
        }
        return frames * 2;
    }

    public void Dispose() => _fs.Dispose();
}
