using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MusicCenter.Core;
namespace MusicCenter.App;

public partial class MainWindow
{
    CancellationTokenSource? _cts; DispatcherTimer? _statusTimer; bool _rescan;

    // ---- menu bar ----
    sealed class Cmd(Action a) : System.Windows.Input.ICommand { public event EventHandler? CanExecuteChanged { add { } remove { } } public bool CanExecute(object? p) => true; public void Execute(object? p) => a(); }
    void InitMenu()
    {
        var mod = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        NativeMenuItem I(string k, Action a, Key key = Key.None, KeyModifiers extra = 0) { var i = new NativeMenuItem(L.T(k)) { Command = new Cmd(a) }; if (key != Key.None) i.Gesture = new KeyGesture(key, mod | extra); return i; }
        NativeMenuItem M(string k, params NativeMenuItemBase[] items) { var m = new NativeMenu(); foreach (var i in items) m.Add(i); return new NativeMenuItem(L.T(k)) { Menu = m }; }
        var menu = new NativeMenu();
        menu.Add(M("file", I("importfiles", ImportFiles, Key.O), I("importfolder", ImportFolder, Key.O, KeyModifiers.Shift), I("importplaylist", ImportPlaylist), I("importlegacy", ImportLegacy), new NativeMenuItemSeparator(), I("backup", BackupLibrary), I("restore", RestoreLibrary), new NativeMenuItemSeparator(), I("newplaylist", () => NewPlaylist([]), Key.N), I("exportplaylist", ExportPlaylist), new NativeMenuItemSeparator(), I("searchinfo", () => Lookup(Selected())), I("tone…", () => AnalyzeTone(Selected())), I("properties", EditSelected, Key.I), I("settings…", () => _ = Dialogs.Settings(this), Key.OemComma)));
        menu.Add(M("viewmenu",
            M("textsize", I("sizes", () => SetTextSize("S")), I("sizem", () => SetTextSize("M")), I("sizel", () => SetTextSize("L"))),
            M("listspacing", I("spacingstd", () => SetListSpacing("standard")), I("spacingnarrow", () => SetListSpacing("narrow"))),
            M("theme", I("system", () => SetTheme("system")), I("light", () => SetTheme("light")), I("dark", () => SetTheme("dark")))));
        menu.Add(M("playback", I("playpause", Player.Toggle, Key.P), I("next", Player.Next, Key.Right), I("prev", Player.Previous, Key.Left), new NativeMenuItemSeparator(), I("shuffle", () => SetShuffle(!Player.Shuffle)), I("eq", ShowEq, Key.E), I("queue", ShowQueue, Key.U)));
        menu.Add(M("library", I("songs", () => Go(new("songs")), Key.D1), I("albums", () => Go(new("albums")), Key.D2), I("artists", () => Go(new("artists")), Key.D3), I("search", () => { Search.Focus(); Search.SelectAll(); }, Key.F), new NativeMenuItemSeparator(), I("findmissing", () => _ = Dialogs.MissingFiles(this))));
        menu.Add(M("help", I("about", () => _ = Dialogs.About(this))));
        NativeMenu.SetMenu(this, menu);
    }
    void SetTextSize(string v) { Lib.Settings.TextSize = v; Lib.MarkDirty(); ApplyDisplaySettings(); }
    void SetListSpacing(string v) { Lib.Settings.ListSpacing = v; Lib.MarkDirty(); ApplyDisplaySettings(); }
    void SetTheme(string v) { Lib.Settings.Theme = v; Lib.MarkDirty(); App.SetTheme(v); }

