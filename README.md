# Music Center（非官方原生移植版）

使用 C# / .NET 10 與 Avalonia 12（Skia 繪圖）打造的跨平台原生音樂播放器與管理程式，音訊底層結合 miniaudio、FFmpeg 與各平台原生獨佔驅動（WASAPI / ASIO / CoreAudio / ALSA），無 Electron、無 WebView。  
本專案與 Sony 無關，原始碼中不含任何 Sony 專有程式、金鑰或素材。

![Music Center UI](docs/screenshot.png)

## 功能介紹

### 1. 原生桌面介面與設計
- **跨平台原生體驗**：支援 Windows（x64 / ARM64）、macOS（Apple Silicon / Intel）與 Linux（x64 / ARM64），提供繁體中文、English、日本語三語介面，並隨系統自動切換深色／淺色主題。
- **120 FPS 流暢渲染與細節視覺**：Windows 採用 `LowLatencyDxgiSwapChain` + Skia 自繪曲目列與 VSync 平滑捲動，並提供 Apple Music 風格內嵌 LRC / SYLT 滾動歌詞、可調寬度與自訂欄位、字體大小（S / M / L）與演出者格狀／清單展開檢視。

![主介面導覽與裝置側邊欄](docs/shot-sidebar.png)

### 2. 音樂庫管理與工具
- **多維度瀏覽**：歌曲、專輯、演出者、新增加的、經常播放、最近播放、未傳輸至裝置、自訂播放清單（`.m3u` / `.m3u8` 匯入與匯出）。
- **搜尋與編輯**：支援跨欄位即時搜尋（忽略全半形、大小寫與假名差異）、星級評價、批次編輯 ID3/FLAC/MP4 標籤（含 `Sort as` 與單曲 EQ 指定）、遺失檔案掃描／批次重新定位與封面快取。
- **進階管理**：背景資料夾監看、UPnP / DLNA `MediaServer:1` 區域網路音樂分享、音樂庫一鍵 ZIP 備份與還原、曲目時間點無損分割（FLAC / WAV）、Windows 原版資料庫匯入與音訊 CD 擷取。

![歌曲清單與 Hi-Res 格式檢視](docs/shot-tracks.png)

### 3. 高解析音訊引擎、獨佔輸出與 Signal Path
- **最高支援 32-bit / 768 kHz PCM 與 DSD512**：獨佔模式下自動依據硬體真實能力協商最佳位元深度（16 / 24 / 32-bit）與取樣率（44.1k–768 kHz），並於 Windows 透過 `IAudioClock` 與 Event-Driven WASAPI Exclusive 驗證實際 DAC 時脈；不支援獨佔的裝置自動回退至標準混音模式。
- **即時 Signal Path 診斷**：點擊播放列狀態燈即可檢視端到端訊號鏈（來源 → 解碼 → 每個啟用的 64-bit DSP 階段 → 驅動輸出與即時 Clipping 警告）。
- **全平台 Native DSD / DoP**：
  - **Windows**：原生 **ASIO**（支援 Native DSD 直連與純整數 DoP）與 **Event-Driven WASAPI 獨佔模式**（純整數 16/24/32-bit PCM 與 DoP，繞過系統 Float32 混音器）。
  - **macOS**：**CoreAudio 獨佔模式**（原生 Hog Mode + Integer Mode DoP，自動切換 DAC 實體格式與取樣率）。
  - **Linux**：**ALSA Direct 獨佔模式**（原生 `DSD_U32_LE/BE` DSD 直連與 DoP）。
- **播放效果**：無縫播放（Gapless）、10 段圖形等化器（含自訂預設）、可調式交叉淡入淡出（Crossfade），並於播放列提供一鍵 **DSP** 設定按鈕。

![播放器控制列、DoP 狀態與 DSEE / EQ / 輸出切換](docs/shot-player.png)

