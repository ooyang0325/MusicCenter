using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using MusicCenter.Core;
namespace MusicCenter.App;

/// <summary>What the user chose in the lookup dialog.</summary>
public sealed record FetchChoice(RecognizedAlbum Album, bool Info, bool Cover, bool Tone, byte[]? Picture);

public static partial class Dialogs
{
    static CheckBox Check(string key, bool on, Action<bool>? set = null) { var c = new CheckBox { Content = L.T(key), IsChecked = on }; if (set != null) c.IsCheckedChanged += (_, _) => set(c.IsChecked == true); return c; }
    static TextBlock Cut(string t, double size = 14, bool sec = false) { var b = new TextBlock { Text = t, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis }; if (sec) b.Classes.Add("sec"); return b; }

    /// <summary>"Title: old → new" for every tag the lookup would change.</summary>
    internal static string Diff(Track t, RecognizedTrack? k, bool cover)
    {
        if (k == null) return L.T("keepasis");
        var e = MusicIdUpdate.Create(t, k, true, true, false).Edit; var l = new List<string>();
        void S(string key, string old, string? v) { if (v != null) l.Add($"{L.T(key)}: {(old == "" ? "—" : old)} → {v}"); } void N(string key, int old, int? v) => S(key, old > 0 ? old.ToString() : "", v?.ToString());
        S("title", t.Title, e.Title); S("artist", t.Artist, e.Artist); S("album", t.Album, e.Album); S("albumartist", t.AlbumArtist, e.AlbumArtist); S("genre", t.Genre, e.Genre); S("composer", t.Composer, e.Composer);
        N("year", t.Year, e.Year); N("trackno", t.TrackNo, e.TrackNo); N("discno", t.DiscNo, e.DiscNo); if (cover) l.Add(L.T("coverart"));
        return l.Count == 0 ? L.T("nochange") : string.Join("\n", l);
    }

