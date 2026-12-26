# Music Center（非官方原生移植版）

使用 C# / .NET 10 與 Avalonia 12（Skia 繪圖）打造的跨平台原生音樂播放器與管理程式，音訊底層結合 miniaudio、FFmpeg 與各平台原生獨佔驅動（WASAPI / ASIO / CoreAudio / ALSA），無 Electron、無 WebView。  
本專案與 Sony 無關，原始碼中不含任何 Sony 專有程式、金鑰或素材。

## 主要功能

- **音樂庫管理**：專輯／演出者／播放清單檢視、即時搜尋、星級評價、標籤與封面編輯、資料夾監看、音樂庫 ZIP 備份與還原、曲目時間點分割（FLAC / WAV）。
- **播放與音質處理**：
  - 無縫播放（Gapless）、10 段等化器（EQ）、Dynamic Normalizer（動態音量平衡）、交叉淡入淡出（Crossfade）。
  - **DSEE Ultimate**：純 C# 潔淨室實作（SRDN 動態範圍修復 + DSX v2 高頻／超高頻合成），支援即時播放升頻與轉檔輸出（48 / 96 / 192 kHz）。
- **全平台獨佔輸出與 DSD 直連 / DoP**：
  - 獨佔模式下依曲目自動切換輸出位元深度（16 / 24 / 32-bit）與取樣率，開啟 DSEE Ultimate 時自動提升輸出規格；不支援獨佔的裝置自動回退至標準混音模式。
  - **Windows**：原生 **ASIO**（支援 Native DSD 直連與純整數 DoP）與 **WASAPI 獨佔模式**（純整數 DoP）。
  - **macOS**：**CoreAudio 獨佔模式**（原生 Hog Mode + Integer Mode DoP，自動切換 DAC 實體格式與取樣率）。
  - **Linux**：**ALSA Direct 獨佔模式**（原生 `DSD_U32_LE/BE` DSD 直連與 DoP）。
- **Walkman 與裝置同步**：分批串流讀取與裝置曲目快取、格式轉換（內建 FLAC / WAV / MP3 編碼；AAC 透過 macOS `afconvert` 或系統 `ffmpeg`）、播放清單同步。
- **曲目辨識與 12 TONE ANALYSIS**：支援 MusicBrainz / AcoustID / Gracenote Web API，並實作 SMFMF 12 TONE 分析與標籤讀寫（可於「設定 → 曲目資訊」指定使用者自己的 `MMLib11.dll`）。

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

# 打包 Windows x64 單檔執行檔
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
