# Music Center（非官方原生移植版）

使用 C# / .NET 10 與 Avalonia 12（Skia 繪圖）打造的跨平台原生音樂播放器與管理程式，音訊底層結合 miniaudio、FFmpeg 與各平台原生獨佔驅動（WASAPI / ASIO / CoreAudio / ALSA），無 Electron、無 WebView。  
本專案與 Sony 無關，原始碼中不含任何 Sony 專有程式、金鑰或素材。

![Music Center UI](docs/screenshot.png)

## 功能介紹

### 1. 原生桌面介面與設計
- **跨平台原生體驗**：支援 Windows（x64 / ARM64）、macOS（Apple Silicon / Intel）與 Linux（x64 / ARM64），提供繁體中文、English、日本語三語介面，並隨系統自動切換深色／淺色主題。
- **細節視覺**：採用漸進曲率（G2 Squircle）圓角、動態 Hi-Res 金色徽章與 Apple HIG 留白間距，支援拖放匯入與鍵盤快捷鍵操作。

![主介面導覽與裝置側邊欄](docs/shot-sidebar.png)

### 2. 音樂庫管理與工具
- **多維度瀏覽**：歌曲、專輯、演出者、新增加的、經常播放、最近播放的、自訂播放清單（`.m3u` / `.m3u8` 匯入與匯出）。
- **搜尋與編輯**：支援跨欄位即時搜尋（忽略全半形、大小寫與假名差異）、星級評價、批次編輯 ID3/FLAC/MP4 標籤與封面快取。
- **進階管理**：背景資料夾監看、音樂庫一鍵 ZIP 備份與還原、曲目時間點無損分割（FLAC / WAV）、Windows 原版資料庫匯入與音訊 CD 擷取。

![歌曲清單與 Hi-Res 格式檢視](docs/shot-tracks.png)

### 3. 高解析音訊引擎、獨佔輸出與 DSD
- **動態位元深度與取樣率**：獨佔模式下自動依據目前曲目切換硬體輸出位元深度（16 / 24 / 32-bit）與取樣率；不支援獨佔的裝置自動回退至標準混音模式。
- **全平台 Native DSD / DoP**：
  - **Windows**：原生 **ASIO**（支援 Native DSD 直連與純整數 DoP）與 **WASAPI 獨佔模式**（純整數 DoP，繞過系統 Float32 混音器）。
  - **macOS**：**CoreAudio 獨佔模式**（原生 Hog Mode + Integer Mode DoP，自動切換 DAC 實體格式與取樣率）。
  - **Linux**：**ALSA Direct 獨佔模式**（原生 `DSD_U32_LE/BE` DSD 直連與 DoP）。
- **播放效果**：無縫播放（Gapless）、10 段等化器（含自訂預設）、Dynamic Normalizer（即時 RMS 音量平衡）、可調式交叉淡入淡出（Crossfade），並於播放列即時顯示 `DSD Native` / `DoP` 狀態與對齊式音量條。

![播放器控制列、DoP 狀態與 DSEE / EQ / 輸出切換](docs/shot-player.png)

### 4. DSEE Ultimate（純 C# 潔淨室實作）
- **雙階段修復**：結合 STFT 域 SRDN DenseNet 動態範圍修復與 DSX v2 高頻／超高頻合成，同時支援**即時播放升頻**與**轉檔輸出**（48 / 96 / 192 kHz）。
- **無接縫串流**：內建 32-tap Kaiser-sinc 重採樣與重疊交叉淡化，確保長時間即時升頻播放平順無雜音，開啟時亦自動提升獨佔裝置的輸出取樣率。

### 5. Walkman 傳輸、曲目辨識與 12 TONE
- **Walkman / 外接裝置**：支援以磁碟（MSC）掛載的 Walkman 與資料夾裝置，採用**分批串流掃描 + 持久化快取**即時顯示曲目；支援依格式／位元率自動轉檔傳輸（內建 FLAC / WAV / MP3 編碼，AAC 透過 macOS `afconvert` 或系統 `ffmpeg`）。
- **曲目辨識**：整合 MusicBrainz、AcoustID 音訊指紋與 Gracenote Web API，可批次補齊曲目資訊與專輯封面。
- **12 TONE ANALYSIS**：支援 SMFMF 12 TONE 分析與標籤讀寫（可於「設定 → 曲目資訊」指定使用者自己的 `MMLib11.dll`）。

## 尚未支援的功能

OpenMG / ATRAC DRM 保護檔案、Gracenote GNSDK 離線授權、mora 商店、DLNA、僅支援 MTP 模式的 Walkman、系統全域媒體鍵。

## 開發與打包

```bash
# 啟動應用程式
dotnet run --project src/MusicCenter.App

# 執行單元測試
dotnet test src/MusicCenter.Tests

# 打包單檔執行檔（macOS / Linux）
python packaging/package.py

# 打包 Windows 單檔執行檔（win-x64 或 win-arm64）
dotnet publish src/MusicCenter.App -c Release -r win-x64 --self-contained -o dist/win-x64 `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishTrimmed=true -p:TrimMode=partial -p:PublishReadyToRun=true `
  -p:DebugType=none -p:SatelliteResourceLanguages=en
```

- `MUSICCENTER_HOME`：自訂音樂庫與設定檔儲存路徑。
- `MUSICCENTER_MMLIB11`：指定測試用的 `MMLib11.dll` 路徑。
- `dsee/`：DSEE Ultimate 權重檔案夾（可於「設定 → 播放」指定，或放於執行檔旁 `dsee/` 目錄）。

## 相關文件

- 開發架構與待辦清單：[HANDOFF.md](HANDOFF.md)
- 原版行為逆向筆記：[docs/original-implementation.md](docs/original-implementation.md)
- 12 TONE 演算法與 SMFMF 格式：[docs/tone-algorithm.md](docs/tone-algorithm.md)、[docs/smfmf-format.md](docs/smfmf-format.md)
