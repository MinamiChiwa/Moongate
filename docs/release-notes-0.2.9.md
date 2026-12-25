# Moongate 0.2.9 更新说明

[简体中文](release-notes-0.2.9.md) · [繁體中文](release-notes-0.2.9.zh-TW.md) · [使用说明](user-guide.md) · [返回首页](../README.md)

<!-- release-header:start -->
> **测试版**：各项功能均可使用，但仍可能存在问题。问题与建议请提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。

**下载**：Assets 中的 **`Moongate-v0.2.9-Windows-x64.zip`**（约 176 MB），完整解压后运行 `Moongate.exe`。其余文件供应用内更新与校验使用，无需下载。无法访问 GitHub 时，可从国内下载源获取：[Moongate-v0.2.9-Windows-x64.zip](https://moongate-update-1508721710.cos.ap-shanghai.myqcloud.com/releases/v0.2.9/Moongate-v0.2.9-Windows-x64.zip)。

**升级**：0.1.7 至 0.2.8 可在设置页“更新”中检查并安装，仅下载有变化的文件，自 0.2.8 更新约需下载 3 MB；0.2.1 及以上版本在无法访问 GitHub 时自动切换至国内源。0.1.6 及更早版本请下载正式包，关闭 Moongate 后以新包中的 `Moongate.exe`、`components`、`licenses` 替换原文件夹中的同名项目，并保留 `userdata`。
<!-- release-header:end -->

本版本修复训练木桩与部分怪物的效果（Buff）不显示的问题。

## 战斗统计

- **训练木桩**：修复以训练木桩为目标时，怪物效果始终为空的问题。
- **战斗中途启动**：修复在战斗开始后启动 Moongate，或首领离场后重新出现时，目标效果可能缺失的问题。此类目标自本人首次命中后开始显示效果。
- 范围内同时存在怪物与训练木桩时，未选择目标的情况下优先显示怪物的效果。

修复前保存的战斗记录不含上述目标的效果，无法补全。

## 已知问题

- 加工完成后偶发无法自动领取并提示“无已完成的加工”，以及 4K 显示器下点击选择游戏窗口绑定无效，上述两项反馈尚未处理。
- 后续游戏更新若更改固定长度的战斗消息、采用精准寻色无法识别的引擎结构，或重命名、删除相关字段，对应功能仍会停用并注明原因，需等待工具更新。
- 0.2.0 的已知问题仍然适用，见 [0.2.0 更新说明](release-notes-0.2.0.md)。

反馈问题时，请在“诊断”页导出排查包，连同问题描述提交至 [GitHub Issues](https://github.com/MinamiChiwa/Moongate/issues)。赞助渠道：[爱发电](https://afdian.com/a/minamichiwa)、[Patreon](https://patreon.com/chiwaminami)。
