using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
namespace MusicCenter.Tests;

/// <summary>
/// Made-up coefficient tables and integer-only test tunes. The expected hashes below were recorded by running the original analyser
/// with these same made-up tables, so the whole algorithm is checked without any Sony data.
/// </summary>
static class FakeTone
{
    /// <param name="taken">Receives address and size of every value set.</param>
    public static byte[] Image(Dictionary<int, int>? taken = null)
    {
        var b = new byte[0x49000]; var seed = 1u; taken ??= [];
        double R() { seed = seed * 1664525 + 1013904223; return (seed >> 16) / 65536.0; }
        void D(int at, double v) { BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(at), v); taken[at] = 8; }
        void F(int at, double v) { BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at), (float)v); taken[at] = 4; }
        D(0x39f58, 2); F(0x39f60, 0); F(0x39f64, 1); D(0x39f68, 0); F(0x3a7e8, 100); F(0x3a7ec, .3333333432674408); F(0x3a7f0, .5); F(0x3a7f4, -1); D(0x3bb50, 50); F(0x3d210, 50); F(0x3c4c0, -2e-6); D(0x3dfd0, 16.66666);

        // Filters: half-band low pass, and one windowed cosine per semitone of the folded upper half band.
        for (var i = 0; i < 256; i++) { var t = i - 127.3; D(0x46138 + 8 * i, Math.Sin(Math.PI * .47 * t) / (Math.PI * t) * (.5 - .5 * Math.Cos(2 * Math.PI * (i + .5) / 256))); }
        for (var k = 0; k < 12; k++)
        {
            D(0x47338 + 8 * k, .8 + .03 * k); var f = 1 - .53 * Math.Pow(2, k / 12.0);
            for (var i = 0; i < 47; i++) D(0x47c38 + 8 * (47 * k + i), Math.Cos(2 * Math.PI * f * (i - 23.2)) * (.5 - .5 * Math.Cos(2 * Math.PI * (i + .7) / 47)) / 13);
        }

        // Scores: what a coefficient is follows from its place in the formula.
        void S(string a, double v) { var at = 0x30000 + Convert.ToInt32(a[1..], 16); if (taken.ContainsKey(at)) return; if (a[0] == 'D') D(at, v); else F(at, v); }
        foreach (var line in Regex.Replace(ToneScores.Formulas, @"\s+(?!\d+:)", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var pct = line.Contains("pct("); var unit = pct ? .01 : 1;
            foreach (Match m in Regex.Matches(line, @"b4\(t\d+,(D\w{4})\)")) S(m.Groups[1].Value, -(1 + R()) * 1e-6);
            foreach (Match m in Regex.Matches(line, @"(?:\)|bell\(.*?),(D\w{4})\)|\)\*(D\w{4})\)")) S(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, (1 + R()) * 1e-6);
            foreach (Match m in Regex.Matches(line, @"\d-(D\w{4})")) S(m.Groups[1].Value, 20 + 60 * R());
            foreach (Match m in Regex.Matches(line, @"(F\w{4})")) S(m.Groups[1].Value, 20 + 60 * R());
            foreach (Match m in Regex.Matches(line, @"[a-zA-Z]\w*\*(D\w{4})|\)\*(D\w{4})")) S(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, unit * .3 * R());
            foreach (Match m in Regex.Matches(line, @"[+\-](D\w{4})")) S(m.Groups[1].Value, unit * (30 + 40 * R()));
        }
        void Fill(int at, int n, double lo, double hi) { for (var i = 0; i < n; i++) D(at + 8 * i, lo + (hi - lo) * R()); }
        foreach (var a in new[] { 0xc88, 0xc98, 0xca8, 0xcb8, 0xcc8, 0xcd8, 0xce8, 0xcf8, 0xd08, 0xd18, 0xd28, 0xd38, 0xd50, 0xd60, 0xd70, 0xd90, 0xda0, 0xdb8 }) { D(0x3d000 + a, .004 + .008 * R()); D(0x3cff8 + a, 5 * R()); }
        D(0x3ddb8, 1); D(0x3dda0, .01); D(0x3dd90, .01); D(0x3dd70, .0002);
        Fill(0x3ddc8, 61, 5e6, 6e7); Fill(0x3e028, 16, 800, 2000); Fill(0x3e0b8, 61, 1e7, 9e7); Fill(0x3e310, 16, 500, 3000);
        F(0x3e3a0, 30); F(0x3e3a4, 2e-4); F(0x3e3a8, 3e-4); F(0x3e3ac, .5);
        Fill(0x3e3b8, 10, 3, 8); D(0x3e3b8, 50); Fill(0x3e410, 10, 3, 8); D(0x3e410, 45); Fill(0x3e498, 14, .1, 1); D(0x3e498, 1.5); Fill(0x3e520, 17, .001, .1); D(0x3e520, 46); Fill(0x3e5f8, 26, .1, 2); D(0x3e5f8, 55);
        return b;
    }

    public static readonly ToneTables Tables = new(Image());

    /// <summary>Triangle-wave chords, a walking lead and noise drums; 16-bit stereo or 24-bit mono.</summary>
    public static byte[] Tune(int seconds, int rate = 44100, int bpm = 120, bool mono24 = false, int silence = 0)
    {
        int n = seconds * rate, step = rate * 60 / bpm; var m = new MemoryStream(n * 4); m.Write(new byte[silence * (mono24 ? 3 : 4)]);
        uint noise = 12345; Span<uint> ph = stackalloc uint[5]; Span<uint> inc = stackalloc uint[5]; int[] roots = [0, 9, 5, 7, 2, 7, 0, 0]; Span<byte> o = stackalloc byte[4];
        for (var i = 0; i < n; i++)
        {
            int beat = i / step, at = i % step, bar = beat / 4;
            if (at == 0)
            {
                var up = bar / 8 % 4 == 2 ? 2 : 0; var root = roots[bar % 8] + up; var minor = roots[bar % 8] is 9 or 2; // the third eight bars are a tone higher
                int[] notes = [36 + root % 12, 60 + root % 12, 60 + (root + (minor ? 3 : 4)) % 12, 60 + (root + 7) % 12, 72 + (root + new[] { 0, 4, 7, 9 }[beat % 4]) % 12];
                for (var k = 0; k < 5; k++) inc[k] = (uint)(440 * Math.Pow(2, (notes[k] - 69) / 12.0) / rate * 4294967296.0);
            }
            var x = 0; for (var k = 0; k < 5; k++) { ph[k] += inc[k]; x += Math.Abs((int)(ph[k] >> 16) - 32768) - 16384 >> 3; }
            noise = noise * 1664525 + 1013904223; var fade = Math.Max(0, 4096 - at * 8192L / rate * 8); x += (int)(((int)(noise >> 18) - 8192) * fade >> (beat % 4 == 0 ? 11 : beat % 2 == 0 ? 12 : 13));
            x = Math.Clamp(x, -32768, 32767);
            if (mono24) { o[0] = (byte)noise; BinaryPrimitives.WriteInt16LittleEndian(o[1..], (short)x); m.Write(o[..3]); }
            else { BinaryPrimitives.WriteInt16LittleEndian(o, (short)x); BinaryPrimitives.WriteInt16LittleEndian(o[2..], (short)(x * 3 / 4)); m.Write(o); }
        }
        return m.ToArray();
    }
}

