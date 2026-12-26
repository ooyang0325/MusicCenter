using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
namespace MusicCenter.App;

/// <summary>Cover from the cache, decoded off the UI thread at the size needed.</summary>
public sealed class CoverImage : Control
{
    public static readonly StyledProperty<string?> SourceProperty = AvaloniaProperty.Register<CoverImage, string?>(nameof(Source));
    public static readonly StyledProperty<int> DecodeProperty = AvaloniaProperty.Register<CoverImage, int>(nameof(Decode), 320);
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<CoverImage, double>(nameof(Radius), 6);
    public string? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public int Decode { get => GetValue(DecodeProperty); set => SetValue(DecodeProperty, value); }
    public double Radius { get => GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    public static Func<string?, string?> Resolve = _ => null;
    static readonly LinkedList<(string Key, Bitmap Bmp)> Lru = new(); static readonly Dictionary<string, LinkedListNode<(string Key, Bitmap Bmp)>> Map = [];
    static readonly SemaphoreSlim Gate = new(4);
    Bitmap? _bmp;
    public CoverImage() => RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);

    static CoverImage() { AffectsRender<CoverImage>(RadiusProperty); SourceProperty.Changed.AddClassHandler<CoverImage>((c, _) => c.Load()); }

    public static bool TryGetCached(string src, int size, out Bitmap? bmp)
    {
        var key = src + "@" + size;
        if (Map.TryGetValue(key, out var n)) { Lru.Remove(n); Lru.AddFirst(n); bmp = n.Value.Bmp; return true; }
        bmp = null; return false;
    }

    public static async void LoadAsync(string src, int size, Action<Bitmap?> onReady)
    {
        if (TryGetCached(src, size, out var cached)) { onReady(cached); return; }
        var path = Resolve(src); if (path == null) return;
        await Gate.WaitAsync();
        Bitmap? b = null;
        try { b = await Task.Run(() => { try { using var s = File.OpenRead(path); return Bitmap.DecodeToWidth(s, size); } catch { return null; } }); }
        finally { Gate.Release(); }
        if (b == null) return;
        var key = src + "@" + size;
        if (!Map.ContainsKey(key))
        {
            Map[key] = Lru.AddFirst((key, b));
            while (Lru.Count > 320) { Map.Remove(Lru.Last!.Value.Key); Lru.RemoveLast(); }
        }
        onReady(b);
    }

    async void Load()
    {
        var src = Source; var size = Decode;
        if (src == null) { if (_bmp != null) { _bmp = null; InvalidateVisual(); } return; }
        var key = src + "@" + size;
        if (Map.TryGetValue(key, out var n))
        {
            Lru.Remove(n); Lru.AddFirst(n);
            if (!ReferenceEquals(_bmp, n.Value.Bmp)) { _bmp = n.Value.Bmp; InvalidateVisual(); }
            return;
        }
        if (_bmp != null) { _bmp = null; InvalidateVisual(); }
        var path = Resolve(src); if (path == null) return;
        await Gate.WaitAsync();
        Bitmap? b = null;
        try { if (Source == src) b = await Task.Run(() => { try { using var s = File.OpenRead(path); return Bitmap.DecodeToWidth(s, size); } catch { return null; } }); }
        finally { Gate.Release(); }
        if (b == null) return;
        if (!Map.ContainsKey(key))
        {
            Map[key] = Lru.AddFirst((key, b));
            // Dropped bitmaps are left to the finalizer: a control may still be drawing one.
            while (Lru.Count > 320) { Map.Remove(Lru.Last!.Value.Key); Lru.RemoveLast(); }
        }
        if (Source == src) { _bmp = b; InvalidateVisual(); }
    }

    public override void Render(DrawingContext c)
    {
        var r = new Rect(Bounds.Size); if (r.Width <= 0) return;
        using var _ = c.PushGeometryClip(Squircle.Path(r, Radius));
        if (_bmp is { } b)
        {
            var s = Math.Max(r.Width / b.Size.Width, r.Height / b.Size.Height); var w = r.Width / s; var h = r.Height / s;
            c.DrawImage(b, new Rect((b.Size.Width - w) / 2, (b.Size.Height - h) / 2, w, h), r); return;
        }
        if (this.TryFindResource("Tile", ActualThemeVariant, out var t)) c.FillRectangle((IBrush)t!, r);
        if (this.TryFindResource("INote", out var g) && g is Geometry geo && this.TryFindResource("Fg2", ActualThemeVariant, out var f))
        {
            var k = r.Width * .42 / 24; using var o = c.PushOpacity(.45); using var m = c.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation((r.Width - 24 * k) / 2, (r.Height - 24 * k) / 2)); c.DrawGeometry((IBrush)f!, null, geo);
        }
    }
}

/// <summary>Five clickable stars; clicking the current value clears it.</summary>
public sealed class Stars : Control
{
    public static readonly StyledProperty<int> ValueProperty = AvaloniaProperty.Register<Stars, int>(nameof(Value), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public int Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    int _hover;
    static Stars() => AffectsRender<Stars>(ValueProperty);
    public Stars() { Width = 80; Height = 24; }
    int At(double x) => Math.Clamp((int)(x / 16) + 1, 1, 5);
    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e) { var h = At(e.GetPosition(this).X); if (h == _hover) return; _hover = h; InvalidateVisual(); }
    protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e) { if (_hover == 0) return; _hover = 0; InvalidateVisual(); }
    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    { if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return; var v = At(e.GetPosition(this).X); Value = v == Value ? 0 : v; e.Handled = true; }
    static Geometry? _starGeo;
    static Avalonia.Styling.ThemeVariant? _starTheme;
    static IBrush? _starAccent, _starFg2;
    public override void Render(DrawingContext c)
    {
        var theme = ActualThemeVariant;
        if (_starGeo == null || _starTheme != theme)
        {
            _starTheme = theme;
            _starGeo = this.TryFindResource("IStar", out var g) ? g as Geometry : null;
            _starAccent = this.TryFindResource("Accent", theme, out var a) ? a as IBrush : null;
            _starFg2 = this.TryFindResource("Fg2", theme, out var f) ? f as IBrush : null;
        }
        if (_starGeo == null || _starAccent == null || _starFg2 == null) return;
        for (var i = 0; i < 5; i++)
        {
            var on = i < Value;
            if (!on && i >= _hover && Value == 0 && _hover == 0) { c.DrawEllipse(_starFg2, null, new Point(i * 16 + 8, 12), 1, 1); continue; }
            using var o = c.PushOpacity(on ? 1 : i < _hover ? .5 : .2);
            using var m = c.PushTransform(Matrix.CreateScale(.58, .58) * Matrix.CreateTranslation(i * 16 + 1, 5));
            c.DrawGeometry(on ? _starAccent : _starFg2, null, _starGeo);
        }
    }
}
