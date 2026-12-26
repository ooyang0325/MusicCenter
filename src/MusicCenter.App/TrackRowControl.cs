using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
namespace MusicCenter.App;

/// <summary>
/// Single-visual high-speed Skia-drawn row for TrackRow inside VirtualizingStackPanel.
/// Eliminates ~22 child controls and 25+ bindings per recycled row so 500+ track lists scroll at 120 FPS.
/// </summary>
public sealed class TrackRowControl : Control
{
    TrackRow? _row;
    SongColumnsModel? _cols;
    Bitmap? _bmp;
    string? _bmpSrc;
    int _starHover;
    double _starX = -1;
    static readonly Dictionary<(string Text, int MaxW, int Size, bool Bold, bool Cur, ThemeVariant Theme, TextAlignment Align), FormattedText> SharedFtCache = [];

    static ThemeVariant? _cachedTheme;
    static IBrush? _fg, _fg2, _accent, _accentText, _tile;
    static Geometry? _playGeo, _starGeo, _noteGeo;
    static readonly IBrush HrBg = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#FCE166"), 0), new GradientStop(Color.Parse("#E89D2C"), 1) }
    };
    static readonly IPen HrPen = new Pen(new SolidColorBrush(Color.Parse("#14120E")), 1);
    static readonly IBrush HrFg = new SolidColorBrush(Color.Parse("#14120E"));
    static Typeface _tfRegular, _tfSemi, _tfExtraBold;
    static bool _tfInit;

    public TrackRowControl()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
        DataContextChanged += (_, _) => Bind(DataContext as TrackRow);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_row != null) _row.PropertyChanged -= OnRowChanged;
        if (_cols != null) _cols.PropertyChanged -= OnColsChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_row != null) { _row.PropertyChanged -= OnRowChanged; _row.PropertyChanged += OnRowChanged; }
        if (_cols != null) { _cols.PropertyChanged -= OnColsChanged; _cols.PropertyChanged += OnColsChanged; }
    }

    void Bind(TrackRow? r)
    {
        if (_row != null) _row.PropertyChanged -= OnRowChanged;
        if (_cols != null) _cols.PropertyChanged -= OnColsChanged;
        _row = r;
        _cols = r?.Cols;
        _starHover = 0;
        if (_row != null) _row.PropertyChanged += OnRowChanged;
        if (_cols != null) _cols.PropertyChanged += OnColsChanged;
        LoadCover(r?.T.Cover);
        InvalidateMeasure();
        InvalidateVisual();
    }

    void OnRowChanged(object? s, PropertyChangedEventArgs e) => InvalidateVisual();
    void OnColsChanged(object? s, PropertyChangedEventArgs e) { InvalidateMeasure(); InvalidateVisual(); }

    void LoadCover(string? src)
    {
        if (src == _bmpSrc) return;
        _bmpSrc = src;
        _bmp = null;
        if (src == null) return;
        if (CoverImage.TryGetCached(src, 72, out var cached)) { _bmp = cached; return; }
        var expected = src;
        CoverImage.LoadAsync(src, 72, bmp =>
        {
            if (_bmpSrc == expected && bmp != null) { _bmp = bmp; InvalidateVisual(); }
        });
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_cols == null) return new Size(0, 56);
        double w = 12 + 40 + _cols.TitleW + 16;
        if (_cols.ShowHr) w += _cols.HrW;
        if (_cols.ShowArtist) w += _cols.ArtistW;
        if (_cols.ShowAlbum) w += _cols.AlbumW;
        if (_cols.ShowRating) w += _cols.RatingW;
        if (_cols.ShowFormat) w += _cols.FormatW;
        if (_cols.ShowLength) w += _cols.LengthW;
        if (_cols.ShowSize) w += _cols.SizeW;
        if (_cols.ShowGenre) w += _cols.GenreW;
        if (_cols.ShowYear) w += _cols.YearW;
        if (_cols.ShowPlays) w += _cols.PlaysW;
        var h = double.IsInfinity(availableSize.Height) ? 56 : availableSize.Height;
        return new Size(w, h);
    }

    void EnsureResources()
    {
        var theme = ActualThemeVariant;
        if (_cachedTheme == theme && _fg != null && _tfInit) return;
        _cachedTheme = theme;
        _fg = this.TryFindResource("Fg", theme, out var v1) ? v1 as IBrush : Brushes.White;
        _fg2 = this.TryFindResource("Fg2", theme, out var v2) ? v2 as IBrush : Brushes.Gray;
        _accent = this.TryFindResource("Accent", theme, out var v3) ? v3 as IBrush : Brushes.Gold;
        _accentText = this.TryFindResource("AccentText", theme, out var v4) ? v4 as IBrush : Brushes.Gold;
        _tile = this.TryFindResource("Tile", theme, out var v5) ? v5 as IBrush : Brushes.DimGray;
        _playGeo ??= this.TryFindResource("IPlay", out var g1) ? g1 as Geometry : null;
        _starGeo ??= this.TryFindResource("IStar", out var g2) ? g2 as Geometry : null;
        _noteGeo ??= this.TryFindResource("INote", out var g3) ? g3 as Geometry : null;
        var ff = this.TryFindResource("AppFont", out var fObj) && fObj is FontFamily f ? f : FontFamily.Default;
        _tfRegular = new Typeface(ff, FontStyle.Normal, FontWeight.Normal);
        _tfSemi = new Typeface(ff, FontStyle.Normal, FontWeight.SemiBold);
        _tfExtraBold = new Typeface(ff, FontStyle.Normal, FontWeight.ExtraBold);
        _tfInit = true;
    }

    double ResDouble(string key, double fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var v) == true && v is double d ? d : fallback;

    public override void Render(DrawingContext c)
    {
        if (_row == null || _cols == null) return;
        EnsureResources();
        var h = Bounds.Height;
        if (h <= 0) return;

        // Hit-testable transparent background
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var fsBase = ResDouble("FsBase", 14);
        var fsSm = ResDouble("FsSm", 12);
        var covSz = Math.Min(h - 6, ResDouble("TrackCoverSize", 38));
        var cur = _row.IsCurrent;
        var mainBrush = cur ? _accentText! : _fg!;
        var secBrush = cur ? _accentText! : _fg2!;
        var mainTf = cur ? _tfSemi : _tfRegular;

        double x = 12;

        // 1. Track # or Play icon (40px)
        if (cur && _playGeo != null)
        {
            var scale = 12.0 / 24.0;
            using (c.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, (h - 12) / 2)))
                c.DrawGeometry(_accent!, null, _playGeo);
        }
        else
        {
            DrawText(c, 0, _row.No.ToString(), _tfRegular, fsSm, _fg2!, cur, x, h, 36, false);
        }
        x += 40;

        // 2. Title + Cover
        using (c.PushTransform(Matrix.CreateTranslation(x, (h - covSz) / 2)))
        using (c.PushGeometryClip(Squircle.Path(new Rect(0, 0, covSz, covSz), 5)))
        {
            var localRect = new Rect(0, 0, covSz, covSz);
            if (_bmp != null)
            {
                var s = Math.Max(covSz / _bmp.Size.Width, covSz / _bmp.Size.Height);
                var sw = covSz / s; var sh = covSz / s;
                c.DrawImage(_bmp, new Rect((_bmp.Size.Width - sw) / 2, (_bmp.Size.Height - sh) / 2, sw, sh), localRect);
            }
            else
            {
                c.FillRectangle(_tile!, localRect);
                if (_noteGeo != null)
                {
                    var k = covSz * 0.42 / 24.0;
                    using (c.PushOpacity(0.45))
                    using (c.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation((covSz - 24 * k) / 2, (covSz - 24 * k) / 2)))
                        c.DrawGeometry(_fg2!, null, _noteGeo);
                }
            }
        }
        DrawText(c, 1, _row.Title, mainTf, fsBase, mainBrush, cur, x + covSz + 12, h, Math.Max(20, _cols.TitleW - covSz - 24), false);
        x += _cols.TitleW;

        // 3. HR column
        if (_cols.ShowHr)
        {
            if (_row.T.IsHiRes)
            {
                const double bw = 28, bh = 18;
                var br = new Rect(x + (_cols.HrW - bw) / 2, (h - bh) / 2, bw, bh);
                c.DrawRectangle(HrBg, HrPen, br, 4, 4);
                DrawText(c, 2, "HR", _tfExtraBold, 9.5, HrFg, false, br.X, h, bw, false, TextAlignment.Center);
            }
            x += _cols.HrW;
        }

        // 4. Artist
        if (_cols.ShowArtist) { DrawText(c, 3, _row.Artist, mainTf, fsBase, secBrush, cur, x, h, Math.Max(10, _cols.ArtistW - 10), false); x += _cols.ArtistW; }
        // 5. Album
        if (_cols.ShowAlbum) { DrawText(c, 4, _row.Album, mainTf, fsBase, secBrush, cur, x, h, Math.Max(10, _cols.AlbumW - 10), false); x += _cols.AlbumW; }

        // 6. Rating stars
        if (_cols.ShowRating)
        {
            _starX = x;
            if (_starGeo != null)
            {
                var sy = (h - 24) / 2;
                var val = _row.Rating;
                for (var i = 0; i < 5; i++)
                {
                    var on = i < val;
                    if (!on && i >= _starHover && val == 0 && _starHover == 0)
                    {
                        c.DrawEllipse(_fg2!, null, new Point(x + i * 16 + 8, sy + 12), 1, 1);
                        continue;
                    }
                    using (c.PushOpacity(on ? 1 : i < _starHover ? 0.5 : 0.2))
                    using (c.PushTransform(Matrix.CreateScale(0.58, 0.58) * Matrix.CreateTranslation(x + i * 16 + 1, sy + 5)))
                        c.DrawGeometry(on ? _accent! : _fg2!, null, _starGeo);
                }
            }
            x += _cols.RatingW;
        }
        else _starX = -1;

        // 7. Format
        if (_cols.ShowFormat) { DrawText(c, 5, _row.Format, _tfRegular, fsSm, secBrush, cur, x, h, Math.Max(10, _cols.FormatW - 10), false); x += _cols.FormatW; }
        // 8. Length
        if (_cols.ShowLength) { DrawText(c, 6, _row.Length, mainTf, fsBase, secBrush, cur, x, h, Math.Max(10, _cols.LengthW - 12), true); x += _cols.LengthW; }
        // 9. File size
        if (_cols.ShowSize) { DrawText(c, 7, _row.FileSize, _tfRegular, fsSm, secBrush, cur, x, h, Math.Max(10, _cols.SizeW - 12), true); x += _cols.SizeW; }
        // 10. Genre
        if (_cols.ShowGenre) { DrawText(c, 8, _row.Genre, _tfRegular, fsSm, secBrush, cur, x, h, Math.Max(10, _cols.GenreW - 10), false); x += _cols.GenreW; }
        // 11. Year
        if (_cols.ShowYear) { DrawText(c, 9, _row.Year, _tfRegular, fsSm, secBrush, cur, x, h, Math.Max(10, _cols.YearW - 12), true); x += _cols.YearW; }
        // 12. Plays
        if (_cols.ShowPlays) { DrawText(c, 10, _row.Plays, _tfRegular, fsSm, secBrush, cur, x, h, Math.Max(10, _cols.PlaysW - 12), true); }
    }

    void DrawText(DrawingContext c, int slot, string text, Typeface tf, double size, IBrush brush, bool cur, double x, double rowH, double maxW, bool right, TextAlignment? align = null)
    {
        if (string.IsNullOrEmpty(text) || maxW <= 4) return;
        var theme = ActualThemeVariant;
        var ta = align ?? (right ? TextAlignment.Right : TextAlignment.Left);
        var key = (text, (int)Math.Round(maxW), (int)Math.Round(size * 2), tf.Weight != FontWeight.Normal, cur, theme, ta);
        if (!SharedFtCache.TryGetValue(key, out var ft))
        {
            if (SharedFtCache.Count > 2048) SharedFtCache.Clear();
            ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, size, brush)
            {
                MaxTextWidth = maxW,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = ta
            };
            SharedFtCache[key] = ft;
        }
        c.DrawText(ft, new Point(x, (rowH - ft.Height) / 2));
    }

    int StarAt(Point p) => _starX >= 0 && p.X >= _starX && p.X < _starX + 80 ? Math.Clamp((int)((p.X - _starX) / 16) + 1, 1, 5) : 0;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var s = StarAt(e.GetPosition(this));
        if (s == _starHover) return;
        _starHover = s;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        if (_starHover == 0) return;
        _starHover = 0;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_row == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var s = StarAt(e.GetPosition(this));
        if (s > 0) { _row.Rating = s == _row.Rating ? 0 : s; e.Handled = true; }
    }
}
