# DreamFlow v0.2.0 · Windows x64

**让笔下的人物，拥有自己的生活。**

中文界面 · 免安装 · 支持无密钥的本地体验

## 第一次使用

1. 完整解压到新文件夹，在其中运行 `DreamFlow.exe`。不要从压缩包内单独打开 EXE。程序自带 .NET 运行时，系统还需 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 在「世界」选择「体验『九州仙途』」，预览三位人物和听雨阁，确认导入。也可以取消后手工创建自己的第一位人物。
3. 在「听雨阁」里发一句「明天谁先过河？」。本人发言只保存这一条消息。点击「模拟回应」，核对并确认后才会收到本地模拟回复。点开成员卡可以单独私聊。
4. 返回世界列表可以预览移除影响。未使用的示例可以归档移除并再次导入。有消息、改动或引用时会保留整批资料。可按需单独归档世界、角色或会话。
5. 世界详情中的生活分支可设置故事时间。选择后台目标后，顶部与托盘可暂停和恢复时钟。在「分支生活」中可以查看本人所知，切到作者管理后可编辑作息、手动模拟事件与发言、核对重大变化和处理约定。
6. 标题栏关闭后程序仍在托盘运行。如需完全退出，请使用托盘菜单或窗口系统菜单。未保存的时钟和分支生活输入可选择保留本机加密副本、放弃或取消退出。保留后请在同一台电脑、同一 Windows 账户及原资料目录，重新打开相同分支、身份、人物与面板核对。副本仅供查阅，不自动提交或恢复批准。

在分支生活中为各会话分别设置互动上限、冷却时间、免打扰和回复节奏。上限只限制已送达的主动消息。混合节奏会参考忙碌度和回复习惯，即时节奏去掉人为等待。「尝试发言」可能因无人适合分享而保持沉默。确认后可停止本轮或去会话插话，已经发出的消息和请求费用保留。故事时间与账本日期分开计算。

## 让人物主动发言

自动互动默认关闭，仅限本地模拟。它不会向供应商发送请求，也不会切换到在线模型。模拟账本中的费用用于演练限额，不产生真实扣款。

1. 在「设置 → 模拟用量与预算」设置非零的每日和每月预算，将每日后台次数上限设为 4 并保存。
2. 在「九州仙途」选择「默认生活」，打开分支时钟，选择「现实时间」并保存。点击顶部后台状态，进入「查看作息、事件与活动」，将查看身份切到「作者管理」。
3. 在「作息与状态」为沈清霜填写近期关注，例如“巡看石桥”，保存。请使用新示例和未开启免打扰的会话，确认人物空闲且有分享意愿。
4. 打开「自动互动」，只勾选「听雨阁」，选择 30 秒检查间隔，核对本地模拟、会话上限和预算，勾选同意后点击「开启自动互动」。关窗到托盘，约半分钟后可唤回查看听雨阁和最近结果。检查间隔决定何时评估，没有合适动机、仍在冷却或话题已结束时会保持沉默。
5. 在面板或托盘暂停自动互动可保留时钟运行。恢复时要重新确认。撤销授权或完全退出会停止自动互动。切换分支、暂停时钟、挂起、相关权限和配置改变等也会使旧授权失效。请重新核对后开启，错过的消息不会补发。

在本机现实日期下，后台请求按实际发出计数，主动消息按已送达条数计数。达到后台次数上限时，前台仍可在剩余费用预算内操作。已送达的消息和有效计量会保留。

## 数据和升级

默认资料目录为 `%LOCALAPPDATA%\DreamFlow`，与程序分开。迁移程序文件不会自动带走资料。想先试用时，可在解压目录的 PowerShell 中运行以下命令，使用独立资料库。

```powershell
$env:DREAMFLOW_DATA = Join-Path $env:LOCALAPPDATA ('DreamFlow.Test-' + [guid]::NewGuid().ToString('N'))
.\DreamFlow.exe
```

