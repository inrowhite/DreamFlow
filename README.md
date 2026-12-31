<div align="center">

<img src="design/logo/DreamFlow.svg" width="88" alt="DreamFlow">

# DreamFlow

**让笔下的人物，拥有自己的生活。**

简体中文 · [English](README.en.md)

[**下载 v0.2.0 · Windows x64**](https://github.com/inrowhite/DreamFlow/releases/download/v0.2.0/DreamFlow-0.2.0-win-x64.zip)　·　[快速开始](docs/Getting-Started.md)　·　[版本说明](https://github.com/inrowhite/DreamFlow/releases/tag/v0.2.0)　·　[开发路线](docs/Roadmap.md)

</div>

DreamFlow 是一款面向小说创作者的 Windows 桌面应用。你可以先写一句人物灵感，再给角色安排身份、外观和相互关系。和一个人私聊，把几个人放进同一个场景，或让不同世界里的角色见上一面。

**无需密钥就能开始。** 手工创作和本地模拟可以离线使用。想让模型自由回应时，再接入自己的在线服务。

![与清霜私聊，右侧展示当前人物形象](docs/images/private-chat.png)

## 从一个问题开始

> 明晨涨潮，石桥就要淹了。听雨阁只有一艘小舟，药箱和引路灯谁先过河？

在「世界」里导入**九州仙途**。沈清霜想先探水深，林远惦记着渔村的病人，白夜要赶在起雾前点灯。进入「听雨阁」说出你的安排，再点「模拟回应」。你也可以从群成员卡单独找一个人聊。

| 建立世界 | 塑造人物 |
| --- | --- |
| ![普通世界与平行世界](docs/images/worlds.png) | ![沈清霜的档案与形象](docs/images/character.png) |
| 为人物选择世界、分支与时期，保留不同版本。 | 手工填写档案或从一句灵感出发，预览后再采纳建议。 |

| 邀请多人接话 | 跨世界相遇 |
| --- | --- |
| ![听雨阁多人模拟回应](docs/images/group.png) | ![不同世界的人物在同一群内交流](docs/images/cross-world.png) |
| 本人单发、邀请回应、插话或停止，已经送达的消息保留。 | 可以沿用原人物的身份，也可以创建独立副本。 |

[查看更多界面与操作步骤](docs/Getting-Started.md) · 以上截图来自 v0.1.0 Windows 桌面，使用合成资料和模拟响应。本地模拟采用预设回复。

## 让人物主动开口

![沈清霜在听雨阁主动问候，使用本地模拟](docs/images/automatic-local.png)

在「九州仙途」里给沈清霜安排巡桥，再给她留出一段空闲时间。你可以只允许她所在的「听雨阁」群参与自动互动。关窗后，程序会留在托盘，人物可以根据作息和当前话题开口，也可以保持沉默。

**自动互动默认关闭，只使用内置本地模拟。** 它不会调用在线模型或产生真实费用。先设置模拟预算和后台次数，再到「分支生活 → 作者管理 → 自动互动」选择会话和检查间隔。你可以暂停、撤销或从托盘完全退出。再次启动需要重新授权。

[设置一次自动互动](docs/Getting-Started.md#automatic) · [了解模拟与在线费用](docs/Model-Setup.md)

## 安装与升级

1. 下载上方的 **Windows x64 便携包**，完整解压到新目录，运行 `DreamFlow.exe`。已包含 .NET 运行时，系统需有 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 第一次打开可以体验示例，或直接创建人物。关闭窗口后程序可能仍在运行，完全退出请使用托盘菜单。
3. **旧版用户先备份并完全退出。** 默认资料位于 `%LOCALAPPDATA%\DreamFlow`。首次打开旧资料库会按需升级至迁移 28，旧版本无法直接打开升级后的库。只想试用时请先[指定独立目录](docs/Data-and-Backup.md)。

## 哪些内容会发给模型？

- 本地资料由你管理。可区分公开内容、人物私有信息、作者设定、指定知情和仅本地内容。发送前可检查当前请求。
- 在线调用使用你配置的模型和凭据，可能产生费用。模拟与在线账本分开，缺少可靠用量时保留待核。中断后先查账再决定是否重试。
- 在线互动仍需手动确认。小说正文工作台、长期记忆和故事回档列在[后续计划](docs/Roadmap.md)中。

[配置模型和 Agent](docs/Model-Setup.md) · [隐私、费用与备份](docs/Data-and-Backup.md) · [更新记录](CHANGELOG.md)

## 开发与反馈

使用 .NET 10、WinForms、WebView2、SQLite、Vue 3 和 TypeScript 构建。请参阅[从源码构建](docs/Development.md)和[贡献指南](CONTRIBUTING.md)。

[报告问题或提出建议](https://github.com/inrowhite/DreamFlow/issues/new/choose) · [私下报告安全问题](SECURITY.md)

## 许可

DreamFlow 采用 [GNU GPL 第 3 版（GPL-3.0-only）](LICENSE)。第三方组件保留各自的[许可和版权声明](THIRD-PARTY-NOTICES.md)。