    /// <summary>Choose among candidate albums and correct which album track each file is.</summary>
    public static async Task<FetchChoice?> Candidates(Window owner, IReadOnlyList<Track> tracks, IReadOnlyList<RecognizedAlbum> found, string? warning, Settings s, CoverCache covers, Func<IEnumerable<string>, CancellationToken, Task<byte[]?>> getCover, bool canTone)
    {
        FetchChoice? result = null; Window w = null!; var albums = found.ToArray(); var single = tracks.Count == 1; var pics = new Dictionary<int, byte[]?>(); var closed = new CancellationTokenSource();
        var info = Check("songinfo", s.FetchSongInfo); var art = Check("coverart", s.FetchCoverArt); var tone = Check("tone", canTone && s.FetchTone); tone.IsEnabled = canTone; var diff = Check("showdiff", false);
        var list = new ListBox { ItemsSource = albums.Select((_, i) => i).ToList() };
        list.ItemTemplate = new FuncDataTemplate<int>((i, _) =>
        {
            var a = albums[i]; var one = a.Tracks.Count == 1 && single;
            var sub = string.Join(" · ", new[] { a.Year > 0 ? a.Year.ToString() : "", a.Country, a.Format, one ? "" : L.F("nsongs", a.Tracks.Count) }.Where(x => x != ""));
            return new StackPanel { Margin = new Thickness(0, 6), Spacing = 1, Children = { Cut(one ? a.Tracks[0].Title : a.Title), Cut(one ? $"{a.Tracks[0].Artist} — {a.Title}" : a.Artist, 13, true), Cut(sub, 12, true) } };
        });
        var img = new CoverImage { Width = 112, Height = 112, Decode = 300 }; var head = Cut("", 20); head.FontWeight = FontWeight.Bold; var by = Cut("", 14, true); var match = Cut("", 13, true); var rows = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 14, 0) };
        Button ok = null!; var diffs = new List<Action>();

        void Refresh() { foreach (var d in diffs) d(); if (list.SelectedIndex is >= 0 and var i) { var n = albums[i].Matches.Count(m => m.Index >= 0); match.Text = L.F("matched", n, tracks.Count); ok.IsEnabled = n > 0 && (info.IsChecked == true || art.IsChecked == true) || tone.IsChecked == true && canTone; } }
        async Task Cover(int i)
        {
            if (!pics.TryGetValue(i, out var b))
            {
                img.Source = null; var a = albums[i];
                try { b = await getCover(a.Covers.Count > 0 ? a.Covers : a.Tracks.SelectMany(t => t.Covers).Distinct().Take(3), closed.Token); } catch (Exception e) when (e is MusicIdException or OperationCanceledException) { b = null; }
                pics[i] = b;
            }
            if (list.SelectedIndex == i) { var pic = b == null ? null : await Task.Run(() => covers.Store(b)); if (list.SelectedIndex == i) img.Source = pic; }
        }
        void Choose()
        {
            var i = list.SelectedIndex; if (i < 0) return; var a = albums[i]; head.Text = a.Title == "" ? L.T("unknownalbum") : a.Title; by.Text = a.Artist + (a.Year > 0 ? $" · {a.Year}" : ""); rows.Children.Clear(); diffs.Clear();
            var names = a.Tracks.Select(t => $"{(t.DiscCount > 1 || t.DiscNo > 1 ? t.DiscNo + "-" : "")}{(t.TrackNo > 0 ? t.TrackNo + ". " : "")}{t.Title}{(t.Duration > 0 ? $"  ({Fmt.Time(t.Duration)})" : "")}").ToList();
            foreach (var t in tracks)
            {
                if (a.Matches.FirstOrDefault(m => m.FileId == t.Id) is not { } m0) continue;
                var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = names.Select((n, k) => k == m0.Suggested && names.Count > 1 ? "★ " + n : n).Prepend(L.T("nomatch")).ToList(), SelectedIndex = m0.Index + 1 };
                Avalonia.Automation.AutomationProperties.SetName(c, t.DisplayTitle);
                var d = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 0, 0) }; d.Classes.Add("sec");
                diffs.Add(() => { d.IsVisible = diff.IsChecked == true; if (d.IsVisible) d.Text = Diff(t, albums[i].For(t.Id), art.IsChecked == true && pics.GetValueOrDefault(i) != null); });
                c.SelectionChanged += (_, _) => { albums[i] = albums[i].Reassign(t.Id, c.SelectedIndex > 0 ? c.SelectedIndex - 1 : null); Refresh(); };
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,18,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Cut(t.DisplayTitle), Cut($"{Path.GetFileName(t.Path)} · {Fmt.Time(t.Duration)}", 12, true) } };
                Grid.SetColumn(c, 2); Grid.SetRow(d, 1); Grid.SetColumnSpan(d, 3); g.Children.AddRange([left, c, d]); rows.Children.Add(g);
            }
            Refresh(); _ = Cover(i).ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh));
        }
        ok = Btn(L.T("apply"), () => { var i = Math.Max(0, list.SelectedIndex); result = new(albums[i], info.IsChecked == true, art.IsChecked == true, canTone && tone.IsChecked == true, pics.GetValueOrDefault(i)); w.Close(); }, true);
        list.SelectionChanged += (_, _) => Choose(); foreach (var c in new[] { info, art, tone, diff }) c.IsCheckedChanged += (_, _) => Refresh();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 14, 14) }; var th = new StackPanel { Spacing = 3, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { head, by, match, diff } }; Grid.SetColumn(th, 1); top.Children.AddRange([img, th]);
        var right = new DockPanel { Margin = new Thickness(18, 0, 0, 0) }; DockPanel.SetDock(top, Dock.Top); right.Children.AddRange([top, new ScrollViewer { Content = rows }]);
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") }; var opts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, VerticalAlignment = VerticalAlignment.Bottom, Children = { info, art, tone } }; var bs = Bar(Btn(L.T("cancel"), () => w.Close()), ok); Grid.SetColumn(bs, 1); bar.Children.AddRange([opts, bs]);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("270,*"), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var warn = new TextBlock { Text = warning, IsVisible = !string.IsNullOrEmpty(warning), TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 0, 0, 12) }; Grid.SetColumnSpan(warn, 2); Grid.SetRow(list, 1); Grid.SetRow(right, 1); Grid.SetColumn(right, 1); Grid.SetRow(bar, 2); Grid.SetColumnSpan(bar, 2);
        body.Children.AddRange([warn, list, right, bar]);
        w = Win(L.T(single ? "searchsong" : "searchalbum").TrimEnd('…'), 940, body); w.SizeToContent = SizeToContent.Manual; w.Height = 640; w.CanResize = true; w.MinWidth = 720; w.MinHeight = 480;
        w.Opened += (_, _) => { list.SelectedIndex = 0; list.Focus(); }; await w.ShowDialog(owner); closed.Cancel(); return result;
    }

    /// <summary>Settings page for recognition and 12 TONE ANALYSIS.</summary>
    static Control FetchSettings(MainWindow owner, Func<Window> win, Func<string, Control, Control> row, Func<(string, string)[], string, Action<string>, ComboBox> combo)
    {
        var s = owner.Lib.Settings; var p = new StackPanel { Spacing = 10 }; void Dirty() => owner.Lib.MarkDirty();
        TextBlock Hint(string k) { var t = new TextBlock { Text = L.T(k), TextWrapping = TextWrapping.Wrap, FontSize = 12 }; t.Classes.Add("sec"); return t; }
        TextBlock Head(string k) => new() { Text = L.T(k), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
        p.Children.Add(Check("autofetch", s.AutoFetch, v => { s.AutoFetch = v; Dirty(); }));
        p.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { Check("songinfo", s.FetchSongInfo, v => { s.FetchSongInfo = v; Dirty(); }), Check("coverart", s.FetchCoverArt, v => { s.FetchCoverArt = v; Dirty(); }), Check("tone", s.FetchTone, v => { s.FetchTone = v; Dirty(); }) } });
        p.Children.Add(Hint("autohint")); p.Children.Add(Head("recognition"));
        TextBox Key(string v, Action<string> set) { var b = new TextBox { Text = v }; b.TextChanged += (_, _) => { set((b.Text ?? "").Trim()); Dirty(); }; return b; }
        var acoust = row("acoustid", Key(s.AcoustIdKey, v => s.AcoustIdKey = v)); var gn = row("gnclient", Key(s.GracenoteClientId, v => { if (v == s.GracenoteClientId) return; s.GracenoteClientId = v; s.GracenoteUserId = ""; }));
        void Service() { acoust.IsVisible = s.RecognitionService != "gracenote"; gn.IsVisible = !acoust.IsVisible; } Service();
        p.Children.Add(row("service", combo([("musicbrainz", "MusicBrainz"), ("gracenote", "Gracenote Web API")], s.RecognitionService, v => { s.RecognitionService = v; Service(); }))); p.Children.Add(acoust); p.Children.Add(gn);
        p.Children.Add(row("infolang", combo([("", L.T("sameasui")), ("zh-TW", "繁體中文"), ("zh-CN", "简体中文"), ("en", "English"), ("ja", "日本語"), ("ko", "한국어")], s.RecognitionLanguage, v => s.RecognitionLanguage = v)));
        var cleared = Lbl(""); p.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Btn(L.T("clearcache"), () => { try { using var svc = owner.Service(); svc.ClearCache(); cleared.Text = L.T("cleared"); } catch (Exception e) { cleared.Text = MainWindow.Explain(e); } }), cleared } });
        p.Children.Add(Hint("lookuphint")); p.Children.Add(Head("tone"));
        var state = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        void State() { try { owner.LoadTables(); state.Text = L.F("tablesok", owner.TablePath); } catch (ToneException e) { state.Text = owner.TablePath == "" ? L.T("tablesnone") : MainWindow.Explain(e); } } State();
        p.Children.Add(state); p.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Btn(L.T("picktables"), async () => { if (await owner.PickTables(win())) State(); }) } });
        return p;
    }
}
