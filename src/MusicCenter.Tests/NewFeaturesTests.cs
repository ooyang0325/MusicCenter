using System.Buffers.Binary;
using MusicCenter.Core;
namespace MusicCenter.Tests;

public class NewFeaturesTests
{
    [Fact]
    public void NormalizerBoostsQuietAndLimitsLoud()
    {
        var n = new Normalizer { Enabled = true };
        n.Configure(48000);

        var quiet = new float[48000 * 3 * 2];
        for (var i = 0; i < quiet.Length; i++) quiet[i] = 0.02f * MathF.Sin(i * 0.05f);
        n.Process(quiet);
        Assert.True(quiet[^2000..].Max(MathF.Abs) > 0.035f);

        var loud = new float[48000 * 2];
        for (var i = 0; i < loud.Length; i++) loud[i] = 0.99f * MathF.Sin(i * 0.05f);
        n.Process(loud);
        Assert.All(loud, v => Assert.InRange(v, -1f, 1f));
    }

    [Fact]
    public void DseeWeightSelectorMatchesSonyRules()
    {
        using var d = new Temp();
        File.WriteAllBytes(d["dsx_param_file.bin"], []);
        var aac128 = DseeWeightSelector.Resolve(d["."], "song.m4a", "aac", 128, 44100);
        Assert.Equal(9, aac128.CutoffBand);
        Assert.EndsWith("DrangeparaAAC128.bin", aac128.DrangeparaPath);

        var mp3_192 = DseeWeightSelector.Resolve(d["."], "song.mp3", "mp3", 320, 44100);
        Assert.Equal(11, mp3_192.CutoffBand);
        Assert.EndsWith("DrangeparaMP3_192.bin", mp3_192.DrangeparaPath);

        var flac44 = DseeWeightSelector.Resolve(d["."], "song.flac", "flac", 0, 44100);
        Assert.Equal(14, flac44.CutoffBand);
        Assert.EndsWith("DrangeparaPCM441.bin", flac44.DrangeparaPath);
    }