    // ---- long tasks ----
    void Status(string text, bool sticky = false)
    {
        StatusText.Text = text; StatusBar.IsVisible = true; StatusProgress.IsVisible = StatusCancel.IsVisible = sticky; _statusTimer?.Stop(); if (sticky) return;
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) }; _statusTimer.Tick += (_, _) => { _statusTimer?.Stop(); if (_cts == null && _auto == null) StatusBar.IsVisible = false; }; _statusTimer.Start();
    }
    async Task Work(string first, Func<Action<int, int, string>, CancellationToken, Task<string?>> job)
    {
        if (_cts != null) { Status(L.T("busy"), true); return; }
        var cts = _cts = new CancellationTokenSource(); Status(first, true); StatusProgress.IsIndeterminate = true; long last = 0; string? end;
        void Report(int d, int t, string s)
        {
            // At most ~15 updates a second reach the UI thread.
            var now = Environment.TickCount64; if (d < t && now - Interlocked.Read(ref last) < 66) return; Interlocked.Exchange(ref last, now);
            Dispatcher.UIThread.Post(() => { if (_cts != cts) return; StatusText.Text = s; StatusProgress.IsIndeterminate = false; StatusProgress.Maximum = Math.Max(1, t); StatusProgress.Value = d; });
        }
        try { end = await job(Report, cts.Token); if (cts.IsCancellationRequested) end = L.T("cancelled"); }
        catch (OperationCanceledException) { end = L.T("cancelled"); } catch (Exception e) { end = L.F("errorx", e.Message); }
        _cts = null; cts.Dispose(); if (end != null) Status(end); else StatusBar.IsVisible = false;
        if (_rescan) { _rescan = false; RescanWatched(); }
    }
    static Task OnUi(Action a) => Dispatcher.UIThread.InvokeAsync(a).GetTask();
    sealed class Prog<T>(Action<T> a) : IProgress<T> { public void Report(T v) => a(v); }

    // ---- import ----
    internal async Task Import(IReadOnlyList<string> paths, bool watch = false) { var n = Lib.Tracks.Count; await ImportFrom(paths, watch); if (Lib.Tracks.Count > n) _ = Auto(); }
    Task ImportFrom(IReadOnlyList<string> paths, bool watch) => Work(L.T("reading"), async (rep, ct) =>
    {
        var r = await Lib.Import(paths, OnUi, new Prog<(int, int)>(p => rep(p.Item1, p.Item2, L.F("importing", p.Item1, p.Item2))), watch, ct);
        return watch && r.Added == 0 ? null : L.F("imported", r.Added, r.Skipped, r.Failed);
    });
    static readonly FilePickerFileType Audio = new("Audio") { Patterns = Tags.Extensions.Select(e => "*" + e).ToList(), AppleUniformTypeIdentifiers = ["public.audio", "public.mpeg-4"], MimeTypes = ["audio/*"] };
    static readonly FilePickerFileType Lists = new("M3U / M3U8") { Patterns = ["*.m3u", "*.m3u8"], AppleUniformTypeIdentifiers = ["public.m3u-playlist"], MimeTypes = ["audio/x-mpegurl"] };
    async void ImportFiles() { var f = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [Audio, FilePickerFileTypes.All] }); if (f.Count > 0) await Import(f.Select(x => x.TryGetLocalPath()).OfType<string>().ToList()); }
    async void ImportFolder() { var f = await StorageProvider.OpenFolderPickerAsync(new() { AllowMultiple = true }); if (f.Count > 0) await Import(f.Select(x => x.TryGetLocalPath()).OfType<string>().ToList()); }
    async void ImportPlaylist() { var f = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [Lists, FilePickerFileTypes.All] }); if (f.Count > 0) await Import(f.Select(x => x.TryGetLocalPath()).OfType<string>().ToList()); }
    async void ImportLegacy()
    {
        if (await Dialogs.Legacy(this) is not { } a) return;
        await Work(L.T("reading"), async (rep, _) => { var r = await LegacyImport.Run(Lib, a.Db, a.Old, a.New, OnUi, new Prog<(int, int)>(p => rep(p.Item1, p.Item2, L.F("importing", p.Item1, p.Item2)))); return L.F("legacydone", r.Tracks, r.Playlists, r.Missing); });
    }
    async void ImportCd()
    {
        var root = await Task.Run(CdImport.Find); if (root == null) { Status(L.T("cdnone")); return; }
        if (await Dialogs.Cd(this, root) is not { } a) return; var folder = Lib.Settings.LibraryFolder;
        await Work(L.T("reading"), async (rep, ct) =>
        {
            var files = await Task.Run(() => CdImport.Rip(root, a.Album, a.Artist, folder, new Prog<(int, int, string)>(p => rep(p.Item1, p.Item2, L.F("importing", p.Item1 + 1, p.Item2))), ct, a.Info, Lib.Covers, Lib.Covers.Store(a.Picture)), ct);
            var r = await Lib.Import(files, OnUi, null, false, ct);
            if (a.Info != null) for (var i = 0; i < files.Count; i++) if (a.Info.For((i + 1).ToString()) is { } k && Lib.FindPath(files[i]) is { } t) { t.MusicId = k.MusicId; t.MusicIdState = 1; }
            return L.F("imported", r.Added, r.Skipped, r.Failed);
        });
        _ = Auto();
    }
    public async void OpenFiles(IReadOnlyList<string> paths)
    {
        await Import(paths); var l = paths.Select(Lib.FindPath).OfType<Track>().ToList(); if (l.Count > 0) PlayTracks(l, 0);
    }
    internal void WatchChanged() { _watch.Set(Lib.Settings.WatchedFolders); RescanWatched(); }
    void RescanWatched() { if (Lib.Settings.WatchedFolders.Count == 0) return; if (_cts != null) { _rescan = true; return; } _ = Import(Lib.Settings.WatchedFolders.Where(Directory.Exists).ToList(), true); }

    // ---- playlists ----
    async void NewPlaylist(IReadOnlyList<Track> tracks) { if (await Dialogs.Prompt(this, L.T("newplaylist"), L.T("playlistname"), "") is { } n) { var p = Lib.CreatePlaylist(n, tracks); if (tracks.Count == 0) Go(new("playlist", p.Id)); } }
    Playlist? CurrentPlaylist => _page.Kind == "playlist" ? Lib.Playlists.FirstOrDefault(p => p.Id == _page.Arg) : null;
    async void ExportPlaylist()
    {
        var l = _rows.Select(r => r.T).ToList(); if (l.Count == 0) return;
        var f = await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = AppPaths.Sanitize(HeadTitle.Text ?? "playlist"), DefaultExtension = "m3u8", FileTypeChoices = [new("M3U8") { Patterns = ["*.m3u8"] }] });
        if (f?.TryGetLocalPath() is { } p) try { PlaylistFile.Write(p, l.Select(t => (t.Path, (Track?)t)), Path.DirectorySeparatorChar == '/'); } catch (Exception e) { Status(L.F("errorx", e.Message)); }
    }
    void OnNavMenu(object? s, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is NavItem { Key: "device", Data: string root } && _devices.FirstOrDefault(d => d.Root == root) is { } dev)
        {
            var dm = new MenuFlyout();
            var m1 = new MenuItem { Header = L.T("managedevice") }; m1.Click += (_, _) => { CloseTransferPanel(); Go(new("device", dev.Root)); }; dm.Items.Add(m1);
            var m2 = new MenuItem { Header = L.T("devicetone") }; m2.Click += (_, _) => AnalyzeDeviceTone(dev); dm.Items.Add(m2);
            dm.ShowAt(Nav, true); e.Handled = true; return;
        }
        if ((e.Source as Control)?.DataContext is not NavItem { Key: "playlist", Data: string id } || Lib.Playlists.FirstOrDefault(p => p.Id == id) is not { } pl) return;
        var m = new MenuFlyout(); MenuItem A(string k, Action a) { var i = new MenuItem { Header = L.T(k) }; i.Click += (_, _) => a(); m.Items.Add(i); return i; }
        A("play", () => PlayTracks(Lib.TracksOf(pl), 0)); A("rename", async () => { if (await Dialogs.Prompt(this, L.T("rename"), L.T("playlistname"), pl.Title) is { } n) { pl.Title = n; Lib.Touch(false); } });
        if (_devices.Count > 0) AddDevices(m, () => Lib.TracksOf(pl), pl.Title);
        A("delete", async () => { if (await Dialogs.Ask(this, L.T("playlists"), L.F("delplmsg", pl.Title), L.T("cancel"), L.T("deletebtn")) == 1) Lib.DeletePlaylist(pl); });
        m.ShowAt(Nav, true); e.Handled = true;
    }
    List<int> PlaylistIndexes() => Tracks.SelectedItems!.OfType<TrackRow>().Select(r => _rows.IndexOf(r)).Order().ToList();
    void MoveInPlaylist(int d)
    {
        if (CurrentPlaylist is not { } p || _sort != null) return; var ix = PlaylistIndexes(); if (ix.Count == 0 || ix[0] + d < 0 || ix[^1] + d >= p.TrackIds.Count) return;
        foreach (var i in d < 0 ? ix : ix.AsEnumerable().Reverse()) (p.TrackIds[i], p.TrackIds[i + d]) = (p.TrackIds[i + d], p.TrackIds[i]);
        Lib.Touch(false); Tracks.SelectedItems!.Clear(); foreach (var i in ix) Tracks.SelectedItems.Add(_rows[i + d]);
    }
    void RemoveFromPlaylist()
    {
        if (CurrentPlaylist is not { } p) return;
        if (_sort == null) foreach (var i in PlaylistIndexes().AsEnumerable().Reverse()) p.TrackIds.RemoveAt(i); else foreach (var t in Selected()) p.TrackIds.Remove(t.Id);
        Lib.Touch(false);
    }

    // ---- track menu ----
    Album? AlbumOf(Track t) => t.Album == "" ? null : Lib.Albums.FirstOrDefault(a => a.Tracks.Contains(t));
    void GoAlbum(Track t) { if (Lib.Albums.FirstOrDefault(a => a.Tracks.Contains(t)) is { } a) { Search.Text = ""; Go(new("album", a.Key)); } }
    void OnTrackMenu(object? s, ContextRequestedEventArgs e)
    {
        if (RowOf(e.Source) is { } r && !Tracks.SelectedItems!.Contains(r)) { Tracks.SelectedItems.Clear(); Tracks.SelectedItems.Add(r); }
        var l = Selected(); if (l.Count == 0) return; e.Handled = true;
        var m = new MenuFlyout(); MenuItem A(string k, Action a) { var i = new MenuItem { Header = L.T(k) }; i.Click += (_, _) => a(); m.Items.Add(i); return i; }
        A("play", () => { if (l.Count > 1) PlayTracks(l, 0); else { var idx = 0; while (idx < _rows.Count && _rows[idx].T != l[0]) idx++; PlayTracks(_rows.Select(x => x.T), idx < _rows.Count ? idx : 0); } }); A("playnext", () => Player.Enqueue(l, true)); A("enqueue", () => Player.Enqueue(l, false)); m.Items.Add(new Separator());
        if (CurrentDevice is { } dev)
        {
            A("tocomputer", () => FromDevice(l)); A("tone…", () => AnalyzeDeviceTone(dev, l.Select(t => t.Path).ToList())); A("reveal", () => Reveal(l[0].Path));
            A("delete", async () => { if (await Dialogs.Ask(this, L.F("deltitle", l.Count), L.T("deldevmsg"), L.T("cancel"), L.T("deletebtn")) != 1) return; Player.Remove(l.Select(t => t.Id).ToHashSet()); try { await Task.Run(() => dev.Delete(l)); } catch (Exception x) { Status(L.F("errorx", x.Message)); } _deviceTracks.Remove(dev.Root); Show(_page, false); });
            m.ShowAt(Tracks, true); return;
        }
        var add = new MenuItem { Header = L.T("addto") }; foreach (var p in Lib.Playlists) { var i = new MenuItem { Header = p.Title }; i.Click += (_, _) => Lib.AddToPlaylist(p, l); add.Items.Add(i); }
        if (Lib.Playlists.Count > 0) add.Items.Add(new Separator()); var np = new MenuItem { Header = L.T("newplaylist") }; np.Click += (_, _) => NewPlaylist(l); add.Items.Add(np); m.Items.Add(add);
        if (_page.Kind == "playlist") { A("removefrompl", RemoveFromPlaylist); if (_sort == null) { A("moveup", () => MoveInPlaylist(-1)); A("movedown", () => MoveInPlaylist(1)); } }
        if (_devices.Count > 0) AddDevices(m, () => l, null);
        var cv = new MenuItem { Header = L.T("convert") }; foreach (var f in TransferFormats().Skip(1)) { var i = new MenuItem { Header = f.Text }; i.Click += (_, _) => ConvertTracks(l, f.Id); cv.Items.Add(i); } m.Items.Add(cv); m.Items.Add(new Separator());
        if (l.Count == 1) { A("goalbum", () => GoAlbum(l[0])); if (l[0].Artist != "") A("goartist", () => { var n = l[0].Artist.Split(';')[0].Trim(); if (Lib.Artists.FirstOrDefault(a => string.Equals(a.Name, n, StringComparison.CurrentCultureIgnoreCase)) is { } ar) { Search.Text = ""; Go(new("artist", ar.Name)); } }); A("reveal", () => Reveal(l[0].Path)); A("divide", () => DivideTrack(l[0])); }
        A(l.Count == 1 ? "searchsong" : "searchalbum", () => Lookup(l)); if (l.Count == 1 && AlbumOf(l[0]) is { Tracks.Count: > 1 } whole) A("searchalbum", () => Lookup(whole.Tracks)); A("tone…", () => AnalyzeTone(l)); m.Items.Add(new Separator());
        A("properties", EditSelected); A("delete", DeleteSelected); m.ShowAt(Tracks, true);
    }

    async void EditSelected()
    {
        var l = Selected(); if (l.Count == 0 && Player.Current is { } c && _page.Kind != "device") l = [c]; if (l.Count == 0 || _page.Kind == "device") return;
        var navList = l.Count == 1 ? _rows.Select(r => r.T).ToList() : null;
        var idx = navList != null ? navList.IndexOf(l[0]) : -1;
        while (true)
        {
            var curList = idx >= 0 && navList != null ? (IReadOnlyList<Track>)[navList[idx]] : l;
            var res = await Dialogs.Properties(this, curList, Lib.Covers, idx > 0, navList != null && idx >= 0 && idx < navList.Count - 1);
            if (res == null) return;
            if (res.EqChanged)
            {
                foreach (var t in curList) t.EqPreset = res.EqPreset;
                Lib.MarkDirty(); ApplyEq();
            }
            if (res.Edit is { } e)
            {
                await Work(L.T("reading"), async (rep, ct) =>
                {
                    var n = 0; string? err = null;
                    foreach (var t in curList) { ct.ThrowIfCancellationRequested(); try { await Task.Run(() => Tags.Write(t.Path, e)); await Task.Run(() => Lib.Refresh(t)); n++; } catch (Exception x) { err = $"{t.DisplayTitle}: {x.Message}"; } rep(n, curList.Count, t.DisplayTitle); }
                    Lib.Touch(); UpdateNow(); return err != null ? L.F("errorx", err) : L.F("edited", n);
                });
            }
            if (res.Step == 0 || navList == null || idx < 0) break;
            idx = Math.Clamp(idx + res.Step, 0, navList.Count - 1);
        }
    }

    async void DeleteSelected()
    {
        if (_page.Kind == "device") return; if (_page.Kind == "playlist") { RemoveFromPlaylist(); return; } var l = Selected(); if (l.Count == 0) return;
        var a = await Dialogs.Ask(this, L.F("deltitle", l.Count), L.T("delmsg"), L.T("cancel"), L.T("delfile"), L.T("dellib")); if (a < 1) return;
        Player.Remove(l.Select(t => t.Id).ToHashSet()); var failed = Lib.Remove(l, a == 1 ? Trash : null); if (failed.Count > 0) Status(L.F("errorx", failed[0]));
    }

    // ---- system ----
    static void Exec(string exe, params string[] args)
    {
        var p = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true }; foreach (var a in args) p.ArgumentList.Add(a);
        using var r = Process.Start(p) ?? throw new IOException(exe); var err = r.StandardError.ReadToEnd(); r.WaitForExit(); if (r.ExitCode != 0) throw new IOException(err.Trim());
    }
    /// <summary>Throws rather than deleting for good when there is no trash.</summary>
    static void Trash(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (File.Exists("/usr/bin/trash")) Exec("/usr/bin/trash", path);
            else Exec("/usr/bin/osascript", "-e", "on run argv", "-e", "tell application \"Finder\" to delete (POSIX file (item 1 of argv))", "-e", "end run", path);
        }
        else if (OperatingSystem.IsLinux()) Exec("gio", "trash", path);
        else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        if (File.Exists(path)) throw new IOException(path);
    }
    internal void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Process.Start("/usr/bin/open", ["-R", path]); else if (OperatingSystem.IsLinux()) Process.Start("xdg-open", [Path.GetDirectoryName(path)!]);
            else Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
        }
        catch (Exception e) { Status(L.F("errorx", e.Message)); }
    }

    // ---- transfer and convert ----
    internal static List<(string Id, string Text, TargetFormat? F, int Rate)> TransferFormats()
    {
        var l = new List<(string, string, TargetFormat?, int)> { ("original", L.T("original"), null, 0), ("flac", "FLAC", TargetFormat.Flac, 0), ("wav", "WAV", TargetFormat.Wav, 0) };
        foreach (var r in new[] { 320, 256, 192, 128 }) if (Converter.CanEncode(TargetFormat.Mp3, r)) l.Add(($"mp3-{r}", $"MP3 {r} kbps", TargetFormat.Mp3, r));
        foreach (var r in new[] { 320, 256, 192, 128, 96 }) if (Converter.CanEncode(TargetFormat.Aac, r)) l.Add(($"aac-{r}", $"AAC {r} kbps", TargetFormat.Aac, r));
        return l;
    }
    static (string Id, string Text, TargetFormat? F, int Rate) FormatOf(string id) { var l = TransferFormats(); var i = l.FindIndex(x => x.Id == id); return l[Math.Max(0, i)]; }

    void AddDevices(MenuFlyout m, Func<IReadOnlyList<Track>> tracks, string? playlist)
    {
        var t = new MenuItem { Header = L.T("transfer") }; foreach (var d in _devices) { var i = new MenuItem { Header = d.Name }; i.Click += (_, _) => _ = Transfer(d, tracks(), playlist); t.Items.Add(i); } m.Items.Add(t);
    }
    internal Task Transfer(Device d, IReadOnlyList<Track> l, string? playlist) => Work(L.T("reading"), async (rep, ct) =>
    {
        var f = FormatOf(Lib.Settings.TransferFormat);
        try { var r = await Task.Run(() => d.Transfer(l, f.F, f.Rate, Lib.Covers, new Prog<(int, int, string)>(p => rep(p.Item1, p.Item2, L.F("transferring", Math.Min(p.Item1 + 1, p.Item2), p.Item2, p.Item3))), ct, playlist, Lib.Tone), ct); return L.F("transferred", r.Copied, r.Skipped, r.Failed.Count) + (r.Failed.Count > 0 ? $" — {r.Failed[0].Track.DisplayTitle}: {r.Failed[0].Error}" : ""); }
        finally { _deviceTracks.Remove(d.Root); UpdateTransferDeviceUi(); if (_page.Kind is "device" or "nottransferred") Show(_page, false); }
    });
    async void FromDevice(List<Track> l)
    {
        var was = Lib.Settings.CopyToLibrary; Lib.Settings.CopyToLibrary = true; try { await Import(l.Select(t => t.Path).ToList()); } finally { Lib.Settings.CopyToLibrary = was; }
    }
    async void BackupLibrary()
    {
        var f = await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = $"MusicCenter-Backup-{DateTime.Now:yyyyMMdd}.zip", DefaultExtension = "zip", FileTypeChoices = [new("ZIP") { Patterns = ["*.zip"] }] });
        if (f?.TryGetLocalPath() is not { } p) return;
        await Work(L.T("reading"), (_, _) => Task.Run<string?>(() => { Lib.Save(); BackupRestore.Backup(Lib.Paths, p); return L.F("backupdone", Path.GetFileName(p)); }));
    }
    async void RestoreLibrary()
    {
        var f = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = false, FileTypeFilter = [new("ZIP") { Patterns = ["*.zip"] }] });
        if (f.FirstOrDefault()?.TryGetLocalPath() is not { } p) return;
        await Work(L.T("reading"), (_, _) => Task.Run<string?>(() => { BackupRestore.Restore(Lib.Paths, p); return L.F("restoredone", Path.GetFileName(p)); }));
    }
    async void DivideTrack(Track t)
    {
        var def = ((int)(t.Duration / 2)).ToString();
        if (await Dialogs.Prompt(this, L.T("divide").TrimEnd('…'), L.T("dividesec"), def) is not { } txt || !double.TryParse(txt, out var sec)) return;
        await Work(L.T("reading"), async (_, ct) =>
        {
            var (p1, p2) = await Task.Run(() => TrackDivide.Split(t, sec, ct: ct), ct);
            await Lib.Import([p1, p2], OnUi, null, false, ct);
            return L.T("dividedone");
        });
    }

    async void ConvertTracks(List<Track> l, string id)
    {
        if ((await StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault()?.TryGetLocalPath() is not { } dir) return; var f = FormatOf(id);
        var s = Lib.Settings;
        var wdir = s.DseeEnabled && f.F is TargetFormat.Flac or TargetFormat.Wav ? DseeWeightSelector.FindWeightsDir(s.DseeWeightsDir) : null;
        await Work(L.T("reading"), (rep, ct) => Task.Run<string?>(() =>
        {
            int ok = 0, bad = 0;
            for (var i = 0; i < l.Count; i++)
            {
                ct.ThrowIfCancellationRequested(); rep(i, l.Count, L.F("converting", i + 1, l.Count, l[i].DisplayTitle));
                try
                {
                    DseeUltimatePipeline? dsee = null;
                    if (wdir != null && l[i].SampleRate <= 48000)
                    {
                        var sel = DseeWeightSelector.Resolve(wdir, l[i].Path, l[i].Codec, l[i].Bitrate, l[i].SampleRate);
                        dsee = new DseeUltimatePipeline(sel.DsxParamPath, sel.DrangeparaPath, new DseeConfig { OutputRate = s.DseeOutputRate is 48000 or 96000 or 192000 ? s.DseeOutputRate : 96000, CutoffBand = sel.CutoffBand });
                    }
                    Converter.Convert(l[i], AppPaths.Unique(Path.Combine(dir, AppPaths.Sanitize(l[i].DisplayTitle) + Converter.Extension(f.F!.Value))), f.F.Value, f.Rate, Lib.Covers, ct, Lib.Tone, dsee);
                    ok++;
                }
                catch (Exception x) when (x is not OperationCanceledException) { bad++; }
            }
            return L.F("converted", ok, bad);
        }, ct));
    }
}
