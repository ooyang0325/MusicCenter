# 開發者交接筆記

Music Center for PC 2.7.4 的非官方原生移植版，目標平台是 macOS 與 Linux，Windows 用於開發。
C# / .NET 10、Avalonia 12（Skia 繪圖）、SoundFlow（miniaudio + FFmpeg）、TagLib#。

## 目前狀態（2026-12-26）

開發停在這裡，沒有背景工作在執行。原始碼可以編譯，最後一次完整測試是 216 項全部通過。
下面依「正在做、還沒做、沒有做、已經做」列出，前兩項附計畫。

### 一、正在做

**讓 48／96／192 kHz 檔案的 12 TONE 結果與原版相同**

現況：拿 NW-A50 系列 Walkman 上已帶有 SMFMF 的歌曲重新分析，逐位元組比對（抽樣，總共 997 首）：

| 檔案 | 完全相同 |
|---|---|
| FLAC 44.1 kHz／16 bit | 12 / 12 |
| FLAC 44.1 kHz／24 bit | 9 / 9 |
| FLAC 48 kHz／24 bit | 4 / 12 |
| FLAC 96 kHz／24 bit | 3 / 12 |
| FLAC 192 kHz／24 bit | 1 / 3 |
| M4A 48 kHz | 1 / 1 |
| M4A 44.1 kHz | 0 / 2 |

已知事實：
- 分析器本身與原版 `MMLib11.dll` 在合成音訊上全部相同（80 個固定、另有兩百多個隨機）。
- `ToneResampler` 與直接呼叫原版 `OmgFsConvFilter.ax` 的結果在 90 組輸入上逐取樣相同。
- 差異出現在需要改變取樣率的檔案，常常只有幾個 byte。

試過的做法（完全相同的首數）：

| 做法 | 結果 |
|---|---|
| 湊滿 4096 bytes 再送入（現行做法） | 4 / 12 |
| 湊滿 8192、1024、16384 | 3、3、2 / 12 |
| 每個來源區塊單獨送入（FLAC 區塊大小） | 0 / 12 |
| 現行取整，另一組 6 首 | 2 / 6 |
| 四捨五入、向零捨去、乘 32767 | 2 / 6 |
| 加入隨機 dither（自訂亂數） | 3 / 6 |
| 濾波器衰減 80、96 dB，頻寬 0.90、0.91 | 2 / 6 |
| 起點前後移動一個取樣 | 0 / 6，起點已對齊 |

計畫：
1. 在 `mediacore.node` 找出檔案分析的完整路徑，確認它如何設定轉換器。起點是 `SetupFsConvFilter`（0x107bacb0）；0x108014ba 屬於 CD 讀取路徑。
2. 讀 `OmgFsConvFilter.ax` 的 `CMtSampleDitherer1ch/2ch`，記下亂數產生方式與啟用條件。
3. 在執行中的 Music Center 擷取送進 `InputPCM` 的 PCM，與 `ToneResampler` 的輸出逐取樣比對，定位第一個不同的取樣。
4. 依結果修改 `ToneResampler`，更新 `docs/tone-algorithm.md` 第 15 節，並加上測試。
5. 用 `tools/walkman-compare` 重新比對。

完成標準：48、96、192 kHz 的 FLAC 抽樣全部相同，再對全部 997 首跑一次。

### 二、還沒做

依建議順序排列。

