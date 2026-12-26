using SoundFlow.Codecs.FFMpeg;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Structs;
namespace MusicCenter.Core;

/// <summary>
/// A decoded file as the analyser's converter needs it: every channel at the file's own rate.
/// <see cref="AudioSource"/> mixes channels down and lowers high rates, which Music Center does not do before its analysis.
/// </summary>
sealed class ToneSource : IDisposable
{
    static readonly FFmpegCodecFactory Factory = new();
    readonly Input _in; readonly ISoundDecoder _dec; readonly bool _lossy;
    public int Rate { get; }
    public int Channels { get; }
    public bool EightBit { get; }
    public double Duration { get; }

    public ToneSource(string path)
    {
        _in = new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17));
        try
        {
            _dec = Factory.TryCreateDecoder(_in, out var f, new AudioFormat { Channels = 2, SampleRate = 48000, Format = SampleFormat.F32 }) ?? throw new InvalidDataException("Unsupported audio file: " + Path.GetFileName(path));
            (Rate, Channels, EightBit) = (f.SampleRate, _dec.Channels, _dec.SampleFormat == SampleFormat.U8);
            _lossy = _dec.SampleFormat == SampleFormat.F32 && Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".aif" or ".aiff" or ".aifc");
            if (Rate <= 0 || Channels <= 0) throw new InvalidDataException("Unsupported audio file: " + Path.GetFileName(path));
            Duration = Math.Max(0, (double)_dec.Length / Channels / Rate);
        }
        catch { Dispose(); throw; }
    }

    /// <summary>
    /// Samples written, 0 at the end. Damaged packets are left out, as in a player; a file that cannot be read any further throws,
    /// because the rest of the song is unknown then.
    /// </summary>
    public int Read(Span<float> o)
    {
        for (var tries = 0; ; tries++)
            try
            {
                var n = _dec.Decode(o[..(o.Length / Channels * Channels)]); if (n == 0 && _in.Error != null) throw new IOException(_in.Error.Message, _in.Error);
                // Music Center's MP3 and AAC decoders deliver 16 bits, rounded to the nearest.
                if (_lossy) foreach (ref var v in o[..n]) v = Math.Clamp(MathF.Round(v * 32768), -32768, 32767) / 32768;
                return n;
            }
            catch (Exception e) when (e is not IOException) { if (_in.Error != null) throw new IOException(_in.Error.Message, _in.Error); if (tries == 1000) return 0; }
    }

    public void Dispose() { _dec?.Dispose(); _in.Dispose(); }

    /// <summary>A read error inside a native callback must not unwind through FFmpeg, so it is kept for later.</summary>
    sealed class Input(Stream s) : Stream
    {
        public Exception? Error;
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override long Length { get; } = s.Length;
        public override long Position { get => s.Position; set => Seek(value, SeekOrigin.Begin); }
        public override int Read(byte[] b, int o, int c) => Read(b.AsSpan(o, c));
        public override int Read(Span<byte> b) { try { return s.Read(b); } catch (Exception e) { Error ??= e; return 0; } }
        public override long Seek(long o, SeekOrigin w) { try { return s.Seek(o, w); } catch (Exception) { return -1; } }
        public override void Flush() { }
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        protected override void Dispose(bool d) { if (d) s.Dispose(); }
    }
}
