Music Center（非官方原生移植版）— macOS 14 以上

安裝：把「Music Center.app」拖到「應用程式」，然後在「終端機」執行一次：

  xattr -cr "/Applications/Music Center.app"
  codesign --force --deep -s - "/Applications/Music Center.app"

原因：這個 app 沒有 Apple 開發者憑證簽章，不做這步 macOS 會拒絕開啟。

檢查音訊元件是否正常：
  "/Applications/Music Center.app/Contents/MacOS/MusicCenter" --self-test

資料位置：~/Library/Application Support/Music Center Native
本程式與 Sony 無關，不含 Sony 的程式碼、圖示或商標素材。
