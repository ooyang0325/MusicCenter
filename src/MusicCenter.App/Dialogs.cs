using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MusicCenter.Core;
namespace MusicCenter.App;

public static partial class Dialogs
{
    static Button Btn(string text, Action click, bool accent = false) { var b = new Button { Content = text, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center }; if (accent) b.Classes.Add("accent"); b.Click += (_, _) => click(); return b; }
    static TextBlock Lbl(string t) { var l = new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 }; l.Classes.Add("sec"); return l; }
    static StackPanel Bar(params Control[] b) { var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) }; s.Children.AddRange(b); return s; }
    static Window Win(string title, double width, Control body)
    {
        var w = new Window { Title = title, Width = width, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new Border { Padding = new Thickness(22), Child = body } };
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); }; return w;
    }

    public static async Task<string?> Prompt(Window owner, string title, string label, string value)
    {
        string? r = null; var box = new TextBox { Text = value }; Window w = null!; void Ok() { if (string.IsNullOrWhiteSpace(box.Text)) return; r = box.Text.Trim(); w.Close(); }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Ok(); };
        w = Win(title.TrimEnd('…'), 400, new StackPanel { Spacing = 8, Children = { Lbl(label), box, Bar(Btn(L.T("cancel"), () => w.Close()), Btn(L.T("ok"), Ok, true)) } });
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); }; await w.ShowDialog(owner); return r;
    }

    /// <summary>Returns the index of the button pressed, or -1. The last button is the default.</summary>
    public static async Task<int> Ask(Window owner, string title, string text, params string[] buttons)
    {
        var r = -1; Window w = null!; var bs = buttons.Select((b, i) => (Control)Btn(b, () => { r = i; w.Close(); }, i == buttons.Length - 1)).ToArray();
        w = Win(title, 460, new StackPanel { Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Bar(bs) } }); await w.ShowDialog(owner); return r;
    }

    public static async Task About(Window owner)
    {
        Window w = null!; w = Win(L.T("about"), 400, new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Music Center", FontSize = 22 }, Lbl("Version " + typeof(Dialogs).Assembly.GetName().Version?.ToString(3)), new TextBlock { Text = L.T("abouttext"), TextWrapping = TextWrapping.Wrap }, new TextBlock { Text = "Avalonia · SoundFlow · miniaudio · FFmpeg (LGPL) · TagLib# (LGPL) · Skia", FontSize = 12, TextWrapping = TextWrapping.Wrap }, Bar(Btn(L.T("close"), () => w.Close(), true)) } });
        await w.ShowDialog(owner);
    }

    public sealed record PropertiesResult(TagEdit? Edit, int Step, string? EqPreset, bool EqChanged);
    public static async Task<PropertiesResult?> Properties(MainWindow owner, IReadOnlyList<Track> l, CoverCache covers, bool canPrev = false, bool canNext = false)
    {
        PropertiesResult? result = null; Window w = null!; var one = l.Count == 1; var t = l[0]; var ok = l.All(x => Tags.CanWrite(x.Path)); byte[]? pic = null;
        var extra = one ? Tags.ReadExtra(t.Path) : new ExtraTags("", "", "", "", "", "", "", "", "", null);
        var orig = new Dictionary<string, string>(); var getters = new Dictionary<string, Func<string>>();
        var allArtists = owner.Lib.Tracks.Select(x => x.Artist).Where(x => x != "").Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        var allAlbumArtists = owner.Lib.Tracks.Select(x => x.AlbumArtist).Where(x => x != "").Concat(allArtists).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        var allGenres = owner.Lib.Tracks.Select(x => x.Genre).Where(x => x != "").Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();

        // ---- Tab 1: General ----
        var genGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("168,*"), RowSpacing = 6, Margin = new Thickness(0, 4, 12, 4) };
        var gRow = 0;
        void AddGen(Control a, Control b) { genGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); Grid.SetRow(a, gRow); Grid.SetRow(b, gRow); Grid.SetColumn(b, 1); genGrid.Children.AddRange([a, b]); gRow++; }
        TextBox MakeBox(string key, string val, bool mixed = false)
        {
            var b = new TextBox { Text = mixed ? "" : val, PlaceholderText = mixed ? L.T("mixed") : "", IsEnabled = ok };
            orig[key] = b.Text!; getters[key] = () => b.Text ?? ""; Avalonia.Automation.AutomationProperties.SetName(b, L.T(key)); return b;
        }
        Control MakeSuggestBox(string key, string val, bool mixed, IReadOnlyList<string> items)
        {
            var b = new AutoCompleteBox { Text = mixed ? "" : val, PlaceholderText = mixed ? L.T("mixed") : "", ItemsSource = items, FilterMode = AutoCompleteFilterMode.Contains, MinimumPrefixLength = 0, IsEnabled = ok };
            orig[key] = b.Text!; getters[key] = () => b.Text ?? ""; Avalonia.Automation.AutomationProperties.SetName(b, L.T(key)); return b;
        }
        void Field(string key, Func<Track, string> get, bool showHr = false, IReadOnlyList<string>? suggest = null)
        {
            var v = l.Select(get).Distinct().ToList();
            Control b = suggest != null ? MakeSuggestBox(key, v.Count == 1 ? v[0] : "", v.Count != 1, suggest) : MakeBox(key, v.Count == 1 ? v[0] : "", v.Count != 1);
            if (!showHr) { AddGen(Lbl(L.T(key)), b); return; }
            var dp = new DockPanel();
            var hr = new Border { Classes = { "hr" }, Margin = new Thickness(0, 0, 8, 0), Child = new TextBlock { Text = "Hi-Res" } };
            DockPanel.SetDock(hr, Dock.Left); dp.Children.AddRange([hr, b]);
            AddGen(Lbl(L.T(key)), dp);
        }
        void ExtraField(string key, string val) => AddGen(Lbl(L.T(key)), MakeBox(key, val));
        static string N(int n) => n > 0 ? n.ToString() : "";

        if (one) { Field("title", x => x.DisplayTitle, t.IsHiRes); ExtraField("titlesort", extra.TitleSort); }
        Field("artist", x => x.Artist, false, allArtists); if (one) ExtraField("artistsort", extra.ArtistSort);
        Field("album", x => x.Album); if (one) ExtraField("albumsort", extra.AlbumSort);
        Field("albumartist", x => x.AlbumArtist, false, allAlbumArtists); if (one) ExtraField("albumartistsort", extra.AlbumArtistSort);
        Field("genre", x => x.Genre, false, allGenres);
        Field("year", x => N(x.Year));
        Field("composer", x => x.Composer);

        // Per-track Equalizer selector
        var eqIds = new List<string?> { null, "__off__" };
        var eqLabels = new List<string> { L.T("followglobal"), L.T("off") };
        foreach (var ep in Equalizer.Presets.Concat(owner.Lib.Settings.UserPresets)) { eqIds.Add(ep.Name); eqLabels.Add(ep.Name); }
        var distinctEq = l.Select(x => string.IsNullOrEmpty(x.EqPreset) ? null : x.EqPreset).Distinct().ToList();
        var origEq = distinctEq.Count == 1 ? distinctEq[0] : "__mixed__";
        var eqCombo = new ComboBox { ItemsSource = eqLabels, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (distinctEq.Count == 1) eqCombo.SelectedIndex = Math.Max(0, eqIds.IndexOf(distinctEq[0]));
        AddGen(Lbl(L.T("eq")), eqCombo);

        if (one)
        {
            ExtraField("conductor", extra.Conductor);
            ExtraField("publisher", extra.Publisher);
            ExtraField("copyright", extra.Copyright);
            ExtraField("isrc", extra.Isrc);
            ExtraField("comment", extra.Comment);
        }
        if (one)
        {
            var tn = new TextBox { Text = N(t.TrackNo), Width = 64, IsEnabled = ok }; orig["track_no"] = tn.Text!; getters["track_no"] = () => tn.Text ?? "";
            var tc = new TextBox { Text = N(t.TrackCount), Width = 64, IsEnabled = ok }; orig["track_cnt"] = tc.Text!; getters["track_cnt"] = () => tc.Text ?? "";
            AddGen(Lbl(L.T("trackno")), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { tn, Lbl("/"), tc } });
        }
        {
            var dnV = l.Select(x => N(x.DiscNo)).Distinct().ToList();
            var dcV = l.Select(x => N(x.DiscCount)).Distinct().ToList();
            var dn = new TextBox { Text = dnV.Count == 1 ? dnV[0] : "", PlaceholderText = dnV.Count == 1 ? "" : L.T("mixed"), Width = 64, IsEnabled = ok }; orig["disc_no"] = dn.Text!; getters["disc_no"] = () => dn.Text ?? "";
            var dc = new TextBox { Text = dcV.Count == 1 ? dcV[0] : "", PlaceholderText = dcV.Count == 1 ? "" : L.T("mixed"), Width = 64, IsEnabled = ok }; orig["disc_cnt"] = dc.Text!; getters["disc_cnt"] = () => dc.Text ?? "";
            AddGen(Lbl(L.T("discno")), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dn, Lbl("/"), dc } });
        }
        if (one)
        {
            AddGen(Lbl(L.T("length")), new TextBlock { Text = Fmt.Time(t.Duration), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            var stars = new Stars { Value = t.Rating, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            stars.PropertyChanged += (_, e) => { if (e.Property == Stars.ValueProperty && t.Rating != stars.Value) { t.Rating = stars.Value; owner.Lib.MarkDirty(); } };
            AddGen(Lbl(L.T("rating")), stars);
        }
        var genStack = new StackPanel { Spacing = 10 };
        if (!ok) genStack.Children.Add(new TextBlock { Text = L.T("readonly"), TextWrapping = TextWrapping.Wrap });
        genStack.Children.Add(genGrid);
        var acqInfoBtn = Btn(L.T("acquiresonginfo"), () => { w.Close(); owner.Lookup(l); });
        acqInfoBtn.HorizontalAlignment = HorizontalAlignment.Center; acqInfoBtn.MinWidth = 220; acqInfoBtn.Margin = new Thickness(0, 6, 0, 4);
        genStack.Children.Add(acqInfoBtn);
        var genTab = new ScrollViewer { MaxHeight = 460, Content = genStack };

        // ---- Tab 2: Cover art ----
        var img = new CoverImage { Width = 240, Height = 240, Decode = 480, Radius = 10, Source = l.Select(x => x.Cover).Distinct().Count() == 1 ? t.Cover : null };
        var coverStatus = Lbl(""); coverStatus.TextTrimming = TextTrimming.CharacterEllipsis;
        var selCover = Btn(L.T("selectcover"), async () =>
        {
            var f = await w.StorageProvider.OpenFilePickerAsync(new() { FileTypeFilter = [new("JPEG / PNG") { Patterns = ["*.jpg", "*.jpeg", "*.png"], AppleUniformTypeIdentifiers = ["public.jpeg", "public.png"], MimeTypes = ["image/jpeg", "image/png"] }] });
            if (f.FirstOrDefault()?.TryGetLocalPath() is not { } p) return;
            pic = await File.ReadAllBytesAsync(p); img.Source = covers.Store(pic) ?? img.Source; coverStatus.Text = Path.GetFileName(p);
        }); selCover.IsEnabled = ok; selCover.HorizontalAlignment = HorizontalAlignment.Stretch;
        var delCover = Btn(L.T("deletecover"), () => { pic = []; img.Source = null; coverStatus.Text = L.T("deletecover"); });
        delCover.IsEnabled = ok; delCover.HorizontalAlignment = HorizontalAlignment.Stretch;
        var expCover = Btn(L.T("exportcover"), async () =>
        {
            var data = pic is { Length: > 0 } ? pic : extra.CoverBytes ?? (img.Source != null && covers.PathOf(img.Source) is { } cp && File.Exists(cp) ? await File.ReadAllBytesAsync(cp) : null);
            if (data == null) return;
            var f = await w.StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = AppPaths.Sanitize(t.Album != "" ? t.Album : t.DisplayTitle) + ".jpg" });
            if (f?.TryGetLocalPath() is { } p) { await File.WriteAllBytesAsync(p, data); coverStatus.Text = Path.GetFileName(p); }
        }); expCover.HorizontalAlignment = HorizontalAlignment.Stretch;
        var acqCover = Btn(L.T("acquirecover"), () => { w.Close(); owner.Lookup(l); }); acqCover.HorizontalAlignment = HorizontalAlignment.Stretch;
        var coverTab = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 8) };
        var cLeft = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 28, 0), Children = { img, coverStatus } };
        var cRight = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Top, MinWidth = 200, Children = { selCover, delCover, expCover, acqCover } };
        Grid.SetColumn(cRight, 1); coverTab.Children.AddRange([cLeft, cRight]);

        // ---- Tab 3: File ----
        var fileStack = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 12, 4) };
        if (one)
        {
            var locBtn = Btn(L.T("reveal"), () => owner.Reveal(t.Path));
            var locRow = new DockPanel(); DockPanel.SetDock(locBtn, Dock.Right); locBtn.Margin = new Thickness(12, 0, 0, 0);
            locRow.Children.AddRange([locBtn, new SelectableTextBlock { Text = t.Path, TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center }]);
            fileStack.Children.AddRange([Lbl(L.T("location")), locRow]);
            fileStack.Children.Add(new StackPanel { Spacing = 2, Children = { Lbl(L.T("format")), new SelectableTextBlock { Text = t.Codec, FontSize = 13 } } });

            Control Pair(string k1, string v1, string k2, string v2)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
                var s1 = new StackPanel { Spacing = 2, Children = { Lbl(L.T(k1)), new SelectableTextBlock { Text = v1, FontSize = 13 } } };
                var s2 = new StackPanel { Spacing = 2, Children = { Lbl(L.T(k2)), new SelectableTextBlock { Text = v2, FontSize = 13 } } };
                Grid.SetColumn(s2, 1); g.Children.AddRange([s1, s2]); return g;
            }
            Control Sep() => new Border { Height = 1, Margin = new Thickness(0, 4), [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line") };

            fileStack.Children.Add(Pair("bitrate", t.Bitrate + " kbps", "samplerate", Fmt.Rate(t.SampleRate)));
            fileStack.Children.Add(Pair("bitdepth", t.BitDepth > 0 ? t.BitDepth + " bit" : "—", "size", Fmt.Size(t.Size)));
            fileStack.Children.Add(Pair("channels", t.Channels > 0 ? t.Channels + " ch" : "—", "tone", L.T("tone" + t.ToneState)));
            fileStack.Children.Add(Pair("songinfo", L.T("info" + t.MusicIdState), "musicid", string.IsNullOrEmpty(t.MusicId) ? "—" : t.MusicId));
            fileStack.Children.Add(Sep());
            fileStack.Children.Add(Pair("added", t.Added.ToLocalTime().ToString("g"), "lastupdated", t.Modified.ToLocalTime().ToString("g")));
            fileStack.Children.Add(Pair("lastplayed", t.LastPlayed?.ToLocalTime().ToString("g") ?? "—", "plays", t.PlayCount.ToString()));

            if (Path.GetExtension(t.Path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            {
                fileStack.Children.Add(Sep());
                var (_, _, _, _, storedMd5) = FlacVerify.ReadStreamInfo(t.Path);
                var md5Text = new SelectableTextBlock { Text = storedMd5 ?? L.T("md5none"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                var md5Status = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap }; md5Status.Classes.Add("sec");
                Button verifyBtn = null!;
                verifyBtn = Btn(L.T("verifymd5"), async () =>
                {
                    verifyBtn.IsEnabled = false; md5Status.Text = L.T("verifying");
                    var res = await Task.Run(() => FlacVerify.Verify(t.Path));
                    md5Status.Text = res.Error != null ? L.F("errorx", res.Error)
                        : !res.HasMd5 ? L.T("md5none")
                        : res.Matched ? L.T("md5ok")
                        : L.F("md5fail", res.ComputedHex ?? "?");
                    verifyBtn.IsEnabled = true;
                });
                verifyBtn.IsEnabled = storedMd5 != null;
                var md5Row = new DockPanel(); DockPanel.SetDock(verifyBtn, Dock.Right); verifyBtn.Margin = new Thickness(12, 0, 0, 0);
                md5Row.Children.AddRange([verifyBtn, md5Text]);
                fileStack.Children.AddRange([Lbl(L.T("flacmd5")), md5Row, md5Status]);
            }
        }
        else
        {
            fileStack.Children.Add(new TextBlock { Text = L.F("nsongs", l.Count), FontSize = 14 });
        }
        var fileTab = new ScrollViewer { MaxHeight = 460, Content = fileStack };

        void Finish(int step)
        {
            string? D(string k) => getters.TryGetValue(k, out var g) && g() != orig[k] ? g().Trim() : null;
            int? I(string k) => D(k) is { } s ? (int.TryParse(s, out var v) ? v : 0) : null;
            var edit = ok ? new TagEdit
            {
                Title = D("title"), TitleSort = D("titlesort"),
                Artist = D("artist"), ArtistSort = D("artistsort"),
                Album = D("album"), AlbumSort = D("albumsort"),
                AlbumArtist = D("albumartist"), AlbumArtistSort = D("albumartistsort"),
                Genre = D("genre"), Composer = D("composer"),
                Conductor = D("conductor"), Publisher = D("publisher"),
                Copyright = D("copyright"), Isrc = D("isrc"), Comment = D("comment"),
                Year = I("year"), TrackNo = I("track_no"), TrackCount = I("track_cnt"),
                DiscNo = I("disc_no"), DiscCount = I("disc_cnt"), Cover = pic
            } : null;
            if (edit == new TagEdit()) edit = null;
            var selEq = eqCombo.SelectedIndex >= 0 && eqCombo.SelectedIndex < eqIds.Count ? eqIds[eqCombo.SelectedIndex] : null;
            var eqChanged = eqCombo.SelectedIndex >= 0 && selEq != origEq;
            result = new PropertiesResult(edit, step, selEq, eqChanged);
            w.Close();
        }

        static TabItem Tab(string k, Control c) => new() { Header = L.T(k), FontSize = 15, Content = new Border { Padding = new Thickness(0, 12, 0, 0), MinHeight = 430, Child = c } };
        var tabs = new TabControl { Padding = new Thickness(0), ItemsSource = new[] { Tab("tabgeneral", genTab), Tab("tabcover", coverTab), Tab("tabfile", fileTab) } };
        var sv = Btn(L.T("ok"), () => Finish(0), true);
        var bottomBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 18, 0, 0) };
        if (one && (canPrev || canNext))
        {
            var prevB = Btn(L.T("prev"), () => Finish(-1)); prevB.IsEnabled = canPrev;
            var nextB = Btn(L.T("next"), () => Finish(1)); nextB.IsEnabled = canNext;
            bottomBar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { prevB, nextB } });
        }
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Btn(L.T("cancel"), () => w.Close()), sv } };
        Grid.SetColumn(rightBtns, 2); bottomBar.Children.Add(rightBtns);
        w = Win(one ? t.DisplayTitle : L.F("nsongs", l.Count), 720, new StackPanel { Children = { tabs, bottomBar } });
        await w.ShowDialog(owner); return result;
    }

    public static async Task Settings(MainWindow owner)
    {
        var s = owner.Lib.Settings; Window w = null!; var p = new StackPanel { Spacing = 14 };
        Control Row(string label, Control c) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") }; Grid.SetColumn(c, 1); g.Children.AddRange([new TextBlock { Text = L.T(label), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, c]); return g; }
        ComboBox Combo((string Id, string Text)[] o, string cur, Action<string> set) { var c = new ComboBox { ItemsSource = o.Select(x => x.Text).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(o, x => x.Id == cur)), MinWidth = 200 }; c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) { set(o[c.SelectedIndex].Id); owner.Lib.MarkDirty(); } }; return c; }
        p.Children.Add(Row("theme", Combo([("system", L.T("system")), ("light", L.T("light")), ("dark", L.T("dark"))], s.Theme, v => { s.Theme = v; App.SetTheme(v); })));
        p.Children.Add(Row("textsize", Combo([("S", L.T("sizes")), ("M", L.T("sizem")), ("L", L.T("sizel"))], s.TextSize, v => { s.TextSize = v; owner.ApplyDisplaySettings(); })));
        p.Children.Add(Row("listspacing", Combo([("standard", L.T("spacingstd")), ("narrow", L.T("spacingnarrow"))], s.ListSpacing, v => { s.ListSpacing = v; owner.ApplyDisplaySettings(); })));
        p.Children.Add(Row("artistgrouping", Combo([("album", L.T("groupbyalbum")), ("song", L.T("groupbysong"))], s.ArtistGrouping, v => { s.ArtistGrouping = v; owner.Lib.Touch(true); })));
        p.Children.Add(Row("language", Combo([("", L.T("system")), ("zh-TW", "繁體中文"), ("en", "English"), ("ja", "日本語")], s.Language, v => s.Language = v)));
        p.Children.Add(Row("transferfmt", Combo(MainWindow.TransferFormats().Select(x => (x.Id, x.Text)).ToArray(), s.TransferFormat, v => s.TransferFormat = v)));
        var folder = new TextBox { Text = s.LibraryFolder, IsReadOnly = true }; var br = Btn(L.T("browse"), async () => { if ((await w.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault()?.TryGetLocalPath() is { } d) { s.LibraryFolder = folder.Text = d; owner.Lib.MarkDirty(); } });
        var fr = new DockPanel(); DockPanel.SetDock(br, Dock.Right); br.Margin = new Thickness(8, 0, 0, 0); fr.Children.AddRange([br, folder]); p.Children.Add(Row("libfolder", fr));
        var cp = new CheckBox { Content = L.T("copylib"), IsChecked = s.CopyToLibrary }; cp.IsCheckedChanged += (_, _) => { s.CopyToLibrary = cp.IsChecked == true; owner.Lib.MarkDirty(); }; p.Children.Add(cp);
        p.Children.Add(new TextBlock { Text = L.T("watched"), Margin = new Thickness(0, 8, 0, 0) });
        var lb = new ListBox { Height = 120, ItemsSource = s.WatchedFolders.ToList() }; p.Children.Add(new Border { BorderThickness = new Thickness(1), [!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line"), Child = lb });
        void Folders() { lb.ItemsSource = s.WatchedFolders.ToList(); owner.Lib.MarkDirty(); owner.WatchChanged(); }
        p.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Btn(L.T("add"), async () => { if ((await w.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault()?.TryGetLocalPath() is { } d && !s.WatchedFolders.Contains(d)) { s.WatchedFolders.Add(d); Folders(); } }), Btn(L.T("remove"), () => { if (lb.SelectedItem is string d) { s.WatchedFolders.Remove(d); Folders(); } }) } });
        var pb = new StackPanel { Spacing = 14 };
        var modeOpts = OperatingSystem.IsWindows()
            ? new (string Id, string Text)[] { ("shared", L.T("modeshared")), ("exclusive", L.T("modeexclusive")), ("asio", L.T("modeasio")) }
            : new (string Id, string Text)[] { ("shared", L.T("modeshared")), ("exclusive", L.T("modeexclusive")) };
        pb.Children.Add(Row("outputmode", Combo(modeOpts, s.OutputMode, v => { s.OutputMode = v; owner.ApplyAudioEffects(); })));
        var dsdOpts = new (string Id, string Text)[] { ("auto", L.T("dsdauto")), ("native", L.T("dsdnative")), ("dop", L.T("dsddop")), ("pcm", L.T("dsdpcm")) };
        pb.Children.Add(Row("dsdmode", Combo(dsdOpts, s.DsdMode, v => { s.DsdMode = v; owner.ApplyAudioEffects(); })));
        var norm = new CheckBox { Content = L.T("normalizer"), IsChecked = s.NormalizerEnabled };
        norm.IsCheckedChanged += (_, _) => { s.NormalizerEnabled = norm.IsChecked == true; owner.Lib.MarkDirty(); owner.ApplyAudioEffects(); };
        pb.Children.Add(norm);
        var cfOpts = new (string Id, string Text)[] { ("0", L.T("off")), ("2", L.F("seconds", 2)), ("4", L.F("seconds", 4)), ("6", L.F("seconds", 6)), ("8", L.F("seconds", 8)), ("12", L.F("seconds", 12)) };
        pb.Children.Add(Row("crossfade", Combo(cfOpts, ((int)s.CrossfadeSeconds).ToString(), v => { s.CrossfadeSeconds = int.Parse(v); owner.ApplyAudioEffects(); })));
        pb.Children.Add(Row("playbackrange", Combo([("all", L.T("rangeall")), ("selected", L.T("rangeselected"))], s.PlaybackRange, v => s.PlaybackRange = v)));
        var dsee = new CheckBox { Content = L.T("dseeon"), IsChecked = s.DseeEnabled, Margin = new Thickness(0, 8, 0, 0) };
        dsee.IsCheckedChanged += (_, _) => { s.DseeEnabled = dsee.IsChecked == true; owner.Lib.MarkDirty(); owner.ReloadCurrentForDsee(); };
        pb.Children.Add(dsee);
        pb.Children.Add(Row("dseerate", Combo([("48000", "48 kHz"), ("96000", "96 kHz"), ("192000", "192 kHz")], s.DseeOutputRate.ToString(), v => { s.DseeOutputRate = int.Parse(v); owner.ReloadCurrentForDsee(); })));
        var dw = new TextBox { Text = s.DseeWeightsDir, IsReadOnly = true };
        var dseeInfo = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap }; dseeInfo.Classes.Add("sec");
        void UpdDsee() { var wd = DseeWeightSelector.FindWeightsDir(s.DseeWeightsDir); dseeInfo.Text = wd != null ? L.F("dseeready", wd) : L.T("dseenone"); }
        UpdDsee();
        var dbr = Btn(L.T("browse"), async () => { if ((await w.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault()?.TryGetLocalPath() is { } d) { s.DseeWeightsDir = dw.Text = d; owner.Lib.MarkDirty(); UpdDsee(); } });
        var dfr = new DockPanel(); DockPanel.SetDock(dbr, Dock.Right); dbr.Margin = new Thickness(8, 0, 0, 0); dfr.Children.AddRange([dbr, dw]);
        pb.Children.Add(Row("dseeweights", dfr)); pb.Children.Add(dseeInfo);

        var colsPanel = new StackPanel { Spacing = 10 };
        colsPanel.Children.Add(new TextBlock { Text = L.T("songcolumns"), FontWeight = FontWeight.SemiBold });
        var colGrid = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var k in SongColumnsModel.AllOptional)
        {
            var col = k;
            var cb = new CheckBox { Content = L.T(col), IsChecked = owner.SongCols.IsVisible(col), Width = 180, Margin = new Thickness(0, 4) };
            cb.IsCheckedChanged += (_, _) => { owner.SongCols.SetVisible(col, cb.IsChecked == true); owner.SongCols.Save(s); owner.Lib.MarkDirty(); };
            colGrid.Children.Add(cb);
        }
        colsPanel.Children.Add(colGrid);
        colsPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { Btn(L.T("resetwidths"), () => { owner.SongCols.ResetWidths(); owner.SongCols.Save(s); owner.Lib.MarkDirty(); }) } });

        var dlnaPanel = new StackPanel { Spacing = 14 };
        var dlnaStatus = new SelectableTextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap }; dlnaStatus.Classes.Add("sec");
        void UpdDlna() => dlnaStatus.Text = owner.Dlna.Running ? L.F("dlnarunning", owner.Dlna.DescriptionUrl) : L.T("dlnastopped");
        var dlnaOn = new CheckBox { Content = L.T("dlnaenable"), IsChecked = s.DlnaEnabled };
        var dlnaName = new TextBox { Text = s.DlnaName, PlaceholderText = $"Music Center ({Environment.MachineName})" };
        var dlnaPort = new TextBox { Text = s.DlnaPort.ToString(), Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
        void RestartDlna()
        {
            s.DlnaEnabled = dlnaOn.IsChecked == true;
            s.DlnaName = dlnaName.Text?.Trim() ?? "";
            if (int.TryParse(dlnaPort.Text, out var pt) && pt is >= 1024 and <= 65535) s.DlnaPort = pt;
            owner.Lib.MarkDirty(); owner.ApplyDlna(); UpdDlna();
        }
        dlnaOn.IsCheckedChanged += (_, _) => RestartDlna();
        dlnaName.LostFocus += (_, _) => { if (s.DlnaEnabled) RestartDlna(); else { s.DlnaName = dlnaName.Text?.Trim() ?? ""; owner.Lib.MarkDirty(); } };
        dlnaPort.LostFocus += (_, _) => { if (int.TryParse(dlnaPort.Text, out var pt) && pt is >= 1024 and <= 65535 && pt != s.DlnaPort) { s.DlnaPort = pt; owner.Lib.MarkDirty(); if (s.DlnaEnabled) RestartDlna(); } };
        UpdDlna();
        dlnaPanel.Children.AddRange([dlnaOn, Row("dlnaname", dlnaName), Row("dlnaport", dlnaPort), dlnaStatus]);

        static TabItem Tab(string k, Control c) => new() { Header = L.T(k), FontSize = 16, Content = new Border { Padding = new Thickness(0, 14, 0, 0), MinHeight = 430, Child = c } };
        var tabs = new TabControl { Padding = new Thickness(0), ItemsSource = new[] { Tab("general", p), Tab("songcolumns", colsPanel), Tab("playback", pb), Tab("sharelib", dlnaPanel), Tab("infotab", FetchSettings(owner, () => w, Row, Combo)) } };
        w = Win(L.T("settings"), 680, new StackPanel { Children = { tabs, Bar(Btn(L.T("close"), () => w.Close(), true)) } }); await w.ShowDialog(owner); _ = owner.Auto();
    }

    public static async Task MissingFiles(MainWindow owner)
    {
        Window w = null!;
        var missing = await Task.Run(owner.Lib.FindMissingFiles);
        if (missing.Count == 0)
        {
            await Ask(owner, L.T("findmissing").TrimEnd('…'), L.T("missingnone"), L.T("ok"));
            return;
        }
        var status = new TextBlock { Text = L.F("missingfound", missing.Count), FontSize = 13, TextWrapping = TextWrapping.Wrap };
        var lb = new ListBox { Height = 300, SelectionMode = SelectionMode.Multiple };
        lb.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Track>((t, _) => t == null ? null : new StackPanel
        {
            Margin = new Thickness(4, 2),
            Children =
            {
                new TextBlock { Text = $"{t.DisplayTitle} — {(t.Artist == "" ? L.T("unknownartist") : t.Artist)}", FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = t.Path, FontSize = 11, Classes = { "sec" }, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        });
        void RefreshList(string? msg = null)
        {
            missing = owner.Lib.FindMissingFiles();
            lb.ItemsSource = missing.ToList();
            status.Text = msg ?? (missing.Count == 0 ? L.T("missingnone") : L.F("missingfound", missing.Count));
        }
        lb.ItemsSource = missing.ToList();
        var relocFile = Btn(L.T("relocatefile"), async () =>
        {
            if (lb.SelectedItems?.OfType<Track>().FirstOrDefault() is not { } t) return;
            var f = await w.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = false });
            if (f.FirstOrDefault()?.TryGetLocalPath() is { } p && owner.Lib.Relocate(t, p)) RefreshList(L.F("relocated", 1));
        });
        var relocFolder = Btn(L.T("relocatefolder"), async () =>
        {
            var f = await w.StorageProvider.OpenFolderPickerAsync(new());
            if (f.FirstOrDefault()?.TryGetLocalPath() is not { } dir) return;
            var n = await Task.Run(() => owner.Lib.RelocateFromFolder(missing, dir));
            RefreshList(L.F("relocated", n));
        });
        var rmSel = Btn(L.T("remove"), () =>
        {
            var sel = lb.SelectedItems?.OfType<Track>().ToList() ?? [];
            if (sel.Count == 0) return;
            owner.Player.Remove(sel.Select(x => x.Id).ToHashSet());
            owner.Lib.Remove(sel);
            RefreshList();
        });
        var rmAll = Btn(L.T("removeall"), () =>
        {
            if (missing.Count == 0) return;
            owner.Player.Remove(missing.Select(x => x.Id).ToHashSet());
            owner.Lib.Remove(missing);
            RefreshList();
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { relocFile, relocFolder, rmSel, rmAll } };
        w = Win(L.T("findmissing").TrimEnd('…'), 680, new StackPanel { Spacing = 12, Children = { status, new Border { BorderThickness = new Thickness(1), [!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line"), Child = lb }, actions, Bar(Btn(L.T("close"), () => w.Close(), true)) } });
        await w.ShowDialog(owner);
    }

    public static async Task<(string Db, string Old, string New)?> Legacy(Window owner)
    {
        (string, string, string)? r = null; Window w = null!; string? db = null; var err = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap }; var old = new TextBox(); var a = new TextBox { IsReadOnly = true }; var n = new TextBox { IsReadOnly = true }; Button go = null!;
        async Task<string?> Pick() => (await w.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault()?.TryGetLocalPath(); void Upd() => go.IsEnabled = db != null && !string.IsNullOrEmpty(n.Text);
        Control With(TextBox t, Action b) { var d = new DockPanel(); var bt = Btn(L.T("browse"), b); bt.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(bt, Dock.Right); d.Children.AddRange([bt, t]); return d; }
        go = Btn(L.T("import"), () => { r = (db!, old.Text ?? "", n.Text!); w.Close(); }, true); go.IsEnabled = false;
        w = Win(L.T("importlegacy").TrimEnd('…'), 600, new StackPanel { Spacing = 8, Children = { new TextBlock { Text = L.T("legacyhint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) },
            Lbl(L.T("legacydb")), With(a, async () => { if (await Pick() is not { } p) return; db = LegacyImport.FindDb(p); a.Text = p; err.Text = db == null ? L.T("legacynone") : ""; if (db != null) old.Text = await Task.Run(() => LegacyImport.CommonRoot(db)); Upd(); }), err,
            Lbl(L.T("legacyold")), old, Lbl(L.T("legacynew")), With(n, async () => { if (await Pick() is { } p) { n.Text = p; Upd(); } }), Bar(Btn(L.T("cancel"), () => w.Close()), go) } });
        await w.ShowDialog(owner); return r;
    }

    public sealed record CdChoice(string Album, string Artist, RecognizedAlbum? Info, byte[]? Picture);
    public static async Task<CdChoice?> Cd(MainWindow owner, string root)
    {
        CdChoice? r = null; Window w = null!; var files = CdImport.TracksOn(root); var label = Path.GetFileName(root); var al = new TextBox { Text = label == "Audio CD" ? "" : label }; var ar = new TextBox();
        using var svc = owner.Service(); using var cts = new CancellationTokenSource(); IReadOnlyList<RecognizedAlbum> found = []; var state = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap }; state.Classes.Add("sec");
        var pick = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch }; var names = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap }; RecognizedAlbum? Now() => pick.SelectedIndex >= 0 && pick.SelectedIndex < found.Count ? found[pick.SelectedIndex] : null;
        pick.SelectionChanged += (_, _) => { if (Now() is not { } a) { names.Text = ""; return; } al.Text = a.Title; ar.Text = a.Artist; names.Text = string.Join("\n", a.Tracks.Select(t => $"{t.TrackNo}. {t.Title}")); };
        Button search = null!; search = Btn(L.T("searchcd"), async () =>
        {
            if (CdImport.Toc(root) is not { } toc) { state.Text = L.T("notfound"); return; } search.IsEnabled = false; state.Text = L.T("searching");
            try
            {
                found = await Task.Run(() => svc.IdentifyDiscAsync(toc, MusicIdServices.Language(owner.Lib.Settings), cts.Token)); state.Text = found.Count == 0 ? L.T("notfound") : svc.Warning ?? "";
                pick.ItemsSource = found.Select(a => string.Join(" · ", new[] { a.Title, a.Artist, a.Year > 0 ? a.Year.ToString() : "", a.Country }.Where(x => x != ""))).Append(L.T("nomatch")).ToList(); pick.IsVisible = found.Count > 0; pick.SelectedIndex = found.Count > 0 ? 0 : -1;
            }
            catch (OperationCanceledException) { } catch (Exception e) { state.Text = MainWindow.Explain(e); }
            search.IsEnabled = true;
        });
        async void Ok()
        {
            var a = Now(); byte[]? pic = null; w.IsEnabled = false; if (a is { Covers.Count: > 0 }) try { pic = await svc.FetchCoverAsync(a.Covers, cts.Token); } catch (Exception e) when (e is MusicIdException or OperationCanceledException) { }
            r = new(al.Text?.Trim() ?? "", ar.Text?.Trim() ?? "", a, pic); w.Close();
        }
        w = Win(L.T("cd"), 500, new StackPanel { Spacing = 8, Children = { new TextBlock { Text = L.F("cdhint", files.Count), TextWrapping = TextWrapping.Wrap }, new StackPanel { Orientation = Orientation.Horizontal, Children = { search } }, state, pick, Lbl(L.T("album")), al, Lbl(L.T("artist")), ar, new ScrollViewer { MaxHeight = 220, Content = names }, Bar(Btn(L.T("cancel"), () => w.Close()), Btn(L.T("import"), Ok, true)) } });
        await w.ShowDialog(owner); cts.Cancel(); return r;
    }
}