### 4. 64-bit 發燒級 DSP 引擎（v2.0）
全程以 64-bit `double` 運算、熱路徑零 GC 配置（在 Intel NUC 與 Raspberry Pi 5 上實測 32-bit/768 kHz 達 **11.6× 即時**、DSD512 達 **2.2×–3.0× 即時**），預設全關維持 Bit-Perfect 直通，可於上方播放列 **DSP** 按鈕或「設定 → DSP 引擎」個別啟用：
- **Headroom、逐樣本削波偵測與 Smooth Limiter**：動態餘量衰減（含 `-3 / -6 dB` 預設）、即時逐樣本削波計數／指示燈與平滑斜坡限幅器。
- **Parametric EQ（64-bit Direct Form I）**：支援任意頻段（Peak / LowShelf / HighShelf / LP / HP / BandPass / Notch / AllPass / Raw Biquad）與 **AutoEQ / Equalizer APO `.txt`** 一鍵匯入。
- **FIR Convolution 卷積引擎**：載入 Mono / Stereo / 2×2 矩陣 WAV（與 `.cfg`）脈衝響應，自動重採樣並以分塊 Overlap-Save FFT 執行房間／耳機校正。
- **PCM Resampling 濾波器家族**：支援 9 種演算法（`Polyphase Linear Phase`、`Minimum Phase`、`Gauss Apodizing`、`Lanczos`、`Halfband 2x`、`Closed-Form FFT`、`FFT sinc-M / sinc-L`、`Sinc`）與 4 種目標率模式（最高 768 kHz）。
- **DSD 48-tap LUT 與多核 PCM→DSD SDM 調變器**：支援 5/7 階調變（`DSD5`、`ASDM5`、`DSD7`、`ASDM7`、`ASDM7EC` 誤差修正）即時升頻至 **DSD64–DSD512**（Native DSD / DoP）與 48-tap 查表 DSD→PCM 雜訊濾波。
- **Dithering & Noise Shaping**：FastPRNG `RPDF` / `TPDF` / `Gauss` 抖動與高階誤差回饋噪聲整形（`NS1` / `NS5` / `NS9`），於 16 / 24 / 32-bit 量化邊界執行。
- **響度與空間處理**：**EBU R128**（Track / Album LUFS 與 4× True Peak 曲庫掃描）、**ISO 226** 隨音量自適應等響度、**BS2B** 雙精度耳機交叉饋電、**Speaker Setup**（2×2 混音矩陣、獨立增益、反相、喇叭距離→樣本延遲）、**RIAA 黑膠等化**（含 50 kHz 補充極點與 20 Hz Subsonic）與 **10 種 Source Cleanup / Junk Filters**。

![64-bit DSP 引擎設定介面](docs/shot-dsp.png)

![64-bit DSP 與 SDM 即時效能實測（Raspberry Pi 5 ARM64 vs Windows x64）](docs/bench-dsp.png)

### 5. DSEE Ultimate（純 C# 潔淨室實作）
- **雙階段修復**：結合 STFT 域 SRDN DenseNet 動態範圍修復與 DSX v2 高頻／超高頻合成，同時支援**即時播放升頻**與**轉檔輸出**（48 / 96 / 192 kHz）。
- **無接縫串流**：內建 32-tap Kaiser-sinc 重採樣與重疊交叉淡化，確保長時間即時升頻播放平順無雜音，開啟時亦自動提升獨佔裝置的輸出取樣率。

![DSEE Ultimate 與即時 Signal Path 訊號路徑](docs/shot-dsee.png)

![DSEE Ultimate 實測 0–48 kHz 高頻還原頻譜圖](docs/bench-dsee.png)

### 6. Walkman 傳輸、曲目辨識與 12 TONE
- **Walkman / 外接裝置**：支援以磁碟（MSC）掛載的 Walkman 與資料夾裝置，提供右側停靠式傳輸面板與「未傳輸」檢視，採用**分批串流掃描 + 持久化快取**即時顯示曲目；支援依格式／位元率自動轉檔傳輸（內建 FLAC / WAV / MP3 編碼，AAC 透過 macOS `afconvert` 或系統 `ffmpeg`）。
- **曲目辨識**：整合 MusicBrainz、AcoustID 音訊指紋與 Gracenote Web API，可批次補齊曲目資訊與專輯封面。
- **12 TONE ANALYSIS**：支援本機與 Walkman 裝置內曲目的批次 SMFMF 12 TONE 分析與標籤寫入（可於「設定 → 曲目資訊」指定使用者自己的 `MMLib11.dll`）。

## 尚未支援的功能

OpenMG / ATRAC DRM 保護檔案、Gracenote GNSDK 離線授權、mora 商店、僅支援 MTP 模式的 Walkman、系統全域媒體鍵。

## 開發與打包

```bash
# 啟動應用程式
dotnet run --project src/MusicCenter.App

# 執行單元測試（330 項測試）
dotnet test src/MusicCenter.Tests

# 執行無頭 DSP 效能基準（32-bit/768 kHz PCM & DSD512）
dotnet run -c Release --project src/MusicCenter.App -- --bench-dsp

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