| 順序  | 工作                       | 計畫                                                                                                                 | 完成標準            |
| --- | ------------------------ | ------------------------------------------------------------------------------------------------------------------ | --------------- |
| 1   | MP3、AAC、WMA 的 12 TONE 比對 | 用 Walkman 上的 MP3 與 M4A 跑 `walkman-compare`；比較 FFmpeg 與 Sony 解碼器的 16 bit 輸出，調整 `ToneSource` 的取整                     | 每種格式都有比對數字      |
| 2   | 整合部分的獨立審查                | 審查 `TrackInfo.cs`、`MainWindow.Fetch.cs`、`Dialogs.Fetch.cs`，以及 `Library`、`Walkman`、`Converter`、`CdImport` 的修改       | 找到的問題都有測試並修正    |
| 3   | 加入兩項新功能後的實際視窗測試          | 用 `package.py win-x64` 產生裁剪版，執行 `--self-test`，再走一次匯入、搜尋、分析、播放、傳輸到一般檔案夾                                             | 全程沒有錯誤          |
| 4   | 重新測量效能                   | 播放 5 分鐘音檔，量 CPU 與記憶體；加測大量歌曲的背景分析。舊版數字：單核心 6.2%、約 291 MB                                                            | 有新數字，並與舊版比較     |
| 5   | 重新打包四個平台                 | 執行 `python packaging/package.py`，檢查執行權限、`Info.plist`、原生程式庫。原專案 `dist/` 內的檔案是加入兩項功能之前的版本，其中 linux-arm64 只有 3 MB、不完整 | 四個套件內容檢查通過      |
| 6   | 在 Mac 與 Linux 上執行        | 安裝、`--self-test`、匯入、播放、傳輸                                                                                          | 兩個系統都走完一次       |
| 7   | Walkman 實機寫入測試           | 分析幾首歌並傳到 Walkman，更新資料庫後查看情境頻道                                                                                      | 歌曲出現在情境頻道       |
| 8   | 音樂 CD 實測                 | 在 Mac 放入 CD，測試資訊搜尋與匯入                                                                                              | 曲名、封面正確         |
| 9   | 最終交付                     | 更新這份筆記與 README 的數字，把原始碼與筆記壓成 zip                                                                                   | zip 解開後可編譯、測試通過 |

### 三、沒有做

- 沒有附上 Sony 的 12 TONE 係數表，還沒附上 `MMLib11.dll`。
- 沒有接入 Gracenote GNSDK；還沒附上 Gracenote Client ID 與 AcoustID 金鑰。
- 沒有 OpenMG／ATRAC DRM 檔案支援。
- 沒有 DSEE HX。
- 沒有 mora 商店。
- 沒有 ASIO、WASAPI 獨占輸出。
- 沒有 DLNA。
- 沒有支援只提供 MTP 的 Walkman。
- 沒有系統媒體鍵整合。
- 沒有自動更新。
- 沒有 DSD（.dsf、.dff）的 12 TONE 分析；這些檔案會顯示「無法分析」。
- 沒有重現 Sony 的 MP3、AAC、WMA 解碼器，解碼使用 FFmpeg。
- 沒有 12 TONE 的響度區塊（GVNM、STNM），Music Center 的輸出同樣沒有這兩塊。

### 四、已經做

- 音樂庫：匯入檔案與檔案夾、監看檔案夾、搜尋、評價、專輯／演出者／播放清單、標籤與封面編輯、M3U 匯入匯出、匯入 Windows 版資料庫。
- 播放：無縫播放、10 段等化器、輸出裝置選擇、播放佇列、隨機與重複。
- 轉檔：FLAC、WAV、MP3 128 kbps 內建；AAC 與其他 MP3 位元率使用系統的 `afconvert` 或 `ffmpeg`。
- 裝置：偵測以磁碟方式掛載的 Walkman、傳輸、轉檔傳輸、刪除、播放清單。
- 12 TONE ANALYSIS：依原版演算法重寫，輸出 SMFMF，寫入 MP3、FLAC、M4A、WMA、AIFF、DSF、OMA；WAV、APE 等格式旁存；轉檔與傳輸時一併帶上。
- 歌曲與專輯資訊搜尋：MusicBrainz、Cover Art Archive、AcoustID 聲紋、Gracenote Web API 用戶端；候選清單、逐首改配對、差異顯示、匯入後自動取得、CD 資訊搜尋。
- 介面：保留原版版面配置，外觀改為現代樣式，淺色與深色，繁中／英／日。
- 打包腳本：macOS（arm64、x64）與 Linux（x64、arm64）。
- 用 MusicBrainz 實際查詢一張專輯的 5 首歌，配對、封面與標籤寫入都正確。
- 新對話框與設定頁已渲染檢查（淺色主題、繁體中文）。
- 規格與比對工具：`docs/tone-algorithm.md`、`docs/smfmf-format.md`、`tools/`。

## 十分鐘上手

1. 安裝 .NET 10 SDK。打包另外需要 Python 3。
2. 執行 app：
   ```
   dotnet run --project src/MusicCenter.App
   ```
3. 執行測試：
   ```
   dotnet test src/MusicCenter.Tests
   ```
