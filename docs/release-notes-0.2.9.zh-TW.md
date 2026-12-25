# Moongate 0.2.9 更新說明

[简体中文](release-notes-0.2.9.md) · [繁體中文](release-notes-0.2.9.zh-TW.md) · [使用說明](user-guide.zh-TW.md) · [返回首頁](../README.zh-TW.md)

<!-- release-header:start -->
> **測試版**：各項功能均可使用，但仍可能存在問題。問題與建議請提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下載**：Assets 中的 **`Moongate-v0.2.9-Windows-x64.zip`**（約 176 MB），完整解壓縮後執行 `Moongate.exe`。其餘檔案供應用程式內更新與校驗使用，無需下載。無法存取 GitHub 時，可從國內下載源取得：[Moongate-v0.2.9-Windows-x64.zip](https://moongate-update-1508721710.cos.ap-shanghai.myqcloud.com/releases/v0.2.9/Moongate-v0.2.9-Windows-x64.zip)。

**升級**：0.1.7 至 0.2.8 可在設定頁「更新」中檢查並安裝，僅下載有變化的檔案，自 0.2.8 更新約需下載 3 MB；0.2.1 及以上版本在無法存取 GitHub 時自動切換至國內源。0.1.6 及更早版本請下載正式包，關閉 Moongate 後以新包中的 `Moongate.exe`、`components`、`licenses` 取代原資料夾中的同名項目，並保留 `userdata`。
<!-- release-header:end -->

本版本修正訓練木樁與部分怪物的效果（Buff）不顯示的問題。

## 戰鬥統計

- **訓練木樁**：修正以訓練木樁為目標時，怪物效果始終為空的問題。
- **戰鬥中途啟動**：修正在戰鬥開始後啟動 Moongate，或首領離場後重新出現時，目標效果可能缺失的問題。此類目標自本人首次命中後開始顯示效果。
- 範圍內同時存在怪物與訓練木樁時，未選擇目標的情況下優先顯示怪物的效果。

修正前儲存的戰鬥紀錄不含上述目標的效果，無法補全。

## 已知問題

- 加工完成後偶發無法自動領取並提示「無已完成的加工」，以及 4K 顯示器下點選遊戲視窗綁定無效，上述兩項回報尚未處理。
- 後續遊戲更新若更改固定長度的戰鬥訊息、採用精準尋色無法識別的引擎結構，或重新命名、刪除相關欄位，對應功能仍會停用並註明原因，需等待工具更新。
- 0.2.0 的已知問題仍然適用，見 [0.2.0 更新說明](release-notes-0.2.0.zh-TW.md)。

回報問題時，請在「診斷」頁匯出排查包，連同問題描述提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。贊助管道：[愛發電](https://afdian.com/a/minamichiwa)、[Patreon](https://patreon.com/chiwaminami)。
