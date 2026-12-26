namespace MusicCenter.Tests;
public class AudioTests
{
    static (int n, double hz, double rms) Measure(AudioSource s)
    {
        var b = new float[8192]; int n = 0, z = 0, g; double sq = 0; var low = false;
        while ((g = s.Read(b)) > 0) for (var i = 0; i < g; i += 2, n++) { sq += b[i] * b[i]; if (b[i] < -.1) low = true; else if (low && b[i] > .1) { z++; low = false; } }
        return (n, z / ((double)n / s.Rate), Math.Sqrt(sq / n));
    }

    [Theory]
    [InlineData("src.wav", 44100, 3)] [InlineData("hr.wav", 96000, 3)] [InlineData("a16.aiff", 44100, 3)] [InlineData("a24.aif", 96000, 3)] [InlineData("sowt.aifc", 44100, 3)]
    [InlineData("t.mp3", 48000, 3)] [InlineData("aac.m4a", 48000, 3)] [InlineData("alac.m4a", 48000, 3)] [InlineData("t.wma", 48000, 3)] [InlineData("hr.flac", 48000, 3)]
    [InlineData("t.dsf", 176400, 2)] [InlineData("t.dff", 176400, 2)]
    public void Decodes(string file, int rate, double sec)
    {
        using var s = AudioSource.Open(Temp.F(file)); var (n, hz, rms) = Measure(s);
        Assert.Equal(rate, s.Rate); Assert.InRange((double)n / rate, sec - .02, sec + .1); Assert.InRange(hz, 425, 445); Assert.InRange(rms, .27, .29);
    }

    [Theory]
    [InlineData("hr.wav", "WAV", 96000, 24, true)] [InlineData("a24.aif", "AIFF", 96000, 24, true)] [InlineData("a16.aiff", "AIFF", 44100, 16, false)] [InlineData("t.mp3", "MP3", 48000, 0, false)]
    [InlineData("aac.m4a", "AAC", 48000, 0, false)] [InlineData("alac.m4a", "ALAC", 48000, null, null)] [InlineData("t.wma", "WMA", 48000, 0, false)] [InlineData("t.dsf", "DSD", 2822400, 1, true)] [InlineData("t.dff", "DSD", 2822400, 1, true)]
    public void ReadsProperties(string file, string codec, int rate, int? bits, bool? hires)
    {
        using var d = new Temp(); var t = Tags.Read(Temp.F(file), new CoverCache(d.Dir))!;
        Assert.Equal(codec, t.Codec); Assert.Equal(rate, t.SampleRate); if (bits != null) Assert.Equal(bits, t.BitDepth); if (hires != null) Assert.Equal(hires, t.IsHiRes);
        Assert.InRange(t.Duration, 1.9, 3.2); Assert.True(t.Bitrate > 0);
    }

    [Fact]
    public void RejectsJunk()
    {
        using var d = new Temp(); File.WriteAllText(d["x.mp3"], new string('a', 5000)); File.WriteAllText(d["e.flac"], "");
        var c = new CoverCache(d.Dir); Assert.Null(Tags.Read(d["e.flac"], c)); Assert.Null(Tags.Read(d["x.mp3"], c));
    }

    [Fact]
    public void GaplessIsSampleExact()
    {
        using var d = new Temp(); short F(int i) => (short)(i % 30000 + 1);
        const int n = 30011; var a = d.Wav("a.wav", 44100, n, F); var b = d.Wav("b.wav", 44100, n, i => F(i + n));
        var o = new FakeOutput(); using var p = new Player(o, x => x()); int changed = 0; p.Pipe.Advanced += _ => changed++; p.Pipe.Volume = 1;
        p.Play([new Track { Path = a }, new Track { Path = b }], 0);
        o.Pull(960); // volume ramp settles in the first buffer
        var r = o.Pull(n * 4);
        Assert.Equal(n * 4 - 960, r.Count);
        for (var i = 0; i < r.Count; i++) Assert.Equal(F(i / 2 + 480), (int)Math.Round(r[i] * 32768));
        Assert.True(Temp.Until(() => changed == 1)); Assert.True(Temp.Until(() => { o.Pull(2, 5); return !p.Playing; }));
    }

