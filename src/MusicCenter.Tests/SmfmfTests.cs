using System.Buffers.Binary;
using System.Text;
namespace MusicCenter.Tests;

public class SmfmfTests
{
    static byte[] Data(int size = 3000) => Smfmf.Write([new("STBF", new byte[36]), new("STMM", [.. Enumerable.Range(0, size).Select(i => (byte)(i * 7 ^ i >> 3))])]);

    [Fact]
    public void BlocksRoundTrip()
    {
        var b = Smfmf.Write([new("GBPM", [1, 2, 3, 4]), new("ELYR", [5], "ABCD", "EFGH", 3)]);
        Assert.Equal("GBPMSTAEMMLW\x01\0\x80\0\0\0\0\x04\x01\x02\x03\x04", Encoding.Latin1.GetString(b, 0, 24)); Assert.Equal(b, Smfmf.Write(Smfmf.Read(b)));
        Assert.Equal(2, Smfmf.Read([.. b, 1, 2, 3]).Count); Assert.Empty(Smfmf.Read(b.AsSpan(0, b.Length - 1))); Assert.Empty(Smfmf.Read("not this kind of file, really"u8));
    }

    [Fact]
    public void UpdateRules()
    {
        static SmfmfBlock[] All(ushort v = 0x8000) => [.. new[] { "GBPM", "STBF", "STSA", "STMO", "STHF", "STMM" }.Select(i => new SmfmfBlock(i, new byte[36], Version: v))];
        Assert.True(Smfmf.IsUpdatable([])); Assert.False(Smfmf.IsUpdatable(Smfmf.Write(All()))); Assert.True(Smfmf.IsUpdatable(Smfmf.Write(All(0x7000)))); Assert.True(Smfmf.IsUpdatable(Smfmf.Write(All()[1..])));
        Assert.False(Smfmf.IsUpdatable(Smfmf.Write([new("STBF", [.. Enumerable.Repeat((byte)255, 36)])]))); // too short: do not try again

        var old = Smfmf.Write([new("STBF", [1], Version: 0x7000), new("ELYR", [2])]); var now = Smfmf.Write([new("STBF", [3]), new("GBPM", [4])]);
        Assert.Equal(Smfmf.Write([new("STBF", [3]), new("ELYR", [2]), new("GBPM", [4])]), Smfmf.Merge(old, now)); Assert.Throws<InvalidDataException>(() => Smfmf.Merge(old, []));
        Assert.Equal(["STBF", "GBPM", "STBF", "ELYR"], Smfmf.Read(Smfmf.Replace(old, now)).Select(b => b.Id)); Assert.Equal(["STBF", "GBPM"], Smfmf.Read(Smfmf.Replace(now, now)).Select(b => b.Id));
        Assert.Equal(["STBF"], Smfmf.Read(Smfmf.ToneOnly(old)).Select(b => b.Id)); Assert.True(Smfmf.HasTone(old));
    }

    [Fact]
    public void RepeatedBlocksFollowTheOriginal()
    {
        SmfmfBlock[] all = [.. new[] { "GBPM", "STBF", "STSA", "STMO", "STHF", "STMM" }.Select(i => new SmfmfBlock(i, new byte[36]))]; byte[] none = [.. Enumerable.Repeat((byte)255, 36)];
        Assert.True(Smfmf.IsUpdatable(Smfmf.Write([.. all, new("STSA", [], Version: 0x7FFF)]))); Assert.False(Smfmf.IsUpdatable(Smfmf.Write([.. all, new("STSA", [], "ABCD", Version: 0x7FFF)])));
        Assert.False(Smfmf.IsUpdatable(Smfmf.Write([new("STBF", new byte[36]), new("STBF", none)]))); Assert.True(Smfmf.IsUpdatable(Smfmf.Write([new("STBF", none), new("STBF", new byte[36])])));
        SmfmfBlock x = new("STMO", [1], Version: 1), y = new("STMO", [2], Version: 2), z = new("STMO", [3], Version: 3), g = new("GBPM", [9]);
        Assert.Equal(Smfmf.Write([g, x, y]), Smfmf.Merge(Smfmf.Write([g]), Smfmf.Write([x, y]))); Assert.Equal(Smfmf.Write([z]), Smfmf.Merge(Smfmf.Write([x]), Smfmf.Write([z, y])));
    }

