# DreamFlow

DreamFlow 是面向个人的 Windows 小说创作与角色聊天应用。作者可以从一句人物灵感开始写作，选定故事进度后进入群聊，旁观或接管角色，再把选中的经历带回作品。正式正文由作者采纳，聊天不会自动改写原作。

**当前状态** 正在开发 v0.1.0-alpha.1。

## 阅读顺序

| 文档 | 用途 |
|---|---|
| [产品需求 v0.8](./DreamFlow-PRD.md) | 第 2 章确定首版边界，第 10 章列出 32 组、36 项验收 |
| [技术设计 v0.6](./DreamFlow-Technical-Design.md) | 运行结构、分支与身份、并发提交、来源权限、付费任务和恢复 |
| [界面与交互 v0.3](./DreamFlow-UI-Design.md) | 六个页面、关键操作与[视觉原型](./design/preview-v1/) |
| [开发计划 v0.4](./DreamFlow-Development-Plan.md) | v0.1 至 v1.0 路线、双机约定、TP-01～TP-08、评审处置和交接记录 |
| [Kimi 独立评审原文](./DreamFlow-Independent-Review-Kimi.md) | 基于提交 bb9ad1d 的历史评审。后续决定以四份现行文档为准 |

## 首版边界

- 创作分支与生活分支独立。跨界空间可以复用，同一人物实例可在多个群和私聊中延续经历。后台只运行一个选定的生活分支。
- 「从存档继续」创建并打开新分支，切换后台需另行确认。整库恢复独立处理，故事回档不回退真实费用。
- AI 使用在线服务。仅本地内容不外发，真实调用受授权和预算约束。开发期间提供便携版，手动更新。
- 首版仅供 Windows 本机使用。手机远程、账号订阅接入、绘图、语音和视觉小说演绎留待后续。

## 开发环境与交接

采用 Windows x64、.NET 10 SDK、ASP.NET Core、WinForms、WebView2 Runtime、Vue 3、TypeScript、Node.js 24、npm 11、SQLite、EF Core 和 Git。具体依赖版本随工程建立锁定。

接手前核对工作区、当前分支、远端提交和开发计划末尾的交接记录。办公端以示例世界和模拟响应为主，家用端验证长期运行及游戏并行。两端使用独立资料库。凭据、私人创作与聊天、数据库、日志和备份不得提交到仓库。

在仓库根目录依次运行 `npm.cmd --prefix Web ci`、`npm.cmd --prefix Web run build`、 `dotnet restore --locked-mode`、`dotnet build --no-restore` 和 `dotnet run --project Desktop --no-build`。末尾追加 `-- --smoke` 自动验证启动与退出。
运行 `dotnet run --project Checks` 验证临时库。Debug 默认使用本机应用数据下的 DreamFlow.Dev，发布版使用 DreamFlow，环境变量 `DREAMFLOW_DATA` 可指定独立目录。程序更新只替换程序目录。
在 PowerShell 运行 `. ./example.ps1` 可切换到独立示例目录。Checks/sample.json 仅供模拟测试，未接入在线服务。
运行 `./package.ps1` 构建并自动启动验证自包含便携包。使用说明见 [便携版](./portable.md)。