4. 打包，結果在 `dist/`：
   ```
   python packaging/package.py                 # 四個平台
   python packaging/package.py osx-arm64       # 單一平台
   ```
5. 在目標機器上檢查原生元件：
   ```
   MusicCenter --self-test
   ```

| 環境變數 | 用途 |
|---|---|
| `MUSICCENTER_HOME` | 指定資料檔案夾。開發時設成暫存位置，就能與平常使用的音樂庫分開 |
| `MUSICCENTER_MMLIB11` | 測試用的 `MMLib11.dll` 路徑。Windows 上有安裝 Music Center 時會自動找到；找不到檔案時，相關測試會顯示為略過 |

## 專案結構

| 位置 | 內容 |
|---|---|
| `src/MusicCenter.Core` | 全部邏輯，與介面無關 |
| `src/MusicCenter.App` | Avalonia 介面 |
| `src/MusicCenter.Tests` | xUnit 測試與測試音檔 |
| `packaging` | 打包腳本、圖示、給使用者的說明 |
| `docs/original-implementation.md` | 原版行為筆記 |
| `docs/tone-algorithm.md`、`tone-scores.json`、`smfmf-format.md` | 12 TONE 演算法與 SMFMF 格式規格 |
| `tools` | 與原版比對的工具 |

### Core

| 檔案 | 負責 |
|---|---|
| `Models.cs` | 歌曲、播放清單、設定的資料模型與 JSON 產生器 |
| `Library.cs` | 音樂庫、匯入、專輯與演出者分組、存檔 |
| `Tags.cs` | 讀寫標籤、封面快取、亂碼修復 |
| `AudioSource.cs` → `Pipeline.cs` → `AudioOutput.cs` | 解碼 → 預先解碼與無縫銜接 → 音效裝置 |
| `Player.cs`、`Equalizer.cs` | 播放佇列、10 段等化器 |
| `Converter.cs`、`FlacWriter.cs`、`CdImport.cs` | 轉檔、CD 匯入 |
| `Walkman.cs` | 偵測裝置、傳輸、刪除 |
| `MusicId*.cs`、`Fingerprint.cs` | 歌曲辨識：介面、MusicBrainz／AcoustID、Gracenote Web API、比對與快取 |
| `Tone*.cs` | 12 TONE ANALYSIS，見下方流程 |
| `Smfmf.cs`、`SmfmfTag.cs`、`ToneStore.cs` | SMFMF 區塊、寫入各種音樂檔、檔案放不下時的旁存 |
| `TrackInfo.cs` | 把辨識與分析結果套用到歌曲 |

### App

| 檔案 | 負責 |
|---|---|
| `MainWindow.axaml` / `.axaml.cs` | 版面、導覽、頁面內容 |
| `MainWindow.Player.cs` | 播放列、等化器、佇列面板 |
| `MainWindow.Actions.cs` | 選單、匯入、傳輸、轉檔、長時間工作 `Work(...)` |
| `MainWindow.Fetch.cs` | 歌曲搜尋、12 TONE、匯入後自動取得 `Auto()` |
| `Dialogs.cs`、`Dialogs.Fetch.cs` | 所有對話框與設定 |
| `L.cs` | 介面文字，順序為繁中、英、日 |
| `App.axaml`、`Styles.axaml` | 淺色與深色色票、控制項樣式 |

## 12 TONE ANALYSIS 流程

```
音樂檔 → 解碼 → 44.1 kHz / 16 bit / 立體聲 → ToneFrontEnd（72 頻段）→ ToneFeatures
      → ToneRhythm（速度、拍點、和弦）→ ToneStructure（段落、副歌、調性）
      → ToneScores + ToneTimeline → Smfmf（GBPM STBF STSA STMO STHF STMM）→ SmfmfTag 寫入檔案
```

- 入口是 `ToneAnalyzer.Analyze(path, tables)`。
- 係數由 `ToneTables.Load(path)` 從使用者的 `MMLib11.dll` 讀取，並以 SHA-256 確認版本。支援的是 Music Center for PC 2.7.4 附的 1.1.02.0643。
- `ToneScores.cs` 內是公式與係數位址，數值來自上述檔案。
- PCM 以每次 4096 bytes 餵入，與 Music Center 相同；這個大小是結果的一部分。
- 狀態存在 `Track.ToneState`：0 未分析、1 已分析、-1 無法分析。

