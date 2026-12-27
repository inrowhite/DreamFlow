# DreamFlow v0.1.0-alpha.4-preview.4 第四轮整改与回归

2026-12-26 · 家用端 Windows x64 · CR-A4P4-005（P2）· 开发侧交接，等待项目总控复验

## 1. 范围与工程身份

本轮处理重生成冒烟观察器的异步生命周期和 720 × 480 候选对比诊断。001～004 按总控决定保持关闭。SQLite 无间隔整页查询单列 P2 风险。没有修改 Core、数据库、产品页面、业务刷新、模型授权、计量和恢复规则。

- 工作区 `E:\Code\DreamFlow`，分支 main，HEAD `9329213d49fb7d36da1b2e9344abcf536c1011b4`，仍为 HOME 修补基线。开工 47 个已修改、16 个未跟踪，暂存为空。218 项与第三轮清单逐项相符，综合 SHA-256 为 `FB11AE4A36F361CCBF3C774BAC4B01CDE11B83FE51C5211FC3A787C981727595`。
- 前置证据见 [总控第三轮复验](./artifacts/p4-qa-fb11ae4a/Review.md)、[任务八节](./artifacts/p4-qa-fb11ae4a/CR-A4P4-005-Prompt.md)、[第三轮开发报告](./DreamFlow-Alpha4-Preview4-Remediation3.md)。旧 ZIP 为 `0CAF7D3A457AFC961176B233C8AB43AC27ACF0E9C00F994AE79A4C3061B59469`，旧 Core.dll 为 `4E3D5171A70608681E4260BF42591DE92C6936D6175E4158789E85FADEF9D1FB`，旧 DreamFlow.dll 为 `A348F9AB29288F41CE0C311DC04B7973BDC9274B1613C10159585F5986DFCCBC`。
- 本轮日志均相对 [artifacts/p4-remediation-4/](./artifacts/p4-remediation-4/)。baseline.log、status-before.txt、others-before.txt、diff-before.patch、diff-cached.patch、before-manifest-sha256.txt、history.log 保留开工状态。green-identity.log 标出实际测试源码。最终清单包含本报告，其完整指纹保存在 final-check.log 和最终交接消息中，避免清单自引用。
- Git 2.56.0.windows.4、.NET SDK 10.0.405、Node 24.16.0、npm 11.13.0、Windows x64 和真实 WebView2。只使用虚构人物、合成资料、临时库、模拟传输、内存 HTTP 及回环服务。没有读取正式资料库或真实凭据、调用真实供应商、产生真实费用或修改第七笔待核对费用。

## 2. 总控故障及证据边界

第三轮开发端同包三次各 559 项通过。总控独立第一轮通过 559 项，第二轮前 51 项通过，第 52 项 `candidate comparison usable at 720` 失败、退出 1，停止该组。见总控 series.txt、run-2.log、run-2-err.log、run-2-progress.log 与 inspect-720.log。失败前 716 ms 处已出现完整候选，四条正式消息、历史 0、原版一份、正文 18 字符、六个完整帧，摘要正确，重生成调用与结算各一次。未见 004 的追加失败症状。

