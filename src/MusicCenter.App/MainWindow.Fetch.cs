using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MusicCenter.Core;
namespace MusicCenter.App;

/// <summary>Song information lookup and 12 TONE ANALYSIS: by hand from the menus, or in the background after an import.</summary>
public partial class MainWindow
{
    internal IMusicIdService Service() => MusicIdServices.Create(Lib.Settings, Path.Combine(Lib.Root, "musicid"), u => Dispatcher.UIThread.Post(() => { Lib.Settings.GracenoteUserId = u; Lib.MarkDirty(); }));
    internal static string Explain(Exception e) => e switch
    {
        MusicIdException m => L.T("mid" + m.Reason), ToneException { Reason: ToneError.TablesMissing } t => L.F("tablesbad", t.Message), _ => L.F("errorx", e.Message)
    };

    // ---- the coefficient file ----
    ToneTables? _tables; string _tablesFrom = "";
    internal string TablePath => Lib.Settings.ToneLibrary != "" ? Lib.Settings.ToneLibrary : ToneTables.FindInstalled() ?? "";
    /// <exception cref="ToneException">No usable MMLib11.dll.</exception>
    internal ToneTables LoadTables()
    {
        var p = TablePath; if (p == "") throw new ToneException(ToneError.TablesMissing, ToneTables.FileName);
        if (_tables == null || _tablesFrom != p) { _tables = ToneTables.Load(p); _tablesFrom = p; }
        return _tables;
    }
    bool HasTables { get { try { LoadTables(); return true; } catch (ToneException) { return false; } } }
    internal async Task<bool> PickTables(Window over)
    {
        var f = await over.StorageProvider.OpenFilePickerAsync(new() { FileTypeFilter = [new(ToneTables.FileName) { Patterns = ["*.dll", "*.DLL"] }, FilePickerFileTypes.All] });
        if (f.FirstOrDefault()?.TryGetLocalPath() is not { } p) return false;
        try { _tables = ToneTables.Load(p); _tablesFrom = Lib.Settings.ToneLibrary = p; Lib.MarkDirty(); return true; }
        catch (ToneException e) { await Dialogs.Ask(over, L.T("tone"), Explain(e), L.T("ok")); return false; }
    }

