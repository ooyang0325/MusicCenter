# Music Center（非官方原生移植版）

C# / .NET 10 + Avalonia（Skia 繪圖），音訊用 miniaudio 與 FFmpeg。沒有 Electron，也沒有 WebView。
與 Sony 無關，不含 Sony 的程式碼、圖示或素材。

## 功能
音樂庫、專輯／演出者／播放清單、搜尋、評價、標籤與封面編輯、無縫播放、10 段等化器、輸出裝置選擇、
資料夾監看、格式轉換（MP3 128k、FLAC、WAV 內建；AAC 與其他 MP3 位元率需要 macOS 的 afconvert 或 ffmpeg）、
傳輸到以磁碟方式掛載的 Walkman、歌曲與專輯資訊搜尋（MusicBrainz、AcoustID、Gracenote Web API）、
12 TONE ANALYSIS（重寫原版演算法，結果以 SMFMF 寫入音樂檔）。

12 TONE ANALYSIS 需要使用者自己的 `MMLib11.dll`（Music Center for PC 2.7.4），在「設置 → 曲目資訊」指定。DSD 檔案無法分析。

## 沒有的功能
OpenMG/ATRAC DRM 檔案、DSEE HX、Gracenote GNSDK、mora、ASIO／WASAPI 獨占、DLNA、只支援 MTP 的 Walkman、系統媒體鍵。

## 開發
```
dotnet run --project src/MusicCenter.App
dotnet test src/MusicCenter.Tests
python packaging/package.py            # 產生 dist/ 內的 macOS 與 Linux 套件
```
`MUSICCENTER_HOME` 可改變資料位置。`MUSICCENTER_MMLIB11` 可指定測試用的 MMLib11.dll。

接手開發請先看 HANDOFF.md；原版行為的筆記在 docs/original-implementation.md。
