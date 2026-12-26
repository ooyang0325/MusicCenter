using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MusicCenter.Core;
using SkiaSharp;
namespace MusicCenter.App;

/// <summary>
/// Live GPU/compositor UI frame-time benchmark (--bench-ui).
/// Measures real RequestAnimationFrame cadence for:
/// 1) Library track-list smooth scrolling (500 rows)
/// 2) LyricsOverlay auto-scroll + manual smooth scroll (80 synced lines + ambient cover)
/// </summary>
static class UiBench
{
    public static int Run()
    {
        var dir = Directory.CreateTempSubdirectory("mcbench").FullName;
        try
        {
            return Program.Build().AfterSetup(_ => { }).StartWithClassicDesktopLifetime(["--bench-ui-internal", dir]);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    public static async Task Execute(MainWindow w, string tempDir, IClassicDesktopStyleApplicationLifetime lifetime)
    {
        // Generate synthetic cover + 500 tracks + 80-line LRC in tempDir
        var coverPath = Path.Combine(tempDir, "cover.jpg");
        using (var bmp = new SKBitmap(512, 512))
        {
            using var c = new SKCanvas(bmp);
            using var paint = new SKPaint
            {
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(512, 512),
                    [SKColor.Parse("#1B3A6B"), SKColor.Parse("#8B264B"), SKColor.Parse("#101824")], SKShaderTileMode.Clamp)
            };
            c.DrawRect(0, 0, 512, 512, paint);
            using var img = SKImage.FromBitmap(bmp);
            File.WriteAllBytes(coverPath, img.Encode(SKEncodedImageFormat.Jpeg, 88).ToArray());
        }
        var coverKey = w.Lib.Covers.Store(File.ReadAllBytes(coverPath));

        var lrc = new System.Text.StringBuilder();
        for (var i = 0; i < 80; i++)
        {
            var t0 = i * 2;
            lrc.AppendLine($"[{t0 / 60:00}:{t0 % 60:00}.00]<{t0 / 60:00}:{t0 % 60:00}.00>Line {i + 1}: <{t0 / 60:00}:{t0 % 60:00}.40>Let's catch <{t0 / 60:00}:{t0 % 60:00}.90>a movie <{t0 / 60:00}:{t0 % 60:00}.40>in the rain");
        }
        var dummyAudio = Path.Combine(tempDir, "bench.flac");
        File.WriteAllBytes(dummyAudio, []);
        File.WriteAllText(Path.ChangeExtension(dummyAudio, ".lrc"), lrc.ToString());

        var tracks = new List<Track>(500);
        for (var i = 0; i < 500; i++)
        {
            var t = new Track
            {
                Path = dummyAudio,
                Title = $"Benchmark Track {i + 1:000} — デート2",
                Artist = $"Artist {(i % 20) + 1}",
                Album = $"Album {(i % 15) + 1}",
                Codec = "FLAC",
                BitDepth = 24,
                SampleRate = 96000,
                Duration = 240,
                Size = 48_000_000,
                Cover = coverKey,
                Rating = (i % 5) + 1,
                Added = DateTime.UtcNow
            };
            tracks.Add(t);
        }
        w.LoadBenchTracks(tracks);
        await Task.Delay(500);

        Console.WriteLine("=== MusicCenter UI Frame Benchmark ===");

        // 1 & 2. Library smooth scroll & extreme scrub (500 rows)
        var libSv = w.GetTracksScrollViewer();
        if (libSv != null)
        {
            var libSmooth = await MeasureFrames(w, 1.5, t =>
            {
                var max = Math.Max(1, libSv.ScrollBarMaximum.Y);
                libSv.Offset = new Vector(0, Math.Min(max, t * 1800.0));
            });
            Print("1. Library Smooth Scroll", libSmooth);

            var libRes = await MeasureFrames(w, 1.5, t =>
            {
                var max = Math.Max(1, libSv.ScrollBarMaximum.Y);
                libSv.Offset = new Vector(0, (0.5 - 0.5 * Math.Cos(t * Math.PI * 1.5)) * max);
            });
            Print("2. Library Extreme Scrub (500)", libRes);

            // 3. Live column drag-resize while 500 rows are visible
            double lastPhase = 0;
            var colDrag = await MeasureFrames(w, 1.5, t =>
            {
                var phase = Math.Sin(t * Math.PI * 3.0) * 60.0;
                w.SongCols.AdjustWidth("title", phase - lastPhase);
                lastPhase = phase;
            });
            w.SongCols.ResetWidths();
            Print("3. Live Column Drag-Resize", colDrag);
        }

        // 4. Album Grid Scroll (120 covers)
        var albumTiles = Enumerable.Range(0, 120).Select(i => new Tile
        {
            Title = $"Album {i + 1:000}",
            Sub = $"Artist {(i % 20) + 1}",
            Cover = coverKey,
            Target = new Page("album", $"k{i}"),
            Tracks = [tracks[i % tracks.Count]]
        }).ToList();
        w.LoadBenchTiles(albumTiles);
        await Task.Delay(250);
        var tileSv = w.GetTilesScrollViewer();
        if (tileSv != null)
        {
            var albumGrid = await MeasureFrames(w, 1.5, t =>
            {
                var max = Math.Max(1, tileSv.ScrollBarMaximum.Y);
                tileSv.Offset = new Vector(0, (0.5 - 0.5 * Math.Cos(t * Math.PI * 1.5)) * max);
            });
            Print("4. Album Grid Scroll (120)", albumGrid);
        }

        // 5. Album List Scroll (120 rows)
        var fakeAlbums = Enumerable.Range(0, 120).Select(i => new Album
        {
            Key = $"k{i}", Title = $"Album {i + 1:000}", Artist = $"Artist {(i % 20) + 1}", IsCompilation = false,
            Tracks = [tracks[i % tracks.Count]]
        }).ToList();
        w.LoadBenchAlbumList(fakeAlbums);
        await Task.Delay(200);
        var alSv = w.GetAlbumListScrollViewer();
        if (alSv != null)
        {
            var albumListRes = await MeasureFrames(w, 1.5, t =>
            {
                var max = Math.Max(1, alSv.ScrollBarMaximum.Y);
                alSv.Offset = new Vector(0, (0.5 - 0.5 * Math.Cos(t * Math.PI * 1.5)) * max);
            });
            Print("5. Album List Scroll (120)", albumListRes);
        }

        // 6. Artist Grid Scroll (80 circular covers)
        var artistTiles = Enumerable.Range(0, 80).Select(i => new Tile
        {
            Title = $"Artist {i + 1:000}",
            Sub = "3 albums · 32 songs",
            Cover = coverKey,
            Target = new Page("artist", $"a{i}"),
            Tracks = [tracks[i % tracks.Count]],
            Radius = 200
        }).ToList();
        w.LoadBenchTiles(artistTiles);
        await Task.Delay(250);
        tileSv = w.GetTilesScrollViewer();
        if (tileSv != null)
        {
            var artistGrid = await MeasureFrames(w, 1.5, t =>
            {
                var max = Math.Max(1, tileSv.ScrollBarMaximum.Y);
                tileSv.Offset = new Vector(0, (0.5 - 0.5 * Math.Cos(t * Math.PI * 1.5)) * max);
            });
            Print("6. Artist Grid Scroll (80)", artistGrid);
        }

        // 7. Page Switch Transition Animations
        int lastStep = -1;
        var transRes = await MeasureFrames(w, 1.5, t =>
        {
            var step = (int)(t / 0.25);
            if (step != lastStep) { lastStep = step; w.TriggerViewTransition(); }
        });
        Print("7. Page Transition Animations", transRes);

        // 8 & 9. LyricsOverlay auto-scroll (word karaoke) + manual scroll
        w.OpenLyricsForBench(tracks[0], Lyrics.Parse(lrc.ToString(), "lrc"));
        await Task.Delay(300);

        var lyrAuto = await MeasureFrames(w, 1.5, t => w.StepLyricsBenchPosition(t * 20.0));
        Print("8. Lyrics Auto-Scroll + Words", lyrAuto);

        var lyrSv = w.GetLyricsScrollViewer();
        if (lyrSv != null)
        {
            var lyrMan = await MeasureFrames(w, 1.5, t =>
            {
                var max = Math.Max(1, lyrSv.ScrollBarMaximum.Y);
                lyrSv.Offset = new Vector(0, (0.5 - 0.5 * Math.Cos(t * Math.PI * 2.0)) * max);
            });
            Print("9. Lyrics Manual Scroll (80)", lyrMan);
        }

        lifetime.Shutdown(0);
    }

    static Task<List<double>> MeasureFrames(TopLevel tl, double seconds, Action<double> onFrame)
    {
        var tcs = new TaskCompletionSource<List<double>>();
        var dts = new List<double>(300);
        var sw = Stopwatch.StartNew();
        double lastMs = 0;
        void Step(TimeSpan _)
        {
            var now = sw.Elapsed.TotalMilliseconds;
            if (lastMs > 0) dts.Add(now - lastMs);
            lastMs = now;
            var elapsedSec = now / 1000.0;
            if (elapsedSec >= seconds) { tcs.TrySetResult(dts); return; }
            onFrame(elapsedSec);
            tl.RequestAnimationFrame(Step);
        }
        tl.RequestAnimationFrame(Step);
        return tcs.Task;
    }

    static void Print(string name, List<double> dts)
    {
        if (dts.Count == 0) { Console.WriteLine($"{name}: no frames"); return; }
        dts.Sort();
        var avg = dts.Average();
        var fps = 1000.0 / avg;
        var p95 = dts[(int)(dts.Count * 0.95)];
        var p99 = dts[Math.Min(dts.Count - 1, (int)(dts.Count * 0.99))];
        var pct120 = dts.Count(d => d <= 9.0) * 100.0 / dts.Count;
        Console.WriteLine($"{name,-32} | {fps,6:0.0} FPS | avg {avg,5:0.00} ms | P95 {p95,5:0.00} ms | P99 {p99,5:0.00} ms | <=9ms: {pct120,5:0.0}% ({dts.Count} frames)");
    }
}
