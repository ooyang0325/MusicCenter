namespace MusicCenter.Tests;
public sealed class Temp : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("mc").FullName;
    public string this[string p] => Path.Combine(Dir, p.Replace('/', Path.DirectorySeparatorChar));
    public string Fx(string fixture, string to) { var d = this[to]; Directory.CreateDirectory(Path.GetDirectoryName(d)!); File.Copy(F(fixture), d, true); return d; }
    public static string F(string n) => Path.Combine(AppContext.BaseDirectory, "fixtures", n);
    public Library Lib() => new(new AppPaths(this["app"]));
    /// <summary>16-bit stereo WAV whose samples come from a function of the frame.</summary>
    public string Wav(string to, int rate, int frames, Func<int, short> f)
    {
        var p = this[to]; Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        using var w = new BinaryWriter(File.Create(p));
        w.Write("RIFF"u8); w.Write(36 + frames * 4); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(frames * 4);
        for (var i = 0; i < frames; i++) { w.Write(f(i)); w.Write(f(i)); }
        return p;
    }
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
    public static Task Post(Action a) { a(); return Task.CompletedTask; }
    public static bool Until(Func<bool> c, int ms = 5000) { var s = System.Diagnostics.Stopwatch.StartNew(); while (s.ElapsedMilliseconds < ms) { if (c()) return true; Thread.Sleep(2); } return c(); }
}
/// <summary>Stands in for the sound card: the test pulls samples.</summary>
public sealed class FakeOutput : IAudioOutput
{
    public AudioOutputMode Mode { get; set; } = AudioOutputMode.Shared;
    public Pipeline? Pipe; public int Rate, Opens; public bool Running;
    public IReadOnlyList<(string, bool)> Devices() => [("Fake", true)];
    public void Open(string? d, int rate, Pipeline p) { if (Pipe != null && Rate == rate) return; Pipe = p; Rate = rate; Opens++; }
    public void Start() => Running = true; public void Pause() => Running = false; public void Dispose() { }
    /// <summary>Pull real audio, waiting for the decoder; stops early when none arrives.</summary>
    public List<float> Pull(int floats, int idleMs = 1500)
    {
        var r = new List<float>(); var b = new float[960]; var idle = System.Diagnostics.Stopwatch.StartNew();
        while (r.Count < floats && idle.ElapsedMilliseconds < idleMs)
        { var n = Pipe!.Read(b.AsSpan(0, Math.Min(960, floats - r.Count))); if (n > 0) { r.AddRange(b.AsSpan(0, n)); idle.Restart(); } else Thread.Sleep(1); }
        return r;
    }
}
