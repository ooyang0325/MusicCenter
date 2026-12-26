using System.Buffers.Binary;
using System.Security.Cryptography;
using SoundFlow.Codecs.FFMpeg;
using SoundFlow.Enums;
using SoundFlow.Structs;
namespace MusicCenter.Core;

public sealed record FlacMd5Result(bool IsFlac, bool HasMd5, bool Matched, string? StoredHex, string? ComputedHex, string? Error = null);

public static class FlacVerify
{
    static readonly FFmpegCodecFactory Factory = new();

    public static (int SampleRate, int Channels, int BitsPerSample, long TotalSamples, string? Md5Hex) ReadStreamInfo(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> hdr = stackalloc byte[42];
        if (fs.Read(hdr) < 42 || hdr[0] != (byte)'f' || hdr[1] != (byte)'L' || hdr[2] != (byte)'a' || hdr[3] != (byte)'C')
            return (0, 0, 0, 0, null);
        if ((hdr[4] & 0x7F) != 0) return (0, 0, 0, 0, null); // block 0 must be STREAMINFO
        // Bytes 8..41 are the 34-byte STREAMINFO payload; bytes 18..33 within STREAMINFO (file 26..41) are MD5.
        uint srChBps = BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(18, 4));
        int sr = (int)(srChBps >> 12);
        int ch = (int)((srChBps >> 9) & 0x7) + 1;
        int bps = (int)((srChBps >> 4) & 0x1F) + 1;
        long total = ((long)(srChBps & 0xF) << 32) | BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(22, 4));
        var md5 = hdr.Slice(26, 16);
        bool allZero = true;
        foreach (var b in md5) if (b != 0) { allZero = false; break; }
        return (sr, ch, bps, total, allZero ? null : Convert.ToHexStringLower(md5));
    }

    public static FlacMd5Result Verify(string path, CancellationToken ct = default)
    {
        if (!Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            return new(false, false, false, null, null);
        try
        {
            var (sr, ch, bps, _, stored) = ReadStreamInfo(path);
            if (sr <= 0 || ch <= 0 || bps <= 0)
                return new(true, false, false, null, null, "Invalid FLAC STREAMINFO");
            if (stored == null)
                return new(true, false, false, null, null);

            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17);
            using var dec = Factory.TryCreateDecoder(s, out _, new AudioFormat { Channels = ch, SampleRate = sr, Format = SampleFormat.F32 });
            if (dec == null) return new(true, true, false, stored, null, "Failed to open FLAC decoder");

            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var fbuf = new float[8192 * ch];
            int bytesPerSample = (bps + 7) / 8;
            var bbuf = new byte[fbuf.Length * bytesPerSample];
            double scale = 1L << (bps - 1);
            long minVal = -(1L << (bps - 1));
            long maxVal = (1L << (bps - 1)) - 1;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int got = dec.Decode(fbuf);
                if (got <= 0) break;
                int outOff = 0;
                for (var i = 0; i < got; i++)
                {
                    long v = Math.Clamp((long)Math.Round(fbuf[i] * scale), minVal, maxVal);
                    for (var b = 0; b < bytesPerSample; b++)
                        bbuf[outOff++] = (byte)(v >> (8 * b));
                }
                md5.AppendData(bbuf, 0, outOff);
            }
            string computed = Convert.ToHexStringLower(md5.GetHashAndReset());
            return new(true, true, string.Equals(stored, computed, StringComparison.OrdinalIgnoreCase), stored, computed);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return new(true, false, false, null, null, e.Message); }
    }
}
