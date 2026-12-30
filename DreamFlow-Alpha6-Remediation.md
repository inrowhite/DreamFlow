# DreamFlow v0.1 封版前集中整改

2026-12-30 · 办公端 · Windows x64 · 0.1.0-alpha.6 · 迁移 22 · 内部批次 r3

**交接范围**　正式基线仍为 alpha.5，main `0f52ba8fd212dd6ca1e0085c32dab7a05042724b`，迁移 21。本次沿用 [r2 开发自验](./DreamFlow-Alpha6-Verification.md) 的未提交功能和隔离策略。Kimi 全阶段审查和总控核实已完成。两项 P2 和一个观察项的最终结论、DF-021、DF-026、DF-130 及 v0.1.0 封版均留给项目总控。

[本机证据与重放入口](./artifacts/a6-remediation/Index.md) · [现行设计](./DreamFlow-Technical-Design.md) · [便携说明](./portable.md) · [主计划](./DreamFlow-Development-Plan.md)

## KIMI-V01-001 · 已发任务首次恢复时正文被占用

**影响与反例**　私聊已经发送，首帧已刷盘，尚无用量、辅助凭据或数据库收件。原核恢复把 `Unavailable` 的默认空串当成读到的文本，写入空摘要，再推进结算和结束。无锁对照能看见 `recover-end`。带锁时同一关闭库副本被写入 `E3B0C442…B855`，文件解锁后原帧仍完整，按收件重读为 `Corrupt`，重启两次也无法在失败草稿显示。没有第二次投递。

**改动**　[CallStore.Recover](./Core/CallStore.cs) 逐笔处理。核对来源、报价、阶段、凭据和收件冲突后，仅在已发、无可用收件依据且正文暂不可读时跳过这一笔的写入。保持任务 `sent/waiting`、流水 `sent`、原预留、原始分片和恢复入口。未发预留仍释放。凭据被占用时先保留原检查点，暂定用量按受证据约束的已确认前缀恢复，确定用量和已有数据库收件仍可独立结算。缺失、过期、损坏、断尾和合法空回复分别按原规则处理。保留原有人工核账与冲突隔离。

**业务顺序**　[桌面入口](./Desktop/Program.cs) 初始化后先执行人物试聊清理，再调用模拟、在线两本账的 [Billing.Recover](./Core/Billing.cs)。其兼容逻辑只补查没有关联任务的流水。暂缓的现代流水仍有关联。服务启动后私聊同步核对原轮次，未结束时保留输入，查询不写收件，也不给出立即重试入口。[中断提示](./Core/ModelCallExecutor.cs) 引导解除文件占用，从托盘完全退出，重开核对草稿和流水。未增加轮询、自动重发或自动采纳。

- [现代双账测试](./Checks/ModernCold.cs) 从真实私聊入口发起本地模拟和进程内 HTTP，各一次。在 streaming 检查点结束专用进程。对每本账同源复制，正对照直接恢复，实验组连续两次持锁冷启，解锁后首次恢复并再开两次。逐轮核对任务、操作、尝试、结果、流水、原价快照、输入、消息、历史、原帧与时间。带锁阶段没有收件，释放后逐字显示“渡口的风 · recover-end”，收件、失败草稿与无锁对照一致，未知费用转待核，用量和金额均为空值。日、月预留不丢失。
- [边界反例](./Checks/RecoveryEdges.cs) 在同一库混放不同阶段的任务。覆盖另一账可继续、暂定与确定计量、最终凭据占用、已收件、已完成候选、独立结算、合法空结果及来源或价格冲突。用一条人为保留的历史空收件验证不会静默翻修。其余首帧中断测试均由执行器实际写入首帧。
- [业务投影](./Checks/RecoveryViews.cs) 使用独立进程。群回复及改答保持中断，不补演未交付后缀，不替换原消息。私聊改答保留原版本，不自动生成可采纳候选。人物试聊原到期时间不变。人物创作不改手稿、不虚构建议。设置页现代 Agent 保留索引，解锁后显示已保存的前缀。恢复进程退出后重查原库和传输标记，独立检查查询前后状态。群聊和创作沿用原有可见范围。
- 原有收件、人物试聊恢复、群聊中断和 A31 继续单独执行，覆盖人工核账、既有候选的显式采纳、重复显示和异步任务边界。

