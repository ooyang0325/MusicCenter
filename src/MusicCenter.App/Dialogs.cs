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
        genStack.AddHandler(Control.RequestBringIntoViewEvent, (_, e) => e.Handled = true);
        var genTab = new ScrollViewer { MaxHeight = 460, BringIntoViewOnFocusChange = false, Content = genStack };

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

    public static async Task Settings(MainWindow owner, int initialTab = 0)
    {
        var s = owner.Lib.Settings; Window w = null!; var p = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 8) };
        Control Row(string label, Control c) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") }; Grid.SetColumn(c, 1); g.Children.AddRange([new TextBlock { Text = L.T(label), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, c]); return g; }
        ComboBox Combo((string Id, string Text)[] o, string cur, Action<string> set) { var c = new ComboBox { ItemsSource = o.Select(x => x.Text).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(o, x => x.Id == cur)), MinWidth = 240 }; c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) { set(o[c.SelectedIndex].Id); owner.Lib.MarkDirty(); } }; return c; }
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
        var pb = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 8) };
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

        var colsPanel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 14, 8) };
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

        var dlnaPanel = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 14, 8) };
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

        var (dspTab, clipTimer) = DspEngineTab(owner, () => w, Row, Combo);
        static TabItem Tab(string k, Control c)
        {
            Control body;
            if (c is ScrollViewer sv)
            {
                if (sv.Content is Control inner) inner.AddHandler(Control.RequestBringIntoViewEvent, (_, e) => e.Handled = true);
                body = sv;
            }
            else
            {
                c.AddHandler(Control.RequestBringIntoViewEvent, (_, e) => e.Handled = true);
                body = new ScrollViewer { BringIntoViewOnFocusChange = false, Content = c };
            }
            return new() { Header = L.T(k), FontSize = 16, Content = new Border { Padding = new Thickness(0, 14, 0, 0), Height = 450, Child = body } };
        }
        var tabs = new TabControl { Padding = new Thickness(0), ItemsSource = new[] { Tab("general", p), Tab("songcolumns", colsPanel), Tab("playback", pb), Tab("dspengine", dspTab), Tab("sharelib", dlnaPanel), Tab("infotab", FetchSettings(owner, () => w, Row, Combo)) }, SelectedIndex = Math.Clamp(initialTab, 0, 5) };
        w = Win(L.T("settings"), 680, new StackPanel { Children = { tabs, Bar(Btn(L.T("close"), () => w.Close(), true)) } });
        w.SizeToContent = SizeToContent.Manual;
        w.Height = 610;
        w.Closed += (_, _) => clipTimer.Stop();
        await w.ShowDialog(owner); _ = owner.Auto();
    }

    static (Control Tab, Avalonia.Threading.DispatcherTimer Timer) DspEngineTab(
        MainWindow owner, Func<Window> getWin,
        Func<string, Control, Control> Row,
        Func<(string Id, string Text)[], string, Action<string>, ComboBox> Combo)
    {
        var d = owner.Lib.Settings.Dsp;
        var root = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 14, 8) };

        static TextBlock Sec(string key) => new() { Text = L.T(key), FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 8, 0, 2) };
        static Border Sep() => new() { Height = 1, Margin = new Thickness(0, 4, 0, 0), [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line") };
        static (StackPanel Panel, Slider Slider) MakeSlider(double min, double max, double step, double val, Func<double, string> fmt, Action<double> onChanged)
        {
            var sl = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, Value = Math.Clamp(val, min, max), Width = 200, VerticalAlignment = VerticalAlignment.Center };
            var lbl = new TextBlock { Text = fmt(sl.Value), Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            sl.PropertyChanged += (_, e) =>
            {
                if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty)
                {
                    lbl.Text = fmt(sl.Value);
                    onChanged(sl.Value);
                }
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { sl, lbl } };
            return (sp, sl);
        }
        static ComboBox EnumCombo<TEnum>(TEnum cur, (TEnum Val, string Text)[] opts, Action<TEnum> set) where TEnum : struct, Enum
        {
            var c = new ComboBox { ItemsSource = opts.Select(x => x.Text).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(opts, x => EqualityComparer<TEnum>.Default.Equals(x.Val, cur))), MinWidth = 240 };
            c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) set(opts[c.SelectedIndex].Val); };
            return c;
        }

        // Live Status & Clipping Indicator
        var clipOkBrush = new SolidColorBrush(Color.Parse("#10B981"));
        var clipErrBrush = new SolidColorBrush(Color.Parse("#EF4444"));
        var clipText = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        string? lastClipStr = null;
        void UpdateClip()
        {
            var cd = owner.Player.Pipe.Dsp.Clipping;
            string nextStr;
            IBrush nextBrush;
            if (cd.ClippedRecently)
            {
                var pk = cd.PeakDbfs;
                var pkStr = double.IsNegativeInfinity(pk) ? "-∞" : $"{pk:0.0}";
                nextStr = $"CLIPPING ({cd.TotalClippedSamples} samples, Peak {pkStr} dBFS)";
                nextBrush = clipErrBrush;
            }
            else
            {
                nextStr = L.T("dsp_clipping_ok");
                nextBrush = clipOkBrush;
            }
            if (nextStr != lastClipStr)
            {
                lastClipStr = nextStr;
                clipText.Text = nextStr;
                clipText.Foreground = nextBrush;
            }
        }
        UpdateClip();
        var resetClipBtn = Btn(L.T("dsp_reset"), () => { owner.Player.Pipe.Dsp.Clipping.Reset(); UpdateClip(); owner.ApplyDspSettings(); });
        resetClipBtn.MinWidth = 70;
        var clipDock = new DockPanel();
        DockPanel.SetDock(resetClipBtn, Dock.Right);
        clipDock.Children.AddRange([resetClipBtn, clipText]);
        root.Children.Add(new Border
        {
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line"),
            Child = clipDock
        });
        var clipTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        clipTimer.Tick += (_, _) => UpdateClip();
        clipTimer.Start();

        // 1. Headroom & Smooth Limiter
        root.Children.Add(Sec("dsp_headroom_sec"));
        var hrEn = new CheckBox { Content = L.T("dsp_headroom_en"), IsChecked = d.HeadroomEnabled };
        hrEn.IsCheckedChanged += (_, _) => { d.HeadroomEnabled = hrEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(hrEn);
        var (hrPanel, hrSlider) = MakeSlider(-24, 0, 0.5, d.HeadroomDb, v => $"{v:0.0} dB", v => { d.HeadroomDb = v; owner.ApplyDspSettings(); });
        hrPanel.Children.Add(Btn("-3 dB", () => hrSlider.Value = -3.0));
        hrPanel.Children.Add(Btn("-6 dB", () => hrSlider.Value = -6.0));
        foreach (var b in hrPanel.Children.OfType<Button>()) { b.MinWidth = 54; b.Padding = new Thickness(6, 3); }
        root.Children.Add(Row("dsp_headroom_db", hrPanel));

        var limEn = new CheckBox { Content = L.T("dsp_limiter_en"), IsChecked = d.LimiterEnabled };
        limEn.IsCheckedChanged += (_, _) => { d.LimiterEnabled = limEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(limEn);
        var (limPanel, _) = MakeSlider(-6.0, -0.1, 0.1, d.LimiterThresholdDb, v => $"{v:0.0} dB", v => { d.LimiterThresholdDb = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_limiter_thresh", limPanel));

        // 2. PCM Resampling
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_resample_sec"));
        root.Children.Add(Row("dsp_resample_target", EnumCombo(d.ResamplerTarget, [
            (ResamplerTargetMode.Off, L.T("off")),
            (ResamplerTargetMode.MaxDacRate, "Max DAC Rate"),
            (ResamplerTargetMode.FamilyPowerOf2, "Family Power-of-2"),
            (ResamplerTargetMode.FixedRate, "Fixed Rate")
        ], v => { d.ResamplerTarget = v; owner.ApplyDspSettings(reopenStream: true); })));
        int[] rates = [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000, 705600, 768000];
        root.Children.Add(Row("dsp_resample_rate", Combo(rates.Select(r => (r.ToString(), $"{r / 1000.0:0.#} kHz")).ToArray(), d.ResamplerFixedRate.ToString(), v => { d.ResamplerFixedRate = int.Parse(v); owner.ApplyDspSettings(reopenStream: true); })));
        root.Children.Add(Row("dsp_resample_filter", EnumCombo(d.ResamplerFilter, [
            (ResamplerFilter.Sinc, "Sinc"),
            (ResamplerFilter.PolyphaseLinearPhase, "Polyphase Linear Phase"),
            (ResamplerFilter.PolyphaseMinimumPhase, "Polyphase Minimum Phase"),
            (ResamplerFilter.PolyphaseGaussApodizing, "Polyphase Gauss Apodizing"),
            (ResamplerFilter.PolyphaseLanczos, "Polyphase Lanczos"),
            (ResamplerFilter.PolyphaseHalfband, "Polyphase Halfband"),
            (ResamplerFilter.ClosedFormFft, "Closed-Form FFT"),
            (ResamplerFilter.FftSincM, "FFT Sinc-M"),
            (ResamplerFilter.FftSincL, "FFT Sinc-L")
        ], v => { d.ResamplerFilter = v; owner.ApplyDspSettings(reopenStream: true); })));

        // 3. Parametric EQ
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_peq_sec"));
        var peqEn = new CheckBox { Content = L.T("dsp_peq_en"), IsChecked = d.PeqEnabled };
        peqEn.IsCheckedChanged += (_, _) => { d.PeqEnabled = peqEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(peqEn);
        var (peqPrePanel, peqPreSlider) = MakeSlider(-24, 12, 0.5, d.PeqPreampDb, v => $"{v:+0.0;-0.0;0.0} dB", v => { d.PeqPreampDb = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_peq_preamp", peqPrePanel));
        var peqSummary = new TextBlock { Text = L.F("dsp_peq_bands", d.PeqBands.Count), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        peqSummary.Classes.Add("sec");
        var peqImport = Btn(L.T("dsp_peq_import"), async () =>
        {
            var files = await getWin().StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("AutoEQ / APO (*.txt)") { Patterns = ["*.txt"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                var text = await File.ReadAllTextAsync(path);
                var (preamp, bands) = ParametricEq.ParseAutoEq(text);
                d.PeqPreampDb = preamp;
                d.PeqBands = bands;
                d.PeqEnabled = true;
                peqEn.IsChecked = true;
                peqPreSlider.Value = Math.Clamp(preamp, -24, 12);
                peqSummary.Text = L.F("dsp_peq_bands", d.PeqBands.Count);
                owner.ApplyDspSettings();
            }
        });
        var peqClear = Btn(L.T("dsp_peq_clear"), () =>
        {
            d.PeqBands.Clear();
            d.PeqEnabled = false;
            peqEn.IsChecked = false;
            peqSummary.Text = L.F("dsp_peq_bands", 0);
            owner.ApplyDspSettings();
        });
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { peqSummary, peqImport, peqClear } });

        // 4. FIR Convolution Engine
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_conv_sec"));
        var convEn = new CheckBox { Content = L.T("dsp_conv_en"), IsChecked = d.ConvolutionEnabled };
        convEn.IsCheckedChanged += (_, _) => { d.ConvolutionEnabled = convEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(convEn);
        var convPath = new TextBox { Text = d.ConvolutionIrPath, IsReadOnly = true };
        var convClear = Btn(L.T("clear"), () => { d.ConvolutionIrPath = ""; d.ConvolutionEnabled = false; convEn.IsChecked = false; convPath.Text = ""; owner.ApplyDspSettings(); });
        var convBrowse = Btn(L.T("dsp_conv_browse"), async () =>
        {
            var files = await getWin().StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Impulse Response (*.wav, *.cfg)") { Patterns = ["*.wav", "*.cfg"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                d.ConvolutionIrPath = path;
                d.ConvolutionEnabled = true;
                convEn.IsChecked = true;
                convPath.Text = path;
                owner.ApplyDspSettings();
            }
        });
        var convRow = new DockPanel();
        DockPanel.SetDock(convClear, Dock.Right); convClear.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(convBrowse, Dock.Right); convBrowse.Margin = new Thickness(8, 0, 0, 0);
        convRow.Children.AddRange([convClear, convBrowse, convPath]);
        root.Children.Add(Row("dsp_conv_ir", convRow));
        var (convGainPanel, _) = MakeSlider(-24, 12, 0.5, d.ConvolutionGainDb, v => $"{v:+0.0;-0.0;0.0} dB", v => { d.ConvolutionGainDb = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_conv_gain", convGainPanel));

        // 5. Headphone Crossfeed (BS2B)
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_crossfeed_sec"));
        root.Children.Add(Row("dsp_crossfeed_preset", EnumCombo(d.CrossfeedPreset, [
            (CrossfeedPreset.Off, L.T("off")),
            (CrossfeedPreset.Default, "Default (700Hz / 4.5dB)"),
            (CrossfeedPreset.ChuMoy, "Chu Moy (700Hz / 6.0dB)"),
            (CrossfeedPreset.JanMeier, "Jan Meier (650Hz / 9.5dB)"),
            (CrossfeedPreset.Custom, L.T("custom"))
        ], v => { d.CrossfeedPreset = v; owner.ApplyDspSettings(); })));
        var (cfCutPanel, _) = MakeSlider(300, 2000, 10, d.CrossfeedFcut, v => $"{(int)v} Hz", v => { d.CrossfeedFcut = (int)v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_crossfeed_fcut", cfCutPanel));
        var (cfFeedPanel, _) = MakeSlider(1.0, 15.0, 0.5, d.CrossfeedFeedDb, v => $"{v:0.0} dB", v => { d.CrossfeedFeedDb = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_crossfeed_feed", cfFeedPanel));

        // 6. Volume Leveling & ISO 226 Adaptive Loudness
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_loudness_sec"));
        root.Children.Add(Row("dsp_loudness_mode", EnumCombo(d.LoudnessMode, [
            (LoudnessMode.Off, L.T("off")),
            (LoudnessMode.DynamicRms, "Dynamic RMS Normalizer"),
            (LoudnessMode.EbuR128Track, "EBU R128 (Track)"),
            (LoudnessMode.EbuR128Album, "EBU R128 (Album)")
        ], v => { d.LoudnessMode = v; owner.ApplyDspSettings(); })));
        var (lufsPanel, _) = MakeSlider(-23, -9, 0.5, d.TargetLufs, v => $"{v:0.0} LUFS", v => { d.TargetLufs = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_loudness_lufs", lufsPanel));
        var tpEn = new CheckBox { Content = L.T("dsp_loudness_tp"), IsChecked = d.PreventLoudnessClipping };
        tpEn.IsCheckedChanged += (_, _) => { d.PreventLoudnessClipping = tpEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(tpEn);
        Button analyzeBtn = null!;
        analyzeBtn = Btn(L.T("dsp_loudness_analyze"), async () =>
        {
            analyzeBtn.IsEnabled = false;
            try
            {
                await Task.Run(() => owner.Lib.AnalyzeLoudness(owner.Lib.Tracks, (done, total) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => analyzeBtn.Content = L.F("dsp_loudness_analyzing", done, total))));
            }
            finally
            {
                analyzeBtn.Content = L.T("dsp_loudness_analyze");
                analyzeBtn.IsEnabled = true;
                owner.ApplyDspSettings();
            }
        });
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { analyzeBtn } });

        var adapEn = new CheckBox { Content = L.T("dsp_adaptive_en"), IsChecked = d.AdaptiveLoudnessEnabled, Margin = new Thickness(0, 4, 0, 0) };
        adapEn.IsCheckedChanged += (_, _) => { d.AdaptiveLoudnessEnabled = adapEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(adapEn);
        var (adapBassPanel, _) = MakeSlider(0.0, 2.0, 0.1, d.AdaptiveBassSteepness, v => $"{v:0.0}x", v => { d.AdaptiveBassSteepness = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_adaptive_bass", adapBassPanel));
        var (adapTrebPanel, _) = MakeSlider(0.0, 2.0, 0.1, d.AdaptiveTrebleSteepness, v => $"{v:0.0}x", v => { d.AdaptiveTrebleSteepness = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_adaptive_treble", adapTrebPanel));

        // 7. Speaker Setup & Channel Routing
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_speaker_sec"));
        var spEn = new CheckBox { Content = L.T("dsp_speaker_en"), IsChecked = d.SpeakerSetupEnabled };
        spEn.IsCheckedChanged += (_, _) => { d.SpeakerSetupEnabled = spEn.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(spEn);
        var chMode = Math.Abs(d.MixLL - 0.5) < 0.01 && Math.Abs(d.MixRL - 0.5) < 0.01 ? "mono"
            : Math.Abs(d.MixLL) < 0.01 && Math.Abs(d.MixRL - 1.0) < 0.01 ? "swap" : "stereo";
        root.Children.Add(Row("dsp_speaker_mode", Combo([("stereo", "Stereo"), ("mono", "Mono"), ("swap", "Swap L/R")], chMode, v =>
        {
            if (v == "mono") { d.MixLL = 0.5; d.MixRL = 0.5; d.MixLR = 0.5; d.MixRR = 0.5; }
            else if (v == "swap") { d.MixLL = 0.0; d.MixRL = 1.0; d.MixLR = 1.0; d.MixRR = 0.0; }
            else { d.MixLL = 1.0; d.MixRL = 0.0; d.MixLR = 0.0; d.MixRR = 1.0; }
            owner.ApplyDspSettings();
        })));
        var (lgPanel, _) = MakeSlider(-24, 12, 0.5, d.LeftGainDb, v => $"{v:+0.0;-0.0;0.0} dB", v => { d.LeftGainDb = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_speaker_lgain", lgPanel));
        var (rgPanel, _) = MakeSlider(-24, 12, 0.5, d.RightGainDb, v => $"{v:+0.0;-0.0;0.0} dB", v => { d.RightGainDb = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_speaker_rgain", rgPanel));
        var (ldPanel, _) = MakeSlider(0, 1000, 5, d.LeftDistanceCm, v => $"{(int)v} cm", v => { d.LeftDistanceCm = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_speaker_ldist", ldPanel));
        var (rdPanel, _) = MakeSlider(0, 1000, 5, d.RightDistanceCm, v => $"{(int)v} cm", v => { d.RightDistanceCm = v; owner.ApplyDspSettings(); });
        root.Children.Add(Row("dsp_speaker_rdist", rdPanel));
        var invL = new CheckBox { Content = L.T("dsp_speaker_linv"), IsChecked = d.InvertLeft };
        invL.IsCheckedChanged += (_, _) => { d.InvertLeft = invL.IsChecked == true; owner.ApplyDspSettings(); };
        var invR = new CheckBox { Content = L.T("dsp_speaker_rinv"), IsChecked = d.InvertRight };
        invR.IsCheckedChanged += (_, _) => { d.InvertRight = invR.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { invL, invR } });

        // 8. RIAA Phono EQ & Source Cleanup
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_riaa_sec"));
        var riaaEn = new CheckBox { Content = L.T("dsp_riaa_en"), IsChecked = d.RiaaEnabled };
        riaaEn.IsCheckedChanged += (_, _) => { d.RiaaEnabled = riaaEn.IsChecked == true; owner.ApplyDspSettings(); };
        var riaaSub = new CheckBox { Content = L.T("dsp_riaa_sub"), IsChecked = d.RiaaSubsonic20Hz };
        riaaSub.IsCheckedChanged += (_, _) => { d.RiaaSubsonic20Hz = riaaSub.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { riaaEn, riaaSub } });
        root.Children.Add(Row("dsp_cleanup_mode", EnumCombo(d.CleanupFilter, [
            (CleanupFilterMode.Off, L.T("off")),
            (CleanupFilterMode.Junk50k, "Junk 50 kHz"),
            (CleanupFilterMode.Junk40k, "Junk 40 kHz"),
            (CleanupFilterMode.Junk30k, "Junk 30 kHz"),
            (CleanupFilterMode.Junk18kLinear, "Junk 18 kHz (Linear)"),
            (CleanupFilterMode.Junk20kLinear, "Junk 20 kHz (Linear)"),
            (CleanupFilterMode.Junk18kMin, "Junk 18 kHz (Min Phase)"),
            (CleanupFilterMode.Junk20kMin, "Junk 20 kHz (Min Phase)"),
            (CleanupFilterMode.Source8x, "Source 8x"),
            (CleanupFilterMode.Source4x, "Source 4x"),
            (CleanupFilterMode.Source2x, "Source 2x")
        ], v => { d.CleanupFilter = v; owner.ApplyDspSettings(); })));
        var skipDsd = new CheckBox { Content = L.T("dsp_cleanup_dsd"), IsChecked = d.CleanupSkipDsd };
        skipDsd.IsCheckedChanged += (_, _) => { d.CleanupSkipDsd = skipDsd.IsChecked == true; owner.ApplyDspSettings(); };
        root.Children.Add(skipDsd);

        // 8b. DC Phase Linearizer & Vinyl Processor
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_analog_sec"));
        root.Children.Add(Row("dsp_dcphase_mode", EnumCombo(d.DcPhaseMode, [
            (DcPhaseLinearizerMode.Off, L.T("off")),
            (DcPhaseLinearizerMode.ALow, "Type A Low (2 Hz / 40 Hz)"),
            (DcPhaseLinearizerMode.AMid, "Type A Standard (4 Hz / 40 Hz)"),
            (DcPhaseLinearizerMode.AHigh, "Type A High (8 Hz / 40 Hz)"),
            (DcPhaseLinearizerMode.BLow, "Type B Low (2 Hz / 50 Hz)"),
            (DcPhaseLinearizerMode.BMid, "Type B Standard (4 Hz / 50 Hz)"),
            (DcPhaseLinearizerMode.BHigh, "Type B High (8 Hz / 50 Hz)")
        ], v => { d.DcPhaseMode = v; owner.ApplyDspSettings(); })));
        root.Children.Add(Row("dsp_dcphase_ch", EnumCombo(d.DcPhaseChannelMode, [
            (DcPhaseChannelMode.Independent, L.T("dsp_dcphase_ind")),
            (DcPhaseChannelMode.Joint, L.T("dsp_dcphase_joint"))
        ], v => { d.DcPhaseChannelMode = v; owner.ApplyDspSettings(); })));
        root.Children.Add(Row("dsp_vinyl_mode", EnumCombo(d.VinylMode, [
            (VinylProcessorMode.Off, L.T("off")),
            (VinylProcessorMode.Full, L.T("dsp_vinyl_full")),
            (VinylProcessorMode.Arm, L.T("dsp_vinyl_arm")),
            (VinylProcessorMode.Platter, L.T("dsp_vinyl_platter")),
            (VinylProcessorMode.Surface, L.T("dsp_vinyl_surface"))
        ], v => { d.VinylMode = v; owner.ApplyDspSettings(); })));

        // 9. Dithering & Noise Shaping
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_dither_sec"));
        root.Children.Add(Row("dsp_dither", EnumCombo(d.Dither, [
            (DitherType.None, L.T("off")),
            (DitherType.Rpdf, "RPDF"),
            (DitherType.Tpdf, "TPDF"),
            (DitherType.Gauss, "Gauss")
        ], v => { d.Dither = v; owner.ApplyDspSettings(); })));
        root.Children.Add(Row("dsp_shaper", EnumCombo(d.NoiseShaper, [
            (NoiseShaperType.None, L.T("off")),
            (NoiseShaperType.Ns1, "NS1"),
            (NoiseShaperType.Ns5, "NS5"),
            (NoiseShaperType.Ns9, "NS9")
        ], v => { d.NoiseShaper = v; owner.ApplyDspSettings(); })));

        // 10. DSD / SDM Engine
        root.Children.Add(Sep());
        root.Children.Add(Sec("dsp_dsd_sec"));
        root.Children.Add(Row("dsp_dsd_noise", EnumCombo(d.DsdNoiseFilter, [
            (DsdPcmNoiseFilter.Low30k, "Low (30 kHz)"),
            (DsdPcmNoiseFilter.Normal50k, "Normal (50 kHz)"),
            (DsdPcmNoiseFilter.High70k, "High (70 kHz)"),
            (DsdPcmNoiseFilter.Ultra100k, "Ultra (100 kHz)"),
            (DsdPcmNoiseFilter.Flat, "Flat")
        ], v => { d.DsdNoiseFilter = v; owner.ApplyDspSettings(); })));
        root.Children.Add(Row("dsp_sdm_mod", EnumCombo(d.SdmModulator, [
            (SdmModulatorType.Off, L.T("off")),
            (SdmModulatorType.Dsd5, "DSD5"),
            (SdmModulatorType.Asdm5, "ASDM5"),
            (SdmModulatorType.Dsd7, "DSD7"),
            (SdmModulatorType.Asdm7, "ASDM7"),
            (SdmModulatorType.Asdm7Ec, "ASDM7EC")
        ], v => { d.SdmModulator = v; owner.ApplyDspSettings(reopenStream: true); })));
        root.Children.Add(Row("dsp_sdm_rate", EnumCombo(d.SdmTargetRate, [
            (SdmRate.Dsd64, "DSD64 (2.8 MHz)"),
            (SdmRate.Dsd128, "DSD128 (5.6 MHz)"),
            (SdmRate.Dsd256, "DSD256 (11.2 MHz)"),
            (SdmRate.Dsd512, "DSD512 (22.6 MHz)")
        ], v => { d.SdmTargetRate = v; owner.ApplyDspSettings(reopenStream: true); })));

        root.AddHandler(Control.RequestBringIntoViewEvent, (_, e) => e.Handled = true);
        var dspScroll = new ScrollViewer { Height = 436, BringIntoViewOnFocusChange = false, Content = root };
        return (dspScroll, clipTimer);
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
