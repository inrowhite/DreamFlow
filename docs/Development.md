# 从源码构建 · Development

[首页](../README.md) · [English quick build](../README.en.md#development) · [贡献指南](../CONTRIBUTING.md)

## Windows x64

安装 [Git](https://git-scm.com/)、[.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.405、[Node.js](https://nodejs.org/) 24、npm 11 和 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。使用 PowerShell 7。`global.json` 固定 SDK，前端依赖和 NuGet 包均有锁文件。

```powershell
git clone https://github.com/inrowhite/DreamFlow.git
Set-Location DreamFlow
git switch --detach v0.1.0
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

下列检查需要交互式 Windows 桌面，逐项串行进行。请用独立目录并保持足够磁盘空间。

```powershell
dotnet run --project Desktop -c Release --no-build -- --journey-smoke
dotnet run --project Desktop -c Release --no-build -- --example-smoke
dotnet run --project Desktop -c Release --no-build -- --example-clean-smoke
dotnet run --project Desktop -c Release --no-build -- --smoke
./package.ps1
```

打包脚本生成自包含的 Windows x64 程序，附带使用说明、GPL 及第三方许可，并在压缩前执行桌面冒烟。输出在 `artifacts/` 下。同名 ZIP 已存在时使用新的构建目录。CI 只运行构建和选定的无界面测试，不生成正式发布。
