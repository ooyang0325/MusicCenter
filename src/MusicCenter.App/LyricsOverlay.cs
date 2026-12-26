using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using MusicCenter.Core;
using SkiaSharp;
using Track = MusicCenter.Core.Track;
namespace MusicCenter.App;

/// <summary>Apple Music-style full-window immersive synchronized lyrics view with ambient blurred cover background.</summary>
public sealed class LyricsOverlay : UserControl
{
    MainWindow? _host;
    readonly Image _bgImg;
    readonly CoverImage _cover;
    readonly TextBlock _title, _sub, _elapsed, _remaining, _audioSpec, _emptyMsg;
    readonly Border _hrBadge, _specBadge;
    readonly Avalonia.Controls.Shapes.Ellipse _specDot;
    readonly Slider _seek, _vol;
    readonly PathIcon _playIcon, _muteIcon;
    readonly Button _bShuffle, _bRepeat;
    readonly TextBlock _repeatOne;
    readonly ScrollViewer _scroll;
    readonly StackPanel _linesPanel;
    readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };

    Track? _loadedTrack;
    LyricsDocument? _doc;
    readonly List<LineVisual> _visuals = [];
    LyricLine[] _cachedLines = [];
    int _activeIdx = -2;
    bool _draggingSeek, _settingUi;
    DateTime _manualScrollUntil = DateTime.MinValue;
    double _autoTargetY, _lastAutoY;
    bool _autoScrolling;
    TimeSpan _lastAnimTs;

    sealed class LineVisual
    {
        public required LyricLine Line;
        public required Border Root;
        public required TextBlock Text;
        public required bool IsDots;
    }

    public LyricsOverlay()
    {
        Opacity = 0;
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(240), Easing = new CubicEaseOut() }];

        _bgImg = new Image { Stretch = Stretch.UniformToFill, Opacity = 0.72 };
        RenderOptions.SetBitmapInterpolationMode(_bgImg, BitmapInterpolationMode.LowQuality);
        var bgScrim = new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#CC101014"), 0),
                    new GradientStop(Color.Parse("#A814141A"), 0.5),
                    new GradientStop(Color.Parse("#D60B0B0F"), 1)
                }
            }
        };

        // ---- Top bar ----
        var closeBtn = PillButton("IClose", 14, () => Hide());
        var topLeft = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#33FFFFFF")),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24, 20, 0, 0),
            Child = closeBtn
        };

        _muteIcon = new PathIcon { Width = 16, Height = 16, Foreground = Brushes.White };
        var muteBtn = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(16), Content = _muteIcon };
        muteBtn.Click += (_, _) => { if (_host == null) return; _host.Lib.Settings.Muted = !_host.Lib.Settings.Muted; _host.ApplyVolumePublic(); _host.Lib.MarkDirty(); SyncControls(); };
        _vol = new Slider { Minimum = 0, Maximum = 1, Width = 100, VerticalAlignment = VerticalAlignment.Center, Classes = { "seek" } };
        _vol.PropertyChanged += (_, e) =>
        {
            if (_settingUi || _host == null || e.Property != RangeBase.ValueProperty) return;
            _host.Lib.Settings.Volume = _vol.Value; _host.Lib.Settings.Muted = false; _host.ApplyVolumePublic(); _host.Lib.MarkDirty();
        };
        var topRight = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#33FFFFFF")),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(12, 4, 14, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 20, 24, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _vol, muteBtn } }
        };

        // ---- Left column: Album art + metadata + bit depth / sample rate + controls ----
        _cover = new CoverImage { Width = 400, Height = 400, Radius = 20, Decode = 800 };
        var coverShadow = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderBrush = new SolidColorBrush(Color.Parse("#28FFFFFF")),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _cover
        };

        _title = new TextBlock { FontSize = 24, LineHeight = 34, FontWeight = FontWeight.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        _hrBadge = new Border { Classes = { "hr" }, Margin = new Thickness(10, 0, 0, 0), IsVisible = false, Child = new TextBlock { Text = "Hi-Res" } };
        var titleRow = new DockPanel { Margin = new Thickness(0, 24, 0, 4) };
        DockPanel.SetDock(_hrBadge, Dock.Right);
        titleRow.Children.AddRange([_hrBadge, _title]);

        _sub = new TextBlock { FontSize = 15, LineHeight = 22, Foreground = new SolidColorBrush(Color.Parse("#B8FFFFFF")), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 16) };

        _seek = new Slider { Minimum = 0, Maximum = 1, Classes = { "seek" }, HorizontalAlignment = HorizontalAlignment.Stretch };
        _seek.AddHandler(PointerPressedEvent, (_, _) => _draggingSeek = true, RoutingStrategies.Tunnel);
        _seek.AddHandler(PointerReleasedEvent, (_, _) => { if (_draggingSeek && _host != null) { _draggingSeek = false; _host.Player.Seek(_seek.Value); TickSync(); } }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        _seek.AddHandler(PointerCaptureLostEvent, (_, _) => { if (_draggingSeek && _host != null) { _draggingSeek = false; _host.Player.Seek(_seek.Value); TickSync(); } });
        _seek.PropertyChanged += (_, e) =>
        {
            if (!_settingUi && _host != null && e.Property == RangeBase.ValueProperty)
            {
                if (_draggingSeek) UpdateTimeLabels(_seek.Value, _seek.Maximum);
                else _host.Player.Seek(_seek.Value);
            }
        };

        _elapsed = new TextBlock { FontSize = 12, LineHeight = 18, Foreground = new SolidColorBrush(Color.Parse("#A6FFFFFF")), FontFeatures = [new FontFeature { Tag = "tnum" }], VerticalAlignment = VerticalAlignment.Center };
        _remaining = new TextBlock { FontSize = 12, LineHeight = 18, Foreground = new SolidColorBrush(Color.Parse("#A6FFFFFF")), FontFeatures = [new FontFeature { Tag = "tnum" }], HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _audioSpec = new TextBlock { FontSize = 12, LineHeight = 18, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#E6FFFFFF")), LetterSpacing = 0.3, TextTrimming = TextTrimming.CharacterEllipsis };
        _specDot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        var specGap = new Border { Width = 6 };
        DockPanel.SetDock(_specDot, Dock.Left);
        DockPanel.SetDock(specGap, Dock.Left);
        _specBadge = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#24FFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse("#38FFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 3),
            Margin = new Thickness(0, 6, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new DockPanel { Children = { _specDot, specGap, _audioSpec } }
        };
        _specBadge.PointerPressed += (_, e) => { _host?.ShowSignalPath(_specBadge); e.Handled = true; };
        var timeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(4, 4, 4, 0) };
        Grid.SetColumn(_remaining, 1);
        timeRow.Children.AddRange([_elapsed, _remaining]);
        var timeSpecGrid = new StackPanel { Children = { timeRow, _specBadge } };

        _bShuffle = IconBtn("IShuffle", 16, () => { if (_host != null) _host.SetShufflePublic(!_host.Player.Shuffle); });
        var bPrev = IconBtn("IPrev", 22, () => _host?.Player.Previous());
        _playIcon = new PathIcon { Width = 30, Height = 30, Foreground = Brushes.White };
        var bPlay = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Width = 54, Height = 54, CornerRadius = new CornerRadius(27), Padding = new Thickness(0), Content = _playIcon };
        bPlay.Click += (_, _) => _host?.Player.Toggle();
        var bNext = IconBtn("INext", 22, () => _host?.Player.Next());
        _repeatOne = new TextBlock { Text = "1", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -4, 0), IsVisible = false };
        var repPanel = new Panel { Children = { new PathIcon { Width = 17, Height = 17, Foreground = Brushes.White, [!PathIcon.DataProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("IRepeat") }, _repeatOne } };
        _bRepeat = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(0), Content = repPanel };
        _bRepeat.Click += (_, _) =>
        {
            if (_host == null) return;
            var r = (RepeatMode)(((int)_host.Player.Repeat + 2) % 3);
            _host.Player.SetRepeat(r); _host.Lib.Settings.Repeat = r; _host.Lib.MarkDirty();
        };

        var controlsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 18,
            Children = { _bShuffle, bPrev, bPlay, bNext, _bRepeat }
        };

        var leftCol = new StackPanel
        {
            Width = 400,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { coverShadow, titleRow, _sub, _seek, timeSpecGrid, controlsRow }
        };
        SizeChanged += (_, e) =>
        {
            var side = Math.Clamp(Math.Min(e.NewSize.Width * 0.32, e.NewSize.Height - 280), 300, 460);
            _cover.Width = _cover.Height = side;
            leftCol.Width = side;
        };

        // ---- Right column: Apple Music rolling lyrics ----
        _linesPanel = new StackPanel { Spacing = 26, Margin = new Thickness(24, 180, 56, 380) };
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = _linesPanel
        };
        SmoothScroll.Attach(_scroll, 110);
        _scroll.AddHandler(PointerWheelChangedEvent, (_, _) => { _autoScrolling = false; _manualScrollUntil = DateTime.UtcNow.AddSeconds(4); }, RoutingStrategies.Tunnel);

        _emptyMsg = new TextBlock
        {
            FontSize = 26,
            LineHeight = 38,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#66FFFFFF")),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsVisible = false
        };

        var rightPane = new Panel { Children = { _scroll, _emptyMsg } };

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("44*,56*"), Margin = new Thickness(32, 64, 16, 24) };
        Grid.SetColumn(rightPane, 1);
        split.Children.AddRange([leftCol, rightPane]);

        Content = new Panel
        {
            Background = new SolidColorBrush(Color.Parse("#FF101014")),
            Children = { _bgImg, bgScrim, split, topLeft, topRight }
        };

        _syncTimer.Tick += (_, _) => TickSync();
    }

    static Button PillButton(string iconKey, double size, Action onClick)
    {
        var icon = new PathIcon { Width = size, Height = size, Foreground = Brushes.White, [!PathIcon.DataProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(iconKey) };
        var b = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(16), Content = icon };
        b.Click += (_, _) => onClick();
        return b;
    }

    static Button IconBtn(string iconKey, double size, Action onClick)
    {
        var icon = new PathIcon { Width = size, Height = size, Foreground = Brushes.White, [!PathIcon.DataProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(iconKey) };
        var b = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Width = 40, Height = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(20), Content = icon };
        b.Click += (_, _) => onClick();
        return b;
    }

    public void Bind(MainWindow host)
    {
        _host = host;
        host.Player.Changed += () => { if (IsVisible) RefreshTrack(); };
    }

    public void Show()
    {
        if (_host != null) _host.SetMainDockVisible(false);
        IsVisible = true;
        RefreshTrack();
        _syncTimer.Start();
        Opacity = 0;
        Dispatcher.UIThread.Post(() => Opacity = 1, DispatcherPriority.Render);
    }

    public void Hide()
    {
        _syncTimer.Stop();
        _autoScrolling = false;
        Opacity = 0;
        IsVisible = false;
        if (_host != null) _host.SetMainDockVisible(true);
    }

    public void Toggle() { if (IsVisible) Hide(); else Show(); }

    public void RefreshTrack()
    {
        if (_host == null) return;
        var t = _host.Player.Current;
        SyncControls();
        if (t == _loadedTrack) return;
        _loadedTrack = t;
        _activeIdx = -2;
        _autoScrolling = false;
        _manualScrollUntil = DateTime.MinValue;

        if (t == null)
        {
            _cover.Source = null; _bgImg.Source = null;
            _title.Text = ""; _sub.Text = ""; _hrBadge.IsVisible = false; _specBadge.IsVisible = false;
            _linesPanel.Children.Clear(); _visuals.Clear();
            _emptyMsg.Text = L.T("nolyrics"); _emptyMsg.IsVisible = true;
            return;
        }

        _cover.Source = t.Cover;
        LoadAmbientBg(t.Cover);
        _title.Text = t.DisplayTitle;
        _sub.Text = (t.Artist == "" ? L.T("unknownartist") : t.Artist) + (t.Album != "" ? " — " + t.Album : "");
        _hrBadge.IsVisible = t.IsHiRes;
        _audioSpec.Text = FormatAudioSpec(t, _host.Player);
        _specBadge.IsVisible = _audioSpec.Text.Length > 0;

        _settingUi = true;
        _seek.Maximum = Math.Max(1, t.Duration);
        _settingUi = false;

        var path = t.Path;
        _ = Task.Run(() => Lyrics.ReadFromFile(path)).ContinueWith(task =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_loadedTrack?.Path != path) return;
                BuildLyricsUi(task.Result);
                TickSync();
            });
        });
    }

    void LoadAmbientBg(string? coverName)
    {
        var path = CoverImage.Resolve(coverName);
        if (path == null || !File.Exists(path)) { _bgImg.Source = null; return; }
        _ = Task.Run(() =>
        {
            try
            {
                using var src = SKBitmap.Decode(path);
                if (src == null) return null;
                const int sz = 160;
                using var dst = new SKBitmap(sz, sz, SKColorType.Rgba8888, SKAlphaType.Premul);
                using (var canvas = new SKCanvas(dst))
                using (var filter = SKImageFilter.CreateBlur(18f, 18f))
                using (var paint = new SKPaint { ImageFilter = filter, IsAntialias = true })
                {
                    canvas.Clear(SKColors.Black);
                    canvas.DrawBitmap(src, new SKRect(-24, -24, sz + 24, sz + 24), paint);
                }
                using var img = SKImage.FromBitmap(dst);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                using var ms = new MemoryStream(data.ToArray());
                return new Bitmap(ms);
            }
            catch { return null; }
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (_loadedTrack?.Cover == coverName) _bgImg.Source = t.Result;
        }));
    }

    static string FormatAudioSpec(Track t, Player p)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(t.Codec)) parts.Add(t.Codec);
        if (t.Codec.StartsWith("DSD", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"1-bit / {Fmt.Rate(t.SampleRate)}");
            if (p.ActiveDsdKind is { } dk) parts.Add(dk);
        }
        else if (t.BitDepth > 0 && t.SampleRate > 0)
        {
            parts.Add($"{t.BitDepth}-bit / {Fmt.Rate(t.SampleRate)}");
        }
        else if (t.SampleRate > 0)
        {
            parts.Add(t.Bitrate > 0 ? $"{Fmt.Rate(t.SampleRate)} · {t.Bitrate} kbps" : Fmt.Rate(t.SampleRate));
        }
        if (p.DseeActive) parts.Add("DSEE Ultimate");
        return string.Join(" · ", parts);
    }

    void SyncControls()
    {
        if (_host == null) return;
        var p = _host.Player;
        _playIcon.Data = (Geometry)_host.FindResource(p.Playing ? "IPause" : "IPlay")!;
        _muteIcon.Data = (Geometry)_host.FindResource(_host.Lib.Settings.Muted || _host.Lib.Settings.Volume == 0 ? "IMute" : "IVolume")!;
        _bShuffle.Opacity = p.Shuffle ? 1.0 : 0.48;
        _bRepeat.Opacity = p.Repeat != RepeatMode.Off ? 1.0 : 0.48;
        _repeatOne.IsVisible = p.Repeat == RepeatMode.One;
        if (_loadedTrack != null)
        {
            _audioSpec.Text = FormatAudioSpec(_loadedTrack, p);
            var sp = SignalPath.Build(p, _host.Lib.Settings);
            _specDot.Fill = new SolidColorBrush(MainWindow.SignalColor(sp.Quality));
            ToolTip.SetTip(_specBadge, L.T("signalpath"));
        }
        _settingUi = true;
        _vol.Value = _host.Lib.Settings.Volume;
        _settingUi = false;
    }

    void BuildLyricsUi(LyricsDocument? doc)
    {
        _doc = doc;
        _linesPanel.Children.Clear();
        _visuals.Clear();
        _activeIdx = -2;
        _scroll.Offset = default;

        if (doc == null || doc.Lines.Count == 0)
        {
            _emptyMsg.Text = L.T("nolyrics");
            _emptyMsg.IsVisible = true;
            return;
        }
        _emptyMsg.IsVisible = false;

        // Add intro instrumental dots if first lyric starts after 3 seconds
        if (doc.Synced && doc.Lines[0].Time >= 3.0)
            AddLineVisual(new LyricLine(0, "•  •  •"), true, false);

        foreach (var line in doc.Lines)
        {
            var isGap = doc.Synced && line.Text.Length == 0;
            AddLineVisual(isGap ? line with { Text = "•  •  •" } : line, isGap, doc.Synced);
        }
        _cachedLines = _visuals.Select(v => v.Line).ToArray();
    }

    void AddLineVisual(LyricLine line, bool isDots, bool clickable)
    {
        var tb = new TextBlock
        {
            Text = line.Text,
            FontSize = isDots ? 28 : 38,
            FontWeight = FontWeight.Bold,
            LineHeight = isDots ? 36 : 52,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap
        };
        var root = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(10),
            Opacity = _doc?.Synced == true ? 0.34 : 0.9,
            RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            RenderTransform = TransformOperations.Parse(_doc?.Synced == true ? "scale(0.95)" : "scale(1)"),
            Cursor = clickable && !isDots ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
            Transitions =
            [
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new CubicEaseOut() },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new CubicEaseOut() }
            ],
            Child = tb
        };
        if (clickable && !isDots)
        {
            root.PointerPressed += (_, _) =>
            {
                if (_host == null || line.Time < 0) return;
                _manualScrollUntil = DateTime.MinValue;
                _host.Player.Seek(line.Time);
                TickSync();
            };
            root.PointerEntered += (_, _) => { root.Effect = null; if (root.Opacity < 0.75) root.Opacity = 0.75; };
            root.PointerExited += (_, _) => ApplyLineStyle(_visuals.FindIndex(v => v.Root == root));
        }
        _visuals.Add(new LineVisual { Line = line, Root = root, Text = tb, IsDots = isDots });
        _linesPanel.Children.Add(root);
    }

    void TickSync()
    {
        if (!IsVisible || _host == null) return;
        var t = _host.Player.Current;
        if (t == null) return;
        var pos = Math.Min(_host.Player.Position, t.Duration);
        if (!_draggingSeek)
        {
            _settingUi = true;
            _seek.Value = pos;
            _settingUi = false;
            UpdateTimeLabels(pos, t.Duration);
        }

        if (_doc is not { Synced: true } || _visuals.Count == 0) return;

        var idx = Lyrics.ActiveIndex(_cachedLines, pos);
        if (idx != _activeIdx)
        {
            var prev = _activeIdx;
            _activeIdx = idx;
            UpdateLineStylesAround(prev, idx);
            if (idx >= 0 && DateTime.UtcNow >= _manualScrollUntil) ScrollToLine(idx);
        }

        // Word-by-word karaoke highlight if the active line has <mm:ss.xx> word timestamps
        if (idx >= 0 && idx < _visuals.Count && _visuals[idx].Line.Words is { Count: > 0 } words)
        {
            var tb = _visuals[idx].Text;
            tb.Inlines!.Clear();
            foreach (var w in words)
                tb.Inlines.Add(new Run(w.Text) { Foreground = w.Time <= pos + 0.05 ? Brushes.White : new SolidColorBrush(Color.Parse("#66FFFFFF")) });
        }
    }

    void UpdateLineStylesAround(int prev, int cur)
    {
        if (prev < -1)
        {
            for (var i = 0; i < _visuals.Count; i++) ApplyLineStyle(i);
            return;
        }
        var lo = Math.Max(0, Math.Min(prev, cur) - 4);
        var hi = Math.Min(_visuals.Count - 1, Math.Max(prev, cur) + 4);
        for (var i = lo; i <= hi; i++) ApplyLineStyle(i);
    }

    void ApplyLineStyle(int i)
    {
        if (i < 0 || i >= _visuals.Count || _doc is not { Synced: true }) return;
        var v = _visuals[i];
        var active = i == _activeIdx;
        var dist = _activeIdx < 0 ? Math.Abs(i) : Math.Abs(i - _activeIdx);
        v.Root.Opacity = active ? 1.0 : dist == 1 ? 0.42 : dist == 2 ? 0.28 : 0.18;
        v.Root.RenderTransform = TransformOperations.Parse(active ? "scale(1)" : "scale(0.95)");
        if (!active && v.Line.Words != null)
        {
            v.Text.Inlines!.Clear();
            v.Text.Text = v.Line.Text;
        }
    }

    void ScrollToLine(int idx)
    {
        if (idx < 0 || idx >= _visuals.Count) return;
        var item = _visuals[idx].Root;
        var pt = item.TranslatePoint(new Point(0, 0), _linesPanel);
        if (pt == null) return;
        var viewportH = _scroll.Viewport.Height;
        if (viewportH <= 0) return;
        // Position the active lyric at ~28% from the top, matching Apple Music's focal zone
        var target = Math.Clamp(pt.Value.Y + _linesPanel.Margin.Top - viewportH * 0.28, 0, Math.Max(0, _scroll.ScrollBarMaximum.Y));
        _autoTargetY = target;
        if (!_autoScrolling)
        {
            _autoScrolling = true;
            _lastAutoY = _scroll.Offset.Y;
            _lastAnimTs = TimeSpan.Zero;
            RequestAutoFrame();
        }
    }

    void RequestAutoFrame()
    {
        if (TopLevel.GetTopLevel(this) is { } tl) tl.RequestAnimationFrame(AutoTick);
        else _autoScrolling = false;
    }

    void AutoTick(TimeSpan ts)
    {
        if (!_autoScrolling || !IsVisible) { _autoScrolling = false; return; }
        var cur = _scroll.Offset.Y;
        if (Math.Abs(cur - _lastAutoY) > 3.0) { _autoScrolling = false; return; }
        var dt = _lastAnimTs == TimeSpan.Zero ? 1.0 / 60.0 : Math.Clamp((ts - _lastAnimTs).TotalSeconds, 1.0 / 240.0, 0.05);
        _lastAnimTs = ts;
        var next = cur + (_autoTargetY - cur) * (1.0 - Math.Exp(-8.5 * dt));
        if (Math.Abs(_autoTargetY - next) < 0.5) { next = _autoTargetY; _autoScrolling = false; }
        _lastAutoY = next;
        _scroll.Offset = new Vector(_scroll.Offset.X, next);
        if (_autoScrolling) RequestAutoFrame();
    }

    internal ScrollViewer GetScrollViewer() => _scroll;
    internal void ShowBench(Track t, LyricsDocument doc)
    {
        if (_host != null) _host.SetMainDockVisible(false);
        IsVisible = true; Opacity = 1;
        _loadedTrack = t; _cover.Source = t.Cover; LoadAmbientBg(t.Cover);
        _title.Text = t.DisplayTitle; _sub.Text = $"{t.Artist} — {t.Album}";
        _hrBadge.IsVisible = t.IsHiRes; _audioSpec.Text = "FLAC · 24-bit / 96 kHz"; _specBadge.IsVisible = true;
        _seek.Maximum = t.Duration;
        BuildLyricsUi(doc);
    }
    internal void StepBench(double posSec)
    {
        _settingUi = true; _seek.Value = Math.Min(posSec, _seek.Maximum); _settingUi = false;
        UpdateTimeLabels(posSec, _seek.Maximum);
        if (_doc is not { Synced: true } || _visuals.Count == 0) return;
        var idx = Lyrics.ActiveIndex(_cachedLines, posSec);
        if (idx != _activeIdx)
        {
            var prev = _activeIdx;
            _activeIdx = idx;
            UpdateLineStylesAround(prev, idx);
            if (idx >= 0) ScrollToLine(idx);
        }
    }

    void UpdateTimeLabels(double pos, double dur)
    {
        _elapsed.Text = Fmt.Time(Math.Floor(pos));
        _remaining.Text = "-" + Fmt.Time(Math.Ceiling(Math.Max(0, dur - pos)));
    }
}