/// <summary>Runs only where the user's own Music Center is installed (or MUSICCENTER_MMLIB11 names its MMLib11.dll).</summary>
sealed class InstalledFactAttribute : FactAttribute
{
    public static string? Dll => Environment.GetEnvironmentVariable("MUSICCENTER_MMLIB11") is { Length: > 0 } p ? File.Exists(p) ? p : null : ToneTables.FindInstalled();
    public InstalledFactAttribute() { if (Dll == null) Skip = "Needs MMLib11.dll of an installed Music Center"; }
}

public class ToneTests
{
    static string Hash(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b))[..16];
    static ToneResult Run(ToneTables t, string name) => name switch
    {
        "stereo" => ToneAnalyzer.Analyze(t, FakeTone.Tune(100), 44100, 2, 16),
        "mono24" => ToneAnalyzer.Analyze(t, FakeTone.Tune(64, 48000, 97, true, 30011), 48000, 1, 24, 4032),
        "slow" => ToneAnalyzer.Analyze(t, FakeTone.Tune(75, 22050, 71), 22050, 2, 16),
        _ => ToneAnalyzer.Analyze(t, FakeTone.Tune(20), 44100, 2, 16)
    };

    [Theory, InlineData("stereo", "bdda31384ed59145"), InlineData("mono24", "5dba83b2ae943f95"), InlineData("slow", "a7566e952c4aec25"), InlineData("short", "c10e78517d8b4d24")]
    public void SameBytesAsTheOriginalWithMadeUpTables(string name, string hash)
    {
        var r = Run(FakeTone.Tables, name); Assert.Equal(name == "short", r.TooShort);
        Assert.Equal(name == "short" ? "STBF STSA STMM" : "GBPM STBF STSA STMO STHF STMM", string.Join(' ', Smfmf.Read(r.Smfmf).Select(b => b.Id)));
        Assert.Equal(hash, Hash(r.Smfmf)); Assert.False(Smfmf.IsUpdatable(r.Smfmf));
    }

    [InstalledFact]
    public void SameBytesAsTheOriginal()
    {
        var t = ToneTables.Load(InstalledFactAttribute.Dll!);
        foreach (var (n, h) in new[] { ("stereo", "e9768c1e68877622"), ("mono24", "6096b55eb061e444"), ("slow", "3d50fbd309153b8e"), ("short", "0e308cadc11deddb") }) Assert.Equal(h, Hash(Run(t, n).Smfmf));
    }

    [Fact]
    public void FilesGoThroughTheDecoder()
    {
        using var d = new Temp(); var pcm = FakeTone.Tune(40, 44100, 120);
        short At(int i) => BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(4 * i));
        var p = d.Wav("a.wav", 44100, pcm.Length / 4, At); var same = new byte[pcm.Length]; for (var i = 0; i < pcm.Length / 4; i++) { pcm.AsSpan(4 * i, 2).CopyTo(same.AsSpan(4 * i)); pcm.AsSpan(4 * i, 2).CopyTo(same.AsSpan(4 * i + 2)); }
        var seen = 0.0; Assert.Equal(ToneAnalyzer.Analyze(FakeTone.Tables, same, 44100, 2, 16).Smfmf, ToneAnalyzer.Analyze(p, FakeTone.Tables, progress: new Sync(v => { Assert.True(v >= seen); seen = v; }))); Assert.Equal(1, seen);
        // Another rate is converted first; the tempo must survive that.
        var hi = FakeTone.Tune(40, 48000, 120); p = d.Wav("b.wav", 48000, hi.Length / 4, i => BinaryPrimitives.ReadInt16LittleEndian(hi.AsSpan(4 * i)));
        Assert.Equal(120, BinaryPrimitives.ReadSingleBigEndian(Smfmf.Read(ToneAnalyzer.Analyze(p, FakeTone.Tables))[0].Data) * 1.0, 1.0);

        Assert.Equal(ToneError.TooShort, Assert.Throws<ToneException>(() => ToneAnalyzer.Analyze(d.Wav("s.wav", 44100, 44100, At), FakeTone.Tables)).Reason);
        File.WriteAllText(d["x.mp3"], "junk"); Assert.Equal(ToneError.Unreadable, Assert.Throws<ToneException>(() => ToneAnalyzer.Analyze(d["x.mp3"], FakeTone.Tables)).Reason);
        Assert.Equal(ToneError.Unreadable, Assert.Throws<ToneException>(() => ToneAnalyzer.Analyze(d["none.mp3"], FakeTone.Tables)).Reason);
        using var c = new CancellationTokenSource(); c.Cancel(); Assert.Throws<OperationCanceledException>(() => ToneAnalyzer.Analyze(p, FakeTone.Tables, c.Token));
    }
    sealed class Sync(Action<double> f) : IProgress<double> { public void Report(double v) => f(v); }

    /// <summary>The hashes are of what Music Center's own converter filter makes of the same samples.</summary>
    [Theory, InlineData(48000, 2, false, "ee4ecb0c8ab3776c"), InlineData(96000, 2, false, "e916bd1ab0a0f797"), InlineData(88200, 1, false, "d33e59832effe321"), InlineData(192000, 6, false, "4a07cddddab0508d"), InlineData(352800, 2, false, "87b3567c8daa5934"), InlineData(22050, 2, false, "bfd72f6bb7cd136f"), InlineData(8000, 1, false, "5b93001ee22fe95c"), InlineData(44100, 2, false, "a394e59dd750a171"), InlineData(48000, 2, true, "03117f2e98517c57"), InlineData(95999, 2, false, "7007e6da3e71f007")]
    public void ConvertsLikeTheOriginal(int rate, int channels, bool eightBit, string hash)
    {
        var s = 1u; var x = new float[20000 * channels]; for (var i = 0; i < x.Length; i++) { s = s * 1664525 + 1013904223; x[i] = eightBit ? ((int)(s >> 24) - 128) / 128f : ((int)s >> 8) / 8388608f; }
        foreach (var step in new[] { 1, 1000, 20000 })
        {
            var r = new ToneResampler(rate, channels, eightBit); var o = new MemoryStream();
            void Add(ReadOnlySpan<short> v) { foreach (var y in v) { o.WriteByte((byte)y); o.WriteByte((byte)(y >> 8)); } }
            for (var p = 0; p < x.Length; p += step * channels) Add(r.Process(x.AsSpan(p, Math.Min(step * channels, x.Length - p)))); Add(r.Process([]));
            Assert.Equal(hash, Hash(o.ToArray()));
        }
    }

    [Fact]
    public void LeadingSilenceOfWholeMillisecondsRoundsDown()
    {
        // The original's constant is slightly above 1/1000, so 9 s of silence count as 8999 ms.
        static int Start(int silence) => BinaryPrimitives.ReadInt32BigEndian(Smfmf.Read(ToneAnalyzer.Analyze(FakeTone.Tables, FakeTone.Tune(20, silence: silence), 44100, 2, 16).Smfmf).Single(b => b.Id == "STSA").Data);
        Assert.Equal(8999, Start(9 * 44100) - Start(0));
    }

    [Fact]
    public void DamagedFilesAreAnalysedAsFarAsTheyPlay()
    {
        using var d = new Temp(); var pcm = FakeTone.Tune(40); var wav = File.ReadAllBytes(d.Wav("a.wav", 44100, pcm.Length / 4, i => BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(4 * i))));
        File.WriteAllBytes(d["cut.wav"], wav[..^1]); Assert.True(Smfmf.HasTone(ToneAnalyzer.Analyze(d["cut.wav"], FakeTone.Tables)));
        var mp3 = File.ReadAllBytes(Temp.F("t.mp3")); if (mp3[0] == 'I') mp3 = mp3[(10 + (mp3[6] << 21 | mp3[7] << 14 | mp3[8] << 7 | mp3[9]))..];
        mp3 = [.. Enumerable.Repeat(mp3, 15).SelectMany(x => x)]; mp3.AsSpan(mp3.Length / 2, 40).Fill(0x55); File.WriteAllBytes(d["spot.mp3"], mp3);
        using (var s = new ToneSource(d["spot.mp3"])) { var b = new float[8192]; long t = 0; int n; while ((n = s.Read(b)) > 0) t += n / 2; Assert.InRange((double)t / s.Rate, 45, 46); }
        ToneAnalyzer.Analyze(d["spot.mp3"], FakeTone.Tables);
        // Not so if the disk fails: the rest of the song is unknown then.
        if (!OperatingSystem.IsWindows()) return;
        using var l = new FileStream(d["a.wav"], FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite); l.Lock(l.Length - 400000, 400000);
        Assert.Equal(ToneError.Unreadable, Assert.Throws<ToneException>(() => ToneAnalyzer.Analyze(d["a.wav"], FakeTone.Tables)).Reason);
    }

    [Fact]
    public void DsdIsRefused()
    {
        foreach (var f in new[] { "t.dsf", "t.dff" }) Assert.Equal(ToneError.Unsupported, Assert.Throws<ToneException>(() => ToneAnalyzer.Analyze(Temp.F(f), FakeTone.Tables)).Reason);
    }

    [Fact]
    public void WrongTableFileIsRefused()
    {
        using var d = new Temp(); File.WriteAllBytes(d["MMLib11.dll"], FakeTone.Image());
        Assert.Equal(ToneError.TablesMissing, Assert.Throws<ToneException>(() => ToneTables.Load(d["MMLib11.dll"])).Reason);
        Assert.Equal(ToneError.TablesMissing, Assert.Throws<ToneException>(() => ToneTables.Load(d["nothing.dll"])).Reason);
    }

    [Fact]
    public void StoreKeepsWhatFilesCannot()
    {
        using var d = new Temp(); var s = new ToneStore(d["tone"]); var data = Smfmf.Write([new("STBF", new byte[36])]);
        var wav = new Track { Path = d.Fx("src.wav", "a.wav") }; var mp3 = new Track { Path = d.Fx("t.mp3", "a.mp3") };
        Assert.False(s.Save(wav, data)); Assert.True(s.Has(wav.Id)); Assert.Equal(data, s.Find(wav));
        Assert.True(s.Save(mp3, data)); Assert.False(s.Has(mp3.Id)); Assert.Equal(data, s.Find(mp3));
        s.Delete(wav.Id); Assert.Null(s.Find(wav));
        // A cut-off AIFF: a chunk behind the end of the last one could never be found again.
        var whole = File.ReadAllBytes(Temp.F("a16.aiff")); File.WriteAllBytes(d["cut.aiff"], whole[..^1000]); var cut = new Track { Path = d["cut.aiff"] };
        Assert.Throws<NotSupportedException>(() => SmfmfTag.Write(cut.Path, data)); Assert.False(s.Save(cut, data)); Assert.Equal(data, s.Find(cut)); Assert.Equal(whole[..^1000], File.ReadAllBytes(cut.Path));
    }
}
