# Moongate 0.2.1 更新說明

[简体中文](release-notes-0.2.1.md) · [繁體中文](release-notes-0.2.1.zh-TW.md) · [使用說明](user-guide.zh-TW.md) · [回到首頁](../README.zh-TW.md)

<!-- release-header:start -->
> **測試版**：各項功能可以使用，但仍可能存在問題。問題與建議請提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下載**：Assets 中的 **`Moongate-v0.2.1-Windows-x64.zip`**（約 176 MB），完整解壓縮後執行 `Moongate.exe`。其餘檔案供應用程式內更新與校驗使用，不需下載。連不上 GitHub 時可以從國內下載源直接下載：[Moongate-v0.2.1-Windows-x64.zip](https://moongate-update-1508721710.cos.ap-shanghai.myqcloud.com/releases/v0.2.1/Moongate-v0.2.1-Windows-x64.zip)。

**升級**：0.1.7 至 0.2.0 可在設定頁「更新」中檢查並安裝，只下載有變化的檔案。0.1.6 及更早版本請下載正式包，關閉 Moongate 後以新包中的 `Moongate.exe`、`components`、`licenses` 取代原資料夾中的同名項目，保留 `userdata`。
<!-- release-header:end -->

## 更新

- 新增國內下載源。Windows 時區為中國標準時間的電腦先從國內源檢查並下載更新，其他電腦在 GitHub 連不上時自動改用國內源。國內源上的版本資訊帶有發行者的簽章，工具核對簽章與每個檔案的校驗值後才會安裝。
- 0.2.0 及更早版本檢查更新仍然只連 GitHub；連不上 GitHub 的使用者請用上方的國內下載連結手動升級到 0.2.1，之後的更新會自動走國內源。

## 合奏

- 「伺服器直連」改為連接新的合奏伺服器，介面不再顯示伺服器位址。
- 伺服器直連房間的「複製邀請」只複製六位房間碼，成員選「伺服器直連」輸入房間碼即可加入。區域網路與 Cloudflare 的邀請不變。
- 新舊版本的伺服器直連不在同一台伺服器上：0.2.0 及更早版本按房間碼找不到 0.2.1 建立的房間，請雙方都更新到 0.2.1。

## 生活

- 遊戲每小時跳出的確認框（台服只顯示「AI」和數字）可以自動確認：開始佇列時勾選「每小時確認框出現時自動確認並繼續」（預設勾選），佇列停頓約 2 秒後在背景向遊戲視窗按一次空白鍵，再繼續剛才那一項。遊戲視窗最小化、背景按鍵不可用或確認後仍被拒絕時，佇列暫停並寫明原因，請在遊戲裡按「確認」後點繼續。
- 生活頁頂部、總佇列按鈕下方常駐這個確認框的提示。
- 加入任務後，頂部顯示「已加入總佇列第幾項」；總佇列卡片每次開啟都是展開的，加入任務時摺疊的卡片會自動展開。
- 修正被每小時確認框拒絕的那次被計入預計花費的問題（遊戲並沒有扣精靈之翼）。

## 已知問題

- 0.2.0 的已知問題仍然適用，見 [0.2.0 更新說明](release-notes-0.2.0.zh-TW.md)。

回報問題時，請在「診斷」頁匯出排查包，連同問題描述提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。贊助管道：[愛發電](https://afdian.com/a/minamichiwa)、[Patreon](https://patreon.com/chiwaminami)。