旧版 [ChatSmoke.cs 快照](./artifacts/p4-remediation-4/ChatSmoke-before.cs.txt) 第 508～537 行中，页面请求已经进入包装器，仍在等待原 fetch 或副本 JSON。清理恢复 fetch 并删除全局 regenProbe，旧请求晚到后按全局名称取状态，可能抛 ReferenceError，也可能改到新一轮对象。[service.ts 第 12 行](./Web/service.ts#L12) 的 api 因此无法交付原本成功的响应，[ChatPage.vue 第 255～299 行](./Web/ChatPage.vue#L255) 的 refresh 进入 catch，设置 issue 并清空 progress，[第 469 行](./Web/ChatPage.vue#L469) 的对比入口条件随之不成立。

该时序可以稳定复现。总控当次实机没有捕获相应 JS 异常，无法证明它是那次失败的唯一原因。另检查 [ChatRevisions.vue](./Web/ChatRevisions.vue#L18) 的单击、打开、版本请求、目标绑定、原版和候选显示、busy/locked、按钮尺寸、历史影响及采纳。未因此调整正常产品行为。

## 3. 确定性反例与修复

先在原工作区运行 `node artifacts/p4-qa-fb11ae4a/late.cjs`。qa-late-before.log 的 plain、normal 保留候选，late 触发 ReferenceError、progress 为空、compare=false、出现同步错误。该命令的退出 0 表示成功复现旧缺陷。原脚本依赖旧代码字面位置，保留原件，未用提取失败来证明修复。

正向用例从实际源码提取 api、refresh 和对比按钮条件，用受控 Promise 分开原请求、克隆和业务消费。旧版从原 ChatSmoke 读取安装与清理语句，修改前保存 probe-before.test.mjs 和 positive-red.log。新测试直接执行桌面工程嵌入的 JS 文件，适配差异见 test-adapter-final.diff。

| 场景 | 第三轮宿主 | 第四轮宿主 |
|---|---|---|
| 无包装、正常完成 | 2 项通过 | 2 项通过 |
| 等待原 fetch、等待 clone.json、异常退出、多个响应乱序 | 4 项失败，出现 ReferenceError 或刷新丢候选 | 4 项通过，原响应可消费，候选正文、入口和空 issue 均正确 |
| 旧请求在下一轮安装后返回 | 失败，下一轮提前变成 candidate | 通过，新旧轮次隔离 |
| 合法网络失败、HTTP 503、中止 | 3 项通过 | 3 项通过，保留实际错误和业务失败状态 |
| 观察解析异常、重复清理与其他接管者、脚本事件、额外 GET 成功/失败/取消 | 新增 | 6 项通过 |
| 交给对比窗口时仍等请求或克隆 | 新增 | 2 项通过 |

旧正向测试 5/10，退出 1。初次修复 16/16，增加最后两项后正式 18/18。可用 `node --test artifacts/p4-remediation-4/replay-red.test.mjs` 读取已保存的旧宿主，修复后用 `node --test Web/tests/regeneration-probe.test.mjs`。两者共用实际产品请求与刷新代码，脚本、源码和日志留存。Node 不替代真实 WebView2 验证。

## 4. 改动与诊断

| 文件 | 行号和作用 |
|---|---|
| [Desktop/RegenerationProbe.js](./Desktop/RegenerationProbe.js) | 新增。14～35 行保存本轮实际接管的 fetch、按原对象和全部参数调用，原 Promise 直接返回，另行观测响应副本。37～72 行分开管理页面观察和额外 GET，75～102 行记录比较与版本结果，103 行起重复清理安全。 |
| [Desktop/DreamFlow.csproj](./Desktop/DreamFlow.csproj#L11) | 仅将真实冒烟脚本作为内嵌资源，未添加用户页面脚本、外部文件或网络端点。 |
| [Desktop/ChatSmoke.cs](./Desktop/ChatSmoke.cs#L489) | 489～524 行记录脱敏任务状态、历史和账本增量。526～549 行检查动作成功及失败快照。后续保留首帧与再次读取交错，567 行先撤销页面观察，570 行拆分 720 断言。原有取消影响、明确双击确认、回看与一次结算继续执行。finally 放行传输并撤销观察。 |
| [Desktop/SmokeCheck.cs](./Desktop/SmokeCheck.cs#L11) | 可选的详细状态记录，检查脚本异常、空结果和观察错误。沿用 60 次条件检查、50 ms 间隔，不增加点击或重试。 |
| [Desktop/Program.cs](./Desktop/Program.cs#L135) | 仅在 smoke 宿主统计顶层窗口的 error 与 unhandledrejection，覆盖页面重建。第 183、234 行安装和核对，任一异常都会使测试失败。 |
| [Web/tests/regeneration-probe.test.mjs](./Web/tests/regeneration-probe.test.mjs#L73) | 新增正式回归。73～137 行为共同业务断言，138 行起覆盖观察器失败与回收，201 行起验证对比交接。 |
| README.md、portable.md、DreamFlow-Development-Plan.md、本报告 | 更新候选位置、回归入口、总控处置、剩余风险和交接。 |

观察期间只读克隆，业务响应保留原身份。停用后旧请求自然完成，异步代码只持有局部引用，不按全局名称查找新对象。仅在当前 fetch 仍属于本轮时恢复。专用 GET 有独立结束状态、拒绝分支和取消句柄，退出不取消真实页面请求。失败快照包含窗口可见性、焦点、按钮矩形、请求计数和脱敏数据库状态，避免输出正文和凭据。未增加固定等待、自动重试、写 DOM 或写数据库来制造通过。

## 5. 第四轮自动化与复跑入口

从仓库根目录在 PowerShell 中运行，先核对工具版本和原始工程清单。完整命令、独立临时目录、隔离副本构造和各段顺序见 [commands.ps1.txt](./artifacts/p4-remediation-4/commands.ps1.txt)，执行明细见 [runs.txt](./artifacts/p4-remediation-4/runs.txt)、phases.log 和各同名日志。复跑应另建空目录，按命令存档开头说明替换第四轮输出位置，保留原始输入路径。旧版复现用本报告第 3 节的快照入口。正式回归按下表执行，专项彼此有交集，不能相加。

| 命令或参数 | 本轮结果 | 证据（.log） |
|---|---|---|
| `node --test Web/tests/regeneration-probe.test.mjs` | 18/18 | lifecycle-final |
| `node --test artifacts/p4-qa-67faa6c9/poll.test.mjs` | 4/4 | poll-green |
| `node --test Web/tests/character-trial.test.mjs` | 42/42 | component |
| `node --test Web/tests/*.test.mjs` | 107/107，旧 89 项及新增 18 项 | node-final |
| `npm.cmd --prefix Web exec --offline -- vue-tsc --noEmit -p Web/tsconfig.json`、`npm.cmd --prefix Web run build` | 均退出 0，Vite 保留既有分块体积提示 | typecheck、web |
| `dotnet restore --locked-mode`、`dotnet build --no-restore` | 均退出 0 | restore、build-final |
| `dotnet run --project Checks --no-build --` 后加下列参数 | 各专项退出 0 | 下列同序日志 |
| `--journal-concurrency`、`--executor`、`--chat` | 42、64、100 | journal-concurrency、executor、private-chat |
| `--trial-recovery`、`--character-trial`、`--revisions` | 28、51、51 | trial-recovery、character-trial、revisions |
| `--a31`、`--schema`、`--v15 artifacts/p4-local/db15`、`--tp01` | 197、61、26、68 | a31、schema、v15、tp01 |
| 隔离版 Checks 的 `--synthetic-estimate`，生成端为 legacy-sim/gen/Checks.dll | 54，保留合成输入与来源，未验证原 preview.3 二进制 | legacy-origin、legacy-sim/replay |

前三条 runs.txt 记录按整秒取值，且早期计数器未识别 Node 的 ✔。以 positive-red.log 和 positive-green.log 自带统计为准，分别是 259.5525 ms、5 过 5 败和 292.5666 ms、16 过 0 败。保留首次构建、16 项专项、105 项 Node、chat 和 full96 日志。补充交接用例和全窗脚本异常统计后，重建并用最终版本独立复验。外部占用与解锁、试聊输入丢响应、下一条草稿与等待查询重叠、旧正文读写共享均保留原断言。

完整 `dotnet run --project Checks --no-build` 退出 0，1258 项通过，281.523 秒，见 full.log。复跑旧快照的 red-replay.log 再现完全相同的 5 个失败，符合预期。

## 6. 004、存储保护与独立 SQLite 风险

- final-page 使用第二轮总控的 SinglePageProbeV2.cs.txt，复制同源 Core 后只在开读句柄后增加时序钩子。按对照、240 ms 交错、240 ms 交错、对照各读一次，四轮正常。audit-page 只对调用端增补断言再跑四轮，均保持完整 18 字符候选、原回复未换、两任务含前置、账本正确、online=0。两组追加共享冲突均为 0。身份分别见同名前缀的 -identity.log。插桩没有进入主工程。
- disk 独立副本注入半帧和 Flush 后未确认两类故障。半帧仅保留已确认 7/8 字符，Flush 后即使物理内容已有 10/11 字符也只认 7/8。四轮均为 draft，已知用量 settled，未知 pending，任务 1、online=0。见 disk-fault.log。未做真实断电。
- regular-page 使用未加存储钩子的源码副本，对 PrivateChat.Page 按 300 ms 间隔，0、1、2、1、2、0 读者分别查询 0、2、7、2、5、0 次。六轮均为完整 18 字符候选，原回复、任务和账本核验通过，零追加共享冲突，未见 SQLite Error 5。普通桌面刷新另见下节。
- **历史风险，非本轮无间隔实测。** [sent-new.log](./artifacts/p4-qa-fb11ae4a/sent-new.log) 中双读者无间隔整页查询 218 次后 CallStore.Record 报 SQLite Error 5。正文 18 字符可读，但任务仍 sent、未持久化收件，两个恢复点都是结果不明草稿、用量未知 pending，原回复完整。[forced.log](./artifacts/p4-qa-fb11ae4a/forced.log) 人为持锁约 2063 ms 复现，重启两次仍只有一次传输，令牌数为空。另一个独占文件等待约 5053 ms 的对照只保留 7 字符，已知用量 settled。诊断程序正常退出不能抵消收件失败。本轮只登记独立 P2 风险，不改事务、超时或重发策略，未知用量不记零。
- **包内原版验证。** 由第二轮总控 JournalProbe2.cs.txt 启动，探针目录仅装载本次独立解压所得原版 Core.dll，未改包和解压树。0、1、2、1、2、0 读者分别进行 0、3641、6477、3973、7279、0 次 CallJournal.Read。另一隔离调用端增加候选、原版与账本检查，分别读取 0、4262、5976、4472、5913、0 次。两组六轮均为 candidate、settled、原版完整、两任务含前置、online=0，追加共享冲突均为 0。后组逐轮确认全文 18 字符。此处是正文分片读取，与整页高频查询分开。见 package-dll.log、package-audit-dll.log、相应 -identity.log、probe-verification.log。

## 7. 最终候选与可复验性

| 项目 | 实测 |
|---|---|
| 本机 ZIP | `E:\Code\DreamFlow\artifacts\p4-remediation-4\DreamFlow-0.1.0-alpha.4-preview.4-win-x64.zip` |
| 大小、内容、版本 | 99,654,187 字节，443 个条目、441 个文件，Windows x64 自包含，`0.1.0-alpha.4-preview.4+9329213d49fb7d36da1b2e9344abcf536c1011b4`。后缀为原 HEAD，另有工作区未提交的修改。 |
| ZIP SHA-256 | `6FBC606EF35E0A0B76972D12A92E2754B51C4CDAB28307008A8C29BD2E71BDEE` |
| Core.dll | `5F64195BD4B007BC702906855A2DA5930998337EB48F84AD85F905583773B649` |
| DreamFlow.exe | `F0DDD833545710A033C1F2D55E8466BE565EB872F9E32AC1823E2E4A60C238E5`，与第三轮相同 |
| DreamFlow.dll | `B24472144EA71612EF5CBD3259240F63E76B4CCBE59771389C58F7C127DD5D8E`，实际桌面程序集 |
| 内嵌观察器 | `A6028ABC83142CB0CA870D3F934581E15CB23F18501A88C114E11AAF7D16A805`，与 Node 测试加载的脚本文件相同 |
| 构建输入清单 | 182 项，`777F961C94D4F49990F247001E6D09C940D5989BBF1F5925C47EC5390E24F306` |

- 由 Git 已跟踪和未忽略的新文件复制 221 项到空白 source 目录。copy-manifest.txt 保留复制时的清单。build-inputs.txt 包含除普通 Markdown 文档外的所有项，随包的 portable.md 也纳入。打包前逐项比较，差异 0。先 `npm.cmd --prefix Web ci --offline --no-audit --no-fund`，再构建前端、锁定还原、构建 .NET，之后仅在隔离副本运行 `pwsh -NoProfile -File ./package.ps1`。见 ci、copy-web、copy-restore、copy-build、source-match、package 日志。
- Release 压缩前真实桌面 559 项，stderr 空，见 [原始冒烟](./artifacts/p4-remediation-4/source/artifacts/109269a4bf424e78a2605e531ccee9a7/smoke.log)、同目录 smoke-errors.log 和 stage-verification.log。随后独立解压，全部相对路径、长度和 SHA-256 逐项一致。未检出探针、临时数据库、测试钩子或敏感文件。见 hash.log、unpacked-manifest.txt、package-audit.log、binary-identity.log。
- 对比第三轮仅 Core.dll、Core.pdb、DreamFlow.dll、DreamFlow.pdb、portable.md 有差异。两版 Core 各 958464 字节，49 份 Core 输入相同。全部 5333 个有方法体的方法，其 IL 和偏移均相同。72 个差异字节全部位于 COFF 时间戳、模块标识、调试时间戳、PDB 标识、构建目录从 3 变 4 的路径字符及 PDB 校验字段。见 zip-delta.log、verify-core.ps1 与 core-identity.log。
- 在独立临时数据、合成占用文件和包外验证工具下启动 Start-Preview.cmd，launcher-1.log 11 项，launcher-v1.log 20 项。验证继承路径隔离、外部占用、二次启动唤回原实例、五次可见唤回、托盘退出与解锁重启清理。两次退出码均为 0。下节连续三轮清空这些外部钩子，直接启动原版 EXE。

## 8. 实际桌面和 005 分项证据

桌面期间不并行构建、压力测试、完整 Checks 或其他桌面。真实 WinForms 与 WebView2 窗口按场景开关，系统缩放由使用者切换。DREAMFLOW_SMOKE_DPI 只校验实测值。根目录执行 `dotnet run --project Desktop --no-build -e DREAMFLOW_SMOKE_DPI=96 -- --chat-smoke`，完整桌面将末尾参数换为 `--smoke`，在 125% 将期望 DPI 换为 120。见 chat-final.log、full96-final.log、full120.log、desk-audit.log。私聊专项只含私聊场景，脚本汇总中 S01-S04=False 表示未选择完整套件。四项在每次完整桌面单独核对。

**候选对比。** 首段在页面读回，额外 GET 发起后立即放开传输，原回复在完整候选生成后仍有效。点击前入口存在、启用、已连接，候选为当前目标。实际单击一次，先观察到对话框加载，再有一次匹配目标的版本请求成功返回。原版为当前第 1 版，候选全文一致。busy 和 locked 均为 false，采纳按钮存在、可用，四边在视口内，下缘严格小于视口高度。焦点、缩放和请求状态随每次条件变化记录。检查 [对比截图](./artifacts/p4-remediation-4/chat-final.chat-candidate.png) 和 [影响确认截图](./artifacts/p4-remediation-4/chat-final.chat-impact.png)，内容和操作可见，两图分别与第三轮 d2 截图逐字节一致。

**采纳及恢复。** 点击采纳先展示影响，关闭保留候选和原版，再打开重新计算。双击确认仍只采纳一次。两次 journal-verified 显示任务 finished，candidate → applied，正式消息 4 → 4、历史 0 → 1、目标版本数 1 → 2。原版可回看。两次均为 calls=1、tasksDelta=1、chargesDelta=1、charge=settled、onlineDelta=0。没有观察到可独立复现的点击、版本绑定、文字、锁定或布局问题。实测通过不能证明历史实机故障的唯一原因。

**旧覆盖。** S-01 模拟 TP 单笔 settled、令牌 12/2。S-02 二次唤回沿用原页面且零重载。S-03 冲突比较保护直接和批量采纳，Ctrl+S 保存并刷新当前版本。S-04 复制时来源已变，拒绝旧提交并保留核对提示。脚本审计逐窗计数，error、unhandledrejection 均为 0。

各列计时为分别进入首段、候选和对比条件检查后的用时，单位 ms，含条件采样和日志开销。读请求列仅统计页面观察期间已进入包装器和已解析副本两项，停用后的迟到响应仍交由页面消费。焦点为对比达标时的采样。矩形顺序为左、上、右、下。表中矩形保留至多三位小数。原始数据见 desktop-matrix.csv、screenshot-comparison.log 和每份日志的 journal-* 行。

| 日志 | 通过 | Web × 采样 | 首段 / 候选 / 对比 | 请求 / 解析 | 点击 / 版本返回 | 按钮矩形 | 视口 | 焦点 |
|---|---:|---|---|---|---|---|---|---|
| chat-final | 182 | 1 × 2 | 282 / 737 / 206 | 9 / 9 | 1 / 1 | 521,354.875,615,388.875 | 704,441 | 有 |
| full96-final | 559 | 1 × 5 | 266 / 817 / 83 | 9 / 9 | 1 / 1 | 521,354.875,615,388.875 | 704,441 | 有 |
| stage | 559 | 1 × 5 | 201 / 864 / 207 | 10 / 10 | 1 / 1 | 521,354.875,615,388.875 | 704,441 | 有 |
| run-1 | 559 | 1 × 5 | 280 / 813 / 234 | 10 / 10 | 1 / 1 | 521,354.875,615,388.875 | 704,441 | 有 |
| run-2 | 559 | 1 × 5 | 263 / 813 / 94 | 9 / 9 | 1 / 1 | 521,354.875,615,388.875 | 704,441 | 有 |
| run-3 | 559 | 1 × 5 | 266 / 879 / 80 | 10 / 10 | 1 / 1 | 521,354.875,615,388.875 | 704,441 | 有 |
| full120 | 559 | 1.25 × 5 | 265 / 816 / 91 | 8 / 8 | 1 / 1 | 434.6,282.238,528.6,316.238 | 562,347 | 有 |

最终私聊、96 DPI 全套、120 DPI 全套分别用时 106.652、126.117、126.524 秒，均退出 0。五次 96 DPI 采样的 Web 为 1，五次 120 DPI 采样均为 1.25。未自动修改系统设置。

[逐项映射](./artifacts/p4-remediation-4/coverage.log) 比较第三轮和本轮 22 组原始通过行。Node 只去掉用时，保留原名称和相对顺序。旧 89 项均可定位，新增 18 项。其余各组名称、数目及先后相符，无拆分或改名。桌面第 52 项沿用原名，将按钮可用、候选文字和下缘三个原条件拆开并增加分项检查，详见第 4 节。测试过程中预期的非零退出仅有旧版正向反例及其快照重放。计数汇总以原始日志为准。命令归档曾因 PowerShell 文本嵌套定界符冲突而中断，已分段保存并完成语法检查。另有一次只读进度查询误将路径用作正则，已改用具名参数复核。两项都未启动或中断被测进程，无桌面组重跑。

## 9. 同一 ZIP 连续三次硬性验收

只运行 [series-1](./artifacts/p4-remediation-4/series-1/series.txt) 这一组。verify-three.ps1 固定上节 ZIP 摘要，三次均从同一全新 expanded 子目录执行原版 `DreamFlow.exe --smoke`。清空外部数据路径、预览捕获、启动钩子和故障注入变量。每次使用独立 TEMP、TMP，实测各留有 5 个隔离测试库。前一进程完全退出并完成核验后才开始下一次。三次开始前及最后一次退出后，共四次重新校验 ZIP 和 441 个解压文件，均一致。

| 轮次 | PID | 开始—结束（12 月 26 日，UTC+8） | 秒 | 断言 | 退出码 | stderr | 实测 DPI / Web | 临时根 |
|---|---:|---|---:|---:|---:|---:|---|---|
| [1](./artifacts/p4-remediation-4/series-1/run-1.log) | 28992 | 19:36:40.177—19:38:46.255 | 126.072 | 559 | 0 | 0 字节 | 96 / 1 × 5 | tmp-1 |
| [2](./artifacts/p4-remediation-4/series-1/run-2.log) | 5884 | 19:38:46.849—19:40:50.675 | 123.821 | 559 | 0 | 0 字节 | 96 / 1 × 5 | tmp-2 |
| [3](./artifacts/p4-remediation-4/series-1/run-3.log) | 35640 | 19:40:51.229—19:42:56.503 | 125.269 | 559 | 0 | 0 字节 | 96 / 1 × 5 | tmp-3 |

每轮有 run-N.log、run-N-err.log、run-N-progress.log，另有 series.txt、identity.log、assertions.log。每轮逐项匹配本轮 full96-final 和第三轮完整 559 项，含 005、采纳前后、账本、S-01～04，未出现 FAIL 或脚本异常。无替换、跳过、补跑或失败组。启动参数中的 Hidden 用于启动进程，应用独立显示真实 WinForms 窗口。进度中的主窗口句柄会随场景关窗和重开变化，候选状态可见性以 WebView2 实测记录为准。

## 10. 工程交接与边界

- 第三轮 218 项 → 第四轮 221 项。相对第三轮改动 Desktop/ChatSmoke.cs、Desktop/DreamFlow.csproj、Desktop/Program.cs、Desktop/SmokeCheck.cs、README.md、portable.md、DreamFlow-Development-Plan.md，新增 Desktop/RegenerationProbe.js、Web/tests/regeneration-probe.test.mjs 和本报告。文档定稿后相对打包时副本只变更开发计划与本报告，构建输入仍逐项相同。Git 相对 HOME 为 48 个已修改、19 个未跟踪，暂存为空，包含前几轮未提交的工程。未跟踪文件只含源码、测试及文档。原包、三轮旧包、旧报告和验收证据保留。
- 最终状态和清单分别见 [final-check.log](./artifacts/p4-remediation-4/final-check.log)、[source-manifest-sha256.txt](./artifacts/p4-remediation-4/source-manifest-sha256.txt)、[final-inputs.log](./artifacts/p4-remediation-4/final-inputs.log)。清单基于 `git -c core.quotePath=false ls-files --cached --others --exclude-standard` 的相对路径 Ordinal 排序，每行是大写 SHA-256、两个空格和路径。UTF-8 无 BOM，以 LF 拼接，无末尾换行，对整体取 SHA-256。附加核对命令见 post-checks.ps1.txt。
- 总控复验可先核对 HEAD、清单、ZIP 和程序集，再复跑旧快照、18 项正向、004 两类读者及真实桌面。验证同一包时另建空证据目录，复制两份验证脚本、已核对的 ZIP、unpacked-manifest.txt 和 full96-final.log，解压到该目录下 expanded，保留完整顶层文件夹名。与第三轮证据目录同级。确认真实 96 DPI 后运行 `pwsh -NoProfile -File ./verify-three.ps1 -ExpectedHash 6FBC606EF35E0A0B76972D12A92E2754B51C4CDAB28307008A8C29BD2E71BDEE`。脚本固定三次，任一失败立即停止，保留现场。
- 既有历史失败，包括相册、Agent 重连和总控原第二次 720 对比，继续保留。001～004 已由总控关闭。开发侧建议将 **CR-A4P4-005 交总控独立复验**，是否关闭及建立基线由总控决定。SQLite 无间隔整页查询风险独立保留。常规路径若出现收件失败、丢数据、错误采纳、重复调用或重复计费，须保留现场并按阻塞处理。
- 未扩大验收范围。C-01 真实模型及费用、C-02 原 preview.3 二进制、C-03 复杂断线和故障组合、C-04 其他环境与长时间运行、DF-141 实体中文输入法和真实位图粘贴、物理断电休眠、真实 24 小时、完整 TP-01、TP-07、CR-A4P1-014 大库、DF-129/130 继续待验。无真实调用，第七笔未知用量待核对不变。未暂存、提交、推送、打标签、发布或同步办公端，停留在 preview.4。
