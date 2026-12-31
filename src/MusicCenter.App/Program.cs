using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using MusicCenter.Core;
using SkiaSharp;
namespace MusicCenter.App;

public static class Program
{
    public static string[] Args = [];
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return SelfTest.Run();
        if (args.Contains("--bench-dsp")) return DspBench.Run();
        if (args.Contains("--bench-ui")) return UiBench.Run();
        Args = args;
        return Build().StartWithClassicDesktopLifetime(args);
    }
    public static AppBuilder Build() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        .With(new Win32PlatformOptions
        {
            RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software],
            CompositionMode = [Win32CompositionMode.LowLatencyDxgiSwapChain, Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition],
            OverlayPopups = true
        })
        .With(new SkiaOptions { MaxGpuResourceSizeBytes = 256 * 1024 * 1024 })
        .With(new FontManagerOptions { FontFallbacks = Fallbacks() })
        .With(new MacOSPlatformOptions { ShowInDock = true });
    // Inter has no CJK glyphs; name the system font so Han characters use local forms.
    static FontFallback[] Fallbacks() => (OperatingSystem.IsMacOS() ? new[] { "PingFang TC", "Hiragino Sans" } : OperatingSystem.IsWindows() ? ["Microsoft JhengHei UI", "Yu Gothic UI"] : ["Noto Sans CJK TC", "Noto Sans TC", "WenQuanYi Micro Hei"])
        .Select(f => new FontFallback { FontFamily = new FontFamily(f) }).ToArray();
}

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            var benchIdx = Array.IndexOf(d.Args ?? [], "--bench-ui-internal");
            var benchDir = benchIdx >= 0 && benchIdx + 1 < (d.Args?.Length ?? 0) ? d.Args![benchIdx + 1] : null;
            var lib = new Library(benchDir != null ? new AppPaths(Path.Combine(benchDir, "data")) : new AppPaths(), Shrink); L.Init(lib.Settings.Language); SetTheme(lib.Settings.Theme);
            var w = new MainWindow(lib, new DeviceOutput()); d.MainWindow = w; d.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (benchDir != null)
            {
                w.Opened += async (_, _) => await UiBench.Execute(w, benchDir, d);
            }
            else
            {
                if (this.TryGetFeature<IActivatableLifetime>() is { } al)
                    al.Activated += (_, e) => { if (e is FileActivatedEventArgs f) w.OpenFiles(f.Files.Select(x => x.TryGetLocalPath()).OfType<string>().ToList()); };
                if (Program.Args.Where(a => File.Exists(a) || Directory.Exists(a)).ToList() is { Count: > 0 } files) w.Opened += (_, _) => w.OpenFiles(files);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
    public static void SetTheme(string t) => Current!.RequestedThemeVariant = t switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };

    /// <summary>Covers are cached as JPEG, 640 px on the long side.</summary>
    public static byte[]? Shrink(byte[] data)
    {
        using var b = SKBitmap.Decode(data); if (b == null) return null;
        var k = Math.Min(1f, 640f / Math.Max(b.Width, b.Height));
        using var s = new SKBitmap(Math.Max(1, (int)(b.Width * k)), Math.Max(1, (int)(b.Height * k)), SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(s)) { c.Clear(SKColors.White); using var i = SKImage.FromBitmap(b); c.DrawImage(i, new SKRect(0, 0, s.Width, s.Height), new SKSamplingOptions(SKCubicResampler.Mitchell)); }
        using var img = SKImage.FromBitmap(s); using var o = img.Encode(SKEncodedImageFormat.Jpeg, 88); return o.ToArray();
    }
}

/// <summary>--self-test: checks the native libraries on this machine without a window.</summary>
static class SelfTest
{
    public static int Run()
    {
        var bad = 0; var dir = Directory.CreateTempSubdirectory("mcself").FullName;
        void Check(string n, Func<string> f) { try { Console.WriteLine($"ok    {n}: {f()}"); } catch (Exception e) { bad++; Console.WriteLine($"FAIL  {n}: {e.GetBaseException().Message}"); } }
        Console.WriteLine($"Music Center {typeof(SelfTest).Assembly.GetName().Version} on {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}");
        var flac = Path.Combine(dir, "a.flac");
        Check("FLAC encoder", () => { using var s = File.Create(flac); using var w = new FlacWriter(s, 96000, 24); var x = new float[96000 * 2]; for (var i = 0; i < x.Length; i++) x[i] = MathF.Sin(i / 40f) * .2f; w.Write(x); return "1 s, 24-bit/96 kHz"; });
        Check("FFmpeg decoder", () => { using var a = AudioSource.Open(flac); var b = new float[8192]; int n = 0, g; while ((g = a.Read(b)) > 0) n += g; return n == 192000 ? $"{n / 2} frames" : throw new Exception($"got {n / 2} frames"); });
        Check("MP3 encoder", () => { var t = Tags.Read(flac, new CoverCache(dir))!; Converter.Convert(t, Path.Combine(dir, "a.mp3"), TargetFormat.Mp3, 128); return new FileInfo(Path.Combine(dir, "a.mp3")).Length + " bytes"; });
        Check("Skia", () => { using var b = new SKBitmap(900, 900); using var i = SKImage.FromBitmap(b); return App.Shrink(i.Encode().ToArray())!.Length + " bytes"; });
        Check("Audio devices", () => { using var o = new DeviceOutput(); var d = o.Devices(); return d.Count == 0 ? "none found" : string.Join(", ", d.Select(x => x.Name + (x.Default ? " (default)" : ""))); });
        Console.WriteLine("AAC encoder: " + (Converter.CanEncode(TargetFormat.Aac, 256) ? "available" : "not available (needs afconvert or ffmpeg)"));
        try { Directory.Delete(dir, true); } catch { }
        return bad;
    }
}
