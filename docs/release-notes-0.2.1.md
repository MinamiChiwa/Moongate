# Moongate 0.2.1 更新说明

[简体中文](release-notes-0.2.1.md) · [繁體中文](release-notes-0.2.1.zh-TW.md) · [使用说明](user-guide.md) · [返回首页](../README.md)

<!-- release-header:start -->
> **测试版**：各项功能可以使用，但仍可能存在问题。问题与建议请提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下载**：Assets 中的 **`Moongate-v0.2.1-Windows-x64.zip`**（约 176 MB），完整解压后运行 `Moongate.exe`。其余文件供应用内更新与校验使用，无需下载。连不上 GitHub 时可以从国内下载源直接下载：[Moongate-v0.2.1-Windows-x64.zip](https://moongate-update-1508721710.cos.ap-shanghai.myqcloud.com/releases/v0.2.1/Moongate-v0.2.1-Windows-x64.zip)。

**升级**：0.1.7 至 0.2.0 可在设置页“更新”中检查并安装，仅下载有变化的文件。0.1.6 及更早版本请下载正式包，关闭 Moongate 后以新包中的 `Moongate.exe`、`components`、`licenses` 替换原文件夹中的同名项目，保留 `userdata`。
<!-- release-header:end -->

## 更新

- 新增国内下载源。Windows 时区为中国标准时间的电脑先从国内源检查并下载更新，其他电脑在 GitHub 连不上时自动改用国内源。国内源上的版本信息带有发行者的签名，工具核对签名与每个文件的校验值后才会安装。
- 0.2.0 及更早版本检查更新仍然只连 GitHub；连不上 GitHub 的用户请用上方的国内下载链接手动升级到 0.2.1，之后的更新会自动走国内源。

## 合奏

- “服务器直连”改为连接新的合奏服务器，界面不再显示服务器地址。
- 服务器直连房间的“复制邀请”只复制六位房间码，成员选“服务器直连”输入房间码即可加入。局域网与 Cloudflare 的邀请不变。
- 新旧版本的服务器直连不在同一台服务器上：0.2.0 及更早版本按房间码找不到 0.2.1 建的房间，请双方都更新到 0.2.1。

## 生活

- 游戏每小时弹出的确认框（台服只显示“AI”和数字）可以自动确认：开始队列时勾选“每小时确认框出现时自动确认并继续”（默认勾选），队列停顿约 2 秒后在后台向游戏窗口按一次空格，再继续刚才那一项。游戏窗口最小化、后台按键不可用或确认后仍被拒绝时，队列暂停并写明原因，请在游戏里按“確認”后点继续。
- 生活页顶部、总队列按钮下方常驻这个确认框的提示。
- 加入任务后，顶部显示“已加入总队列第几项”；总队列卡片每次打开都是展开的，加入任务时折叠的卡片会自动展开。
- 修复被每小时确认框拒绝的那次被计入预计花费的问题（游戏并没有扣精靈之翼）。

## 已知问题

- 0.2.0 的已知问题仍然适用，见 [0.2.0 更新说明](release-notes-0.2.0.md)。

反馈问题时，请在“诊断”页导出排查包，连同问题描述提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。赞助渠道：[爱发电](https://afdian.com/a/minamichiwa)、[Patreon](https://patreon.com/chiwaminami)。
