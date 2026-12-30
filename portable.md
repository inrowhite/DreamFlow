# DreamFlow v0.1.0 · Windows x64

**让笔下的人物，拥有自己的生活。**

中文界面 · 免安装 · 支持无密钥的本地体验

## 第一次使用

1. 完整解压到新文件夹，在其中运行 `DreamFlow.exe`。不要从压缩包内单独打开 EXE。程序自带 .NET 运行时，系统还需 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 在「世界」选择「体验『九州仙途』」，预览三位人物和听雨阁，确认导入。也可以取消后手工创建自己的第一位人物。
3. 在「听雨阁」里发一句「明天谁先过河？」。本人发言只保存这一条消息。点击「模拟回应」，核对并确认后才会收到本地模拟回复。点开成员卡可以单独私聊。
4. 返回世界列表可以预览移除影响。未使用的示例可以归档移除并再次导入。有消息、改动或引用时会保留整批资料。可按需单独归档世界、角色或会话。
5. 关闭窗口后可能仍在托盘运行。如需完全退出，请使用托盘菜单。

## 数据和升级

默认资料目录为 `%LOCALAPPDATA%\DreamFlow`，与程序分开。迁移程序文件不会自动带走资料。想先试用时，可在解压目录的 PowerShell 中运行以下命令，使用独立资料库。

```powershell
$env:DREAMFLOW_DATA = Join-Path $env:LOCALAPPDATA 'DreamFlow.Example'
.\DreamFlow.exe
```

仅对当前终端及其启动的进程生效。请使用程序目录外的绝对路径。每个资料库在同一时间只运行一个实例。

- 升级前在旧版「设置 → 数据与备份」创建已校验备份，再从托盘完全退出。保留原资料与旧程序，解压新版到新文件夹。正式版使用原正式库，内部试用库不会自动合并。
- 数据库按需升级至迁移 22。不要用旧程序打开已升级的库。如需回退，请保留升级后现场，使用升级前独立备份及匹配旧版，并核对之后新增的内容及费用。
- 应用备份包含数据库、已保存的内容、费用记录和原图。凭据、独立收件文件、临时模型正文、缩略图、日志及未确认的恢复副本不随备份迁移。勿使用 `.partial` 目录。v0.1.0 尚无整库恢复界面。
- 不要将资料库内的受管目录设置为联接或符号链接。请保护本机原稿、聊天、备份与可能包含明文的 Temp 和 Recovery。分享程序时只分享原始程序压缩包。

## 在线模型与中断

本地模拟用于试用工作流程，不代表真实模型质量。在线连接测试、试聊或生成可能会把资料发给服务商并产生费用。先检查服务地址、授权范围、价格与预算，确认要发送的内容。密钥只通过原生凭据窗口输入，不写进角色、笔记、截图或反馈。

- 如遇文件占用，请保留原资料库，解除占用后从托盘完全退出并重新打开。原有效期内可以尝试恢复已保存的片段。临时试聊的有效期最长 24 小时，已完成的试聊正常退出后清理。不要在核对前清空或发起下一轮。
- 已发请求中断时请先查账，避免重复发送。确定未发出的请求释放预留，已发送但缺少可靠用量的请求保持待核。用量未知不能填零。重试属于新的请求。
- 在「设置 → 在线调用 → 在线预算与流水」对照服务商账单核实未结算项。手动核对只改费用，失败草稿不会自动成为正式消息。请保留 Receipts 内的文件，不要自行拼接或覆盖不同库的流水。
- 第一次落盘前退出、磁盘不可写、分片已过期或损坏时，无法保证恢复。旧版本已经写成空终态的记录不会自动改写。

## English quick start

Extract the whole archive into a new folder and run `DreamFlow.exe`. Windows x64 and the WebView2 Runtime are required. The app interface is in Simplified Chinese. In 世界 (Worlds), import 九州仙途, open 听雨阁, send a message and select 模拟回应 for a local simulation. No API key is required for this path. Online use may transmit selected content and incur charges.

Back up in the previous version and quit from the system tray before upgrading. Data defaults to `%LOCALAPPDATA%\DreamFlow`. An absolute `DREAMFLOW_DATA` path outside the app folder selects another library. Never open an upgraded library with an older build. Do not resubmit interrupted online requests until you have checked usage and charges.

## 项目和许可 · Project and license

[源码与使用指南 / Source and guides](https://github.com/inrowhite/DreamFlow/tree/v0.1.0) · [反馈 / Issues](https://github.com/inrowhite/DreamFlow/issues)

Copyright © 2026 DreamFlow contributors. DreamFlow is free software licensed under the GNU General Public License, version 3 only, without any warranty. See [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).