## CR-V01-002 · 旧版 Agent 试聊恢复

**影响与反例**　旧索引没有 TaskId，原流水没有 Origin。它不经过现代任务收件。原 [ModelGateway.Restore](./Core/ModelGateway.cs) 遇到 running 且 Reply 为空时直接取分片的 Text，暂不可读也会覆盖原索引。独占使删除分片失败，解锁后分片仍在，但索引已是空 draft，随后两次打开都不再重读。旧版同源无锁对照能恢复“旧版片段”。

**改动**　旧流水与模型、版本及期限核对通过后，只有这个旧分支暂不可读时才在内存投影提示。保留磁盘上的 running、原起始时间、原分片和费用。拒绝新一轮覆盖暂缓入口。明确清空前先检查分片能否操作，索引删除失败时亦保留分片。未清空时解锁再启动，将同轮有效前缀写入草稿并刷盘，替换成功后按旧规则清理分片。没有补造任务、来源、资格或批准。

**证据边界**　[旧库测试](./Checks/LegacyCold.cs) 用实际迁移链建立版本 10，再复制关闭库升级到 22。对照三次冷启，实验组持锁两次、解锁一次、再开两次。两条索引都核对原始字节、起始时间、费用快照和正文。以历史提交 `130783b` 的在线写入格式构造 online-trial.json.parts。旧模拟通常把非空 Reply 存在索引内，trial.json.parts 按总控反例构造，覆盖同一读取分支。没有假称正在运行历史客户端或使用真实旧用户库。[边界测试](./Checks/LegacyColdBoundaries.cs) 另验非空 Reply、reserved、received、完成、主动清空、索引占用、到期、错 ID、配置不匹配、空帧、无完整前缀、错误编码和既有空终态。首次升级和再次打开未续期、未补发。

## 独立工程与完整回归

新目录由 Git 已跟踪文件和未被忽略的未跟踪源码筛出 258 项工程输入，逐文件核验副本。使用 .NET SDK 10.0.405、.NET 10.0.16、Node 24.16.0、npm 11.13.0。离线 npm ci、NuGet 锁定还原、Vue 类型检查及 Vite 构建均通过。Debug、Release 各零警告零错误，版本 0.1.0-alpha.6。Vite 保留 534.88 kB 主分块提示。独立 Release Checks 及桌面输出的 Core.dll SHA-256 均为 `c210580c1cf60ea79d33430c0fa67e6ee9e1a228b7040314501fa8edf8bb37f5`。

Node 161 项按原顺序通过，无跳过。Release **4,862 项**在该次最终输入上实际执行，用时 22 分 35 秒，退出码 0。r2 对应的 57 个测试运行文件与当时 r1 一致。仅用其历史日志做有序对照。原 4,650 项无改名、删除或调序，在第 4,380 项之后增加 212 项。以下专项先独立运行，再逐条与全量比对，不重复计数。

| 单独入口 | 通过数 | 核对重点 |
|---|---:|---|
| `--modern-cold` | 28 | 两本账、首帧、持锁、释放和冷启 |
| `--legacy-cold` | 85 | 迁移 10 两类索引、清空和期限 |
| `--recovery-edges` | 21 | 计量、冲突、过期和旧终态 |
| `--recovery-views` | 78 | 六条业务路径与查询副作用 |
| `--executor`、`--schema`、`--trial-recovery` | 64、86、28 | 执行器、各版迁移、试聊 |
| `--a31`、`--sqlite-receipts` | 197、273 | 进程中断和持久边界 |
| `--receipt-r1`、`--receipt-r2` | 285、162 | 旧版收件、冲突和人工核账 |
| `--group-online-crash`、`--model-audit` | 34、68 | 在线群模拟和模型审计 |
| `--backup-audit`、`--examples` | 27、36 | 备份、还原和示例归属 |

复算 B2.1 十场景 428 行，17 次预览、186 个任务、185 次内存投递、183 笔结算、2 笔待核，另 6 笔释放。另验六类模型记录、在线群 43 对、历史 5 对和归档 8 对。各组为独立合成样本。撤权、重新披露、共享图片、未登记的备份文件沿用原规则。

### 在全新 Windows x64 工程副本中重跑

