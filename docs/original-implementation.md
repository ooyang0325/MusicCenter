# 原版 Music Center 2.7.4 的實作筆記

方法：用 Ghidra 靜態反編譯。七個 Sony DirectShow 濾鏡／DLL 做了完整反編譯；`mediacore.node` 太大，只反編譯了由字串定位的 37 個函式。
沒有執行期觀測，也沒有分析或繞過 DRM。這裡只記行為，不含反編譯出的程式碼。

## 架構
- 介面是 Electron，經 N-API 模組 `mediacore.node` 呼叫 Sony OpenMG 的 COM 物件，播放走 DirectShow 濾鏡圖。
- 播放核心有 Mars、Earth、AudioCD 三種。Walkman 內容用 SQLite 做本機鏡像。
- 傳輸經 OpenMG 的 check-out 介面，標籤以屬性傳遞。

## 等化器（OmgEqxlFilter）
- 雙精度 RBJ biquad。峰值頻段 Q 0.7，最後一段是 high shelf。
- 頻段數依取樣率而變：8k 為 7 段、11.025–16k 為 8 段、22.05/24k 為 9 段、32k 以上為 10 段。
- 44.1/48k：中心 31 Hz 到 8 kHz，8k 段 Q 0.6，shelf 8400 Hz Q 0.4。96/192k 的 shelf 是 8300 Hz Q 0.5。
- 參數改變時分 16 步、8192 frames 滑到新值。
- 有兩種增益模式：手動 pregain，以及帶前視限幅器的自動 headroom。

推論（未證實）：`mediacore` 傳入的模式 0 是手動 pregain。

## 播放
- 跳轉到離結尾 400 ms 內，直接視為播完（某個無縫狀態下是 3000 ms）。
- 無縫播放要求下一首的格式、取樣率、聲道、位元深度都相同。

## 曲目資訊與辨識
- 取得目標是位元旗標：1 歌曲資訊、2 封面、4 12 TONE ANALYSIS。手動搜尋等於 7 並覆寫；背景自動取得只補空白欄位，標題等於檔名時視為空白。
- 專輯搜尋一次最多 99 首（超過回傳 -28690）。使用者可以改每個檔案對應的曲目，選項有推薦、候選、清除。
- -6195 是找不到相符；-6209、-6210 是 12 TONE 太短或太長，狀態記成 -1。
- 辨識使用 Gracenote GNSDK。

## 12 TONE ANALYSIS
- 由 `AVLib\MMLib11.dll` 在本機計算，輸入是 44.1 kHz／16 bit／立體聲 PCM，每次 4096 bytes；每次餵入的大小會影響結果。
- 結果是 SMFMF：連續區塊，各有 20 bytes 的 big-endian 標頭。Music Center 產生 GBPM、STBF、STSA、STMO、STHF、STMM。沒有加密、簽章或檢查碼。
- 少於約 33 秒時資料不足；只分析前 300 秒。
- 寫入位置：MP3、AIFF、DSF、OMA 是 ID3v2 GEOB（描述 `USR_SMFMF`）；M4A 是 `ID32` box；FLAC 是 APPLICATION `SMFM`；WMA 是 Metadata Library 的 `SMFMF`。WAV、APE 存在旁邊的 `smfmf.bin`。
- 電腦版只顯示有沒有分析過，情境頻道由 Walkman 使用。

## 移植版的對應
| 項目 | 移植版 |
|---|---|
| EQ 頻段、Q、shelf | 依上面的規格重寫 |
| EQ 滑動 | 同樣 8192 frames，但分 128 步，減少可聽見的階梯 |
| 過載 | 柔性限幅，原版手動模式是硬切 |
| 跳到結尾 | 400 ms 規則相同 |
| 無縫播放 | 取樣率相同時無縫，不要求格式相同 |
| 歌曲資訊搜尋 | 流程與覆寫規則相同；服務是 MusicBrainz／AcoustID，或使用者自己的 Gracenote Web API Client ID |
| 12 TONE ANALYSIS | 依規格重寫；訓練係數在執行時從使用者的 MMLib11.dll 讀取 |
| 無法分析的歌曲 | 顯示「無法分析」，原版顯示為已分析 |
| DSEE HX、OpenMG/ATRAC DRM | 未移植 |
