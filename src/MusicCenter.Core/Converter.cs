using System.Diagnostics;
using SoundFlow.Codecs.FFMpeg;
using SoundFlow.Enums;
using SoundFlow.Structs;
namespace MusicCenter.Core;

public enum TargetFormat { Flac, Wav, Mp3, Aac }

/// <summary>
/// FLAC, WAV and 128 kbps MP3 use the bundled codec. AAC, and MP3 at other bit rates,
/// use what the system has: afconvert on macOS, or ffmpeg when installed.
/// </summary>
public static class Converter
{
    public const int BuiltInMp3Bitrate = 128;
    static readonly Lazy<string?> Ffmpeg = new(() => Which("ffmpeg"));
    static readonly Lazy<string?> Afconvert = new(() => File.Exists("/usr/bin/afconvert") ? "/usr/bin/afconvert" : null);

    static string? Which(string exe)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"]);
        foreach (var d in dirs) if (d.Length > 0) foreach (var n in new[] { exe, exe + ".exe" }) { var p = Path.Combine(d, n); if (File.Exists(p)) return p; }
        return null;
    }

    public static bool CanEncode(TargetFormat f, int bitrate) => f switch
    {
        TargetFormat.Flac or TargetFormat.Wav => true,
        TargetFormat.Mp3 => bitrate == BuiltInMp3Bitrate || Ffmpeg.Value != null,
        _ => Afconvert.Value != null || Ffmpeg.Value != null
    };
    public static string Extension(TargetFormat f) => f switch { TargetFormat.Flac => ".flac", TargetFormat.Wav => ".wav", TargetFormat.Mp3 => ".mp3", _ => ".m4a" };

    public static void Convert(Track t, string dest, TargetFormat f, int bitrate, CoverCache? covers = null, CancellationToken ct = default, ToneStore? tone = null, DseeUltimatePipeline? dsee = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = Path.Combine(Path.GetDirectoryName(dest)!, "." + Guid.NewGuid().ToString("N") + Extension(f));
        var wav = tmp + ".wav";
        try
        {
            var lossy = f is TargetFormat.Mp3 or TargetFormat.Aac;
            if (dsee != null && !lossy)
            {
                WriteWithDsee(t.Path, tmp, f == TargetFormat.Flac, dsee, ct);
            }
            else
            {
                var rate = lossy ? 48000 : AudioSource.MaxRate;
                var external = lossy && !(f == TargetFormat.Mp3 && bitrate == BuiltInMp3Bitrate);
                if (external)
                {
                    if (!CanEncode(f, bitrate)) throw new NotSupportedException("No encoder for this format on this system");
                    WriteWav(t.Path, wav, rate, 16, ct); RunExternal(wav, tmp, f, bitrate, ct);
                }
                else if (f == TargetFormat.Mp3) EncodeMp3(t.Path, tmp, rate, ct);
                else if (f == TargetFormat.Flac) WriteFlac(t.Path, tmp, t.IsHiRes ? 24 : 16, ct);
                else WriteWav(t.Path, tmp, rate, t.IsHiRes ? 24 : 16, ct);
            }
            ct.ThrowIfCancellationRequested();
            byte[]? pic = null; if (covers?.PathOf(t.Cover) is { } cp && File.Exists(cp)) pic = File.ReadAllBytes(cp);
            Tags.Write(tmp, new TagEdit
            {
                Title = t.DisplayTitle, Artist = t.Artist, AlbumArtist = t.AlbumArtist, Album = t.Album, Genre = t.Genre, Composer = t.Composer,
                Year = t.Year, TrackNo = t.TrackNo, TrackCount = t.TrackCount, DiscNo = t.DiscNo, DiscCount = t.DiscCount, Cover = pic
            });
            // The song is the same, so its 12 TONE ANALYSIS data goes along.
            if (tone != null && SmfmfTag.CanWrite(tmp) && tone.Find(t) is { } smfmf) SmfmfTag.Write(tmp, smfmf);
            File.Move(tmp, dest, true);
        }
        finally { foreach (var x in new[] { tmp, wav }) if (File.Exists(x)) File.Delete(x); }
    }

    static void EncodeMp3(string src, string dst, int maxRate, CancellationToken ct)
    {
        using var a = AudioSource.Open(src, null, maxRate); using var o = File.Create(dst);
        using var e = new FFmpegCodecFactory().CreateEncoder(o, "mp3", new AudioFormat { Channels = 2, SampleRate = a.Rate, Format = SampleFormat.F32 })
            ?? throw new InvalidDataException("No mp3 encoder");
        var b = new float[16384]; long n = 0; int g;
        while ((g = a.Read(b)) > 0) { ct.ThrowIfCancellationRequested(); e.Encode(b.AsSpan(0, g)); n += g; }
        if (n == 0) throw new InvalidDataException("No audio decoded");
    }

    static void WriteWithDsee(string src, string dst, bool flac, DseeUltimatePipeline dsee, CancellationToken ct)
    {
        using var a = AudioSource.Open(src);
        var all = new List<float>();
        var b = new float[16384]; int g;
        while ((g = a.Read(b)) > 0) { ct.ThrowIfCancellationRequested(); all.AddRange(b.AsSpan(0, g)); }
        if (all.Count == 0) throw new InvalidDataException("No audio decoded");

        var pcm = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(all);
        float[] pcm48;
        if (a.Rate == 48_000) pcm48 = pcm.ToArray();
        else
        {
            int inFrames = pcm.Length / 2;
            int outFrames = (int)Math.Round(inFrames * 48_000.0 / a.Rate);
            pcm48 = new float[outFrames * 2];
            double step = (double)a.Rate / 48_000.0;
            for (var i = 0; i < outFrames; i++)
            {
                double pos = i * step;
                int i0 = Math.Min((int)pos, inFrames - 1), i1 = Math.Min(i0 + 1, inFrames - 1);
                float frac = (float)(pos - i0);
                pcm48[2 * i] = pcm[2 * i0] + (pcm[2 * i1] - pcm[2 * i0]) * frac;
                pcm48[2 * i + 1] = pcm[2 * i0 + 1] + (pcm[2 * i1 + 1] - pcm[2 * i0 + 1]) * frac;
            }
        }

        var up = dsee.ProcessInterleaved48k(pcm48);
        using var o = new BufferedStream(File.Create(dst), 1 << 17);
        if (flac)
        {
            using var w = new FlacWriter(o, dsee.OutputRate, 24);
            w.Write(up);
        }
        else
        {
            var w = new BinaryWriter(o); int ba = 3 * 2;
            w.Write("RIFF"u8); w.Write(0); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(dsee.OutputRate); w.Write(dsee.OutputRate * ba); w.Write((short)ba); w.Write((short)24); w.Write("data"u8); w.Write(0);
            float max = 1 << 23;
            for (var i = 0; i < up.Length; i++) { var v = (int)Math.Clamp(Math.Round((double)up[i] * max), -max, max - 1); w.Write((byte)v); w.Write((byte)(v >> 8)); w.Write((byte)(v >> 16)); }
            long bytes = up.Length * 3L; w.Flush(); o.Position = 4; w.Write((int)(36 + bytes)); o.Position = 40; w.Write((int)bytes);
        }
    }

    static void WriteFlac(string src, string dst, int bits, CancellationToken ct)
    {
        using var a = AudioSource.Open(src); using var o = new BufferedStream(File.Create(dst), 1 << 17); using var w = new FlacWriter(o, a.Rate, bits);
        var b = new float[16384]; long n = 0; int g;
        while ((g = a.Read(b)) > 0) { ct.ThrowIfCancellationRequested(); w.Write(b.AsSpan(0, g)); n += g; }
        if (n == 0) throw new InvalidDataException("No audio decoded");
    }

    static void WriteWav(string src, string dst, int maxRate, int bits, CancellationToken ct)
    {
        using var a = AudioSource.Open(src, null, maxRate); var rate = a.Rate; using var o = new BufferedStream(File.Create(dst), 1 << 17);
        var w = new BinaryWriter(o); int ba = bits / 8 * 2;
        w.Write("RIFF"u8); w.Write(0); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * ba); w.Write((short)ba); w.Write((short)bits); w.Write("data"u8); w.Write(0);
        var b = new float[16384]; long n = 0; int g; float max = 1 << (bits - 1);
        while ((g = a.Read(b)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < g; i++) { var v = (int)Math.Clamp(Math.Round((double)b[i] * max), -max, max - 1); w.Write((byte)v); w.Write((byte)(v >> 8)); if (bits == 24) w.Write((byte)(v >> 16)); }
            n += g;
        }
        if (n == 0) throw new InvalidDataException("No audio decoded");
        var len = n * (bits / 8); if (len > uint.MaxValue - 100) throw new InvalidDataException("Too long for WAV");
        w.Flush(); o.Position = 4; w.Write((uint)(len + 36)); w.Flush(); o.Position = 40; w.Write((uint)len); w.Flush();
    }

    static void RunExternal(string wav, string dst, TargetFormat f, int kbps, CancellationToken ct)
    {
        var useAf = f == TargetFormat.Aac && Afconvert.Value != null;
        var psi = new ProcessStartInfo(useAf ? Afconvert.Value! : Ffmpeg.Value!) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        string[] args = useAf ? ["-f", "m4af", "-d", "aac", "-b", $"{kbps * 1000}", wav, dst]
            : ["-y", "-nostdin", "-loglevel", "error", "-i", wav, "-c:a", f == TargetFormat.Aac ? "aac" : "libmp3lame", "-b:a", $"{kbps}k", dst];
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = (Process.Start(psi) ?? throw new IOException("Cannot start " + psi.FileName)); var err = p.StandardError.ReadToEndAsync(ct);
        while (!p.WaitForExit(200)) if (ct.IsCancellationRequested) { p.Kill(true); p.WaitForExit(); ct.ThrowIfCancellationRequested(); }
        if (p.ExitCode != 0) throw new InvalidDataException(err.Result.Trim());
    }
}