    [Fact]
    public void SeekIsAccurate()
    {
        using var d = new Temp(); var a = d.Wav("a.wav", 48000, 48000 * 4, i => (short)(i / 48)); // value = milliseconds
        var o = new FakeOutput(); using var p = new Player(o, x => x()); p.Pipe.Volume = 1; p.Play([new Track { Path = a }], 0); o.Pull(960);
        foreach (var s in new[] { 2.5, .25, 0, 3.5 })
        {
            p.Seek(s); Assert.Equal(s, p.Position, 3); var r = o.Pull(9600);
            Assert.InRange(r[^1] * 32768, s * 1000 + 98, s * 1000 + (s < 3 ? 102 : 190)); Assert.Equal(s + .1, p.Position, 2);
        }
    }

    [Fact]
    public void RateChangeReopensDeviceAndContinues()
    {
        using var d = new Temp(); var a = d.Wav("a.wav", 44100, 20000, _ => 100); var b = d.Wav("b.wav", 96000, 20000, _ => 200);
        var o = new FakeOutput(); using var p = new Player(o, x => x()); p.Pipe.Volume = 1; p.Play([new Track { Path = a }, new Track { Path = b }], 0);
        o.Pull(40000); Assert.True(Temp.Until(() => { o.Pull(2, 20); return o.Rate == 96000; })); Assert.Equal(2, o.Opens); Assert.Equal(1, p.Index);
        Assert.Equal(200, (int)Math.Round(o.Pull(4000)[^1] * 32768));
    }

    [Fact]
    public void EqualizerHitsItsGainAndStaysInRange()
    {
        double Gain(float hz, float[] bands, float pre = 0, float amp = .1f)
        {
            var e = new Equalizer(); e.Configure(48000); e.Set(true, pre, bands); var x = new float[96000];
            for (var i = 0; i < 48000; i++) x[2 * i] = x[2 * i + 1] = amp * MathF.Sin(2 * MathF.PI * hz * i / 48000);
            e.Process(x); Assert.All(x, v => Assert.InRange(v, -1f, 1f));
            return 20 * Math.Log10(Math.Sqrt(2 * x.Skip(48000).Average(v => (double)v * v)) / amp);
        }
        for (var b = 0; b < 9; b++) { var g = new float[10]; g[b] = 6; Assert.Equal(6, Gain(Equalizer.Frequencies[b], g), .3); }
        var top = new float[10]; top[9] = 6; Assert.InRange(Gain(20000, top), 5, 6.5); Assert.Equal(3, Gain(8400, top), .2); Assert.Equal(0, Gain(100, top), .1);
        Assert.Equal(-6, Gain(1000, new float[10], -6), .1);
        Gain(62, Equalizer.Presets.First(p => p.Name == "Hard and Heavy").Bands, 0, .99f);
        Assert.Equal(20, Equalizer.Presets.Length); Assert.All(Equalizer.Presets, p => Assert.Equal(10, p.Bands.Length));
    }

    [Fact] public void EqualizerGlidesWhenChangedAndIsTransparentWhenOff()
    {
        foreach (var rate in new[] { 8000, 11025, 22050, 32000, 44100, 48000, 96000, 192000, 384000 })
        {
            var e = new Equalizer(); e.Configure(rate); var x = new float[rate * 2]; for (var i = 0; i < rate; i++) x[2 * i] = x[2 * i + 1] = .2f * MathF.Sin(2 * MathF.PI * 50 * i / rate);
            var src = (float[])x.Clone(); e.Process(x); Assert.Equal(src, x);
            e.Set(true, 3, [6, 6, 6, 6, 6, 6, 6, 6, 6, 6]); for (var p = 0; p < x.Length; p += 700) e.Process(x.AsSpan(p, Math.Min(700, x.Length - p)));
            Assert.All(x, v => Assert.InRange(v, -1f, 1f)); double step = 0; for (var i = 2; i < x.Length; i++) step = Math.Max(step, Math.Abs(x[i] - x[i - 2]));
            Assert.True(step < 6 * .2 * 2 * Math.PI * 50 / rate + .02, $"{rate}: {step}"); Assert.True(x.Skip(rate).Max() > .4f);
        }
    }

    [Theory] [InlineData("src.wav")] [InlineData("hr.wav")] [InlineData("a24.aif")]
    public void FlacIsBitExact(string f)
    {
        using var d = new Temp(); var c = new CoverCache(d.Dir); var t = Tags.Read(Temp.F(f), c)!; Converter.Convert(t, d["o.flac"], TargetFormat.Flac, 0, c); Assert.Equal(t.BitDepth, Tags.Read(d["o.flac"], c)!.BitDepth);
        using var a = AudioSource.Open(t.Path); using var b = AudioSource.Open(d["o.flac"]); Assert.Equal(All(a), All(b));
    }
    static float[] All(AudioSource s) { var l = new List<float>(); var b = new float[8192]; int g; while ((g = s.Read(b)) > 0) l.AddRange(b.AsSpan(0, g)); return [.. l]; }