副本必须包含未跟踪文件，可使用本次 Share 的独立复制件。在副本根目录按仓库要求安装已锁定工具链。下列离线命令需要本机已有完整依赖缓存。检查库、缓存和临时文件均与个人目录分开。检查程序会结束专用子进程。

~~~powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = [IO.Directory]::CreateTempSubdirectory('DreamFlow-r3-').FullName
$env:DREAMFLOW_DATA = Join-Path $work 'isolated data'
$env:TEMP = $env:TMP = (New-Item -ItemType Directory (Join-Path $work 'tmp')).FullName
$env:RestoreSources = (New-Item -ItemType Directory (Join-Path $work 'offline')).FullName
npm.cmd --prefix Web ci --offline --no-audit --no-fund
dotnet restore --locked-mode -p:NuGetAudit=false -m:1
node --test Web/tests/*.test.mjs
npm.cmd --prefix Web run build
dotnet build -c Debug --no-restore -p:UseSharedCompilation=false -m:1
dotnet build -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet run --project Checks -c Release --no-build -- --modern-cold
dotnet run --project Checks -c Release --no-build -- --legacy-cold
dotnet run --project Checks -c Release --no-build -- --recovery-edges
dotnet run --project Checks -c Release --no-build -- --recovery-views
dotnet run --project Checks -c Release --no-build
~~~

其余专项仅替换最后的开关。运行方式和输出清单见[本机索引](./artifacts/a6-remediation/Index.md)。第一次临时集成时旧索引边界测试文件尚未就绪，发生 CS0103。文件齐备后重建通过。分组早期夹具参数类型错误及沙箱改名失败也保留原始日志。以上均发生在本次锁定的最终工程构建之前。

## OBS-V01-001 · 空库首次发送

**原现场**　总控 r2 在空库 40 项通过后，等待 `single send 你好` 失败。[首错日志](./artifacts/a6-remediation/frozen/Local/reference/obs/errors1.log)和[截图](./artifacts/a6-remediation/frozen/Local/reference/obs/screen.failure.png)原样保留。截图中已有“你好”、模拟回复和空输入。只读复核关闭库，F05846CF 会话只有一轮，任务 31DC4CA1 为 finished/applied，两条消息，无在线流水。总控独立新库串行重试 90 项通过。截图捕获于等待结束后，不能推出最后一次判断时页面一定已就绪，也没有证据将负载认定为原因。

**本轮结果**　[JourneySmoke](./Desktop/JourneySmoke.cs) 与 [Shell](./Desktop/Shell.cs) 均与 r2 逐字节相同，保留 60 次检查、间隔 50 毫秒及原组合条件。实际等待还包含每次脚本执行时间。原首发断言同时验证消息计数为 2、输入为空、页面包含“你好”。独立 Release 工程和解压版均以原 `--journey-smoke` 在新库首次串行通过 90 项，退出码 0，重开无脚本异常。各自完整流程结束后直接查关闭库，8ABB120E 会话首轮任务 9723A9AA，6E918DF8 会话首轮任务 CBBAEDF8，均为 finished/applied，零在线流水。后续消息来自走查中的其他操作。**未复现，根因未定，保留观察。** 若再次出现，需在同一会话按任务提交、前端接收、当前会话选择和 DOM 就绪的时序继续定位。

## 真实桌面与升级

**普通入口**　独立解压后，以 EXE 和 Start-Preview.cmd 分别在隔离默认目录、显式含空格目录启动共四次。只重定向测试进程自己的 LOCALAPPDATA。两种入口在每种路径共用同一个新库。逐次确认窗口就绪、同库二次打开激活原窗、原进程持有独占租约、向本次窗口发送结束会话消息后完全退出、退出码零及租约释放。关闭库迁移 22，无预置供应商、任务或流水，通过完整性与外键核对。example.ps1 另验默认和显式路径。

**实测环境**　Windows 真正的 WinForms 与 WebView2 进程。桌面脚本以 DOM 事件、脚本调用及宿主窗口消息执行，使用本机模拟和内存 HTTP。实测宿主 96 DPI、Web 比例 1。另查 704×441 窄窗截图、会话重开与冷启候选对照。未覆盖物理鼠标、键盘、中文输入法、高 DPI 或真实系统注销。各路径独立造样，按实际进程顺序串行执行。

| 执行对象 | 路径与通过数 |
|---|---|
| 新工程 | Debug 普通群 109，Release 空库 90 |
| 自包含压缩前 | 完整桌面 562 |
| 解压后四条用户路径 | 空库 90，使用示例 104，纯净移除重导 32，旧库升级 27＋10 |
| 解压后其余五条路径 | 完整桌面 562，普通群 109，跨界 124，内存在线群 67，归档 130 |

以上各进程退出码均为 0，脚本异常及未处理拒绝均为 0。压缩前与解压后完整桌面有序断言一致。另对桌面备份做 34 项独立复核。初次额外比较桌面构建目录时发现发布形态不同。回查原清单，框架依赖的 34 项转为自包含 439 项，增加 405 个运行时文件，仅 deps 和 runtimeconfig 两项原配置变化。439 项全部与 ZIP 同名成员一致，另两项为启动脚本和便携说明。Checks 57 项和 Web 8 项在打包前后逐字节相同。

**A28 真实上一版升级**　先校验 alpha.5 ZIP `72675e12c5f902bc8f14439b87615cf42465a13a30f3adfc36ce5720e49d26b7` 和旧核 `79e9aa1b7bb7ab8203af132543e4357c9c75c854d393301cc1178d342d47690b`。用该旧核和对应 Checks 夹具分别生成两份当日迁移 21 混合库。每份均关闭后核对 9 项原始文件，保留原时效。

- 桌面样本世界 76f942b0，专用旧库参数与重启参数分别运行。原会话历史、成员、备份和费用保留，新导入示例独立归属。升级从未把历史同名或原世界认成新示例。
- 故障样本世界 1cc0f3a9，对新包核心单独跑 103 项。原图占用、复制取消、校验失败、迁移 SQL 冲突、迁移取消、切换取消、替换失败均保留原库。重试成功，重开两次不采纳旧候选。逐表对照原图、历史和成员可见区间、草稿、归档、两本账和示例归属。核验五份升级前快照和一份手动备份。手动备份的独立还原副本缺少临时正文，仅对应待选任务和轮次失效。另验十种目录或文件联接 40 项，未越界。

## 原探针与新包重放

两轮都从校验后的目标 ZIP 取得 Core.dll。用同一组原始探针源文件和 r2 编译引用建立隔离的 .NET 10 Checks 宿主，在运行目录装入各自实包核心。模块初始化核对加载路径、版本与 SHA-256，每轮 21 个进程。见[按进程输出](./artifacts/a6-remediation/frozen/Local/main/probe-r3/)和[关闭库复算](./artifacts/a6-remediation/frozen/Local/tools/r3-step-audit.log)。每轮重新生成 seed，锁定与无锁组在本轮共用同一个已关闭的源样本，未改旧夹具时间。

| 实包与样本 | 无锁对照 | 连续带锁两次 → 释放 → 再冷启两次 |
|---|---|---|
| r2 现代，任务 02E701D5 | 失败草稿可见 recover-end | 生成错误空收件，解锁后原文可直读，校验 Corrupt，草稿始终为空 |
| r3 现代，任务 5A3C8763，结果 DFC9304C，流水 A571E7A4 | 收件和草稿可核对 | 两次保留 sent/waiting、流水 sent，释放后 finished/draft，草稿 recover-end。后两次与对照一致 |
| r2 旧试聊 CE77B89A | 草稿为旧版片段 | 索引已变空 draft，原帧仍在，解锁并重开无法恢复 |
| r3 旧试聊 79EB8029 | 正确保留旧版片段 | 两次磁盘 running，解除占用重启写入旧版片段，然后清理分片。后两次索引与对照一致 |

现代 seed 在首帧已刷盘、未取得计量时按预期退出 71。各轮从 seed 起仅一次内存 POST、一条用户输入。原探针初始预留均为 ¥0.004662，另一组双账专项为本地 ¥0.01325 和内存在线 ¥0.004674，均按各自原报价核对。r3 两条现代路径的 recover-end 正文摘要一致，为 `05fc403816821700eeab739a155851a26415ec74ee5c87ef5ca379ab856f2e9f`，收件记录摘要为 `1e84d030be3ec53ca7f996fa953250b575154b157ffa3b33bd72f00696383ff9`。旧路径零模型任务，起始时间、原流水及待核状态不变。原始索引、分片、报价和逐轮标识的完整摘要见专项日志。

总控 Cold 的“during-lock”行在独占期间读取。该行之后的 JSON 在释放句柄后查询，所以可以同时看到正文 Available、任务 sent 和等待中的空显示。此时尚未再次执行启动恢复。另用 Kimi 原探针确认同进程解锁即可读到原帧，下一次正常启动的业务结果由 Cold 和双账冷启专项验证。r2 该探针预期失败，r3 成功。撤权与再披露、共享图片及未登记备份文件两项探针在两包均通过，未扩大此类样本的证明范围。

## 候选身份与冻结边界

| 项目 | 本次实物 |
|---|---|
| 版本和目录 | 0.1.0-alpha.6，迁移 22。默认 Release 为 DreamFlow.Alpha6，Debug 为 DreamFlow.Dev.Alpha6。DREAMFLOW_DATA 优先 |
| [r3 内部 ZIP](./artifacts/a6-remediation/frozen/Package/DreamFlow-0.1.0-alpha.6-win-x64.zip) | 99,769,691 字节。SHA-256 `dfebb05365d9e25fc3e20aa903986ce56b417e0b9e947117ee956e28acd2f93b` |
| 包内 Core.dll | 1,662,976 字节。SHA-256 `c210580c1cf60ea79d33430c0fa67e6ee9e1a228b7040314501fa8edf8bb37f5` |
| 解压内容 | 441 文件，278,592,810 字节，其中 Web 8 文件。完整名单见 [Package](./artifacts/a6-remediation/frozen/Package/) |
| [清单](./artifacts/a6-remediation/frozen/Manifests/) | 工程输入、可共享副本、本机证据、相对 HEAD 完整修改、相对 r2 增量和实包分开校验。总清单自身的摘要在交接消息中提供 |

修改前旧版 `Recheck.py --live` 通过，r2 总清单 SHA-256 `0cd9f799d73a955ee66631d0b0860146cc29ce9e2e97a044563def1b32cf7f49`。r2 ZIP 为 `dbff3ffbeb38a04d4746b33b459255f301977cd05cfad1a428b46868dc6e40d2`，其 Core.dll 为 `05e96b1487fbe93df0add1949f69880d9658547a5ce25bef64f479162e59ecff`。改动后只读回查旧冻结树。r3 在原 29 修改、14 新文件基础上，相对 HEAD 为 32 修改、20 新文件，相对 r2 为 8 修改、6 新增。仅改动 3 个产品源码文件，新增 5 个测试文件，修改测试入口与说明。未更改 Web、桌面走查或迁移。

## 交回总控的结论与保留事项

- **开发侧自验通过**　KIMI-V01-001 与 CR-V01-002 均有整改前失败、无锁对照、整改后专项、完整回归及实包重放。OBS-V01-001 两轮新库未复现，继续观察。四份包清单逐字节一致，运行后未在程序目录留下数据。原始日志、合成库、截图及专用工具只放本机隔离目录。
- **存量保护**　两条改动都防止新的误写。历史错误空收件与合法空结果、主动清空、到期或迟到残片不能单靠空摘要区分。未回填历史、绕过正文校验或改账。若有疑似个案，先停止继续写入，完全退出并原样保全整个库及临时索引、原帧、收件和账本，限制本机访问。普通应用备份不含全部临时证据。应由总控单列授权后在关闭副本上判断，不能保证可恢复。超过原期限、文件已被删除或实际损坏时不保证有可用前缀。
- **费用与授权**　使用独立合成库、虚构凭据、本地模拟及进程内 HTTP。真实模型投递、探测、付费重试均为 0 次，预算及新增实际费用均为 ¥0。未读取个人库、真实凭据或历史费用专库。历史 ¥0.00722000 和 ¥0.00622200 待核原样保留。供应商计费、模型表现、断电、长时共存、其他机器与大库表现未验证。
- **决策边界**　未暂存、提交、推送、打标签、对外送审或发布。未启动 v0.2。两个缺陷仍待总控独立验收，观察项保留，DF-021、DF-026、DF-130 的总控裁决未代办。
