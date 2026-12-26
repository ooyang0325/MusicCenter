using Avalonia.Markup.Xaml;
namespace MusicCenter.App;

/// <summary>UI strings. Order: zh-Hant, en, ja.</summary>
public static class L
{
    static int _i = 1;
    public static void Init(string lang)
    {
        var c = lang == "" ? System.Globalization.CultureInfo.CurrentUICulture.Name : lang;
        _i = c.StartsWith("zh") ? 0 : c.StartsWith("ja") ? 2 : 1;
    }
    public static string T(string k) => S.TryGetValue(k, out var v) ? v[_i] : k;
    public static string F(string k, params object[] a) => string.Format(T(k), a);

    static readonly Dictionary<string, string[]> S = new()
    {
        ["manage"] = ["傳輸和管理", "Transfer & Manage", "転送と管理"], ["library"] = ["我的音樂庫", "My Library", "マイライブラリー"], ["import"] = ["匯入", "Import", "取り込み"],
        ["new"] = ["新增加的", "Newly Added", "最近追加した曲"], ["songs"] = ["歌曲", "Songs", "曲"], ["albums"] = ["專輯", "Albums", "アルバム"], ["artists"] = ["演出者", "Artists", "アーティスト"],
        ["frequent"] = ["經常播放", "Frequently Played", "よく聴く曲"], ["recent"] = ["最近播放的", "Recently Played", "最近再生した曲"], ["playlists"] = ["播放清單", "Playlists", "プレイリスト"],
        ["nodevice"] = ["連接 Walkman 或選擇資料夾…", "Connect a Walkman or pick a folder…", "ウォークマンを接続、またはフォルダーを選択…"], ["cd"] = ["音樂 CD", "Audio CD", "音楽CD"],
        ["search"] = ["搜尋", "Search", "検索"], ["results"] = ["「{0}」的搜尋結果", "Results for “{0}”", "「{0}」の検索結果"],
        ["title"] = ["標題", "Title", "タイトル"], ["artist"] = ["演出者", "Artist", "アーティスト"], ["album"] = ["專輯", "Album", "アルバム"], ["albumartist"] = ["專輯演出者", "Album Artist", "アルバムアーティスト"],
        ["genre"] = ["類型", "Genre", "ジャンル"], ["composer"] = ["作曲者", "Composer", "作曲者"], ["year"] = ["發行年份", "Year", "リリース年"], ["trackno"] = ["歌曲編號", "Track Number", "トラック番号"], ["discno"] = ["碟片編號", "Disc Number", "ディスク番号"],
        ["length"] = ["長度", "Length", "長さ"], ["rating"] = ["評價", "Rating", "評価"], ["format"] = ["格式", "Format", "形式"], ["size"] = ["檔案大小", "File Size", "ファイルサイズ"], ["bitrate"] = ["位元速率", "Bit Rate", "ビットレート"],
        ["samplerate"] = ["取樣頻率", "Sample Rate", "サンプリング周波数"], ["bitdepth"] = ["位元深度", "Bit Depth", "ビット深度"], ["location"] = ["檔案位置", "Location", "ファイルの場所"], ["plays"] = ["播放次數", "Play Count", "再生回数"],
        ["notitle"] = ["無標題", "Untitled", "無題"], ["unknownartist"] = ["未知演出者", "Unknown Artist", "不明なアーティスト"], ["unknownalbum"] = ["未知專輯", "Unknown Album", "不明なアルバム"], ["various"] = ["多位演出者", "Various Artists", "オムニバス"],
        ["play"] = ["播放", "Play", "再生"], ["pause"] = ["暫停", "Pause", "一時停止"], ["playpause"] = ["播放／暫停", "Play / Pause", "再生／一時停止"], ["next"] = ["下一首", "Next", "次の曲"], ["prev"] = ["上一首", "Previous", "前の曲"], ["shuffle"] = ["隨機播放", "Shuffle", "シャッフル"],
        ["repeat0"] = ["重複播放：關", "Repeat: Off", "リピート：オフ"], ["repeat1"] = ["重複播放：單曲", "Repeat: One", "リピート：1曲"], ["repeat2"] = ["重複播放：全部", "Repeat: All", "リピート：すべて"],
        ["volume"] = ["音量", "Volume", "音量"], ["eq"] = ["等化器", "Equalizer", "イコライザー"], ["output"] = ["音訊輸出", "Audio Output", "オーディオ出力"], ["queue"] = ["播放佇列", "Play Queue", "再生キュー"], ["default"] = ["系統預設", "System Default", "システムの既定"],
        ["file"] = ["檔案", "File", "ファイル"], ["playback"] = ["播放", "Playback", "再生"], ["help"] = ["說明", "Help", "ヘルプ"], ["settings"] = ["設置", "Settings", "設定"], ["settings…"] = ["設置…", "Settings…", "設定…"],
        ["importfiles"] = ["匯入檔案…", "Import Files…", "ファイルを取り込む…"], ["importfolder"] = ["匯入檔案夾…", "Import Folder…", "フォルダーを取り込む…"], ["importplaylist"] = ["匯入播放清單…", "Import Playlist…", "プレイリストを取り込む…"], ["importlegacy"] = ["匯入 Windows 版資料庫…", "Import Windows Library…", "Windows版ライブラリーを取り込む…"], ["importcd"] = ["匯入音樂 CD…", "Import Audio CD…", "音楽CDを取り込む…"],
        ["newplaylist"] = ["建立新播放清單…", "New Playlist…", "新規プレイリスト…"], ["playlistname"] = ["播放清單名稱", "Playlist name", "プレイリスト名"], ["exportplaylist"] = ["匯出播放清單…", "Export Playlist…", "プレイリストを書き出す…"], ["rename"] = ["重新命名…", "Rename…", "名前を変更…"],
        ["playnext"] = ["播放下一首", "Play Next", "次に再生"], ["enqueue"] = ["加到播放佇列", "Add to Queue", "キューに追加"], ["addto"] = ["新增到播放清單", "Add to Playlist", "プレイリストに追加"], ["transfer"] = ["傳輸到裝置", "Transfer to Device", "機器へ転送"], ["tocomputer"] = ["匯入到電腦", "Import to Computer", "パソコンに取り込む"],
        ["goalbum"] = ["前往專輯", "Go to Album", "アルバムを表示"], ["goartist"] = ["前往演出者", "Go to Artist", "アーティストを表示"], ["reveal"] = ["顯示檔案位置", "Show in File Manager", "ファイルの場所を表示"], ["properties"] = ["屬性…", "Properties…", "プロパティ…"], ["delete"] = ["刪除…", "Delete…", "削除…"], ["convert"] = ["轉換格式", "Convert", "形式を変換"],
        ["removefrompl"] = ["從播放清單移除", "Remove from Playlist", "プレイリストから削除"], ["moveup"] = ["上移", "Move Up", "上へ移動"], ["movedown"] = ["下移", "Move Down", "下へ移動"], ["remove"] = ["移除", "Remove", "削除"], ["clear"] = ["清空", "Clear", "クリア"],
        ["ok"] = ["確定", "OK", "OK"], ["cancel"] = ["取消", "Cancel", "キャンセル"], ["save"] = ["儲存", "Save", "保存"], ["close"] = ["關閉", "Close", "閉じる"], ["add"] = ["新增…", "Add…", "追加…"], ["browse"] = ["瀏覽…", "Browse…", "参照…"],
        ["deltitle"] = ["刪除 {0} 首歌曲", "Delete {0} song(s)", "{0}曲を削除"], ["delmsg"] = ["只從音樂庫移除，還是同時把檔案移到垃圾桶？", "Remove from the library only, or also move the files to the Trash?", "ライブラリーからのみ削除しますか？ファイルもゴミ箱に移動しますか？"], ["dellib"] = ["只從音樂庫移除", "Library Only", "ライブラリーのみ"], ["delfile"] = ["同時移到垃圾桶", "Also Move to Trash", "ゴミ箱にも移動"],
        ["deldevmsg"] = ["這些檔案會從裝置上永久刪除，無法復原。", "The files will be permanently deleted from the device. This cannot be undone.", "機器からファイルを完全に削除します。元に戻せません。"], ["delplmsg"] = ["刪除播放清單「{0}」？歌曲會留在音樂庫。", "Delete playlist “{0}”? Its songs stay in the library.", "プレイリスト「{0}」を削除しますか？曲はライブラリーに残ります。"], ["deletebtn"] = ["刪除", "Delete", "削除"],
        ["nsongs"] = ["{0} 首歌曲", "{0} songs", "{0}曲"], ["nalbums"] = ["{0} 張專輯", "{0} albums", "{0}枚のアルバム"], ["nartists"] = ["{0} 位演出者", "{0} artists", "{0}組のアーティスト"], ["free"] = ["剩餘 {0}，共 {1}", "{0} free of {1}", "空き {0} / {1}"],
        ["reading"] = ["正在讀取…", "Reading…", "読み込み中…"], ["importing"] = ["正在匯入 {0} / {1}", "Importing {0} / {1}", "取り込み中 {0} / {1}"], ["imported"] = ["已匯入 {0} 首；略過 {1} 首；失敗 {2} 首", "Imported {0}; skipped {1}; failed {2}", "取り込み {0}曲、スキップ {1}曲、失敗 {2}曲"],
        ["transferring"] = ["正在傳輸 {0} / {1}：{2}", "Transferring {0} / {1}: {2}", "転送中 {0} / {1}：{2}"], ["transferred"] = ["已傳輸 {0} 首；已存在 {1} 首；失敗 {2} 首", "Transferred {0}; already there {1}; failed {2}", "転送 {0}曲、転送済み {1}曲、失敗 {2}曲"], ["converting"] = ["正在轉換 {0} / {1}：{2}", "Converting {0} / {1}: {2}", "変換中 {0} / {1}：{2}"], ["converted"] = ["已轉換 {0} 首；失敗 {1} 首", "Converted {0}; failed {1}", "変換 {0}曲、失敗 {1}曲"],
        ["cannotplay"] = ["無法播放「{0}」：{1}", "Cannot play “{0}”: {1}", "「{0}」を再生できません：{1}"], ["busy"] = ["另一個工作還在進行。", "Another task is still running.", "別の処理を実行中です。"], ["cancelled"] = ["已取消", "Cancelled", "キャンセルしました"], ["damaged"] = ["音樂庫檔案損毀，已保留在 {0}", "The library file was damaged and has been kept at {0}", "ライブラリーファイルが破損していたため {0} に保存しました"], ["errorx"] = ["發生錯誤：{0}", "Error: {0}", "エラー：{0}"],
        ["empty"] = ["還沒有音樂。把檔案或資料夾拖進來，或按「匯入檔案夾」。", "No music yet. Drop files or folders here, or import a folder.", "曲がありません。ファイルやフォルダーをドロップするか、フォルダーを取り込んでください。"], ["emptylist"] = ["這裡沒有歌曲。", "No songs here.", "曲がありません。"],
        ["appearance"] = ["外觀", "Appearance", "外観"], ["theme"] = ["主題", "Theme", "テーマ"], ["system"] = ["跟隨系統", "System", "システムに合わせる"], ["light"] = ["淺色", "Light", "ライト"], ["dark"] = ["深色", "Dark", "ダーク"], ["language"] = ["語言（重新啟動後生效）", "Language (after restart)", "言語（再起動後に有効）"],
        ["watched"] = ["監看的檔案夾（自動匯入）", "Watched folders (import automatically)", "監視フォルダー（自動取り込み）"], ["copylib"] = ["匯入時把檔案複製到音樂庫檔案夾", "Copy files into the library folder when importing", "取り込み時にファイルをライブラリーフォルダーへコピー"], ["libfolder"] = ["音樂庫檔案夾", "Library folder", "ライブラリーフォルダー"], ["transferfmt"] = ["傳輸到裝置的格式", "Format for transfers", "転送形式"], ["original"] = ["原始格式", "Original", "元の形式"],
        ["onoff"] = ["開啟", "On", "オン"], ["preset"] = ["預設組合", "Preset", "プリセット"], ["custom"] = ["自訂", "Custom", "カスタム"], ["savepreset"] = ["儲存為預設組合…", "Save as Preset…", "プリセットとして保存…"], ["pregain"] = ["前級", "Pre", "プリ"], ["presetname"] = ["名稱", "Name", "名前"],
        ["mixed"] = ["（多個值）", "(multiple values)", "（複数の値）"], ["changecover"] = ["更換封面…", "Change Cover…", "カバーを変更…"], ["readonly"] = ["這個檔案格式無法寫入標籤。", "Tags cannot be written to this file format.", "この形式にはタグを書き込めません。"], ["edited"] = ["已儲存 {0} 首", "Saved {0} song(s)", "{0}曲を保存しました"],
        ["legacyhint"] = ["選擇從 Windows 複製過來的「%APPDATA%\\Sony\\Music Center\\db」檔案夾，再指定音樂檔案現在的位置。會帶入播放次數、評價與播放清單。", "Choose the “%APPDATA%\\Sony\\Music Center\\db” folder copied from Windows, then say where the music files are now. Play counts, ratings and playlists are brought over.", "Windowsからコピーした「%APPDATA%\\Sony\\Music Center\\db」フォルダーを選び、音楽ファイルの現在の場所を指定してください。再生回数、評価、プレイリストを取り込みます。"],
        ["legacydb"] = ["資料庫檔案夾", "Database folder", "データベースフォルダー"], ["legacyold"] = ["Windows 上的音樂位置", "Music location on Windows", "Windowsでの音楽の場所"], ["legacynew"] = ["現在的音樂位置", "Music location now", "現在の音楽の場所"], ["legacynone"] = ["這個檔案夾裡找不到 tracks.db。", "No tracks.db in this folder.", "このフォルダーに tracks.db がありません。"], ["legacydone"] = ["帶入 {0} 首歌曲、{1} 個播放清單；找不到 {2} 個檔案", "Brought over {0} songs and {1} playlists; {2} files not found", "{0}曲、{1}個のプレイリストを取り込みました。{2}個のファイルが見つかりません"],
        ["searchsong"] = ["搜尋歌曲資訊…", "Look Up Song Information…", "曲情報を検索…"], ["searchalbum"] = ["搜尋專輯資訊…", "Look Up Album Information…", "アルバム情報を検索…"], ["searchinfo"] = ["搜尋曲目資訊…", "Look Up Information…", "曲情報を検索…"], ["searchcd"] = ["搜尋 CD 資訊", "Look Up CD", "CD情報を検索"], ["searching"] = ["正在搜尋…", "Searching…", "検索中…"], ["notfound"] = ["找不到相符的資訊。", "No matching information found.", "一致する情報が見つかりません。"],
        ["tone"] = ["12 TONE ANALYSIS", "12 TONE ANALYSIS", "12音解析"], ["tone…"] = ["進行 12 TONE ANALYSIS", "Run 12 TONE ANALYSIS", "12音解析を実行"], ["tone0"] = ["未分析", "Not analysed", "未解析"], ["tone1"] = ["已分析", "Analysed", "解析済み"], ["tone-1"] = ["無法分析", "Cannot be analysed", "解析できません"],
        ["info0"] = ["未搜尋", "Not looked up", "未検索"], ["info1"] = ["已取得", "Matched", "取得済み"], ["info-1"] = ["沒有相符的資訊", "No match", "一致なし"], ["songinfo"] = ["歌曲資訊", "Song information", "曲情報"], ["coverart"] = ["專輯封面", "Cover art", "ジャケット写真"],
        ["analysing"] = ["正在分析 {0} / {1}：{2}", "Analysing {0} / {1}: {2}", "解析中 {0} / {1}：{2}"], ["analysed"] = ["已分析 {0} 首；無法分析 {1} 首", "Analysed {0}; could not analyse {1}", "解析 {0}曲、解析不可 {1}曲"], ["autosearch"] = ["正在取得曲目資訊 {0} / {1}", "Getting song information {0} / {1}", "曲情報を取得中 {0} / {1}"],
        ["nomatch"] = ["不更新這首", "Do not update", "更新しない"], ["keepasis"] = ["不會變更", "Will not be changed", "変更しません"], ["nochange"] = ["資訊相同", "No differences", "差分なし"], ["showdiff"] = ["顯示差異", "Show differences", "差分を表示"], ["matched"] = ["{1} 首中有 {0} 首相符", "{0} of {1} matched", "{1}曲中{0}曲が一致"], ["apply"] = ["套用", "Apply", "適用"],
        ["general"] = ["一般", "General", "一般"], ["infotab"] = ["曲目資訊", "Song Information", "曲情報"], ["autofetch"] = ["匯入後自動取得", "Get automatically after importing", "取り込み後に自動取得"], ["autohint"] = ["自動取得只會填入空白的欄位，不會覆寫既有的資訊。", "Automatic lookups only fill in empty fields and never overwrite.", "自動取得は空欄のみを補い、上書きしません。"],
        ["recognition"] = ["歌曲辨識", "Music recognition", "楽曲認識"], ["service"] = ["服務", "Service", "サービス"], ["acoustid"] = ["AcoustID 金鑰（選填）", "AcoustID key (optional)", "AcoustIDキー（任意）"], ["gnclient"] = ["Gracenote Client ID", "Gracenote Client ID", "Gracenote Client ID"], ["infolang"] = ["資訊語言", "Information language", "情報の言語"], ["sameasui"] = ["與介面相同", "Same as interface", "表示言語と同じ"],
        ["clearcache"] = ["清除辨識快取", "Clear Lookup Cache", "検索キャッシュを消去"], ["cleared"] = ["已清除", "Cleared", "消去しました"], ["lookuphint"] = ["搜尋時會把歌名、演出者、專輯與長度傳給所選的服務；填了 AcoustID 金鑰時也會傳送音訊指紋。", "A lookup sends title, artist, album and length to the chosen service, and an audio fingerprint when an AcoustID key is set.", "検索時に曲名、アーティスト、アルバム、長さを選択したサービスへ送信します。AcoustIDキーを設定した場合は音声指紋も送信します。"],
        ["tablesok"] = ["可以使用。係數檔：{0}", "Ready. Coefficient file: {0}", "利用できます。係数ファイル：{0}"], ["tablesnone"] = ["12 TONE ANALYSIS 需要 Music Center for PC 2.7.4 的 MMLib11.dll，位置在「C:\\Program Files (x86)\\Sony\\Music Center\\AVLib」。請把它複製到這台電腦，再選擇該檔案。", "12 TONE ANALYSIS needs MMLib11.dll from Music Center for PC 2.7.4, found in “C:\\Program Files (x86)\\Sony\\Music Center\\AVLib”. Copy it to this computer, then choose it.", "12音解析にはMusic Center for PC 2.7.4のMMLib11.dllが必要です（「C:\\Program Files (x86)\\Sony\\Music Center\\AVLib」）。このコンピューターにコピーして選択してください。"], ["tablesbad"] = ["無法使用這個檔案：{0}", "This file cannot be used: {0}", "このファイルは使用できません：{0}"], ["picktables"] = ["選擇 MMLib11.dll…", "Choose MMLib11.dll…", "MMLib11.dllを選択…"],
        ["midOffline"] = ["無法連線到辨識服務。", "The recognition service cannot be reached.", "認識サービスに接続できません。"], ["midNotConfigured"] = ["請先在設置中填入這個服務的金鑰。", "Enter the key for this service in Settings first.", "設定でこのサービスのキーを入力してください。"], ["midRefused"] = ["辨識服務拒絕了這個要求，請檢查金鑰。", "The recognition service refused the request. Check the key.", "認識サービスに拒否されました。キーを確認してください。"], ["midRateLimited"] = ["查詢次數太多，請稍後再試。", "Too many requests. Try again later.", "リクエストが多すぎます。しばらくしてからお試しください。"], ["midServerError"] = ["辨識服務發生錯誤，請稍後再試。", "The recognition service had an error. Try again later.", "認識サービスでエラーが発生しました。"], ["midTooManyTracks"] = ["一次最多可搜尋 99 首歌曲。", "At most 99 songs can be looked up at once.", "一度に検索できるのは99曲までです。"],
        ["cdnone"] = ["找不到音樂 CD。", "No audio CD found.", "音楽CDが見つかりません。"], ["cdhint"] = ["{0} 首曲目會以 FLAC 匯入音樂庫檔案夾。", "{0} tracks will be imported as FLAC into the library folder.", "{0}曲をFLACでライブラリーフォルダーに取り込みます。"],
        ["about"] = ["關於", "About", "このアプリについて"], ["abouttext"] = ["非官方的原生移植版，與 Sony 無關，也未經 Sony 認可。", "An unofficial native port. Not affiliated with or endorsed by Sony.", "非公式のネイティブ移植版です。Sonyとは無関係です。"], ["nodev"] = ["沒有已連接的裝置。", "No device connected.", "機器が接続されていません。"], ["back"] = ["返回", "Back", "戻る"], ["eject"] = ["移除此檔案夾", "Remove This Folder", "このフォルダーを外す"], ["added"] = ["加入日期", "Date Added", "追加日"],
        ["dsee"] = ["DSEE Ultimate", "DSEE Ultimate", "DSEE Ultimate"],
        ["dseeon"] = ["啟用 DSEE Ultimate（轉檔為 Hi-Res FLAC / WAV 時升級音質）", "Enable DSEE Ultimate (upscale when converting to Hi-Res FLAC / WAV)", "DSEE Ultimateを有効にする（Hi-Res FLAC/WAV変換時に高音質化）"],
        ["dseerate"] = ["DSEE Ultimate 輸出取樣率", "DSEE Ultimate output rate", "DSEE Ultimate出力サンプルレート"],
        ["dseeweights"] = ["DSEE Ultimate 權重檔案夾", "DSEE Ultimate weights folder", "DSEE Ultimate重みフォルダー"],
        ["dseeready"] = ["權重已就緒：{0}", "Weights ready: {0}", "重みファイル準備完了：{0}"],
        ["dseenone"] = ["找不到 dsx_param_file.bin", "dsx_param_file.bin not found", "dsx_param_file.binが見つかりません"],
        ["normalizer"] = ["動態等化器（自動平衡各曲音量）", "Dynamic Normalizer (balance track loudness)", "ダイナミックノーマライザー（音量バランス調整）"],
        ["crossfade"] = ["交叉淡入淡出", "Crossfade", "クロスフェード"],
        ["off"] = ["關閉", "Off", "オフ"],
        ["seconds"] = ["{0} 秒", "{0} s", "{0}秒"],
        ["backup"] = ["備份音樂庫…", "Back Up Library…", "ライブラリーをバックアップ…"],
        ["restore"] = ["還原音樂庫…", "Restore Library…", "ライブラリーを復元…"],
        ["backupdone"] = ["已備份至 {0}", "Backed up to {0}", "{0} にバックアップしました"],
        ["restoredone"] = ["已從 {0} 還原，請重新啟動應用程式。", "Restored from {0}. Please restart the app.", "{0} から復元しました。アプリを再起動してください。"],
        ["divide"] = ["分割曲目…", "Divide Track…", "曲を分割…"],
        ["dividesec"] = ["輸入分割時間點（秒，例如 90）", "Split position in seconds (e.g. 90)", "分割位置（秒、例: 90）"],
        ["dividedone"] = ["已分割為 2 首曲目", "Split into 2 tracks", "2曲に分割しました"],
        ["outputmode"] = ["音訊輸出模式", "Audio output mode", "オーディオ出力モード"],
        ["modeshared"] = ["標準（系統混音）", "Standard (Shared)", "標準（共有）"],
        ["modeexclusive"] = ["獨佔模式（WASAPI / CoreAudio / ALSA Direct）", "Exclusive Mode (WASAPI / CoreAudio / ALSA)", "排他モード（WASAPI / CoreAudio / ALSA）"],
        ["modeasio"] = ["ASIO（Windows 專用）", "ASIO (Windows)", "ASIO（Windows）"],
        ["dsdmode"] = ["DSD 輸出方式", "DSD output mode", "DSD出力方式"],
        ["dsdauto"] = ["自動（原生 DSD → DoP → PCM）", "Auto (Native DSD → DoP → PCM)", "自動（ネイティブDSD → DoP → PCM）"],
        ["dsdnative"] = ["原生 DSD 直連（ASIO / ALSA）", "Native DSD Direct (ASIO / ALSA)", "ネイティブDSD直結（ASIO / ALSA）"],
        ["dsddop"] = ["DoP（DSD over PCM，全平台獨佔）", "DoP (DSD over PCM, Exclusive)", "DoP（DSD over PCM、排他モード）"],
        ["dsdpcm"] = ["轉換為 PCM", "Convert to PCM", "PCMに変換"],
        ["viewgrid"] = ["格狀檢視", "Grid View", "グリッド表示"],
        ["viewlist"] = ["清單檢視", "List View", "リスト表示"],
    };
}
public sealed class TExtension(string key) : MarkupExtension { public override object ProvideValue(IServiceProvider s) => L.T(key); }
