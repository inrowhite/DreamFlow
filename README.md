# DreamFlow

DreamFlow 是面向个人的 Windows 小说创作与角色聊天应用。作者可以从一句人物灵感开始写作，选定故事进度后进入群聊，旁观或接管角色，再把选中的经历带回作品。正式正文由作者采纳，聊天不会自动改写原作。

**当前状态** v0.1.0-alpha.1.1 修补版涵盖保存重试、关机恢复、工作区校验、渲染重建、备份清理和弹层键盘操作。可试用窗口与托盘、六页工作区、多标签随手记、手动备份与升级保护。世界和分支为布局示例，角色、聊天、小说正文和模型调用尚未开放。

## 阅读顺序

| 文档 | 用途 |
|---|---|
| [产品需求 v0.8](./DreamFlow-PRD.md) | 第 2 章确定首版边界，第 10 章列出 32 组、36 项验收 |
| [技术设计 v0.6](./DreamFlow-Technical-Design.md) | 运行结构、分支与身份、并发提交、来源权限、付费任务和恢复 |
| [界面与交互 v0.3](./DreamFlow-UI-Design.md) | 六个页面、关键操作与[视觉原型](./design/preview-v1/) |
| [开发计划 v0.5](./DreamFlow-Development-Plan.md) | v0.1 至 v1.0 路线、双机约定、TP-01～TP-08、评审处置和交接记录 |
| [Kimi 独立评审原文](./DreamFlow-Independent-Review-Kimi.md) | 基于提交 bb9ad1d 的历史评审。后续决定以四份现行文档为准 |

## 首版边界

- 创作分支与生活分支独立。跨界空间可以复用，同一人物实例可在多个群和私聊中延续经历。后台只运行一个选定的生活分支。
- 「从存档继续」创建并打开新分支，切换后台需另行确认。整库恢复独立处理，故事回档不回退真实费用。
- AI 使用在线服务。仅本地内容不外发，真实调用受授权和预算约束。开发期间提供便携版，手动更新。
- 首版仅供 Windows 本机使用。手机远程、账号订阅接入、绘图、语音和视觉小说演绎留待后续。

## 开发环境与交接

采用 Windows x64、.NET 10 SDK、ASP.NET Core、WinForms、WebView2 Runtime、Vue 3、TypeScript、Node.js 24、npm 11、SQLite、EF Core 和 Git。具体依赖版本随工程建立锁定。

接手前核对工作区、当前分支、远端提交和开发计划末尾的交接记录。办公端以示例世界和模拟响应为主，家用端验证长期运行及游戏并行。两端使用独立资料库。凭据、私人创作与聊天、数据库、日志和备份不得提交到仓库。

## 在 Windows 上构建与验证

使用 .NET SDK 10.0.405、Node.js 24 和 npm 11。办公端实测 Node.js 24.16.0、npm 11.13.0。在仓库根目录用 PowerShell 运行以下命令。

```powershell
npm.cmd --prefix Web ci
node --test Web/tests/layout.test.mjs
npm.cmd --prefix Web run build
dotnet restore --locked-mode
dotnet build --no-restore
dotnet run --project Checks --no-build
dotnet run --project Desktop --no-build -- --smoke
dotnet run --project Desktop --no-build
```

- 前端源码改动后重新构建前端，再运行 dotnet build。Checks 使用独立临时库和 [模拟剧本](./Checks/sample.json)。桌面冒烟测试会在系统临时目录生成独立资料，打开真实窗口，验证界面、备份、托盘与宿主重建后自动退出。
- Debug 默认使用 `%LOCALAPPDATA%\DreamFlow.Dev`，发布版使用 `%LOCALAPPDATA%\DreamFlow`。可在启动前点源 `. ./example.ps1` 使用独立示例目录，或设置 `DREAMFLOW_DATA` 指向程序目录之外的绝对路径。
- 运行 `./package.ps1` 生成自包含便携包，脚本会在压缩前验证启动。解压与更新说明见 [便携版](./portable.md)。
