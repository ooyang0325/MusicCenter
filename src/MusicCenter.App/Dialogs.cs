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

    public static async Task<TagEdit?> Properties(Window owner, IReadOnlyList<Track> l, CoverCache covers)
    {
        TagEdit? result = null; Window w = null!; var one = l.Count == 1; var t = l[0]; var ok = l.All(x => Tags.CanWrite(x.Path)); byte[]? pic = null;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("134,*") }; var row = 0; var orig = new Dictionary<string, string>(); var boxes = new Dictionary<string, TextBox>();
        void Add(Control a, Control b) { g.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); b.Margin = new Thickness(0, 3); Grid.SetRow(a, row); Grid.SetRow(b, row); Grid.SetColumn(b, 1); g.Children.AddRange([a, b]); row++; }
        void Field(string key, Func<Track, string> get)
        {
            var v = l.Select(get).Distinct().ToList(); var b = boxes[key] = new TextBox { Text = v.Count == 1 ? v[0] : "", PlaceholderText = v.Count == 1 ? "" : L.T("mixed"), IsEnabled = ok }; orig[key] = b.Text!; Avalonia.Automation.AutomationProperties.SetName(b, L.T(key)); Add(Lbl(L.T(key)), b);
        }
        static string N(int n) => n > 0 ? n.ToString() : ""; static string Of(int a, int b) => b > 0 ? $"{N(a)}/{b}" : N(a);
        if (one) Field("title", x => x.DisplayTitle); Field("artist", x => x.Artist); Field("album", x => x.Album); Field("albumartist", x => x.AlbumArtist); Field("genre", x => x.Genre); Field("composer", x => x.Composer); Field("year", x => N(x.Year));
        if (one) Field("trackno", x => Of(x.TrackNo, x.TrackCount)); Field("discno", x => Of(x.DiscNo, x.DiscCount));
        if (one)
            foreach (var (k, v) in new[] { ("format", t.Codec), ("length", Fmt.Time(t.Duration)), ("samplerate", Fmt.Rate(t.SampleRate)), ("bitdepth", t.BitDepth > 0 ? t.BitDepth + " bit" : "—"), ("bitrate", t.Bitrate + " kbps"), ("size", Fmt.Size(t.Size)), ("songinfo", L.T("info" + t.MusicIdState)), ("tone", L.T("tone" + t.ToneState)), ("plays", t.PlayCount.ToString()), ("added", t.Added.ToLocalTime().ToString("d")), ("location", t.Path) })
                Add(Lbl(L.T(k)), new SelectableTextBlock { Text = v, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
        var img = new CoverImage { Width = 170, Height = 170, Decode = 400, Source = l.Select(x => x.Cover).Distinct().Count() == 1 ? t.Cover : null }; var chosen = Lbl(""); chosen.TextTrimming = TextTrimming.CharacterEllipsis; chosen.MaxWidth = 170;
        var ch = Btn(L.T("changecover"), async () =>
        {
            var f = await w.StorageProvider.OpenFilePickerAsync(new() { FileTypeFilter = [new("JPEG / PNG") { Patterns = ["*.jpg", "*.jpeg", "*.png"], AppleUniformTypeIdentifiers = ["public.jpeg", "public.png"], MimeTypes = ["image/jpeg", "image/png"] }] });
            if (f.FirstOrDefault()?.TryGetLocalPath() is not { } p) return; pic = await File.ReadAllBytesAsync(p); img.Source = covers.Store(pic) ?? img.Source; chosen.Text = Path.GetFileName(p);
        }); ch.IsEnabled = ok; ch.HorizontalAlignment = HorizontalAlignment.Stretch;
        void Save()
        {
            string? D(string k) => boxes.TryGetValue(k, out var b) && (b.Text ?? "") != orig[k] ? (b.Text ?? "").Trim() : null;
            static (int?, int?) P(string? s) { if (s == null) return (null, null); var a = s.Split('/'); int.TryParse(a[0], out var x); var y = 0; if (a.Length > 1) int.TryParse(a[1], out y); return (x, y); }
            var (tn, tc) = P(D("trackno")); var (dn, dc) = P(D("discno"));
            result = new TagEdit { Title = D("title"), Artist = D("artist"), Album = D("album"), AlbumArtist = D("albumartist"), Genre = D("genre"), Composer = D("composer"), Year = D("year") is { } y ? int.TryParse(y, out var yi) ? yi : 0 : null, TrackNo = tn, TrackCount = tc, DiscNo = dn, DiscCount = dc, Cover = pic };
            if (result == new TagEdit()) result = null; w.Close();
        }
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") }; var left = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 22, 0), Children = { img, ch, chosen } };
        var right = new StackPanel(); if (!ok) right.Children.Add(new TextBlock { Text = L.T("readonly"), Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap }); right.Children.Add(g); Grid.SetColumn(right, 1);
        var sv = Btn(L.T("save"), Save, true); sv.IsEnabled = ok; var bar = Bar(Btn(L.T("cancel"), () => w.Close()), sv); Grid.SetRow(bar, 1); Grid.SetColumnSpan(bar, 2); body.Children.AddRange([left, right, bar]);
        w = Win(one ? t.DisplayTitle : L.F("nsongs", l.Count), 680, body); await w.ShowDialog(owner); return result;
    }

    public static async Task Settings(MainWindow owner)
    {
        var s = owner.Lib.Settings; Window w = null!; var p = new StackPanel { Spacing = 14 };
        Control Row(string label, Control c) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") }; Grid.SetColumn(c, 1); g.Children.AddRange([new TextBlock { Text = L.T(label), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, c]); return g; }
        ComboBox Combo((string Id, string Text)[] o, string cur, Action<string> set) { var c = new ComboBox { ItemsSource = o.Select(x => x.Text).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(o, x => x.Id == cur)), MinWidth = 200 }; c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) { set(o[c.SelectedIndex].Id); owner.Lib.MarkDirty(); } }; return c; }
        p.Children.Add(Row("theme", Combo([("system", L.T("system")), ("light", L.T("light")), ("dark", L.T("dark"))], s.Theme, v => { s.Theme = v; App.SetTheme(v); })));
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

        static TabItem Tab(string k, Control c) => new() { Header = L.T(k), FontSize = 16, Content = new Border { Padding = new Thickness(0, 14, 0, 0), MinHeight = 430, Child = c } };
        var tabs = new TabControl { Padding = new Thickness(0), ItemsSource = new[] { Tab("general", p), Tab("playback", pb), Tab("infotab", FetchSettings(owner, () => w, Row, Combo)) } };
        w = Win(L.T("settings"), 680, new StackPanel { Children = { tabs, Bar(Btn(L.T("close"), () => w.Close(), true)) } }); await w.ShowDialog(owner); _ = owner.Auto();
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
