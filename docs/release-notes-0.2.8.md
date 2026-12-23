# Moongate 0.2.8 更新说明

[简体中文](release-notes-0.2.8.md) · [繁體中文](release-notes-0.2.8.zh-TW.md) · [使用说明](user-guide.md) · [返回首页](../README.md)

<!-- release-header:start -->
> **测试版**：各项功能可以使用，但仍可能存在问题。问题与建议请提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下载**：Assets 中的 **`Moongate-v0.2.8-Windows-x64.zip`**（约 176 MB），完整解压后运行 `Moongate.exe`。其余文件供应用内更新与校验使用，无需下载。连不上 GitHub 时可以从国内下载源直接下载：[Moongate-v0.2.8-Windows-x64.zip](https://moongate-update-1508721710.cos.ap-shanghai.myqcloud.com/releases/v0.2.8/Moongate-v0.2.8-Windows-x64.zip)。

**升级**：0.1.7 至 0.2.7 可在设置页“更新”中检查并安装，仅下载有变化的文件，从 0.2.7 更新约下载 6 MB；0.2.1 起在 GitHub 连不上时会自动改用国内源。0.1.6 及更早版本请下载正式包，关闭 Moongate 后以新包中的 `Moongate.exe`、`components`、`licenses` 替换原文件夹中的同名项目，保留 `userdata`。
<!-- release-header:end -->

这一版修复精准寻色读不到色板位置、工具放得较深时应用内更新装不上的问题，并在打首领时显示你的输出贡献。

## 精准寻色

- 修复精准寻色显示“精准寻色校验未通过”而停止的一种情况：游戏界面元素很多时，读取色板位置会一直失败，重启游戏才恢复。台服、韩服都适用。
- 读不到色板位置时改为显示“未能读取色板位置”，不再是笼统的“校验未通过”；导出的排查包里会写明是哪项核对没有通过。

这一修复是根据代码与用户反馈的记录推断出来的，还没有在出问题的电脑上确认。更新后仍遇到时，请导出排查包反馈。

## 应用内更新

- 修复 Moongate 放在较深的文件夹（例如“下载”里再套两层文件夹）时更新总是失败、提示“暂存的新版本文件与发行身份不符”的问题。之前因此更新不了的，直接在设置页再更新一次即可。

## 战斗统计

- **首领贡献**：打首领时，血量区块右侧显示“本人贡献 X%”，即当前分段你对这只首领的伤害占它最大血量的比例。战斗页与 DPS 浮窗都有，按目标明细里也多一列“首领贡献”，历史记录同样保留。旧记录没有首领血量，不显示。

## 已知问题

- 加工完成后有时无法自动领取、显示“无已完成的加工”，以及 4K 显示器下点击选择游戏窗口绑定无效，这两个反馈尚未处理。
- 以后的游戏更新如果改了固定长度的战斗消息、精准寻色认不出的引擎结构，或者把字段改名、删除，相应功能仍会停用并写明原因，需要等工具更新。
- 0.2.0 的已知问题仍然适用，见 [0.2.0 更新说明](release-notes-0.2.0.md)。

反馈问题时，请在“诊断”页导出排查包，连同问题描述提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。赞助渠道：[爱发电](https://afdian.com/a/minamichiwa)、[Patreon](https://patreon.com/chiwaminami)。