仅对当前终端及其启动的进程生效。请使用程序目录外的绝对路径。每个资料库在同一时间只运行一个实例。

- 升级前在旧版「设置 → 数据与备份」创建已校验备份，再从托盘完全退出。保留原资料与旧程序，解压新版到新文件夹。正式版沿用 v0.1.0 资料目录。若设置过 DREAMFLOW_DATA，请确认其指向预期的资料库。
- 数据库按需升级至迁移 28。不要用旧程序打开已升级的库。如需回退，请保留升级后现场，使用升级前独立备份及匹配旧版，并核对之后新增的内容及费用。
- 断线后在作者管理中重新读取发言轮次。仅仍有权限的在途轮次可以停止，部分送达时保留已发消息。如有待核用量请先查看账本。关窗到托盘仍可运行已授权的本地自动互动。
- 参加本地模拟活动时，个人行动留在本次活动。另行选定并确认的共同动作才会进入参与者的活动结果。旁观为只读视角。
- 应用备份包含数据库、已保存的内容、费用记录和原图。凭据、独立收件文件、临时模型正文、缩略图、日志及未确认的恢复副本不随备份迁移。勿使用 `.partial` 目录。本版尚无整库恢复界面。
- 不要将资料库内的受管目录设置为联接或符号链接。请保护本机原稿、聊天、备份与可能包含明文的 Temp 和 Recovery。分享程序时只分享原始程序压缩包。

## 在线模型与中断

本地模拟用于试用工作流程，不代表真实模型质量。在线连接测试、试聊或生成可能会把资料发给服务商并产生费用。先检查服务地址、授权范围、价格与预算，确认要发送的内容。密钥只通过原生凭据窗口输入，不写进角色、笔记、截图或反馈。

- 如遇文件占用，请保留原资料库，解除占用后从托盘完全退出并重新打开。原有效期内可以尝试恢复已保存的片段。临时试聊的有效期最长 24 小时，已完成的试聊正常退出后清理。不要在核对前清空或发起下一轮。
- 已发请求中断时请先查账，避免重复发送。确定未发出的请求释放预留，已发送但缺少可靠用量的请求保持待核。用量未知不能填零。重试属于新的请求。
- 在「设置 → 在线调用 → 在线预算与流水」对照服务商账单核实未结算项。手动核对只改费用，失败草稿不会自动成为正式消息。请保留 Receipts 内的文件，不要自行拼接或覆盖不同库的流水。
- 第一次落盘前退出、磁盘不可写、分片已过期或损坏时，无法保证恢复。旧版本已经写成空终态的记录不会自动改写。

## English quick start

Automatic interaction is off by default and supports only local simulation. Review your simulation budget, select a running real-time branch and choose the conversations in the author panel before enabling it. Closing the window keeps the app in the system tray. Pause or revoke automatic interaction there, or quit completely to end the session.

Extract the whole archive into a new folder and run `DreamFlow.exe`. Windows x64 and the WebView2 Runtime are required. The app interface is in Simplified Chinese. In 世界 (Worlds), import 九州仙途, open 听雨阁, send a message and select 模拟回应 for a local simulation. No API key is required for this path. Online use may transmit selected content and incur charges.

Automatic interaction is opt-in and uses local simulation only. Closing the window keeps it running in the tray. Quit to end the authorization.

Back up in the previous version and quit from the system tray before upgrading. Data defaults to `%LOCALAPPDATA%\DreamFlow`. An absolute `DREAMFLOW_DATA` path outside the app folder selects another library. Never open an upgraded library with an older build. Do not resubmit interrupted online requests until you have checked usage and charges.

## 项目和许可 · Project and license

[源码与使用指南 / Source and guides](https://github.com/inrowhite/DreamFlow/tree/main) · [反馈 / Issues](https://github.com/inrowhite/DreamFlow/issues)

Copyright © 2026 DreamFlow contributors. DreamFlow is free software licensed under the GNU General Public License, version 3 only, without any warranty. See [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).
