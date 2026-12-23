# Moongate 0.2.8 更新說明

[简体中文](release-notes-0.2.8.md) · [繁體中文](release-notes-0.2.8.zh-TW.md) · [使用說明](user-guide.zh-TW.md) · [返回首頁](../README.zh-TW.md)

<!-- release-header:start -->
> **測試版**：各項功能可以使用，但仍可能存在問題。問題與建議請提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下載**：Assets 中的 **`Moongate-v0.2.8-Windows-x64.zip`**（約 176 MB），完整解壓縮後執行 `Moongate.exe`。其餘檔案供應用程式內更新與校驗使用，不需下載。連不上 GitHub 時可以從國內下載源直接下載：[Moongate-v0.2.8-Windows-x64.zip](https://moongate-update-1508721710.cos.ap-shanghai.myqcloud.com/releases/v0.2.8/Moongate-v0.2.8-Windows-x64.zip)。

**升級**：0.1.7 至 0.2.7 可在設定頁「更新」中檢查並安裝，只下載有變化的檔案，從 0.2.7 更新約下載 6 MB；0.2.1 起在 GitHub 連不上時會自動改用國內源。0.1.6 及更早版本請下載正式包，關閉 Moongate 後以新包中的 `Moongate.exe`、`components`、`licenses` 取代原資料夾中的同名項目，保留 `userdata`。
<!-- release-header:end -->

這一版修正精準尋色讀不到色板位置、工具放得較深時應用程式內更新裝不上的問題，並在打首領時顯示你的輸出貢獻。

## 精準尋色

- 修正精準尋色顯示「精準尋色校驗未通過」而停止的一種情況：遊戲介面元素很多時，讀取色板位置會一直失敗，重新啟動遊戲才恢復。台服、韓服都適用。
- 讀不到色板位置時改為顯示「未能讀取色板位置」，不再是籠統的「校驗未通過」；匯出的排查包裡會寫明是哪項核對沒有通過。

這一修正是根據程式碼與使用者回報的記錄推斷出來的，還沒有在出問題的電腦上確認。更新後仍遇到時，請匯出排查包回報。

## 應用程式內更新

- 修正 Moongate 放在較深的資料夾（例如「下載」裡再套兩層資料夾）時更新總是失敗、提示「暫存的新版本檔案與發行身分不符」的問題。之前因此更新不了的，直接在設定頁再更新一次即可。

## 戰鬥統計

- **首領貢獻**：打首領時，血量區塊右側顯示「本人貢獻 X%」，即目前分段你對這隻首領的傷害占它最大血量的比例。戰鬥頁與 DPS 浮窗都有，依目標明細裡也多一欄「首領貢獻」，歷史紀錄同樣保留。舊紀錄沒有首領血量，不顯示。

## 已知問題

- 加工完成後有時無法自動領取、顯示「無已完成的加工」，以及 4K 顯示器下點選遊戲視窗綁定無效，這兩個回報尚未處理。
- 以後的遊戲更新如果改了固定長度的戰鬥訊息、精準尋色認不出的引擎結構，或者把欄位改名、刪除，相應功能仍會停用並寫明原因，需要等工具更新。
- 0.2.0 的已知問題仍然適用，見 [0.2.0 更新說明](release-notes-0.2.0.zh-TW.md)。

回報問題時，請在「診斷」頁匯出排查包，連同問題描述提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。贊助管道：[愛發電](https://afdian.com/a/minamichiwa)、[Patreon](https://patreon.com/chiwaminami)。
