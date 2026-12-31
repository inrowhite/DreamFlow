# 从源码构建 · Development

[首页](../README.md) · [English quick build](../README.en.md#development) · [贡献指南](../CONTRIBUTING.md)

## Windows x64

安装 [Git](https://git-scm.com/)、[.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405、[Node.js](https://nodejs.org/) 24、npm 11 和 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。使用 PowerShell 7。`global.json` 固定 SDK，前端依赖和 NuGet 包均有锁文件。

```powershell
git clone https://github.com/inrowhite/DreamFlow.git
Set-Location DreamFlow
npm.cmd --prefix Web ci
node --test Web/tests/*.test.mjs
npm.cmd --prefix Web run build
dotnet restore --locked-mode
dotnet build -c Release --no-restore
```

在开发机上始终指定个人资料库以外的目录。`example.ps1` 仅在变量尚未设置时赋值。可改用下列命令为本次构建单独创建新库。

```powershell
$env:DREAMFLOW_DATA = Join-Path $env:LOCALAPPDATA ("DreamFlow.Test-" + [guid]::NewGuid().ToString("N"))
dotnet run --project Desktop -c Release --no-build
```

修改前端后先重新构建 Web，再编译桌面宿主。退出时从托盘完全退出。

## 目录与执行边界

| 目录 | 职责 |
|---|---|
| [Core](../Core) | 世界、人物、上下文、模型网关、预算、SQLite 事务与升级恢复 |
| [Desktop](../Desktop) | WinForms、WebView2、托盘、凭据、本机回环服务和桌面验收 |
| [Web](../Web) | Vue 3、TypeScript、Pinia、Naive UI 与 Vite 客户端 |
| [Checks](../Checks) | 使用合成资料和模拟传输的控制台检查 |
| [design/logo](../design/logo) | 应用图标与品牌素材 |

客户端通过 HTTP 执行操作和查询，通过 SignalR 接收变化。重开和重连后从后端重新取得状态。模型请求期间不持有数据库写事务。提交回复前在事务中核实对象、版本和授权。费用收件与业务采纳分别判断。

## 检查与打包

```powershell
dotnet run --project Checks -c Release --no-build -- --examples
dotnet run --project Checks -c Release --no-build -- --model-audit
dotnet run --project Checks -c Release --no-build -- --backup-audit
dotnet run --project Checks -c Release --no-build
```

前三项已包含在全量中。恢复专项可单跑 `--modern-cold`、`--legacy-cold`、`--recovery-edges`、`--recovery-views`。中断测试会启动和结束专用子进程。请保留合成数据隔离，不要传入个人配置或服务密钥。

v0.2 开发版请从待验证的源码目录开始，跳过克隆和切换目录。在上面的构建和数据隔离设置完成后，可单独运行以下离线检查。

```powershell
dotnet run --project Checks -c Release --no-build -- --clock
dotnet run --project Checks -c Release --no-build -- --life
dotnet run --project Checks -c Release --no-build -- --social
dotnet run --project Checks -c Release --no-build -- --schema
dotnet run --project Checks -c Release --no-build -- --rounds
dotnet run --project Checks -c Release --no-build -- --director
dotnet run --project Checks -c Release --no-build -- --director-race
dotnet run --project Checks -c Release --no-build -- --director-cold
dotnet run --project Checks -c Release --no-build -- --automatic
```

v0.2.0 使用数据库迁移 28。时钟检查包含合成电源事件。实际设备的挂起恢复和连续数日试用需要另外验证。普通桌面和便携包支持明确授权的本地自动互动，使用步骤见 [便携说明](../portable.md)。验证时仅用合成示例和本地模拟，勿配置在线服务。

轮次专项检查旧事件去重、恢复停止权、限额和逐条送达。导演专项在独立进程中使用隔离模拟传输。自动互动专项通过普通服务构造器和内置模拟器检查授权代次、会话范围、撤权、限额、暂停、重复启动与冷重开。授权不存盘，普通程序禁止在线自动调用。并发及恢复检查会新建资料库、启动专用子进程并在指定节点中止，不会令电脑休眠或重启。

下列检查需要交互式 Windows 桌面，逐项串行进行。请用独立目录并保持足够磁盘空间。

```powershell
dotnet run --project Desktop -c Release --no-build -- --clock-smoke
dotnet run --project Desktop -c Release --no-build -- --life-smoke
dotnet run --project Desktop -c Release --no-build -- --social-smoke
dotnet run --project Desktop -c Release --no-build -- --exit-smoke
dotnet run --project Desktop -c Release --no-build -- --reconnect-smoke
dotnet run --project Desktop -c Release --no-build -- --automatic-smoke
dotnet run --project Desktop -c Release --no-build -- --journey-smoke
dotnet run --project Desktop -c Release --no-build -- --example-smoke
dotnet run --project Desktop -c Release --no-build -- --example-clean-smoke
dotnet run --project Desktop -c Release --no-build -- --smoke
./package.ps1
```

打包脚本生成自包含的 Windows x64 程序，附带使用说明、GPL 及第三方许可。便携构建排除桌面测试入口，压缩前用标准启动、外部界面检查和正常退出验证。输出在 `artifacts/` 下。同名 ZIP 已存在时请换用独立源码副本。独立解压后可执行 `./package.ps1 -VerifyOnly <含有 DreamFlow.exe 的目录>` 复核。CI 只运行构建和选定的无界面测试，不生成正式发布。