    [Fact]
    public void DseePipelineRunsWithSyntheticOrInstalledWeights()
    {
        var wdir = DseeWeightSelector.FindWeightsDir() ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "MusicCenter.App", "dsee"));
        if (!File.Exists(Path.Combine(wdir, "dsx_param_file.bin"))) return;

        var sel = DseeWeightSelector.Resolve(wdir, "a.mp3", "mp3", 128, 44100);
        var pipe = new DseeUltimatePipeline(sel.DsxParamPath, sel.DrangeparaPath, new DseeConfig { OutputRate = 96000, CutoffBand = sel.CutoffBand });
        var inPcm = new float[4800 * 2]; // 0.1s at 48 kHz
        for (var i = 0; i < 4800; i++)
        {
            float v = 0.3f * MathF.Sin(2f * MathF.PI * 1000f * i / 48000f);
            inPcm[2 * i] = v; inPcm[2 * i + 1] = v;
        }
        var outPcm = pipe.ProcessInterleaved48k(inPcm);
        Assert.Equal(9600 * 2, outPcm.Length);
        Assert.All(outPcm, v => Assert.True(float.IsFinite(v) && v is >= -1f and <= 1f));

        using var d = new Temp();
        var wav = d.Wav("dsee_src.wav", 44100, 44100, i => (short)(6000 * Math.Sin(i * 0.05)));
        using var src = AudioSource.Open(wav, dsee: pipe);
        Assert.True(src.DseeActive);
        Assert.Equal(96000, src.Rate);
        var buf = new float[8192];
        int got = src.Read(buf);
        Assert.True(got > 0);
        Assert.All(buf.AsSpan(0, got).ToArray(), v => Assert.True(float.IsFinite(v) && v is >= -1f and <= 1f));
    }

    [Fact]
    public void BackupAndRestoreRoundTrip()
    {
        using var src = new Temp(); using var dst = new Temp();
        var p1 = new AppPaths(src["data"]);
        var tone1 = Path.Combine(p1.Root, "smfmf");
        Directory.CreateDirectory(p1.Covers); Directory.CreateDirectory(tone1);
        File.WriteAllText(p1.Library, "{\"tracks\":[]}");
        File.WriteAllText(p1.Settings, "{\"theme\":\"dark\"}");
        File.WriteAllBytes(Path.Combine(p1.Covers, "c1.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(tone1, "t1.smfmf"), [4, 5, 6]);

        var zip = src["backup.zip"];
        BackupRestore.Backup(p1, zip);
        var p2 = new AppPaths(dst["data"]);
        BackupRestore.Restore(p2, zip);

        Assert.Equal("{\"tracks\":[]}", File.ReadAllText(p2.Library));
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(p2.Settings));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(p2.Covers, "c1.jpg")));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(Path.Combine(p2.Root, "smfmf", "t1.smfmf")));
    }

    [Fact]
    public void TrackDivideSplitsIntoTwoValidFiles()
    {
        using var d = new Temp();
        var wav = d.Wav("long.wav", 44100, 44100 * 4, i => (short)(8000 * Math.Sin(i * 0.05)));
        var tr = new Track { Path = wav, Title = "SplitMe", Duration = 4.0, SampleRate = 44100, TrackNo = 3 };
        var (p1, p2) = TrackDivide.Split(tr, 2.0, d["."], "flac");
        Assert.True(File.Exists(p1) && File.Exists(p2));
        using var f1 = TagLib.File.Create(p1); using var f2 = TagLib.File.Create(p2);
        Assert.Equal("SplitMe (1)", f1.Tag.Title);
        Assert.Equal("SplitMe (2)", f2.Tag.Title);
        Assert.InRange(f1.Properties.Duration.TotalSeconds, 1.8, 2.2);
        Assert.InRange(f2.Properties.Duration.TotalSeconds, 1.8, 2.2);
    }

    [Fact]
    public void AudioOutputModeSwitchesCleanly()
    {
        using var outDev = new DeviceOutput();
        Assert.Equal(AudioOutputMode.Shared, outDev.Mode);
        outDev.Mode = AudioOutputMode.Exclusive;
        Assert.Equal(AudioOutputMode.Exclusive, outDev.Mode);
        var sharedDevs = new DeviceOutput().Devices();
        Assert.NotNull(sharedDevs);
        outDev.Mode = AudioOutputMode.Asio;
        var asioDevs = outDev.Devices();
        Assert.NotNull(asioDevs);
    }

    [Fact]
    public void DeviceReadTracksStreamsBatchesAndUsesCache()
    {
        using var d = new Temp();
        var musicDir = Path.Combine(d["."], "MUSIC");
        Directory.CreateDirectory(musicDir);
        d.Wav(Path.Combine("MUSIC", "a.wav"), 44100, 44100, i => (short)(8000 * Math.Sin(i * 0.05)));
        d.Wav(Path.Combine("MUSIC", "b.wav"), 44100, 44100, i => (short)(8000 * Math.Sin(i * 0.1)));
        var covers = new CoverCache(d["covers"]);
        var dev = Device.Manual(d["."]);
        var cachePath = Path.Combine(d["."], "device-cache.json");

        var batches = new List<IReadOnlyList<Track>>();
        var tracks1 = dev.ReadTracks(covers, b => batches.Add(b), cachePath);
        Assert.Equal(2, tracks1.Count);
        Assert.NotEmpty(batches);
        Assert.True(File.Exists(cachePath));

        // Second read should hit the cache and preserve track IDs.
        var tracks2 = dev.ReadTracks(covers, null, cachePath);
        Assert.Equal(2, tracks2.Count);
        Assert.Equal(tracks1.Select(t => t.Id).Order(), tracks2.Select(t => t.Id).Order());
    }

    [Fact]
    public void DsdStreamParsesDsfAndPacksBitExactDop()
    {
        using var d = new Temp();
        var dsfPath = d["test.dsf"];
        // Build a minimal valid stereo DSD64 .dsf with 1 block (4096 bytes/ch), LSB-first 0xA5 -> MSB-first 0xA5, 0x01 -> 0x80.
        using (var bw = new BinaryWriter(File.Create(dsfPath)))
        {
            bw.Write("DSD "u8);
            bw.Write(28L); // DSD chunk size
            bw.Write(28L + 52L + 12L + 8192L); // total file size
            bw.Write(0L); // metadata offset

            bw.Write("fmt "u8);
            bw.Write(52L);
            bw.Write(1); // version
            bw.Write(0); // format ID (DSD raw)
            bw.Write(2); // channel type (stereo)
            bw.Write(2); // channels
            bw.Write(2822400); // DSD64
            bw.Write(1); // bits per sample
            bw.Write(4096L * 8); // sample count per ch
            bw.Write(4096); // block size per ch
            bw.Write(0); // reserved

            bw.Write("data"u8);
            bw.Write(12L + 8192L);
            var ch0 = new byte[4096]; var ch1 = new byte[4096];
            ch0[0] = 0x01; ch0[1] = 0x02; // LSB-first -> MSB-first 0x80, 0x40
            ch1[0] = 0xFF; ch1[1] = 0x00; // LSB-first -> MSB-first 0xFF, 0x00
            bw.Write(ch0);
            bw.Write(ch1);
        }

        using var src = AudioSource.Open(dsfPath, null, AudioSource.MaxRate, null, DsdTransport.Dop);
        Assert.True(src.IsDop);
        Assert.Equal(176400, src.Rate);
        Assert.Equal(2822400, src.NativeRate);

        var buf = new float[4]; // 2 stereo DoP frames
        int got = src.Read(buf);
        Assert.Equal(4, got);

        // Verify bit-exact 24-bit DoP recovery through SoundFlow's S32 (2147483647) scaling:
        int f0L = ((int)(buf[0] * 2147483647.0) >> 8) & 0xFFFFFF;
        int f0R = ((int)(buf[1] * 2147483647.0) >> 8) & 0xFFFFFF;
        int f1L = ((int)(buf[2] * 2147483647.0) >> 8) & 0xFFFFFF;
        Assert.Equal(0x058040, f0L); // marker 0x05 + 0x80 + 0x40
        Assert.Equal(0x05FF00, f0R); // marker 0x05 + 0xFF + 0x00
        Assert.Equal(0xFA, (f1L >> 16) & 0xFF); // alternating marker 0xFA

        // Verify S24 (8388607) scaling and direct Int32 DoP for ASIO:
        using var srcS24 = AudioSource.Open(dsfPath, null, AudioSource.MaxRate, null, DsdTransport.Dop);
        srcS24.DopIsS24 = true;
        var buf24 = new float[4];
        Assert.Equal(4, srcS24.Read(buf24));
        Assert.Equal(0x058040, (int)(buf24[0] * 8388607.0f) & 0xFFFFFF);
        Assert.Equal(0xFA, (((int)(buf24[2] * 8388607.0f)) >> 16) & 0xFF);

        using var srcInt = AudioSource.Open(dsfPath, null, AudioSource.MaxRate, null, DsdTransport.Dop);
        var bufInt = new int[4];
        Assert.Equal(4, srcInt.ReadDopInt32(bufInt));
        Assert.Equal(0x05804000, bufInt[0]);
        Assert.Equal(0x05FF0000, bufInt[1]);
        Assert.Equal(0xFA000000, unchecked((uint)bufInt[2]) & 0xFF000000u);

        // Pipeline must pass DoP floats bit-exactly even when volume=0.2 and EQ is enabled.
        using var pipe = new Pipeline();
        pipe.Volume = 0.2;
        pipe.Eq.Set(true, 6f, [6f, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        using var src2 = AudioSource.Open(dsfPath, null, AudioSource.MaxRate, null, DsdTransport.Dop);
        pipe.Start(src2);
        Thread.Sleep(50);
        var outBuf = new float[4];
        int pgot = pipe.Read(outBuf);
        Assert.Equal(4, pgot);
        Assert.Equal(buf[0], outBuf[0]);
        Assert.Equal(buf[1], outBuf[1]);
    }

    [Fact]
    public void DsdStreamParsesDffAndReadsNativeDsd()
    {
        using var d = new Temp();
        var dffPath = d["test.dff"];
        using (var bw = new BinaryWriter(File.Create(dffPath)))
        {
            static void WriteU64Be(BinaryWriter w, ulong v) { var b = new byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(b, v); w.Write(b); }
            static void WriteU32Be(BinaryWriter w, uint v) { var b = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b, v); w.Write(b); }
            static void WriteU16Be(BinaryWriter w, ushort v) { var b = new byte[2]; System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(b, v); w.Write(b); }

            // PROP(SND + FS + CHNL + CMPR) = 4 + (12+4) + (12+2) + (12+4) = 50 bytes
            bw.Write("FRM8"u8); WriteU64Be(bw, 4 + (12 + 50) + (12 + 8)); bw.Write("DSD "u8);
            bw.Write("PROP"u8); WriteU64Be(bw, 50); bw.Write("SND "u8);
            bw.Write("FS  "u8); WriteU64Be(bw, 4); WriteU32Be(bw, 5644800); // DSD128
            bw.Write("CHNL"u8); WriteU64Be(bw, 2); WriteU16Be(bw, 2);
            bw.Write("CMPR"u8); WriteU64Be(bw, 4); bw.Write("DSD "u8);
            bw.Write("DSD "u8); WriteU64Be(bw, 8);
            bw.Write(new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0 });
        }

        using var src = AudioSource.Open(dffPath, null, AudioSource.MaxRate, null, DsdTransport.Native);
        Assert.True(src.IsNativeDsd);
        Assert.Equal(5644800, src.Rate);
        var ch0 = new byte[4]; var ch1 = new byte[4];
        int got = src.ReadNativeDsd(ch0, ch1);
        Assert.Equal(4, got);
        Assert.Equal(new byte[] { 0x12, 0x56, 0x9A, 0xDE }, ch0);
        Assert.Equal(new byte[] { 0x34, 0x78, 0xBC, 0xF0 }, ch1);
    }

    [Fact]
    public void FlacVerifyChecksStreamInfoMd5AndExtraTagsRoundTrip()
    {
        var flac = Temp.F("hr.flac");
        var res = FlacVerify.Verify(flac);
        Assert.True(res.IsFlac);
        Assert.Null(res.Error);
        if (res.HasMd5) Assert.True(res.Matched);

        using var d = new Temp();
        var copy = d.Fx("hr.flac", "copy.flac");
        Tags.Write(copy, new TagEdit { TitleSort = "Sort Title", Conductor = "Maestro", Publisher = "Sony", Isrc = "JPU901600001", Comment = "Verified" });
        var ex = Tags.ReadExtra(copy);
        Assert.Equal("Sort Title", ex.TitleSort);
        Assert.Equal("Maestro", ex.Conductor);
        Assert.Equal("Sony", ex.Publisher);
        Assert.Equal("JPU901600001", ex.Isrc);
        Assert.Equal("Verified", ex.Comment);
    }

    [Fact]
    public async Task MissingFilesScanAndRelocateFromFolder()
    {
        using var d = new Temp();
        var lib = new Library(new AppPaths(d["data"]));
        var srcDir = Path.Combine(d.Dir, "orig"); Directory.CreateDirectory(srcDir);
        var movedDir = Path.Combine(d.Dir, "moved"); Directory.CreateDirectory(movedDir);
        var f1 = Path.Combine(srcDir, "track1.flac");
        File.Copy(Temp.F("hr.flac"), f1);
        await lib.Import([f1], a => { a(); return Task.CompletedTask; });
        Assert.Empty(lib.FindMissingFiles());

        var f2 = Path.Combine(movedDir, "track1.flac");
        File.Move(f1, f2);
        var missing = lib.FindMissingFiles();
        Assert.Single(missing);

        var relocated = lib.RelocateFromFolder(missing, movedDir);
        Assert.Equal(1, relocated);
        Assert.Empty(lib.FindMissingFiles());
        Assert.Equal(f2, lib.Tracks[0].Path);
    }

    [Fact]
    public async Task ArtistGroupingRespectsAlbumVsSongSetting()
    {
        using var d = new Temp();
        var lib = new Library(new AppPaths(d["data"]));
        var f1 = d.Fx("hr.flac", "a.flac");
        Tags.Write(f1, new TagEdit { Album = "Collab", AlbumArtist = "Main Artist", Artist = "Main Artist; Guest Singer" });
        await lib.Import([f1], a => { a(); return Task.CompletedTask; });

        lib.Settings.ArtistGrouping = "album";
        lib.Touch(true);
        Assert.Single(lib.Artists);
        Assert.Equal("Main Artist", lib.Artists[0].Name);

        lib.Settings.ArtistGrouping = "song";
        lib.Touch(true);
        Assert.Equal(2, lib.Artists.Count);
        Assert.Contains(lib.Artists, a => a.Name == "Guest Singer");
    }

    [Fact]
    public void PlayerAllRangeContinuesToNextList()
    {
        using var d = new Temp();
        var f1 = d.Fx("hr.flac", "1.flac");
        var f2 = d.Fx("hr.flac", "2.flac");
        var covers = new CoverCache(d["c"]);
        var t1 = Tags.Read(f1, covers)!;
        var t2 = Tags.Read(f2, covers)!;
        using var fake = new FakeOutput();
        using var player = new Player(fake, a => a());
        player.GetNextList = last => last == t1 ? [t2] : null;
        player.Play([t1], 0, true);
        Assert.Equal(t1, player.Current);

        player.Next();
        Assert.Equal(t2, player.Current);

        player.Next();
        Assert.False(player.Playing);
    }

    [Fact]
    public async Task DlnaServerServesDescriptionBrowseAndHttpRangeAudio()
    {
        using var d = new Temp();
        var lib = new Library(new AppPaths(d["data"]));
        var f1 = d.Fx("hr.flac", "song.flac");
        await lib.Import([f1], a => { a(); return Task.CompletedTask; });
        var track = lib.Tracks[0];

        using var dlna = new DlnaServer(lib);
        dlna.Start("Test Media Server", 0);
        Assert.True(dlna.Running);
        Assert.True(dlna.Port > 0);

        using var http = new HttpClient();
        var baseUrl = $"http://127.0.0.1:{dlna.Port}";
        var desc = await http.GetStringAsync($"{baseUrl}/description.xml");
        Assert.Contains("Test Media Server", desc);
        Assert.Contains("ContentDirectory:1", desc);

        var soapReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/control/ContentDirectory")
        {
            Content = new StringContent("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><u:Browse xmlns:u=\"urn:schemas-upnp-org:service:ContentDirectory:1\"><ObjectID>songs</ObjectID><BrowseFlag>BrowseDirectChildren</BrowseFlag><StartingIndex>0</StartingIndex><RequestedCount>10</RequestedCount></u:Browse></s:Body></s:Envelope>", System.Text.Encoding.UTF8, "text/xml")
        };
        soapReq.Headers.Add("SOAPACTION", "\"urn:schemas-upnp-org:service:ContentDirectory:1#Browse\"");
        var soapResp = await http.SendAsync(soapReq);
        var soapXml = await soapResp.Content.ReadAsStringAsync();
        Assert.Contains($"/media/{track.Id}", soapXml);

        var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/media/{track.Id}");
        rangeReq.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 63);
        var rangeResp = await http.SendAsync(rangeReq);
        Assert.Equal(System.Net.HttpStatusCode.PartialContent, rangeResp.StatusCode);
        var chunk = await rangeResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(64, chunk.Length);
        Assert.Equal("fLaC", System.Text.Encoding.ASCII.GetString(chunk, 0, 4));
    }

    [Fact]
    public void DeviceAnalyzeMissingToneSkipsAlreadyTaggedAndCountsUnsupported()
    {
        using var d = new Temp();
        var musicDir = Path.Combine(d.Dir, "MUSIC");
        Directory.CreateDirectory(musicDir);
        var tagged = Path.Combine(musicDir, "tagged.flac");
        File.Copy(Temp.F("hr.flac"), tagged);
        SmfmfTag.Write(tagged, Smfmf.Write([new("STBF", new byte[36])]));
        var wav = Path.Combine(musicDir, "raw.wav");
        File.WriteAllBytes(wav, [0, 1, 2, 3]);

        var dev = Device.Manual(d.Dir);
        var res = dev.AnalyzeMissingTone(null!);
        Assert.Equal(0, res.Analysed);
        Assert.Equal(1, res.AlreadyDone);
        Assert.Equal(1, res.Unsupported);
        Assert.Equal(0, res.Failed);
    }

    [Fact]
    public void LyricsReadsEmbeddedFlacLrcAndWordTimestamps()
    {
        using var d = new Temp();
        var flac = d.Fx("hr.flac", "with-lrc.flac");
        const string lrc = "[offset:0]\n[00:05.50]<00:05.50>Let's <00:06.10>catch a movie\n[00:10.00][00:25.00]Cruel world\n";
        using (var f = TagLib.File.Create(flac))
        {
            f.Tag.Lyrics = lrc;
            f.Save();
        }

        var doc = Lyrics.ReadFromFile(flac);
        Assert.NotNull(doc);
        Assert.True(doc!.Synced);
        Assert.Equal(3, doc.Lines.Count);
        Assert.Equal(5.50, doc.Lines[0].Time, 2);
        Assert.Equal("Let's catch a movie", doc.Lines[0].Text);
        Assert.NotNull(doc.Lines[0].Words);
        Assert.Equal(2, doc.Lines[0].Words!.Count);
        Assert.Equal(10.0, doc.Lines[1].Time, 2);
        Assert.Equal("Cruel world", doc.Lines[1].Text);
        Assert.Equal(25.0, doc.Lines[2].Time, 2);

        Assert.Equal(-1, Lyrics.ActiveIndex(doc.Lines, 2.0));
        Assert.Equal(0, Lyrics.ActiveIndex(doc.Lines, 6.0));
        Assert.Equal(1, Lyrics.ActiveIndex(doc.Lines, 12.0));
        Assert.Equal(2, Lyrics.ActiveIndex(doc.Lines, 30.0));
    }

    [Fact]
    public void SignalPathClassifiesLosslessEnhancedHighAndLowQuality()
    {
        using var d = new Temp();
        var flac = d.Fx("hr.flac", "lossless.flac");
        var covers = new CoverCache(d["c"]);
        var t = Tags.Read(flac, covers)!;

        using var fake = new FakeOutput { Mode = AudioOutputMode.Exclusive };
        using var player = new Player(fake, a => a());
        var settings = new Settings { OutputMode = "exclusive", EqEnabled = false };
        player.Pipe.Volume = 1.0;
        player.Play([t], 0, false);

        // Lossless: FLAC + Exclusive + no DSP + 100% volume
        var sp1 = SignalPath.Build(player, settings);
        Assert.Equal(SignalQuality.Lossless, sp1.Quality);
        Assert.Equal(3, sp1.Stages.Count);

        // Enhanced: FLAC + Exclusive + EQ enabled
        settings.EqEnabled = true;
        var sp2 = SignalPath.Build(player, settings);
        Assert.Equal(SignalQuality.Enhanced, sp2.Quality);
        Assert.Contains(sp2.Stages, s => s.Kind == SignalStageKind.Dsp && s.Title.Contains("Equalizer"));

        // HighQuality: FLAC + Shared OS mixer
        fake.Mode = AudioOutputMode.Shared;
        settings.EqEnabled = false;
        var sp3 = SignalPath.Build(player, settings);
        Assert.Equal(SignalQuality.HighQuality, sp3.Quality);
        Assert.Contains(sp3.Stages, s => s.Kind == SignalStageKind.Mixer);

        // LowQuality: 128 kbps MP3
        var lowMp3 = new Track { Path = flac, Codec = "MP3", Bitrate = 128, SampleRate = 44100, Channels = 2 };
        fake.Mode = AudioOutputMode.Exclusive;
        player.Play([lowMp3], 0, false);
        var sp4 = SignalPath.Build(player, settings);
        Assert.Equal(SignalQuality.LowQuality, sp4.Quality);
    }

    [Fact]
    public void RankRatesSelectsExactThenSameFamilyThenCrossFamily()
    {
        // Exact match wins
        Assert.Equal(96000, DeviceOutput.RankRates(96000, r => r is 48000 or 96000 or 192000));
        // 192k on 96k-max DAC -> 96k (same 48k family, highest <= desired)
        Assert.Equal(96000, DeviceOutput.RankRates(192000, r => r is 44100 or 48000 or 96000));
        // 352.8k on 176.4k-max DAC -> 176.4k (same 44.1k family)
        Assert.Equal(176400, DeviceOutput.RankRates(352800, r => r is 44100 or 48000 or 88200 or 96000 or 176400 or 192000));
        // 44.1k on 48k/96k-only DAC -> 48k (cross-family lowest > desired since none <= 44.1k)
        Assert.Equal(48000, DeviceOutput.RankRates(44100, r => r is 48000 or 96000));
        // 88.2k on 48k/96k-only DAC -> 48k (highest <= 88.2k)
        Assert.Equal(48000, DeviceOutput.RankRates(88200, r => r is 48000 or 96000));
    }

    static void WriteTestWav(string path, int rate, int bits, bool isFloat = false, double seconds = 0.25)
    {
        int ch = 2;
        int frames = Math.Max(64, (int)(rate * seconds));
        int bytesPerSample = bits / 8;
        int dataBytes = frames * ch * bytesPerSample;
        using var bw = new BinaryWriter(File.Create(path));
        bw.Write("RIFF"u8); bw.Write(36 + dataBytes); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16);
        bw.Write((ushort)(isFloat ? 3 : 1)); // IEEE float = 3, PCM = 1
        bw.Write((ushort)ch);
        bw.Write(rate);
        bw.Write(rate * ch * bytesPerSample);
        bw.Write((ushort)(ch * bytesPerSample));
        bw.Write((ushort)bits);
        bw.Write("data"u8); bw.Write(dataBytes);
        for (int i = 0; i < frames; i++)
        {
            double s = Math.Sin(2.0 * Math.PI * 440.0 * i / rate) * 0.2;
            for (int c = 0; c < ch; c++)
            {
                if (isFloat) bw.Write((float)s);
                else if (bits == 8) bw.Write((byte)Math.Clamp((int)(s * 127 + 128), 0, 255));
                else if (bits == 16) bw.Write((short)(s * 32767));
                else if (bits == 24) { int v = (int)(s * 8388607); bw.Write((byte)v); bw.Write((byte)(v >> 8)); bw.Write((byte)(v >> 16)); }
                else if (bits == 32) bw.Write((int)(s * 2147483647.0));
            }
        }
    }

    [Fact]
    public void UncommonAndCommonBitRateMatrixSwitchesCleanly()
    {
        using var d = new Temp();
        var cases = new (int Rate, int Bits, bool IsFloat)[]
        {
            (8000, 8, false),
            (11025, 16, false),
            (16000, 16, false),
            (22050, 24, false),
            (32000, 16, false),
            (44100, 16, false),
            (44100, 24, false),
            (48000, 16, false),
            (48000, 24, false),
            (48000, 32, false),
            (48000, 32, true),
            (64000, 24, false),
            (88200, 24, false),
            (96000, 24, false),
            (96000, 32, false),
            (128000, 24, false),
            (176400, 24, false),
            (192000, 24, false),
            (192000, 32, false),
            (352800, 24, false),
            (384000, 32, false),
        };

        var covers = new CoverCache(d["c"]);
        var tracks = new List<Track>();
        foreach (var (rate, bits, flt) in cases)
        {
            var p = d[$"t_{rate}_{bits}_{(flt ? "f" : "i")}.wav"];
            WriteTestWav(p, rate, bits, flt);
            var t = Tags.Read(p, covers);
            Assert.NotNull(t);
            tracks.Add(t!);
        }

        // Verify AudioSource + SincResampler / Decimator cleanly resample every rate/bit combo to a 48 kHz-only Exclusive DAC
        foreach (var t in tracks)
        {
            var negotiated = DeviceOutput.RankRates(Math.Min(t.SampleRate, AudioSource.MaxRate), r => r == 48000);
            Assert.Equal(48000, negotiated);
            using var src = AudioSource.Open(t.Path, null, AudioSource.MaxRate, null, DsdTransport.Pcm, t.BitDepth, negotiated);
            Assert.Equal(48000, src.Rate);
            var buf = new float[4096];
            int got = src.Read(buf);
            Assert.True(got > 0, $"Failed to read resampled PCM for {t.SampleRate}Hz/{t.BitDepth}bit");
            // Verify Seek resets resampler cleanly and continues producing samples
            src.Seek(0.05);
            int afterSeek = src.Read(buf);
            Assert.True(afterSeek > 0, $"Failed after Seek for {t.SampleRate}Hz/{t.BitDepth}bit");
        }

        // If running on a Windows machine with a real audio playback device, switch through all 21 tracks live in WASAPI Exclusive!
        if (OperatingSystem.IsWindows())
        {
            using var devOut = new DeviceOutput { Mode = AudioOutputMode.Exclusive };
            var devs = devOut.Devices();
            if (devs.Count > 0)
            {
                var speaker = devs.FirstOrDefault(x => x.Name.Contains("Surface", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("Realtek", StringComparison.OrdinalIgnoreCase)).Name
                    ?? devs.FirstOrDefault(x => x.Name.Contains("Speaker", StringComparison.OrdinalIgnoreCase)).Name ?? devs[0].Name;
                string? failedMsg = null;
                using var player = new Player(devOut, _ => { }); // avoid concurrent auto-advance while matrix test steps manually
                player.SetDevice(speaker);
                player.Failed += (tr, err) => failedMsg = $"{tr.SampleRate}Hz/{tr.BitDepth}bit: {err}";
                var settings = new Settings { OutputMode = "exclusive" };
                player.Play(tracks, 0, true);
                for (int i = 0; i < tracks.Count; i++)
                {
                    if (i > 0) player.JumpTo(i);
                    Thread.Sleep(35);
                    Assert.Null(failedMsg);
                    Assert.True(player.Loaded && player.Playing, $"Track {i} ({tracks[i].SampleRate}Hz/{tracks[i].BitDepth}bit) failed to play on {speaker}");
                    var sp = SignalPath.Build(player, settings);
                    Assert.NotEmpty(sp.Stages);
                    Assert.NotNull(player.OutputTelemetry);
                    Assert.Equal(player.Pipe.Current!.Rate, player.OutputTelemetry!.SampleRate);
                }
                // Verify real-time playback speed when switching 24/48 -> 32/192 on built-in speakers
                var idx48 = tracks.FindIndex(x => x.SampleRate == 48000 && x.BitDepth == 24);
                var idx192 = tracks.FindIndex(x => x.SampleRate == 192000 && x.BitDepth == 32);
                var p48 = d["speed48.wav"]; WriteTestWav(p48, 48000, 24, false, 3.0);
                var p192 = d["speed192.wav"]; WriteTestWav(p192, 192000, 32, false, 3.0);
                var tr48 = Tags.Read(p48, covers)!; var tr192 = Tags.Read(p192, covers)!;
                player.Play([tr48, tr192], 0, true);
                Thread.Sleep(500);
                var pos48 = player.Position;
                var tel48 = player.OutputTelemetry;
                player.Next();
                Thread.Sleep(500);
                var pos192 = player.Position;
                var tel192 = player.OutputTelemetry;
                player.Stop();
                Assert.True(pos48 is >= 0.25 and <= 0.85, $"48k speed wrong: pos={pos48:0.000}s src={tr48.SampleRate} tel={tel48}");
                Assert.True(pos192 is >= 0.25 and <= 0.85, $"192k speed wrong: pos={pos192:0.000}s src={tr192.SampleRate} rate={player.Pipe.Current?.Rate} tel={tel192}");
            }
        }
    }
}
