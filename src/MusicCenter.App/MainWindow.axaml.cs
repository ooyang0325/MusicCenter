using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MusicCenter.Core;
using Track = MusicCenter.Core.Track;
namespace MusicCenter.App;

public partial class MainWindow : Window
{
    internal readonly Library Lib; internal readonly Player Player; internal readonly SongColumnsModel SongCols = new(); internal readonly DlnaServer Dlna;
    readonly ObservableCollection<NavItem> _nav = []; readonly Stack<Page> _back = [];
    Page _page = new("songs"); ObservableCollection<TrackRow> _rows = []; ObservableCollection<object> _listItems = []; string? _sort; bool _desc; NavItem? _navSel; string? _headArtist;
    readonly List<Device> _devices = []; readonly List<string> _manual = []; readonly Dictionary<string, List<Track>> _deviceTracks = []; Device? _transferDev; bool _storageLock;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) }, _save = new() { Interval = TimeSpan.FromSeconds(4) }, _devTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly FolderWatch _watch; List<Tile> _tiles = []; double _tileWidth;

    public MainWindow() : this(new Library(new AppPaths()), new DeviceOutput()) { } // designer
    public MainWindow(Library lib, IAudioOutput output)
    {
        Lib = lib; CoverImage.Resolve = lib.Covers.PathOf; Dlna = new DlnaServer(lib); InitializeComponent();
        Player = new Player(output, a => Dispatcher.UIThread.Post(a));
        Width = Math.Max(MinWidth, lib.Settings.WindowWidth); Height = Math.Max(MinHeight, lib.Settings.WindowHeight);
        _watch = new FolderWatch(() => Dispatcher.UIThread.Post(RescanWatched));
        InitPlayer(); InitMenu(); ApplyDisplaySettings();
        SmoothScroll.Attach(Tracks, 110); SmoothScroll.Attach(Tiles, 130); SmoothScroll.Attach(AlbumList, 110); SmoothScroll.Attach(Nav, 90);
        void Glass() => Classes.Set("translucent", ActualTransparencyLevel != WindowTransparencyLevel.None); // opaque where the desktop cannot blur
        PropertyChanged += (_, e) => { if (e.Property == ActualTransparencyLevelProperty) Glass(); }; Glass();

        Nav.ItemsSource = _nav; Nav.ContainerPrepared += (_, e) => { var h = _nav.ElementAtOrDefault(e.Index) is { IsHeader: true }; e.Container.IsEnabled = !h; e.Container.Opacity = 1; };
        Nav.SelectionChanged += (_, _) => OnNav(); Nav.ContextRequested += OnNavMenu;
        Tracks.DoubleTapped += (_, e) => { if (RowOf(e.Source) is { } r) PlayRow(r); };
        Tracks.SelectionChanged += (_, _) => UpdateTransferSelection();
        Tracks.ContextRequested += OnTrackMenu; Tracks.KeyDown += OnTrackKey;
        BTransferClose.Click += (_, _) => CloseTransferPanel();
        BTransferGo.Click += (_, _) => { if (_transferDev is { } d && TransferSelection() is { Count: > 0 } sel) _ = Transfer(d, sel, _page.Kind == "playlist" ? HeadTitle.Text : null); };
        BManageDevice.Click += (_, _) => { if (_transferDev is { } d) { CloseTransferPanel(); Go(new("device", d.Root)); } };
        BDeviceTone.Click += (_, _) => { if (_transferDev is { } d) AnalyzeDeviceTone(d); };
        BTransferSettings.Click += (_, _) => _ = Dialogs.Settings(this);
        TransferStorage.SelectionChanged += (_, _) =>
        {
            if (_storageLock || TransferStorage.SelectedIndex < 0 || TransferStorage.SelectedIndex >= _devices.Count) return;
            _transferDev = _devices[TransferStorage.SelectedIndex];
            UpdateTransferDeviceUi();
            if (_page.Kind == "nottransferred") Show(_page, true);
        };
        SongCols.Load(Lib.Settings); Heads.DataContext = SongCols;
        Heads.ContextRequested += OnHeadMenu;
        foreach (var b in HeadButtons()) b.Click += (_, _) => { var k = (string)b.Tag!; if (_sort == k) { if (_desc) { _sort = null; _desc = false; } else _desc = true; } else { _sort = k; _desc = false; } Show(_page, false); };
        Tracks.TemplateApplied += (_, _) =>
        {
            if (Tracks.Scroll is not ScrollViewer sv) return;
            sv.BringIntoViewOnFocusChange = false;
            sv.ScrollChanged += (_, _) => { if (Math.Abs(HeadScroll.Offset.X - sv.Offset.X) > 0.1) HeadScroll.Offset = new Vector(sv.Offset.X, 0); };
            if (sv.Content is Control inner)
            {
                inner.AddHandler(Control.RequestBringIntoViewEvent, (_, e) =>
                {
                    if (sv.Viewport.Width <= 0) return;
                    double localX = 0;
                    if (e.TargetObject is Visual v && sv.Presenter is Visual p && v.TranslatePoint(default, p) is { } pt && pt.X < 0)
                        localX = -pt.X + 1;
                    e.TargetRect = new Rect(localX, e.TargetRect.Y, 1, e.TargetRect.Height);
                });
            }
        };
        BBack.Click += (_, _) => GoBack(); BPlayAll.Click += (_, _) => { if (_rows.Count > 0) { if (Player.Shuffle) SetShuffle(false); PlayRow(_rows[0]); } else if (AllShown() is { Count: > 0 } all) { if (Player.Shuffle) SetShuffle(false); PlayTracks(all, 0); } };
        BShuffleAll.Click += (_, _) => { var l = AllShown(); if (l.Count == 0) return; if (!Player.Shuffle) SetShuffle(true); PlayTracks(l, Random.Shared.Next(l.Count)); };
        BMore.Click += (_, _) => { if (_page.Kind == "device") { _manual.Remove(_page.Arg); PollDevices(); Go(new("songs")); } else if (_page.Kind == "album") Lookup(_rows.Select(r => r.T).ToList()); };
        HeadSub.PointerPressed += (_, _) => { if (_headArtist != null) Go(new("artist", _headArtist)); };
        BViewGrid.Click += (_, _) => SetListView(false);
        BViewList.Click += (_, _) => SetListView(true);
        AlbumList.SelectionChanged += (_, _) => UpdateTransferSelection();
        AlbumList.DoubleTapped += (_, e) =>
        {
            var dc = (e.Source as Control)?.DataContext;
            if (dc is AlbumRow r) Go(new("album", r.A.Key));
            else if (dc is ArtistRow ar) Go(new("artist", ar.Ar.Name));
            else if (dc is SubTrackRow st) PlayTracks(st.Album.Tracks, st.Album.Tracks.ToList().IndexOf(st.T));
        };
        AlbumList.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (AlbumList.SelectedItem is AlbumRow r) { Go(new("album", r.A.Key)); e.Handled = true; }
            else if (AlbumList.SelectedItem is ArtistRow ar) { Go(new("artist", ar.Ar.Name)); e.Handled = true; }
            else if (AlbumList.SelectedItem is SubTrackRow st) { PlayTracks(st.Album.Tracks, st.Album.Tracks.ToList().IndexOf(st.T)); e.Handled = true; }
        };
        BEmptyImport.Click += (_, _) => ImportFolder();
        Tiles.SizeChanged += (_, _) => LayoutTiles();
        var searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) }; searchTimer.Tick += (_, _) => { searchTimer.Stop(); ApplySearch(); };
        Search.TextChanged += (_, _) => { searchTimer.Stop(); searchTimer.Start(); };
        Search.KeyDown += (_, e) => { if (e.Key == Key.Escape) { Search.Text = ""; Tracks.Focus(); } };
        AddHandler(DragDrop.DropEvent, (_, e) => { var l = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList(); if (l is { Count: > 0 }) _ = Import(l); });
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        StatusCancel.Click += (_, _) => (_cts ?? _auto)?.Cancel();

        Lib.Changed += () => { BuildNav(); Show(_page, false); };
        _save.Tick += (_, _) => TrySave(); _save.Start(); _devTimer.Tick += (_, _) => PollDevices(); _devTimer.Start();
        BuildNav(); var last = lib.Settings.LastView; Go(new Page(new[] { "new", "songs", "albums", "artists", "frequent", "recent" }.Contains(last) ? last : "songs"));
        RestoreQueue();
        Opened += (_, _) => { PollDevices(); _watch.Set(Lib.Settings.WatchedFolders); RescanWatched(); ApplyDlna(); if (Lib.LoadWarning is { } w) Status(L.F("damaged", w)); _ = Auto(); };
        Closing += (_, _) => { _cts?.Cancel(); _auto?.Cancel(); SaveState(); try { Lib.Save(); } catch (Exception) { } _tick.Stop(); _watch.Dispose(); Dlna.Dispose(); Player.Dispose(); };
    }
    internal void ApplyDlna()
    {
        var s = Lib.Settings;
        if (s.DlnaEnabled) Dlna.Start(s.DlnaName, s.DlnaPort);
        else Dlna.Stop();
    }

    internal void ApplyDisplaySettings()
    {
        var s = Lib.Settings;
        var res = Application.Current!.Resources;
        var (scale, fsBase, fsSm, fsMd, fsNav, fsSub, fsTitle, navH) = s.TextSize switch
        {
            "S" => (0.86, 12.0, 10.5, 11.5, 12.5, 14.0, 25.0, 38.0),
            "L" => (1.18, 16.5, 14.0, 15.0, 16.5, 18.5, 36.0, 50.0),
            _ => (1.0, 14.0, 12.0, 13.0, 14.0, 16.0, 30.0, 44.0)
        };
        var narrow = s.ListSpacing == "narrow";
        res["FsBase"] = fsBase;
        res["FsSm"] = fsSm;
        res["FsMd"] = fsMd;
        res["FsNav"] = fsNav;
        res["FsSub"] = fsSub;
        res["FsTitle"] = fsTitle;
        res["NavRowH"] = navH;
        res["TrackRowH"] = narrow ? Math.Round(34.0 * scale) : Math.Round(56.0 * scale);
        res["TrackRowMargin"] = narrow ? new Thickness(8, 0) : new Thickness(8, 4);
        res["TrackCoverSize"] = narrow ? Math.Round(24.0 * scale) : Math.Round(38.0 * scale);
        SongCols.NotifyDisplayChanged();
    }
    void TrySave() { if (!Lib.Dirty) return; try { SaveState(); Lib.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status(L.F("errorx", e.Message)); } }
    void SaveState()
    {
        var s = Lib.Settings; if (WindowState == WindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
        s.LastView = _page.Kind; s.Queue = Player.Queue.Select(t => t.Id).ToList(); s.QueueIndex = Player.Index;
    }

    // ---- navigation ----
    Geometry Geo(string k) => (Geometry)this.FindResource(k)!;
    void BuildNav()
    {
        NavItem H(string t) => new() { IsHeader = true, Text = L.T(t) }; NavItem I(string k, string ic) => new() { Key = k, Text = L.T(k), Icon = Geo(ic) };
        var l = new List<NavItem> { H("manage") };
        foreach (var d in _devices) l.Add(new() { Key = "device", Text = d.Name, Icon = Geo("IDevice"), Data = d.Root });
        l.Add(new() { Key = "!pickdevice", Text = L.T("nodevice"), Icon = Geo("IPlus") });
        l.AddRange([H("library"), I("new", "IPlus")]);
        if (_devices.Count > 0) l.Add(I("nottransferred", "IDevice"));
        l.AddRange([I("songs", "INote"), I("albums", "IDisc"), I("artists", "IPerson"), I("frequent", "IStar"), I("recent", "IClock"), H("playlists")]);
        foreach (var p in Lib.Playlists) l.Add(new() { Key = "playlist", Text = p.Title, Icon = Geo("IList"), Data = p.Id });
        l.Add(new() { Key = "!newplaylist", Text = L.T("newplaylist"), Icon = Geo("IPlus") });
        l.AddRange([H("import"), new() { Key = "!importfolder", Text = L.T("importfolder"), Icon = Geo("IPlus") }]);
        if (OperatingSystem.IsMacOS()) l.Add(new() { Key = "!importcd", Text = L.T("importcd"), Icon = Geo("IDisc") });
        if (l.Count == _nav.Count && l.Zip(_nav).All(x => x.First.Key == x.Second.Key && x.First.Text == x.Second.Text && Equals(x.First.Data, x.Second.Data))) return;
        _navLock = true; _nav.Clear(); foreach (var i in l) _nav.Add(i); _navLock = false; SyncNav();
    }
    bool _navLock;
    void SyncNav()
    {
        _navLock = true;
        _navSel = _nav.FirstOrDefault(n => !n.IsHeader && (n.Key == _page.Kind && (n.Data as string ?? "") == _page.Arg)) ?? _nav.FirstOrDefault(n => n.Key == (_page.Kind == "album" ? "albums" : _page.Kind == "artist" ? "artists" : "-"));
        Nav.SelectedItem = _navSel; _navLock = false;
    }
    void OnNav()
    {
        if (_navLock || Nav.SelectedItem is not NavItem n) return;
        if (n.Key.StartsWith('!'))
        {
            _navLock = true; Nav.SelectedItem = _navSel; _navLock = false;
            switch (n.Key) { case "!pickdevice": PickDevice(); break; case "!newplaylist": NewPlaylist([]); break; case "!importfolder": ImportFolder(); break; case "!importcd": ImportCd(); break; }
            return;
        }
        if (n.Key == "device" && n.Data is string devRoot && _devices.FirstOrDefault(d => d.Root == devRoot) is { } dev)
        {
            _navLock = true; Nav.SelectedItem = _navSel; _navLock = false;
            if (TransferPanel.IsVisible && _transferDev?.Root == dev.Root) CloseTransferPanel();
            else OpenTransferPanel(dev);
            return;
        }
        if (!string.IsNullOrEmpty(Search.Text)) Search.Text = "";
        _back.Clear();
        Go(new Page(n.Key, n.Data as string ?? ""));
    }
    internal void Go(Page p) { if (p == _page && _shown) { Show(p, true); return; } if (_shown && _page.Kind != "search") _back.Push(_page); _shown = true; _sort = null; _desc = false; Show(p, true); }
    bool _shown;
    void GoBack() { if (_page.Kind == "search") Search.Text = ""; if (_back.Count > 0) { _sort = null; Show(_back.Pop(), true); } }
    void ApplySearch()
    {
        var q = Search.Text?.Trim() ?? "";
        if (q == "") { if (_page.Kind == "search") GoBack(); return; }
        if (_page.Kind != "search") _back.Push(_page); Show(new Page("search", q), true);
    }

    IReadOnlyList<Track> AllShown() => _rows.Count > 0 ? _rows.Select(r => r.T).ToList() : _page.Kind == "albums" ? Lib.Albums.SelectMany(a => a.Tracks).ToList() : _page.Kind == "artists" ? Lib.Artists.SelectMany(a => a.Tracks).Distinct().ToList() : _page.Kind == "artist" ? (Lib.Artists.FirstOrDefault(a => a.Name == _page.Arg)?.Tracks ?? []) : [];
    static string AlbumArtist(Album a) => a.IsCompilation ? L.T("various") : a.Artist == "" ? L.T("unknownartist") : a.Artist;
    static string Or(string s, string k) => s == "" ? L.T(k) : s;
    static string Info(IReadOnlyList<Track> l) => l.Count == 0 ? L.F("nsongs", 0) : $"{L.F("nsongs", l.Count)} · {Fmt.Time(l.Sum(t => t.Duration))} · {Fmt.Size(l.Sum(t => t.Size))}";

    internal void Show(Page p, bool scrollTop)
    {
        var selected = scrollTop ? null : Selected().Select(t => t.Id).ToHashSet();
        var animate = scrollTop && _shown && _page != p;
        _page = p; SyncNav();
        IReadOnlyList<Track> tracks = []; _tiles = []; string title = "", sub = "", info = ""; string? cover = null; var tiles = false; var albumList = false; var showCover = false; BMore.IsVisible = false; ViewToggle.IsVisible = false; _headArtist = null;
        switch (p.Kind)
        {
            case "songs": tracks = Lib.Tracks.OrderBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase).ToList(); title = L.T("songs"); break;
            case "new": tracks = Lib.Tracks.Where(t => t.Added > DateTime.UtcNow.AddDays(-30)).OrderByDescending(t => t.Added).ThenBy(t => t.Album).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo).ToList(); title = L.T("new"); break;
            case "nottransferred":
                var td = _transferDev ?? _devices.FirstOrDefault();
                var tf = FormatOf(Lib.Settings.TransferFormat).F;
                tracks = td == null ? [] : Lib.Tracks.Where(t => !td.HasTrack(t, tf)).OrderBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase).ToList();
                title = L.T("nottransferred"); sub = td?.Name ?? ""; break;
            case "frequent": tracks = Lib.Tracks.Where(t => t.PlayCount > 0).OrderByDescending(t => t.PlayCount).ThenByDescending(t => t.LastPlayed).Take(100).ToList(); title = L.T("frequent"); break;
            case "recent": tracks = Lib.Tracks.Where(t => t.LastPlayed != null).OrderByDescending(t => t.LastPlayed).Take(100).ToList(); title = L.T("recent"); break;
            case "search": var w = p.Arg.Split(' ', StringSplitOptions.RemoveEmptyEntries); tracks = Lib.Tracks.Where(t => Library.Matches(t, w)).OrderBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase).ToList(); title = L.F("results", p.Arg); break;
            case "albums": title = L.T("albums"); info = L.F("nalbums", Lib.Albums.Count);
                ViewToggle.IsVisible = true; BViewGrid.Classes.Set("on", !Lib.Settings.AlbumListView); BViewList.Classes.Set("on", Lib.Settings.AlbumListView);
                if (Lib.Settings.AlbumListView) { albumList = true; }
                else { tiles = true; _tiles = Lib.Albums.Select(a => new Tile { Title = Or(a.Title, "unknownalbum"), Sub = AlbumArtist(a), Cover = a.Cover, Target = new("album", a.Key), Tracks = a.Tracks }).ToList(); }
                break;
            case "artists": title = L.T("artists"); info = L.F("nartists", Lib.Artists.Count);
                ViewToggle.IsVisible = true; BViewGrid.Classes.Set("on", !Lib.Settings.ArtistListView); BViewList.Classes.Set("on", Lib.Settings.ArtistListView);
                if (Lib.Settings.ArtistListView) { albumList = true; }
                else { tiles = true; _tiles = Lib.Artists.Select(a => new Tile { Title = Or(a.Name, "unknownartist"), Sub = $"{L.F("nalbums", a.Albums.Count)} · {L.F("nsongs", a.Tracks.Count)}", Cover = a.Cover, Target = new("artist", a.Name), Tracks = a.Tracks, Radius = 200 }).ToList(); }
                break;
            case "album":
                if (Lib.Albums.FirstOrDefault(a => a.Key == p.Arg) is not { } al) { Leave("albums"); return; }
                tracks = al.Tracks; title = Or(al.Title, "unknownalbum"); sub = AlbumArtist(al) + (al.Year > 0 ? $" · {al.Year}" : ""); cover = al.Cover; showCover = true; BMore.IsVisible = true; BMore.Content = L.T("searchalbum");
                if (!al.IsCompilation && al.Artist != "") _headArtist = Lib.Artists.FirstOrDefault(a => string.Equals(a.Name, al.Artist, StringComparison.CurrentCultureIgnoreCase))?.Name;
                break;
            case "artist":
                if (Lib.Artists.FirstOrDefault(a => a.Name == p.Arg) is not { } ar) { Leave("artists"); return; }
                title = Or(ar.Name, "unknownartist"); sub = L.F("nalbums", ar.Albums.Count); info = Info(ar.Tracks); cover = ar.Cover; showCover = true;
                ViewToggle.IsVisible = true; BViewGrid.Classes.Set("on", !Lib.Settings.AlbumListView); BViewList.Classes.Set("on", Lib.Settings.AlbumListView);
                if (Lib.Settings.AlbumListView) { albumList = true; }
                else { tiles = true; _tiles = ar.Albums.Select(a => new Tile { Title = Or(a.Title, "unknownalbum"), Sub = (a.Year > 0 ? $"{a.Year} · " : "") + L.F("nsongs", a.Tracks.Count), Cover = a.Cover, Target = new("album", a.Key), Tracks = a.Tracks }).ToList(); }
                break;
            case "playlist":
                if (Lib.Playlists.FirstOrDefault(x => x.Id == p.Arg) is not { } pl) { Leave("songs"); return; }
                tracks = Lib.TracksOf(pl); title = pl.Title; cover = tracks.FirstOrDefault(t => t.Cover != null)?.Cover; showCover = tracks.Count > 0; break;
            case "device":
                if (_devices.FirstOrDefault(d => d.Root == p.Arg) is not { } dev) { Leave("songs"); return; }
                title = dev.Name; info = L.F("free", Fmt.Size(dev.Free), Fmt.Size(dev.Total)); BMore.IsVisible = _manual.Contains(dev.Root); BMore.Content = L.T("eject");
                if (_deviceTracks.TryGetValue(dev.Root, out var dt))
                {
                    tracks = dt;
                    info = _loading.Contains(dev.Root) ? (dt.Count > 0 ? $"{Info(dt)} · {L.T("reading")}" : L.T("reading")) : Info(dt) + " · " + info;
                }
                else { info = L.T("reading"); LoadDevice(dev); }
                break;
        }
        if (_sort != null && !tiles)
        {
            var c = StringComparer.CurrentCultureIgnoreCase;
            IOrderedEnumerable<Track> By<TK>(Func<Track, TK> k, IComparer<TK>? cmp = null) => _desc ? tracks.OrderByDescending(k, cmp) : tracks.OrderBy(k, cmp);
            tracks = (_sort switch
            {
                "title" => By(t => t.TitleSort != "" ? t.TitleSort : t.DisplayTitle, c), "hr" => By(t => t.IsHiRes ? 1 : 0),
                "artist" => By(t => t.ArtistSort != "" ? t.ArtistSort : t.Artist, c).ThenBy(t => t.AlbumSort != "" ? t.AlbumSort : t.Album, c).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
                "album" => By(t => t.AlbumSort != "" ? t.AlbumSort : t.Album, c).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
                "rating" => By(t => t.Rating), "format" => By(t => Fmt.Format(t), c), "size" => By(t => t.Size),
                "genre" => By(t => t.Genre, c), "year" => By(t => t.Year), "plays" => By(t => t.PlayCount), _ => By(t => t.Duration)
            }).ToList();
        }
        foreach (var b in HeadButtons()) b.Content = L.T((string)b.Tag!) + ((string)b.Tag! == _sort ? _desc ? " ▾" : " ▴" : "");
        var cur = Player.Current; var useNo = p.Kind == "album" && _sort == null;
        _rows = tiles || albumList ? [] : new ObservableCollection<TrackRow>(tracks.Select((t, i) => new TrackRow(t, useNo && t.TrackNo > 0 ? t.TrackNo : i + 1, _ => Lib.MarkDirty(), SongCols) { IsCurrent = t == cur }));
        HeadTitle.Text = title; HeadSub.Text = sub; HeadSub.IsVisible = sub != ""; HeadSub.Cursor = _headArtist != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default; HeadInfo.Text = info != "" ? info : Info(tracks); HeadCover.IsVisible = showCover; HeadCover.Radius = p.Kind == "artist" ? 200 : 10; HeadCover.Source = cover;
        BBack.IsVisible = _back.Count > 0 && p.Kind is "album" or "artist" or "search"; TrackPane.IsVisible = !tiles && !albumList; Tiles.IsVisible = tiles; AlbumList.IsVisible = albumList;
        _listItems = [];
        if (albumList)
        {
            if (p.Kind == "artists") foreach (var (ar, i) in Lib.Artists.Select((x, idx) => (x, idx))) _listItems.Add(new ArtistRow(ar, i + 1) { IsCurrent = cur != null && ar.Tracks.Contains(cur) });
            else
            {
                var albumItems = p.Kind == "artist" ? Lib.Artists.FirstOrDefault(a => a.Name == p.Arg)?.Albums : Lib.Albums;
                if (albumItems != null) foreach (var (a, i) in albumItems.Select((x, idx) => (x, idx))) _listItems.Add(new AlbumRow(a, i + 1) { IsCurrent = cur != null && a.Tracks.Contains(cur) });
            }
        }
        AlbumList.ItemsSource = albumList ? _listItems : null;
        var off = Tracks.Scroll?.Offset;
        if (scrollTop) { Tracks.ItemsSource = null; if (Tracks.Scroll != null) Tracks.Scroll.Offset = default; }
        Tracks.ItemsSource = _rows; _tileWidth = 0; LayoutTiles();
        if (scrollTop)
        {
            Dispatcher.UIThread.Post(() => { if (Tracks.Scroll != null) Tracks.Scroll.Offset = default; }, DispatcherPriority.Loaded);
        }
        else { foreach (var r in _rows) if (selected!.Contains(r.T.Id)) Tracks.SelectedItems!.Add(r); if (off is { } o) Dispatcher.UIThread.Post(() => { if (Tracks.Scroll != null) Tracks.Scroll.Offset = o; }, DispatcherPriority.Loaded); }
        var empty = tiles ? _tiles.Count == 0 : albumList ? _listItems.Count == 0 : _rows.Count == 0;
        Empty.IsVisible = empty; if (empty) { TrackPane.IsVisible = false; AlbumList.IsVisible = false; }
        BPlayAll.IsVisible = BShuffleAll.IsVisible = !empty; EmptyText.Text = Lib.Tracks.Count == 0 && p.Kind != "device" ? L.T("empty") : L.T("emptylist"); BEmptyImport.IsVisible = Lib.Tracks.Count == 0 && p.Kind != "device";
        UpdateTransferSelection();
        if (animate)
        {
            ContentPane.Opacity = 0.0;
            ContentPane.RenderTransform = TransformOperations.Parse("translateY(8px)");
            Dispatcher.UIThread.Post(() =>
            {
                ContentPane.Opacity = 1.0;
                ContentPane.RenderTransform = TransformOperations.Parse("translateY(0px)");
            }, DispatcherPriority.Render);
        }
    }
    void Leave(string to) { while (_back.Count > 0 && _back.Peek().Kind is "album" or "artist") _back.Pop(); Show(new Page(to), true); }

    List<Tile> _laidOutTiles = [];
    void LayoutTiles()
    {
        if (!Tiles.IsVisible) { Tiles.ItemsSource = null; _laidOutTiles = []; return; }
        var avail = Tiles.Bounds.Width - 40; if (avail < 200) avail = Math.Max(400, ClientSize.Width - 290); if (Math.Abs(avail - _tileWidth) < 1) return;
        _tileWidth = avail; var n = Math.Max(2, (int)(avail / 230)); var w = Math.Floor(avail / n);
        var cur = Player.Current;
        _laidOutTiles = _tiles.Select(t => new Tile { Title = t.Title, Sub = t.Sub, Cover = t.Cover, Target = t.Target, Tracks = t.Tracks, Width = w, Radius = t.Radius, IsPlaying = cur != null && t.Tracks.Contains(cur) }).ToList();
        Tiles.ItemsSource = _laidOutTiles.Chunk(n).Select(c => new TileRow { Items = c.ToList() }).ToList();
    }
    void OnTilePressed(object? s, PointerPressedEventArgs e)
    {
        if ((s as Control)?.DataContext is not Tile t) return;
        foreach (var x in _laidOutTiles) x.IsSelected = x == t;
        UpdateTransferSelection();
    }
    void OnTileDoubleTapped(object? s, TappedEventArgs e) { if ((s as Control)?.DataContext is Tile t) Go(t.Target); }
    void OnTilePlay(object? s, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((s as Control)?.DataContext is Tile t && t.Tracks.Count > 0) PlayTracks(t.Tracks, 0);
    }
    IEnumerable<Button> HeadButtons() => Heads.Children.OfType<DockPanel>().SelectMany(d => d.Children.OfType<Button>());
    void OnColResize(object? s, VectorEventArgs e) { if ((s as Control)?.Tag is string k) SongCols.AdjustWidth(k, e.Vector.X); }
    void OnColResizeDone(object? s, VectorEventArgs e) { SongCols.Save(Lib.Settings); Lib.MarkDirty(); }
    void OnHeadMenu(object? s, ContextRequestedEventArgs e)
    {
        var m = new MenuFlyout();
        foreach (var k in SongColumnsModel.AllOptional)
        {
            var col = k;
            var item = new MenuItem { Header = L.T(col), ToggleType = MenuItemToggleType.CheckBox, IsChecked = SongCols.IsVisible(col) };
            item.Click += (_, _) => { SongCols.SetVisible(col, !SongCols.IsVisible(col)); SongCols.Save(Lib.Settings); Lib.MarkDirty(); };
            m.Items.Add(item);
        }
        m.Items.Add(new Separator());
        var reset = new MenuItem { Header = L.T("resetwidths") };
        reset.Click += (_, _) => { SongCols.ResetWidths(); SongCols.Save(Lib.Settings); Lib.MarkDirty(); };
        m.Items.Add(reset);
        m.ShowAt(Heads, true);
        e.Handled = true;
    }
    void SetListView(bool list)
    {
        if (_page.Kind == "artists") { if (Lib.Settings.ArtistListView == list) return; Lib.Settings.ArtistListView = list; }
        else { if (Lib.Settings.AlbumListView == list) return; Lib.Settings.AlbumListView = list; }
        Lib.MarkDirty(); Show(_page, true);
    }
    void OnExpandAlbum(object? s, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((s as Control)?.DataContext is not AlbumRow row) return;
        var idx = _listItems.IndexOf(row);
        if (idx < 0) return;
        row.IsExpanded = !row.IsExpanded;
        if (row.IsExpanded)
        {
            var cur = Player.Current;
            var insertAt = idx + 1;
            for (var i = 0; i < row.A.Tracks.Count; i++)
            {
                var t = row.A.Tracks[i];
                _listItems.Insert(insertAt++, new SubTrackRow(row.A, t, t.TrackNo > 0 ? t.TrackNo : i + 1) { IsCurrent = t == cur });
            }
        }
        else
        {
            while (idx + 1 < _listItems.Count && _listItems[idx + 1] is SubTrackRow st && st.Album == row.A)
                _listItems.RemoveAt(idx + 1);
        }
    }

    // ---- selection and playing ----
    static TrackRow? RowOf(object? src) => (src as Control)?.DataContext as TrackRow;
    List<Track> Selected() => Tracks.SelectedItems?.OfType<TrackRow>().OrderBy(r => _rows.IndexOf(r)).Select(r => r.T).ToList() ?? [];
    void PlayRow(TrackRow r) => PlayTracks(_rows.Select(x => x.T), _rows.IndexOf(r));
    void PlayTracks(IEnumerable<Track> l, int i) { Player.Play(l, i); Lib.MarkDirty(); }

    void OnTrackKey(object? s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Tracks.SelectedItem is TrackRow r) { PlayRow(r); e.Handled = true; }
        else if (e.Key is Key.Delete or Key.Back) { DeleteSelected(); e.Handled = true; }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down && _page.Kind == "playlist") { MoveInPlaylist(e.Key == Key.Up ? -1 : 1); e.Handled = true; }
    }
    void OnKey(object? s, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && LyricsView.IsVisible) { LyricsView.Hide(); e.Handled = true; return; }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && FocusManager?.GetFocusedElement() is not (TextBox or Button)) { Player.Toggle(); e.Handled = true; }
        else if (e.Key == Key.MediaPlayPause) { Player.Toggle(); e.Handled = true; } else if (e.Key == Key.MediaNextTrack) { Player.Next(); e.Handled = true; } else if (e.Key == Key.MediaPreviousTrack) { Player.Previous(); e.Handled = true; }
    }

    // ---- devices ----
    bool _polling;
    async void PollDevices()
    {
        if (_polling) return; _polling = true;
        try
        {
            var manual = _manual.ToList(); var found = await Task.Run(() => Device.DetectAll().Concat(manual.Where(Directory.Exists).Select(Device.Manual)).DistinctBy(d => d.Root).ToList());
            if (found.Select(d => d.Root).SequenceEqual(_devices.Select(d => d.Root))) return;
            foreach (var gone in _devices.Where(d => found.All(f => f.Root != d.Root)))
            {
                _deviceTracks.Remove(gone.Root);
                if (_deviceCts.Remove(gone.Root, out var gcts)) { gcts.Cancel(); gcts.Dispose(); }
            }
            _devices.Clear(); _devices.AddRange(found); BuildNav();
            if (_transferDev != null && _devices.All(d => d.Root != _transferDev.Root)) { _transferDev = _devices.FirstOrDefault(); if (_transferDev == null) CloseTransferPanel(); else UpdateTransferDeviceUi(); }
            else if (TransferPanel.IsVisible) UpdateTransferDeviceUi();
            if (_page.Kind == "device" && found.All(f => f.Root != _page.Arg)) Leave("songs");
            if (_page.Kind == "nottransferred" && _devices.Count == 0) Leave("songs");
        }
        finally { _polling = false; }
    }
    readonly HashSet<string> _loading = [];
    readonly Dictionary<string, CancellationTokenSource> _deviceCts = [];
    async void LoadDevice(Device d)
    {
        if (!_loading.Add(d.Root)) return;
        var cts = new CancellationTokenSource();
        if (_deviceCts.TryGetValue(d.Root, out var old)) { old.Cancel(); old.Dispose(); }
        _deviceCts[d.Root] = cts;
        _deviceTracks[d.Root] = [];
        try
        {
            var cachePath = Lib.Paths.DeviceCache(d.Root);
            await Task.Run(() => d.ReadTracks(Lib.Covers, batch => Dispatcher.UIThread.Post(() =>
            {
                if (!_deviceTracks.TryGetValue(d.Root, out var list)) return;
                var startIdx = list.Count;
                list.AddRange(batch);
                if (_page != new Page("device", d.Root)) return;
                if (_sort != null || _rows.Count == 0) { Show(_page, false); return; }
                var cur = Player.Current;
                for (var i = 0; i < batch.Count; i++)
                    _rows.Add(new TrackRow(batch[i], startIdx + i + 1, _ => Lib.MarkDirty(), SongCols) { IsCurrent = batch[i] == cur });
                HeadInfo.Text = $"{Info(list)} · {L.T("reading")}";
            }), cachePath, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _deviceTracks[d.Root] = []; Status(L.F("errorx", e.Message)); }
        finally
        {
            _loading.Remove(d.Root);
            if (_deviceCts.TryGetValue(d.Root, out var curCts) && curCts == cts) _deviceCts.Remove(d.Root);
            cts.Dispose();
        }
        if (_page == new Page("device", d.Root)) Show(_page, false);
    }
    async void PickDevice() { var f = await StorageProvider.OpenFolderPickerAsync(new()); if (f.FirstOrDefault()?.TryGetLocalPath() is { } p) AddDevice(p); }
    internal void AddDevice(string p) { if (!_manual.Contains(p)) _manual.Add(p); if (_devices.All(d => d.Root != p)) _devices.Add(Device.Manual(p)); BuildNav(); OpenTransferPanel(_devices.First(d => d.Root == p)); }
    Device? CurrentDevice => _page.Kind == "device" ? _devices.FirstOrDefault(d => d.Root == _page.Arg) : null;

    // ---- right-side Walkman transfer panel ----
    void OpenTransferPanel(Device d)
    {
        _transferDev = d;
        TransferPanel.IsVisible = true;
        UpdateTransferDeviceUi();
        UpdateTransferSelection();
    }
    void CloseTransferPanel() { TransferPanel.IsVisible = false; }
    internal void UpdateTransferDeviceUi()
    {
        if (!TransferPanel.IsVisible || _transferDev == null) return;
        TransferDevName.Text = _transferDev.Name;
        _storageLock = true;
        TransferStorage.ItemsSource = _devices.Select(x => $"{x.Name} ({x.Root.TrimEnd('\\', '/')})").ToList();
        TransferStorage.SelectedIndex = Math.Max(0, _devices.FindIndex(x => x.Root == _transferDev.Root));
        _storageLock = false;
        var total = Math.Max(1, _transferDev.Total);
        var free = Math.Clamp(_transferDev.Free, 0, total);
        TransferCapBar.Value = Math.Round((total - free) * 100.0 / total, 1);
        TransferFreeText.Text = L.F("freespace", Fmt.Size(free));
    }
    IReadOnlyList<Track> TransferSelection()
    {
        if (_page.Kind == "device") return [];
        if (Tracks.IsVisible)
        {
            var sel = Selected();
            return sel.Count > 0 ? sel : _rows.Select(r => r.T).ToList();
        }
        if (Tiles.IsVisible)
        {
            var selTile = _laidOutTiles.FirstOrDefault(t => t.IsSelected);
            return selTile != null ? selTile.Tracks : [];
        }
        if (AlbumList.IsVisible)
        {
            if (AlbumList.SelectedItem is AlbumRow ar) return ar.A.Tracks;
            if (AlbumList.SelectedItem is ArtistRow art) return art.Ar.Tracks;
            if (AlbumList.SelectedItem is SubTrackRow st) return [st.T];
        }
        return [];
    }
    void UpdateTransferSelection()
    {
        if (!TransferPanel.IsVisible) return;
        var sel = TransferSelection();
        TransferCount.Text = L.F("nsongs", sel.Count);
        TransferSize.Text = sel.Count > 0 ? Fmt.Size(sel.Sum(t => t.Size)) : "0 KB";
        BTransferGo.IsEnabled = _transferDev != null && sel.Count > 0;
    }
    internal void SetMainDockVisible(bool visible) => MainDock.IsVisible = visible;
    internal void LoadBenchTracks(IReadOnlyList<Track> tracks)
    {
        _rows = new ObservableCollection<TrackRow>(tracks.Select((t, i) => new TrackRow(t, i + 1, _ => { }, SongCols)));
        TrackPane.IsVisible = true; Tiles.IsVisible = false; AlbumList.IsVisible = false; Empty.IsVisible = false;
        Tracks.ItemsSource = _rows;
    }
    internal void LoadBenchTiles(IReadOnlyList<Tile> tiles)
    {
        TrackPane.IsVisible = false; AlbumList.IsVisible = false; Empty.IsVisible = false; Tiles.IsVisible = true;
        _tiles = tiles.ToList(); _tileWidth = 0; LayoutTiles();
    }
    internal void LoadBenchAlbumList(IReadOnlyList<Album> albums)
    {
        TrackPane.IsVisible = false; Tiles.IsVisible = false; Empty.IsVisible = false; AlbumList.IsVisible = true;
        _listItems = new ObservableCollection<object>(albums.Select((a, i) => (object)new AlbumRow(a, i + 1)));
        AlbumList.ItemsSource = _listItems;
    }
    internal void TriggerViewTransition()
    {
        ContentPane.Opacity = 0.0;
        ContentPane.RenderTransform = TransformOperations.Parse("translateY(8px)");
        Dispatcher.UIThread.Post(() =>
        {
            ContentPane.Opacity = 1.0;
            ContentPane.RenderTransform = TransformOperations.Parse("translateY(0px)");
        }, DispatcherPriority.Render);
    }
    internal ScrollViewer? GetTracksScrollViewer() => Tracks.Scroll as ScrollViewer;
    internal ScrollViewer? GetTilesScrollViewer() => Tiles.Scroll as ScrollViewer;
    internal ScrollViewer? GetAlbumListScrollViewer() => AlbumList.Scroll as ScrollViewer;
    internal ScrollViewer? GetLyricsScrollViewer() => LyricsView.GetScrollViewer();
    internal void OpenLyricsForBench(Track t, LyricsDocument doc) => LyricsView.ShowBench(t, doc);
    internal void StepLyricsBenchPosition(double posSec) => LyricsView.StepBench(posSec);
}