    // ---- by hand ----
    async void AnalyzeTone(IReadOnlyList<Track> l)
    {
        if (l.Count == 0) return;
        if (!HasTables && (await Dialogs.Ask(this, L.T("tone"), L.T("tablesnone"), L.T("cancel"), L.T("picktables")) != 1 || !await PickTables(this))) return;
        await Work(L.T("reading"), (rep, ct) => ToneAll(l, rep, ct));
    }
    internal async void AnalyzeDeviceTone(Device dev, IReadOnlyList<string>? files = null)
    {
        if (!HasTables && (await Dialogs.Ask(this, L.T("tone"), L.T("tablesnone"), L.T("cancel"), L.T("picktables")) != 1 || !await PickTables(this))) return;
        await Work(L.T("reading"), async (rep, ct) =>
        {
            var tables = LoadTables();
            try
            {
                var r = await Task.Run(() => dev.AnalyzeMissingTone(tables, files, new Prog<(int, int, string)>(p => rep(p.Item1, p.Item2, L.F("devicetonerunning", Math.Min(p.Item1 + 1, p.Item2), p.Item2, p.Item3))), ct), ct);
                return L.F("devicetonedone", r.Analysed, r.AlreadyDone, r.Unsupported, r.Failed) + (r.LastError != null ? " — " + r.LastError : "");
            }
            finally
            {
                _deviceTracks.Remove(dev.Root);
                if (_page == new Page("device", dev.Root)) Show(_page, false);
            }
        });
    }
    async Task<string?> ToneAll(IReadOnlyList<Track> l, Action<int, int, string> rep, CancellationToken ct)
    {
        var tables = LoadTables(); int done = 0, ok = 0, bad = 0; string? err = null;
        await Parallel.ForEachAsync(l, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = ct }, (t, c) =>
        {
            try { if (TrackInfo.Analyze(Lib, t, tables, c)) Interlocked.Increment(ref ok); else Interlocked.Increment(ref bad); }
            catch (Exception e) when (e is not OperationCanceledException) { Interlocked.Increment(ref bad); err = $"{t.DisplayTitle}: {e.Message}"; }
            rep(Interlocked.Increment(ref done), l.Count, L.F("analysing", done, l.Count, t.DisplayTitle)); return ValueTask.CompletedTask;
        });
        return L.F("analysed", ok, bad) + (err != null ? " — " + err : "");
    }

    /// <summary>One song: its candidates. Several: candidate albums with a track for each file.</summary>
    internal async void Lookup(IReadOnlyList<Track> l)
    {
        if (l.Count == 0) return; if (l.Count > MusicIdServices.MaxAlbumTracks) { Status(L.T("midTooManyTracks")); return; }
        using var svc = Service(); IReadOnlyList<RecognizedAlbum> found = []; var lang = MusicIdServices.Language(Lib.Settings);
        await Work(L.T("searching"), async (rep, ct) =>
        {
            try
            {
                found = l.Count == 1 ? AsAlbums(l[0], await Task.Run(() => svc.IdentifyTrackAsync(l[0], lang, ct), ct))
                    : await Task.Run(() => svc.IdentifyAlbumAsync(l, lang, new Prog<double>(v => rep((int)(v * 100), 101, L.T("searching"))), ct), ct);
                return found.Count == 0 ? L.T("notfound") + (svc.Warning is { } x ? " — " + x : "") : null;
            }
            catch (MusicIdException e) { return Explain(e); }
        });
        if (found.Count == 0 || await Dialogs.Candidates(this, l, found, svc.Warning, Lib.Settings, Lib.Covers, svc.FetchCoverAsync, HasTables) is not { } c) return;
        await Work(L.T("reading"), async (rep, ct) =>
        {
            int n = 0, i = 0; string? err = null; var pic = c.Picture;
            if (c.Cover && pic == null) try { pic = await svc.FetchCoverAsync(c.Album.Covers.Count > 0 ? c.Album.Covers : c.Album.Tracks.SelectMany(t => t.Covers).Distinct().Take(3), ct); } catch (MusicIdException e) { err = Explain(e); }
            if (c.Info || c.Cover) foreach (var (id, k) in c.Album.ToCommit(true).ToList())
            {
                ct.ThrowIfCancellationRequested(); if (l.FirstOrDefault(t => t.Id == id) is not { } t) continue; rep(i++, l.Count, t.DisplayTitle);
                try { await Task.Run(() => TrackInfo.Apply(Lib, t, k, true, c.Info, c.Cover, pic)); n++; } catch (Exception e) { err = $"{t.DisplayTitle}: {(e is NotSupportedException ? L.T("readonly") : e.Message)}"; }
            }
            Lib.Touch(); UpdateNow(); var end = err != null ? L.F("errorx", err) : L.F("edited", n);
            return c.Tone ? end + " · " + await ToneAll(l, rep, ct) : end;
        });
    }
    internal static IReadOnlyList<RecognizedAlbum> AsAlbums(Track t, IReadOnlyList<RecognizedTrack> l) =>
        l.Select(k => new RecognizedAlbum { Id = k.MusicId, Title = k.Album, Artist = k.AlbumArtist != "" ? k.AlbumArtist : k.Artist, Year = k.Year, Tracks = [k], Matches = [new(t.Id, 0, 0, k.Score)], Score = k.Score, Covers = k.Covers }).ToList();

    // ---- in the background ----
    CancellationTokenSource? _auto; bool _autoAgain;
    /// <summary>Fill in what new songs lack. Waits while another task runs, and stops asking a service that does not answer.</summary>
    internal async Task Auto()
    {
        var s = Lib.Settings; if (!s.AutoFetch) return; if (_auto != null) { _autoAgain = true; return; }
        var cts = _auto = new CancellationTokenSource(); var ct = cts.Token; string? end = null;
        void Say(string t, int d, int n) { if (_cts != null) return; Status(t, true); StatusProgress.IsIndeterminate = false; StatusProgress.Maximum = Math.Max(1, n); StatusProgress.Value = d; }
        async Task Idle() { while (_cts != null) await Task.Delay(400, ct); ct.ThrowIfCancellationRequested(); }
        try
        {
            do
            {
                _autoAgain = false;
                if (s.FetchSongInfo || s.FetchCoverArt)
                {
                    var groups = Lib.Albums.SelectMany(a => a.Title == "" ? a.Tracks.Select(t => new[] { t }) : a.Tracks.Chunk(MusicIdServices.MaxAlbumTracks)).Select(g => g.Where(t => t.MusicIdState == 0).ToArray()).Where(g => g.Length > 0).ToList();
                    using var svc = Service(); var lang = MusicIdServices.Language(s); var i = 0;
                    try
                    {
                        foreach (var g in groups)
                        {
                            await Idle(); Say(L.F("autosearch", i + 1, groups.Count), i++, groups.Count);
                            var found = await Task.Run(async () => g.Length == 1 ? AsAlbums(g[0], await svc.IdentifyTrackAsync(g[0], lang, ct)) : await svc.IdentifyAlbumAsync(g, lang, null, ct), ct);
                            var best = found.FirstOrDefault() is { Confident: true } b ? b : null; byte[]? pic = null;
                            if (best != null && s.FetchCoverArt && g.Any(t => t.Cover == null)) try { pic = await svc.FetchCoverAsync(best.Covers.Count > 0 ? best.Covers : best.Tracks.SelectMany(t => t.Covers).Distinct().Take(3), ct); } catch (MusicIdException) { }
                            await Idle(); var changed = false;
                            foreach (var t in g)
                            {
                                if (Lib.Find(t.Id) == null) continue; // removed meanwhile
                                try { await Task.Run(() => TrackInfo.Apply(Lib, t, best?.For(t.Id), false, s.FetchSongInfo, s.FetchCoverArt, pic)); changed |= best != null; }
                                catch (Exception e) when (e is not OutOfMemoryException) { end = L.F("errorx", $"{t.DisplayTitle}: {e.Message}"); }
                            }
                            if (changed) { Lib.Touch(); UpdateNow(); }
                        }
                    }
                    catch (MusicIdException e) { end = Explain(e); } // tried again after the next import or start
                }
                if (s.FetchTone && HasTables)
                {
                    var l = Lib.Tracks.Where(t => t.ToneState == 0).ToList(); var tables = LoadTables(); var i = 0;
                    foreach (var t in l)
                    {
                        await Idle(); Say(L.F("analysing", ++i, l.Count, t.DisplayTitle), i, l.Count); if (Lib.Find(t.Id) == null) continue;
                        try { await Task.Run(() => TrackInfo.Analyze(Lib, t, tables, ct), ct); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end = L.F("errorx", e.Message); }
                    }
                }
            } while (_autoAgain);
        }
        catch (OperationCanceledException) { end = L.T("cancelled"); }
        catch (Exception e) { end = Explain(e); }
        _auto = null; cts.Dispose(); if (_cts == null) { if (end != null) Status(end); else StatusBar.IsVisible = false; }
    }
}
