using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MusicCenter.Core;
using Track = MusicCenter.Core.Track;
namespace MusicCenter.App;

public partial class MainWindow
{
    bool _dragging, _setting;

    void InitPlayer()
    {
        var s = Lib.Settings;
        Player.DseeFactory = CreateDseeForTrack;
        Player.DseeFactoryAtRate = CreateDseeForTrackAtRate;
        Player.GetNextList = NextListAfter;
        Player.SetRepeat(s.Repeat); Player.SetShuffle(s.Shuffle); Player.SetDevice(s.OutputDevice); ApplyEq(); ApplyVolume(); ApplyAudioEffects();
        BPlay.Click += (_, _) => Player.Toggle(); BNext.Click += (_, _) => Player.Next(); BPrev.Click += (_, _) => Player.Previous();
        BShuffle.Click += (_, _) => SetShuffle(!Player.Shuffle); BRepeat.Click += (_, _) => { var r = (RepeatMode)(((int)Player.Repeat + 2) % 3); Player.SetRepeat(r); s.Repeat = r; Lib.MarkDirty(); };
        BMute.Click += (_, _) => { s.Muted = !s.Muted; ApplyVolume(); Lib.MarkDirty(); };
        Vol.Value = s.Volume; Vol.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) { s.Volume = Vol.Value; s.Muted = false; ApplyVolume(); Lib.MarkDirty(); } };
        Vol.PointerWheelChanged += (_, e) => { Vol.Value += Math.Sign(e.Delta.Y) * .03; e.Handled = true; };
        BDsee.Click += (_, _) => { s.DseeEnabled = !s.DseeEnabled; Lib.MarkDirty(); ReloadCurrentForDsee(); };
        BDsp.Click += async (_, _) => await Dialogs.Settings(this, 3);
        BEq.Click += (_, _) => ShowEq(); BOut.Click += (_, _) => ShowOutputs(); BQueue.Click += (_, _) => ShowQueue();
        BSignalPath.Click += (_, _) => ShowSignalPath(BSignalPath);
        BLyrics.Click += (_, _) => { LyricsView.Toggle(); BLyrics.Classes.Set("on", LyricsView.IsVisible); };
        NowCoverBtn.PointerPressed += (_, e) => { if (Player.Current != null) { LyricsView.Toggle(); BLyrics.Classes.Set("on", LyricsView.IsVisible); e.Handled = true; } };
        LyricsView.Bind(this);
        LyricsView.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) BLyrics.Classes.Set("on", LyricsView.IsVisible); };
        NowPlaying.DoubleTapped += (_, _) => { if (Player.Current is { } t) GoAlbum(t); };

        Seek.AddHandler(PointerPressedEvent, (_, _) => _dragging = true, RoutingStrategies.Tunnel);
        Seek.AddHandler(PointerReleasedEvent, (_, _) => { if (_dragging) { _dragging = false; var v = Seek.Value; Player.Seek(v); UpdateTime(); } }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        Seek.AddHandler(PointerCaptureLostEvent, (_, _) => { if (_dragging) { _dragging = false; var v = Seek.Value; Player.Seek(v); UpdateTime(); } });
        Seek.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty && !_setting) { if (_dragging) TimeText.Text = $"{Fmt.Time(Seek.Value)} / {Fmt.Time(Seek.Maximum)}"; else Player.Seek(Seek.Value); } };

        Player.Changed += UpdateNow; Player.QueueChanged += () => Lib.MarkDirty();
        Player.Played += t => { t.PlayCount++; t.LastPlayed = DateTime.UtcNow; Lib.MarkDirty(); };
        Player.Failed += (t, m) => Status(L.F("cannotplay", t.DisplayTitle, m));
        _tick.Tick += (_, _) => { if (WindowState != WindowState.Minimized) UpdateTime(); }; PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) UpdateTime(); }; UpdateNow();
    }
    internal void SetShufflePublic(bool on) => SetShuffle(on);
    internal void ApplyVolumePublic() { Vol.Value = Lib.Settings.Volume; ApplyVolume(); }
    void SetShuffle(bool on) { Player.SetShuffle(on); Lib.Settings.Shuffle = on; Lib.MarkDirty(); }
    void ApplyVolume()
    {
        // Squared: loudness follows the slider more evenly than raw amplitude.
        var v = Lib.Settings.Muted ? 0 : Lib.Settings.Volume; Player.Pipe.Volume = v * v; MuteIcon.Data = Geo(v == 0 ? "IMute" : "IVolume");
        UpdateSignalDot();
    }
    internal void ApplyEq()
    {
        var s = Lib.Settings;
        var teq = Player.Current?.EqPreset;
        if (teq == "__off__") { Player.Pipe.Eq.Set(false, 0, s.EqBands); BEq.Classes.Set("on", false); UpdateSignalDot(); return; }
        if (!string.IsNullOrEmpty(teq) && Equalizer.Presets.Concat(s.UserPresets).FirstOrDefault(p => p.Name == teq) is { } tp)
        {
            Player.Pipe.Eq.Set(true, tp.Pregain, tp.Bands); BEq.Classes.Set("on", true); UpdateSignalDot(); return;
        }
        Player.Pipe.Eq.Set(s.EqEnabled, s.EqPregain, s.EqBands); BEq.Classes.Set("on", s.EqEnabled);
        UpdateSignalDot();
    }
    internal void ReloadCurrentForDsee()
    {
        ApplyAudioEffects();
        if (Player.Loaded && Player.Index >= 0)
        {
            var was = Player.Playing;
            var pos = Player.Position;
            Player.JumpTo(Player.Index);
            if (pos > 0.5) Player.Seek(pos);
            if (!was && Player.Playing) Player.Toggle();
        }
    }
    internal void ApplyDspSettings(bool reopenStream = false)
    {
        Player.ApplyDspSettings(Lib.Settings.Dsp);
        BDsp.Classes.Set("on", Player.Pipe.Dsp.HasActivePcmDsp || Player.Pipe.Dsp.SdmEnabled);
        Lib.MarkDirty();
        UpdateSignalDot();
        if (reopenStream && Player.Current != null && Player.Loaded && Player.Index >= 0)
        {
            var was = Player.Playing;
            var pos = Player.Position;
            Player.JumpTo(Player.Index);
            if (pos > 0.5) Player.Seek(pos);
            if (!was && Player.Playing) Player.Toggle();
        }
    }
    internal void ApplyAudioEffects()
    {
        var s = Lib.Settings;
        Player.Pipe.Normalizer.Enabled = s.NormalizerEnabled;
        Player.Pipe.CrossfadeSeconds = s.CrossfadeSeconds;
        BDsee.Classes.Set("on", s.DseeEnabled);
        var wantMode = s.OutputMode switch { "exclusive" => AudioOutputMode.Exclusive, "asio" when OperatingSystem.IsWindows() => AudioOutputMode.Asio, _ => AudioOutputMode.Shared };
        if (Player.OutputMode != wantMode) { Player.SetOutputMode(wantMode); s.OutputDevice = null; }
        var wantDsd = s.DsdMode switch { "native" => DsdMode.Native, "dop" => DsdMode.Dop, "pcm" => DsdMode.Pcm, _ => DsdMode.Auto };
        if (Player.DsdMode != wantDsd) Player.SetDsdMode(wantDsd);
        Player.ApplyDspSettings(s.Dsp);
        BDsp.Classes.Set("on", Player.Pipe.Dsp.HasActivePcmDsp || Player.Pipe.Dsp.SdmEnabled);
        UpdateSignalDot();
    }
    internal static Color SignalColor(SignalQuality q) => q switch
    {
        SignalQuality.Lossless => Color.Parse("#A78BFA"),    // Roon Purple
        SignalQuality.Enhanced => Color.Parse("#38BDF8"),    // Roon Blue
        SignalQuality.HighQuality => Color.Parse("#34D399"), // Green
        _ => Color.Parse("#FBBF24")                          // Amber
    };
    static string SignalLabel(SignalQuality q) => q switch
    {
        SignalQuality.Lossless => L.T("sq_lossless"),
        SignalQuality.Enhanced => L.T("sq_enhanced"),
        SignalQuality.HighQuality => L.T("sq_high"),
        _ => L.T("sq_low")
    };
    void UpdateSignalDot()
    {
        if (Player.Current == null) { BSignalPath.IsVisible = false; return; }
        var sp = SignalPath.Build(Player, Lib.Settings);
        var clipping = Player.Pipe.Dsp.Clipping.ClippedRecently;
        BSignalPath.IsVisible = true;
        SignalDot.Fill = new SolidColorBrush(clipping ? Color.Parse("#EF4444") : SignalColor(sp.Quality));
        ToolTip.SetTip(BSignalPath, clipping ? $"{L.T("signalpath")}: CLIPPING" : $"{L.T("signalpath")}: {SignalLabel(sp.Quality)}");
    }
    internal void ShowSignalPath(Control anchor)
    {
        if (Player.Current == null) return;
        var host = new ContentControl();
        void Rebuild()
        {
            if (Player.Current == null) return;
            host.Content = BuildSignalPathContent();
            UpdateSignalDot();
        }
        Rebuild();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Rebuild();
        var f = new Flyout { Content = host, Placement = PlacementMode.BottomEdgeAlignedLeft };
        Player.Changed += Rebuild;
        f.Closed += (_, _) => { timer.Stop(); Player.Changed -= Rebuild; };
        timer.Start();
        f.ShowAt(anchor);
    }

    Control BuildSignalPathContent()
    {
        var info = SignalPath.Build(Player, Lib.Settings);
        var qColor = SignalColor(info.Quality);
        var qBrush = new SolidColorBrush(qColor);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Avalonia.Controls.Shapes.Ellipse { Width = 9, Height = 9, Fill = qBrush, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = SignalLabel(info.Quality), Foreground = qBrush, FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
            }
        };
        if (Player.Pipe.Dsp.Clipping.ClippedRecently)
        {
            badge.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#EF4444")),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "CLIPPING", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.Bold }
            });
        }
        DockPanel.SetDock(badge, Dock.Right);
        header.Children.AddRange([badge, new TextBlock { Text = L.T("signalpath"), FontSize = 17, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center }]);

        var sub = new TextBlock { Text = info.Summary, FontSize = 12, Classes = { "sec" }, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        var sep = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 12), [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line") };

        var timeline = new StackPanel { Spacing = 0 };
        for (var i = 0; i < info.Stages.Count; i++)
        {
            var st = info.Stages[i];
            var stColor = SignalColor(st.Quality);
            var stBrush = new SolidColorBrush(stColor);
            var isFirst = i == 0;
            var isLast = i == info.Stages.Count - 1;

            // Left timeline connector + circular icon badge
            var rail = new Grid { Width = 38, RowDefinitions = new RowDefinitions("*,Auto,*") };
            if (!isFirst) rail.Children.Add(new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center, [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line") });
            if (!isLast)
            {
                var bot = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center, [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line") };
                Grid.SetRow(bot, 2); rail.Children.Add(bot);
            }

            Control iconContent = st.Badge != null
                ? new TextBlock { Text = st.Badge.Length > 4 ? st.Badge[..4] : st.Badge, FontSize = 9, FontWeight = FontWeight.ExtraBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new PathIcon
                {
                    Width = 14, Height = 14, Foreground = Brushes.White,
                    Data = Geo(st.Kind switch { SignalStageKind.Decoder => "INote", SignalStageKind.Dsp => "IEq", SignalStageKind.Mixer => "IQueue", _ => "IOutput" })
                };
            var circle = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Color.FromArgb(220, stColor.R, stColor.G, stColor.B)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = iconContent
            };
            Grid.SetRow(circle, 1); rail.Children.Add(circle);

            // Right stage title + dot + detail
            var titleLine = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = st.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = stBrush, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            var detail = new TextBlock { Text = st.Detail, FontSize = 12, Classes = { "sec" }, TextWrapping = TextWrapping.Wrap };
            var textCol = new StackPanel { Spacing = 2, Margin = new Thickness(12, 8, 4, 8), VerticalAlignment = VerticalAlignment.Center, Children = { titleLine, detail } };

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            Grid.SetColumn(textCol, 1);
            row.Children.AddRange([rail, textCol]);
            timeline.Children.Add(row);
        }

        return new StackPanel { Width = 360, Margin = new Thickness(4), Children = { header, sub, sep, timeline } };
    }
    IReadOnlyList<Track>? NextListAfter(Track? last)
    {
        if (Lib.Settings.PlaybackRange != "all" || last == null) return null;
        if (_page.Kind == "playlist" && Lib.Playlists.Count > 1)
        {
            var pi = Lib.Playlists.ToList().FindIndex(p => p.Id == _page.Arg);
            if (pi >= 0)
            {
                for (var i = pi + 1; i < Lib.Playlists.Count; i++)
                {
                    var tr = Lib.TracksOf(Lib.Playlists[i]);
                    if (tr.Count > 0) return tr;
                }
            }
        }
        var albums = Lib.Albums;
        var ai = albums.ToList().FindIndex(a => a.Tracks.Contains(last));
        if (ai >= 0 && ai + 1 < albums.Count) return albums[ai + 1].Tracks;
        return null;
    }
    DseeUltimatePipeline? CreateDseeForTrack(Track t)
    {
        var s = Lib.Settings;
        int rate = s.DseeOutputRate is 48000 or 96000 or 192000 ? s.DseeOutputRate : 96000;
        return CreateDseeForTrackAtRate(t, rate);
    }
    DseeUltimatePipeline? CreateDseeForTrackAtRate(Track t, int rate)
    {
        var s = Lib.Settings;
        if (!s.DseeEnabled || t.SampleRate > 48000) return null;
        var wdir = DseeWeightSelector.FindWeightsDir(s.DseeWeightsDir);
        if (wdir == null) return null;
        var sel = DseeWeightSelector.Resolve(wdir, t.Path, t.Codec, t.Bitrate, t.SampleRate);
        return new DseeUltimatePipeline(sel.DsxParamPath, sel.DrangeparaPath, new DseeConfig { OutputRate = rate, CutoffBand = sel.CutoffBand });
    }

    void UpdateNow()
    {
        var t = Player.Current; PlayIcon.Data = Geo(Player.Playing ? "IPause" : "IPlay");
        NowTitle.Text = t?.DisplayTitle ?? "";
        var dsdTag = Player.ActiveDsdKind is { } dk ? $" · {dk}" : "";
        NowSub.Text = t == null ? "" : Or(t.Artist, "unknownartist") + (t.Album != "" ? " — " + t.Album : "") + dsdTag; NowHr.IsVisible = t?.IsHiRes == true; NowDsee.IsVisible = Player.DseeActive; NowCover.Source = t?.Cover; NowCoverBtn.Classes.Set("has-track", t != null); BDsee.Classes.Set("on", Lib.Settings.DseeEnabled);
        NowTitle.MaxWidth = double.PositiveInfinity;
        Title = t == null ? "Music Center" : $"{t.DisplayTitle} – {Or(t.Artist, "unknownartist")}";
        BShuffle.Classes.Set("on", Player.Shuffle); BRepeat.Classes.Set("on", Player.Repeat != RepeatMode.Off); RepeatOne.IsVisible = Player.Repeat == RepeatMode.One;
        var rt = L.T("repeat" + (int)Player.Repeat); ToolTip.SetTip(BRepeat, rt); Avalonia.Automation.AutomationProperties.SetName(BRepeat, rt);
        _setting = true; Seek.Maximum = Math.Max(1, t?.Duration ?? 1); Seek.IsEnabled = t != null; _setting = false;
        foreach (var r in _rows) r.IsCurrent = r.T == t;
        foreach (var item in _listItems)
        {
            if (item is AlbumRow ar) ar.IsCurrent = t != null && ar.A.Tracks.Contains(t);
            else if (item is ArtistRow art) art.IsCurrent = t != null && art.Ar.Tracks.Contains(t);
            else if (item is SubTrackRow st) st.IsCurrent = st.T == t;
        }
        foreach (var tile in _laidOutTiles) tile.IsPlaying = t != null && tile.Tracks.Contains(t);
        ApplyEq();
        if (Player.Playing) _tick.Start(); else _tick.Stop(); UpdateTime();
    }
    void UpdateTime()
    {
        var t = Player.Current; if (t == null) { TimeText.Text = ""; _setting = true; Seek.Value = 0; _setting = false; return; }
        if (_dragging) return; var p = Math.Min(Player.Position, t.Duration); _setting = true; Seek.Value = p; _setting = false; TimeText.Text = $"{Fmt.Time(Math.Floor(p))} / {Fmt.Time(t.Duration)}";
    }
    void RestoreQueue()
    {
        var s = Lib.Settings; var cur = s.QueueIndex >= 0 && s.QueueIndex < s.Queue.Count ? s.Queue[s.QueueIndex] : null; var l = s.Queue.Select(Lib.Find).OfType<Track>().ToList(); if (l.Count == 0) return;
        Player.Play(l, Math.Max(0, l.FindIndex(t => t.Id == cur)), false);
    }

    void Popup(Control anchor, Control content) { var f = new Flyout { Content = content, Placement = PlacementMode.BottomEdgeAlignedRight }; f.ShowAt(anchor); }

    void ShowOutputs()
    {
        var m = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void AddMode(string k, string id)
        {
            var i = new MenuItem { Header = L.T(k), ToggleType = MenuItemToggleType.Radio, IsChecked = Lib.Settings.OutputMode == id };
            i.Click += (_, _) => { Lib.Settings.OutputMode = id; Lib.Settings.OutputDevice = null; Lib.MarkDirty(); ApplyAudioEffects(); };
            m.Items.Add(i);
        }
        AddMode("modeshared", "shared"); AddMode("modeexclusive", "exclusive");
        if (OperatingSystem.IsWindows()) AddMode("modeasio", "asio");
        m.Items.Add(new Separator());
        void Add(string text, string? id) { var i = new MenuItem { Header = text, ToggleType = MenuItemToggleType.Radio, IsChecked = Player.Device == id }; i.Click += (_, _) => { Player.SetDevice(id); Lib.Settings.OutputDevice = id; Lib.MarkDirty(); }; m.Items.Add(i); }
        Add(L.T("default"), null); foreach (var (n, _) in Player.Outputs()) Add(n, n);
        m.ShowAt(BOut);
    }

    void ShowEq()
    {
        var s = Lib.Settings; var busy = false; var sliders = new Slider[11];
        var on = new CheckBox { Content = L.T("onoff"), IsChecked = s.EqEnabled }; var combo = new ComboBox { MinWidth = 190 };
        void Fill() { busy = true; combo.ItemsSource = Equalizer.Presets.Concat(s.UserPresets).Select(p => p.Name).Append(L.T("custom")).ToList(); combo.SelectedItem = Equalizer.Presets.Concat(s.UserPresets).Any(p => p.Name == s.EqPreset) ? s.EqPreset : L.T("custom"); busy = false; }
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("48,16,46,46,46,46,46,46,46,46,46,46"), RowDefinitions = new RowDefinitions("170,Auto,Auto"), Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < 11; i++)
        {
            var b = i - 1; var col = i == 0 ? 0 : i + 1; var val = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            var name = i == 0 ? L.T("pregain") : Equalizer.Frequencies[b] >= 1000 ? $"{Equalizer.Frequencies[b] / 1000:0}k" : $"{Equalizer.Frequencies[b]:0}"; var lbl = new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center }; lbl.Classes.Add("sec");
            var sl = sliders[i] = new Slider { Orientation = Orientation.Vertical, Minimum = -12, Maximum = 12, Value = i == 0 ? s.EqPregain : s.EqBands[b], TickFrequency = .5, IsSnapToTickEnabled = false, HorizontalAlignment = HorizontalAlignment.Center, Height = 165 };
            Avalonia.Automation.AutomationProperties.SetName(sl, name); val.Text = $"{sl.Value:+0.0;-0.0;0}";
            sl.PropertyChanged += (_, e) => { if (e.Property != RangeBase.ValueProperty) return; val.Text = $"{sl.Value:+0.0;-0.0;0}"; if (busy) return; if (b < 0) s.EqPregain = (float)sl.Value; else s.EqBands[b] = (float)sl.Value; s.EqPreset = ""; s.EqEnabled = true; on.IsChecked = true; Fill(); ApplyEq(); Lib.MarkDirty(); };
            Grid.SetColumn(sl, col); Grid.SetColumn(val, col); Grid.SetRow(val, 1); Grid.SetColumn(lbl, col); Grid.SetRow(lbl, 2); g.Children.AddRange([sl, val, lbl]);
        }
        on.IsCheckedChanged += (_, _) => { s.EqEnabled = on.IsChecked == true; ApplyEq(); Lib.MarkDirty(); };
        combo.SelectionChanged += (_, _) =>
        {
            if (busy || combo.SelectedItem is not string n || Equalizer.Presets.Concat(s.UserPresets).FirstOrDefault(p => p.Name == n) is not { } p) return;
            busy = true; s.EqPreset = n; s.EqPregain = p.Pregain; s.EqBands = [.. p.Bands]; s.EqEnabled = true; on.IsChecked = true; sliders[0].Value = p.Pregain; for (var i = 0; i < 10; i++) sliders[i + 1].Value = p.Bands[i]; busy = false; ApplyEq(); Lib.MarkDirty();
        };
        var save = new Button { Content = L.T("savepreset") }; save.Click += async (_, _) =>
        {
            var n = await Dialogs.Prompt(this, L.T("savepreset"), L.T("presetname"), ""); if (n == null || Equalizer.Presets.Any(p => p.Name == n)) return;
            s.UserPresets.RemoveAll(p => p.Name == n); s.UserPresets.Add(new EqPreset { Name = n, Pregain = s.EqPregain, Bands = [.. s.EqBands] }); s.EqPreset = n; Fill(); Lib.MarkDirty();
        };
        Fill(); var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { on, combo, save } };
        Popup(BEq, new StackPanel { Margin = new Thickness(6), Children = { top, g } });
    }

    void ShowQueue()
    {
        var lb = new ListBox { Width = 380, MaxHeight = 460, SelectionMode = SelectionMode.Multiple }; lb.Classes.Add("tracks");
        lb.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<QueueRow>((r, _) =>
        {
            if (r == null) return null; var a = new TextBlock { Text = r.T.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = r.Current ? FontWeight.SemiBold : FontWeight.Normal }; var b = new TextBlock { Text = Or(r.T.Artist, "unknownartist"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis }; b.Classes.Add("sec");
            if (r.Current) a[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AccentText"); return new StackPanel { Margin = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { a, b } };
        });
        void Fill() { lb.ItemsSource = Player.Queue.Select((t, i) => new QueueRow(t, i, i == Player.Index)).ToList(); }
        lb.DoubleTapped += (_, e) => { if ((e.Source as Control)?.DataContext is QueueRow r) Player.JumpTo(r.I); };
        void Drop() { foreach (var i in lb.SelectedItems!.OfType<QueueRow>().Select(r => r.I).OrderDescending().ToList()) Player.RemoveAt(i); }
        lb.KeyDown += (_, e) => { if (e.Key is Key.Delete or Key.Back) { Drop(); e.Handled = true; } };
        var rm = new Button { Content = L.T("remove") }; rm.Click += (_, _) => Drop(); var cl = new Button { Content = L.T("clear") }; cl.Click += (_, _) => Player.Play([], 0, false);
        var sv = new Button { Content = L.T("newplaylist") }; sv.Click += (_, _) => NewPlaylist(Player.Queue.ToList());
        var f = new Flyout { Content = new StackPanel { Spacing = 10, Children = { new TextBlock { Text = L.T("queue"), FontSize = 16 }, lb, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { rm, cl, sv } } } }, Placement = PlacementMode.BottomEdgeAlignedRight };
        Player.QueueChanged += Fill; Player.Changed += Fill; f.Closed += (_, _) => { Player.QueueChanged -= Fill; Player.Changed -= Fill; }; Fill(); f.ShowAt(BQueue);
        if (Player.Index > 0) lb.ScrollIntoView(Player.Index);
    }
    sealed record QueueRow(Track T, int I, bool Current);
}