## 歌曲辨識流程

- `MusicIdServices.Create(...)` 依設定回傳 `IMusicIdService`。
- 手動搜尋：`Lookup()` → 候選對話框 → `TrackInfo.Apply(overwrite: true)`。
- 自動取得：`Auto()` 只套用信心足夠的結果，並只填入空白欄位。
- 狀態存在 `Track.MusicIdState`：0 未搜尋、1 有相符、-1 沒有相符。

## 開發指引

**架構**
- 邏輯放在 Core，介面層只負責呼叫與顯示，這樣每個功能都能用單元測試涵蓋。
- 音樂庫的增減在 UI 執行緒進行；讀檔、解碼、網路放在 `Task.Run`，再把結果交回 UI 執行緒。
- 長時間工作透過 `Work(...)` 執行，就會有進度、取消與錯誤顯示。

**常見工作的做法**

| 想做的事 | 做法 |
|---|---|
| 新增介面文字 | 在 `L.cs` 加一個 key 與三種語言，程式用 `L.T("key")`，XAML 用 `{a:T key}` |
| 新增設定 | 在 `Settings` 加屬性，在 `Dialogs.Settings` 加一列，改變後呼叫 `MarkDirty()` |
| 新增歌曲欄位 | 在 `Track` 加屬性，並在 `Tags.Read`、`Tags.Write`、`Library.Refresh` 補上對應 |
| 新增辨識服務 | 實作 `IMusicIdService`，在 `MusicIdServices.Create` 與設定的服務清單各加一項 |
| 新增 SMFMF 容器格式 | 在 `SmfmfTag` 的 `CanWrite`、`Read`、`Write` 加上副檔名，並在 `SmfmfTests` 加一個測試檔 |
| 支援另一版 `MMLib11.dll` | 在 `ToneTables` 加入該版本的 SHA-256 與各係數表位址 |
| 新增轉檔格式 | 在 `TargetFormat`、`Converter` 與 `MainWindow.TransferFormats()` 各加一項 |
| 調整外觀 | 顏色改 `App.axaml` 的色票，形狀改 `Styles.axaml`；兩種主題一起檢查 |

**品質**
- 寫入使用者的檔案時沿用現有模式：先寫到暫存檔，完成後再替換。
- 修正問題時，先寫一個會失敗的測試，再修到通過。
- 修改 `Tone*.cs` 後執行 `ToneTests`，它會與原版的輸出雜湊比對。
- JSON 使用 `JsonSerializerContext` 產生器，與裁剪發佈相容。加入新套件後，用 `package.py` 產生的版本執行 `--self-test`。
- 對外連線使用通用的 User-Agent；歌名等查詢內容只送往使用者選擇的服務。

**比對工具**

| 工具 | 用途 |
|---|---|
| `tools/walkman-compare` | 以唯讀方式掃描檔案夾，把歌曲內既有的 SMFMF 與重新分析的結果比對。`dotnet run -c Release --project tools/walkman-compare -- 12 "D:/MUSIC;E:/MUSIC" 60`，參數是每種格式的首數、檔案夾、秒數 |
| `tools/converter-variants` | 對一份歌曲清單（每行一個路徑）嘗試不同的轉換做法。第二個參數是要試的名稱，例如 `base,dither-tpdf` |
| `tools/original/oracle.cs` | 在 Windows 上以 32 位元程式執行原版 `MMLib11.dll`，編譯指令與參數見檔案內容；DLL 路徑用 `--dll=` 指定 |
| `tools/original/fsorc.cs` | 執行原版 `OmgFsConvFilter.ax` 的轉換 |
| `tools/original/mcx.py` | 反組譯 `mediacore.node` 的指定位址（需要 capstone） |
| `tools/original/gen.py`、`golden.py`、`smfmf-check.py` | 產生合成音訊、錄下原版結果、逐區塊比對 |

`tools/original` 的腳本使用相對路徑 `../re` 與 `../re_tone/bin` 尋找 Sony 的檔案，執行前先改成自己的 Music Center 安裝位置。

**下一步**

從「正在做」的第 1 步開始，接著依「還沒做」的順序進行。