    [Fact] public void FlacSurvivesNoiseSilenceAndOddLengths()
    {
        using var d = new Temp(); var r = new Random(1);
        foreach (var bits in new[] { 16, 24 }) foreach (var n in new[] { 1, 3, 4096, 4097, 9999, 700000 })
        {
            float q = 1 << (bits - 1); var x = new float[n * 2];
            for (var i = 0; i < x.Length; i++) x[i] = (i / 8192 % 4) switch { 0 => (float)(r.NextInt64(-(long)q, (long)q) / q), 1 => 0, 2 => i % 2 == 0 ? -1 : (q - 1) / q, _ => MathF.Round(MathF.Sin(i / 90f) * .5f * q) / q };
            using (var s = File.Create(d["n.flac"])) using (var w = new FlacWriter(s, 44100, bits)) w.Write(x);
            using var a = AudioSource.Open(d["n.flac"]); Assert.Equal(x, All(a));
        }
    }

    [Fact] public void MonoAndSurroundBecomeStereo()
    {
        using var d = new Temp(); void W(string p, int ch) { using var w = new BinaryWriter(File.Create(d[p])); int n = 9000; w.Write("RIFF"u8); w.Write(36 + n * ch * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)ch); w.Write(44100); w.Write(44100 * ch * 2); w.Write((short)(ch * 2)); w.Write((short)16); w.Write("data"u8); w.Write(n * ch * 2); for (var i = 0; i < n; i++) for (var c = 0; c < ch; c++) w.Write((short)(c == 0 || ch == 1 ? 8192 : 0)); }
        W("m.wav", 1); W("s.wav", 6); using var m = AudioSource.Open(d["m.wav"]); var a = All(m); Assert.Equal(18000, a.Length); Assert.All(a, v => Assert.Equal(.25f, v));
        using var s = AudioSource.Open(d["s.wav"]); a = All(s); Assert.Equal(18000, a.Length); Assert.True(a[0] > .08f); Assert.Equal(0, a[1]);
    }

    [Fact] public void DecimatorKeepsLengthAndRejectsAliases()
    {
        using var d = new Temp(); double Rms(double hz) { var p = d.Wav("x.wav", 96000, 96000, i => (short)(16000 * Math.Sin(2 * Math.PI * hz * i / 96000))); using var s = AudioSource.Open(p, null, 48000); var a = All(s); Assert.Equal(48000, s.Rate); Assert.InRange(a.Length, 95998, 96002); return Math.Sqrt(a.Skip(2000).SkipLast(2000).Average(v => (double)v * v)) / (16000 / 32768.0 / Math.Sqrt(2)); }
        Assert.InRange(Rms(1000), .999, 1.001); Assert.InRange(Rms(20000), .98, 1.01); Assert.InRange(Rms(30000), 0, .001);
    }

    [Theory]
    [InlineData("src.wav", TargetFormat.Flac, 44100)] [InlineData("hr.wav", TargetFormat.Flac, 96000)] [InlineData("src.wav", TargetFormat.Mp3, 44100)] [InlineData("hr.wav", TargetFormat.Mp3, 48000)]
    [InlineData("alac.m4a", TargetFormat.Wav, 48000)] [InlineData("t.dsf", TargetFormat.Flac, 176400)] [InlineData("t.dsf", TargetFormat.Mp3, 44100)]
    public void Converts(string src, TargetFormat f, int rate)
    {
        using var d = new Temp(); var c = new CoverCache(d.Dir); var t = Tags.Read(Temp.F(src), c)!; t.Title = "標題"; t.Artist = "演出者"; t.TrackNo = 7;
        var o = d["o" + Converter.Extension(f)]; Converter.Convert(t, o, f, 128, c);
        var r = Tags.Read(o, c)!; Assert.Equal(("標題", "演出者", 7, rate), (r.Title, r.Artist, r.TrackNo, r.SampleRate)); Assert.InRange(r.Duration, t.Duration - .1, t.Duration + .15);
        using var s = AudioSource.Open(o); var m = Measure(s); Assert.InRange(m.hz, 425, 445); Assert.InRange(m.rms, .26, .29);
        Assert.Single(Directory.GetFiles(d.Dir)); // no temporary files left
    }
}