    [Theory, InlineData(0), InlineData(200), InlineData(40000)]
    public void RepairsId3v24WithPlainSizes(int padding)
    {
        // Old iTunes versions wrote frame sizes of 2.4 tags as plain numbers.
        using var d = new Temp(); byte[] title = [3, .. "Hello"u8], picture = [0, .. "image/jpeg\0\x03\0"u8, .. Enumerable.Range(0, 9000).Select(i => (byte)(i * 31 + 7))];
        byte[] Frame(string id, byte[] b) => [.. Encoding.ASCII.GetBytes(id), 0, 0, (byte)(b.Length >> 8), (byte)b.Length, 0, 0, .. b];
        byte[] tag = [.. Frame("TIT2", title), .. Frame("APIC", picture), .. new byte[padding]]; var n = tag.Length; var audio = File.ReadAllBytes(Temp.F("t.mp3")); if (audio[0] == 'I') audio = audio[(10 + (audio[6] << 21 | audio[7] << 14 | audio[8] << 7 | audio[9]))..];
        File.WriteAllBytes(d["a.mp3"], [.. "ID3"u8, 4, 0, 0, (byte)(n >> 21), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127), .. tag, .. audio]);
        foreach (var size in new[] { 1700, 60000, 5 })
        {
            SmfmfTag.Write(d["a.mp3"], Data(size)); Assert.Equal(Data(size), SmfmfTag.Read(d["a.mp3"])); Assert.EndsWith(Convert.ToHexString(audio), Convert.ToHexString(File.ReadAllBytes(d["a.mp3"])));
            using var f = TagLib.File.Create(d["a.mp3"]); var t = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2); Assert.Equal("Hello", t.Title);
            Assert.Equal(Data(size), Assert.Single(t.GetFrames<TagLib.Id3v2.AttachmentFrame>(), x => x.Description == "USR_SMFMF").Data.Data); Assert.Equal(picture[^9000..], Assert.Single(t.GetFrames<TagLib.Id3v2.AttachmentFrame>(), x => x.MimeType == "image/jpeg").Data.Data);
        }
    }

    static List<float> Sound(string p) { using var s = AudioSource.Open(p); var r = new List<float>(); var b = new float[8192]; int n; while ((n = s.Read(b)) > 0) r.AddRange(b.AsSpan(0, n)); return r; }

    [Theory, InlineData("t.mp3"), InlineData("hr.flac"), InlineData("aac.m4a"), InlineData("alac.m4a"), InlineData("t.wma"), InlineData("t.dsf"), InlineData("a16.aiff"), InlineData("sowt.aifc")]
    public void EmbedsWithoutTouchingTheRest(string f)
    {
        using var d = new Temp(); var p = d.Fx(f, f); var cover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        if (Tags.CanWrite(p)) Tags.Write(p, new TagEdit { Title = "歌", Artist = "A/B", Album = "Al", Year = 1999, TrackNo = 3, Cover = cover });
        var covers = new CoverCache(d.Dir); var before = Sound(p); var t0 = Tags.Read(p, covers)!; Assert.Null(SmfmfTag.Read(p));
        foreach (var data in new[] { Data(), Data(70000), Data(10) })
        {
            SmfmfTag.Write(p, data); Assert.Equal(data, SmfmfTag.Read(p)); Assert.Equal(before, Sound(p));
            var t = Tags.Read(p, covers)!; Assert.Equal((t0.Title, t0.Artist, t0.Album, t0.Year, t0.TrackNo, t0.Cover, t0.SampleRate, t0.Codec), (t.Title, t.Artist, t.Album, t.Year, t.TrackNo, t.Cover, t.SampleRate, t.Codec)); Assert.Equal(t0.Duration, t.Duration, .01);
        }
        if (Tags.CanWrite(p)) { Tags.Write(p, new TagEdit { Title = "changed" }); Assert.Equal(Data(10), SmfmfTag.Read(p)); Assert.Equal(before, Sound(p)); }
        SmfmfTag.Write(p, null); Assert.Null(SmfmfTag.Read(p)); Assert.Equal(before, Sound(p)); Assert.DoesNotContain(Directory.GetFiles(d.Dir), x => Path.GetFileName(x)[0] == '.');
    }

    [Fact]
    public void OtherProgramsSeeTheOriginalsLayout()
    {
        using var d = new Temp(); var data = Data(); var mp3 = d.Fx("t.mp3", "a.mp3"); SmfmfTag.Write(mp3, data);
        using (var f = TagLib.File.Create(mp3))
        {
            var g = Assert.Single(((TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2)).GetFrames<TagLib.Id3v2.AttachmentFrame>(), x => x.Description == "USR_SMFMF"); Assert.Equal("application/SMFMF", g.MimeType); Assert.Equal(data, g.Data.Data);
        }
        var flac = d.Fx("hr.flac", "a.flac"); SmfmfTag.Write(flac, data); var b = File.ReadAllBytes(flac); int p = 4, found = 0;
        while (true) { var n = b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]; if ((b[p] & 127) == 2) { found++; Assert.Equal([.. "SMFM"u8, .. data], b[(p + 4)..(p + 4 + n)]); } var last = b[p] > 127; p += 4 + n; if (last) break; }
        Assert.Equal(1, found); Assert.Equal(0xFF, b[p]);
        var wma = d.Fx("t.wma", "a.wma"); SmfmfTag.Write(wma, data); var w = Encoding.Latin1.GetString(File.ReadAllBytes(wma)); Assert.Contains("\0\0\0\0\x0C\0\0\0" + Encoding.Latin1.GetString(BitConverter.GetBytes(data.Length)) + "S\0M\0F\0M\0F\0\0\0" + "STBFSTAE", w);
        var m4a = d.Fx("aac.m4a", "a.m4a"); SmfmfTag.Write(m4a, data); Assert.Contains("\0\0\0\x21hdlr\0\0\0\0\0\0\0\0ID32\0\0\0\0\0\0\0\0\0\0\0\0\0", Encoding.Latin1.GetString(File.ReadAllBytes(m4a)));
    }

    [Theory, InlineData(2, false), InlineData(3, false), InlineData(3, true), InlineData(4, false), InlineData(4, true)]
    public void KeepsForeignFramesOfEveryId3Version(int version, bool unsync)
    {
        using var d = new Temp(); byte[] body = [0, .. "x/y\0n\0OTHER\0"u8, 0xFF, 0xE0, 0xFF, 0, 1]; var stored = unsync ? body[..^4].Concat(new byte[] { 0, 0xE0, 0xFF, 0, 0, 1 }).ToArray() : body; var n = stored.Length;
        byte[] frame = version == 2 ? [.. "GEO"u8, 0, 0, (byte)n, .. stored] : [.. "GEOB"u8, 0, 0, 0, (byte)n, 0, (byte)(version == 4 && unsync ? 2 : 0), .. stored];
        // In 2.3 the frame size counts the data before unsynchronisation.
        if (version == 3 && unsync) frame[7] = (byte)body.Length;
        var audio = File.ReadAllBytes(Temp.F("t.mp3")); if (audio[0] == 'I') audio = audio[(10 + (audio[6] << 21 | audio[7] << 14 | audio[8] << 7 | audio[9]))..];
        File.WriteAllBytes(d["a.mp3"], [.. "ID3"u8, (byte)version, 0, (byte)(unsync ? 128 : 0), 0, 0, 0, (byte)(frame.Length + 5), .. frame, .. new byte[5], .. audio]);
        SmfmfTag.Write(d["a.mp3"], Data()); Assert.Equal(Data(), SmfmfTag.Read(d["a.mp3"])); Assert.EndsWith(Convert.ToHexString(audio), Convert.ToHexString(File.ReadAllBytes(d["a.mp3"])));
        using var f = TagLib.File.Create(d["a.mp3"]); var t = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2); Assert.Equal(version, t.Version);
        var o = Assert.Single(t.GetFrames<TagLib.Id3v2.AttachmentFrame>(), x => x.Description == "OTHER"); if (version != 4 || !unsync) Assert.Equal(body[^5..], o.Data.Data);
    }

    [Fact]
    public void MovesSampleTablesOfMp4WithTheHeaderInFront()
    {
        // Make a "fast start" file: moov before mdat.
        using var d = new Temp(); var b = File.ReadAllBytes(Temp.F("aac.m4a")); var boxes = new List<(string Id, int At, int Size)>();
        for (var p = 0; p < b.Length;) { var n = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p)); boxes.Add((Encoding.ASCII.GetString(b, p + 4, 4), p, n)); p += n; }
        var moov = boxes.Single(x => x.Id == "moov"); var mdat = boxes.Single(x => x.Id == "mdat"); var fast = b;
        if (moov.At > mdat.At)
        {
            var m = b[moov.At..(moov.At + moov.Size)]; var at = Encoding.Latin1.GetString(m).IndexOf("stco", StringComparison.Ordinal);
            for (int i = 0, c = BinaryPrimitives.ReadInt32BigEndian(m.AsSpan(at + 8)); i < c; i++) { var s = m.AsSpan(at + 12 + 4 * i); BinaryPrimitives.WriteInt32BigEndian(s, BinaryPrimitives.ReadInt32BigEndian(s) + moov.Size); }
            fast = [.. b[..mdat.At], .. m, .. b[mdat.At..moov.At], .. b[(moov.At + moov.Size)..]];
        }
        File.WriteAllBytes(d["f.m4a"], fast); var before = Sound(d["f.m4a"]); Assert.NotEmpty(before); SmfmfTag.Write(d["f.m4a"], Data(50000)); Assert.Equal(before, Sound(d["f.m4a"])); Assert.Equal(Data(50000), SmfmfTag.Read(d["f.m4a"]));
    }

    [Fact]
    public void AtracTagAndRefusals()
    {
        using var d = new Temp(); byte[] title = [.. "TIT2"u8, 0, 0, 0, 3, 0, 0, 0, (byte)'h', (byte)'i'], audio = [.. "EA3"u8, 1, 0, 96, 0xFF, 0xFF, .. new byte[500]];
        File.WriteAllBytes(d["a.oma"], [.. "ea3"u8, 3, 0, 0, 0, 0, 0, (byte)title.Length, .. title, .. audio]); SmfmfTag.Write(d["a.oma"], Data());
        var b = File.ReadAllBytes(d["a.oma"]); Assert.Equal("ea3", Encoding.ASCII.GetString(b, 0, 3)); Assert.Equal(title, b[10..23]); Assert.Equal(audio, b[^audio.Length..]); Assert.Equal(Data(), SmfmfTag.Read(d["a.oma"]));
        Assert.Throws<NotSupportedException>(() => SmfmfTag.Write(d.Fx("src.wav", "a.wav"), Data())); Assert.Throws<InvalidDataException>(() => SmfmfTag.Write(d["a.oma"], [1, 2, 3]));
        File.WriteAllText(d["x.flac"], "this is not a FLAC file"); Assert.Null(SmfmfTag.Read(d["x.flac"])); Assert.Throws<NotSupportedException>(() => SmfmfTag.Write(d["x.flac"], Data())); Assert.Equal("this is not a FLAC file", File.ReadAllText(d["x.flac"]));
    }
}
