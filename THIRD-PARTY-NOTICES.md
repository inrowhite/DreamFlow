# Third-party notices · 第三方声明

DreamFlow's own code is licensed under **GPL-3.0-only**. Third-party components retain their own licenses. The [license texts and attribution file](licenses/NOTICES.txt) travels with the Windows build. Identical notices are grouped. The web list covers the production dependency graph, including packages that bundling may omit.

DreamFlow 自有代码使用 GPL 第 3 版。第三方组件保留各自的许可。便携包内的 [许可原文与版权声明](licenses/NOTICES.txt) 按相同文本合并，前端清单还包括构建时可能被消除的传递依赖。

| Component | Version | License or notice |
|---|---|---|
| .NET, Windows Desktop, ASP.NET Core, EF Core, Microsoft.Data.Sqlite | 10.0.16 | MIT and accompanying runtime notices |
| Microsoft.Web.WebView2 SDK and loader | 1.0.3650.58 | Microsoft redistribution terms and notices |
| SQLitePCLRaw | 2.1.14 | Apache-2.0 |
| SQLite | via SQLitePCLRaw | [Public domain](https://www.sqlite.org/copyright.html) |
| SkiaSharp and Win32 native assets | 4.159.0 | MIT and upstream notices |
| Vue, Pinia, Naive UI | 3.5.48, 3.0.4, 2.45.3 | MIT |
| Microsoft SignalR client | 10.0.11 | MIT |
| Lucide Vue icons | 1.95.0 | ISC and included icon notices |

The Microsoft Edge WebView2 Runtime is installed separately. It is not included in this archive. The package includes the SDK assemblies and loader. See [Microsoft's runtime distribution guide](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution).

WebView2 运行时需在系统中单独安装。程序包仅包含相应 SDK 程序集及加载器。项目根目录的 `LICENSE` 是 DreamFlow 的许可正文。v0.1.0 对应源码及构建说明见 [GitHub 上的 v0.1.0](https://github.com/inrowhite/DreamFlow/tree/v0.1.0)。
