# Moongate 0.3.0 更新說明

[简体中文](release-notes-0.3.0.md) · [繁體中文](release-notes-0.3.0.zh-TW.md) · [使用說明](user-guide.zh-TW.md) · [返回首頁](../README.zh-TW.md)

<!-- release-header:start -->
> 測試版，問題請回報至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下載**：[Moongate-v0.3.0-Windows-x64.zip](https://github.com/MinamiChiwa/Moongate/releases/download/v0.3.0/Moongate-v0.3.0-Windows-x64.zip)（約 176 MB），解壓縮後執行 `Moongate.exe`。

**升級**：在設定頁「更新」中安裝，自 0.2.9 更新約需下載 9 MB。0.1.6 及更早版本請[手動升級](https://github.com/MinamiChiwa/Moongate/blob/v0.3.0/docs/user-guide.zh-TW.md#6-資料位置升級與解除安裝)。
<!-- release-header:end -->

## 新增

- **任務進度**：新增浮窗，彙總全部角色的銀幣、貢品、金幣、日常與週常任務。每個角色在抓包開啟時登入一次即可，之後自動推算。
- **擴充市場**：「模組與擴充」頁列出經過審核的擴充，可搜尋並直接安裝。
- **從 GitHub 安裝擴充**：貼上儲存庫網址即可安裝，有新版本時提示升級；無法存取 GitHub 時自動改用鏡像。

擴充由第三方提供，帶程式的擴充直接在本機執行，審核不包含逐行檢查程式碼，請自行判斷後安裝。製作與上架方法見[擴充模組開發](extensions.md)（簡體中文）。

## 改進

- 浮窗文字更清晰，消除字邊的彩色毛邊。
- 關閉後重新開啟的浮窗預設解鎖；「浮窗版面」入口移至側欄底部。
- 精簡「模組與擴充」頁，內建模組收入一張可展開的卡片。

## 修正

- 修正 2026 年 12 月 16 日遊戲更新後無法讀取錢包數值的問題。

## 已知問題

- 會員角色的會員兼職進度，以及擴充鏡像在中國大陸的可用性，尚未驗證。
- 加工完成後偶發無法自動領取、4K 顯示器下點選遊戲視窗綁定無效，尚未處理。
- 其餘已知問題見 [0.2.9 更新說明](release-notes-0.2.9.zh-TW.md#已知問題)。

回報時請附上「診斷」頁匯出的排查包。贊助：[愛發電](https://afdian.com/a/minamichiwa) · [Patreon](https://patreon.com/chiwaminami)
