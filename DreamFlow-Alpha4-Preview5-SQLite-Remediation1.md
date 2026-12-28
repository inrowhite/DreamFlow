# DreamFlow · alpha.4-preview.5 第一批第一轮整改

2026-12-28 · 办公端 Windows x64 · 开发侧自验 · 待总控独立复验

版本保持 0.1.0-alpha.4-preview.5，迁移仍为 16。[第一批开发自验](./DreamFlow-Alpha4-Preview5-SQLite-Verification.md)原文保留。首次受审包的 1531 项 Checks、273 项 SQLite 专项、559 项完整桌面及兼容检查均通过，未识别总控另外发现的三种故障。总控裁决为暂缓放行。本轮只处理 CR-A4P5-B1-001、002、003 及相关回归，不替总控关闭缺陷。

## 1. 受审起点与证据

- main 的 HEAD 与本地 origin/main 都是 `73cd678f69bccc3255c1bdf3c415a6da4bf51d41`。暂存区空。先对照原 review.csv 与 project.csv 验证 22 份已跟踪改动、5 份新增和全部 226 项工程文件。取本机工作区原始字节，包括原新增文件。保留 snapshot 和 before.zip，归档 SHA-256 为 `37E11BCF64CE107F7012E0EE86CBE4CC3CA58BBCD25EBD2D69C10945DB1A220E`。
- [总控报告](./artifacts/p5-qa-0bb22846/Review.md)及[正式任务书](./artifacts/office-receive-73cd678/Preview5-Batch1-R1.md)均已核对。原受审清单 SHA-256 为 `0BB228466642CB2F3B3A550DCC9C4563C38097CE6A2F553975A738F2A87E15D1`。原 ZIP SHA-256 为 `F3F135FF7C71932F82B755320601A95FA65939A9C9FCF5DFE36C68ABFAEFFDD2`。两个原目录只读保留。
- 以下路径相对 [artifacts/p5-b1-r1](./artifacts/p5-b1-r1/)。复现使用原候选 Core.dll，SHA-256 为 `1A55E563D76E0357B9529C3AEEF994BE036890CC55067FA7F34CB2E9C203832E`。先运行原 Probe、Proof 的两组私聊和一组设置页试聊，再用新增 Checks 装入原包核心。新检查旧版五次均报错，见 red-up-both、red-down-both、red-up-read、red-remove、red-agent 各 .log，均为 -532462766。前三项覆盖少算、多算及清理冲突，后两项覆盖删除阻断、试聊永久草稿。
- 另一独立副本按原样复制三份探针源文件，接入本轮 Core 源码重新编译，无需改变首份凭据已可读的同步点。两轮各三个命令均退出 0，只表示已采样。目录分别为 before-dfff10a0fd5346d2bb88e478e061e1a7 和 after-8c22ed072012472e8a6b305b1ee879ef。每组 cores.txt 列出实际加载位置和哈希。新探针核心在 probes/{Probe,Proof}/bin/Debug/net10.0/Core.dll，SHA-256 为 `4379E167CD882037C57BF064133360BF328552DF194AB28EED7B3A5E534B9199`。逐项核对 initial.log、extra.log、gateway.log。before-audit.log 与 after-audit.log 各覆盖 18 个合成库，全部完整性、外键通过，每库一个任务、一条对应流水、一次传输。
- 仅使用本地合成资料、模拟器和阻止真实出网的内存 HTTP。下文单价和金额只来自合成账本。没有真实服务验证，不推断供应商是否会发送多份计量。无个人库、真实凭据或预算操作，历史第七笔 ¥0.00722000 待核对预留不变。

## 2. CR-A4P5-B1-001 · P1 · 累计计量修正

原协议读取允许多段有效用量。此前每段均尝试替换同一份文件，Windows 共享读可阻止替换。旧文件始终可验，Final=false 只限制正文成功。若数据库也写不进，启动会把早先的累计值确定结算。只占文件时，清理冲突可中断最终回调，或解锁后误判为新冲突。

| 原探针输入 | 原包两次冷启动后 | 本轮两次冷启动后 |
|---|---|---|
| 36/1 → 36/6，双锁，两轮 | 均结算 36/1、¥0.00015625，未标核对 | 均为 36/6、¥0.0009375，普通回复提交一次 |
| 36/9 → 36/6，双锁 | 36/9、¥0.00140625，未标核对 | 36/6、¥0.0009375，提交一次 |
| 36/6 → 36/6，双锁 | 同值，正文草稿 | 同值只结算一次，完整正文按授权提交 |
| 仅共享读阻止替换、仅独占 | 新账已结算，前者停在候选，解锁重启均误标核对 | 新账 36/6，始终只有两条消息、核对标记为否 |
| 正常、仅占 SQLite，含向下修正 | 36/6、¥0.0009375 | 沿用同一价格，结果一致 |
| 仅 36/1 后断流 | 36/1、草稿 | 36/1、¥0.00015625，草稿，双锁扩展用例也通过 |

### 判定与协议

实施前的判定表在 Decision.md。只在内存标记、在旧文件上再试、取最大值或累加都无法保证向下修正与锁内退出安全。判定如下。

| 可用证据 | 正文 | 计量、收件及恢复动作 |
|---|---|---|
| 在线流仍可能继续，首值已落盘 | 只能证明已写前缀 | 格式 2 暂定。若重启仍无终态和数据库收件，保留文件，pending 并保留原预留，明确提示核对 |
| 正常结束、单份有效计量后断流、停止或追加故障 | 完整成功才有采用资格，停止、断流和写失败只保留可信片段 | 同值去重，增减取最后有效累计值。停止接收后独立发布格式 3，再尝试数据库收件 |
| 整包和本地固定单值模拟 | 前缀不能作成功正文 | 格式 4 可在正文还未完成时证明单值。即使后续中断仍可结算 |
| 从未收到计量 | 按原业务规则判定 | 未知保留 pending 和预留，不估算、不补零 |
| 数据库已有收件，首份文件迟到或无法清理 | 按数据库收件、版本和权限继续 | 独立核对任务及摘要。已证实为旧副本的可以清理，不重算、不阻断完成回调 |
| 错库、错任务、损坏、真实冲突或人工核对 | 不从异常文件采纳 | 保留原数据和异常证据，启动逐笔隔离，不覆盖历史流水 |

[执行器](./Core/ModelCallExecutor.cs)与[凭据](./Core/ReceiptJournal.cs)把可变流的首份 `{task}.json` 在首次发布前就标成暂定。读到修正值不依赖替换首份文件。流终止后用独立的 `.json.seal` 保存实际状态、最后用量、正文摘要及首份摘要。文件分别独占创建 .new、刷盘、原子改名。新 [CallReceipt](./Core/ModelRequests.cs) 仅在需要时序列化 FirstProof。数据库收件和终态文件均能识别同一首份凭据。原有库、账本、任务、报价、流水、尝试、结果和来源绑定继续生效。只有摘要相同且内容校验通过才能把不同的暂定值视作已取代的旧副本。未新增正文、提示、供应商原始响应或密钥副本。

只留下首值的两种历史可能完全相同。其一是进程未收到第二个值，其二是已在内存收到修正、未能持久化就退出。因此不把暂定值当成最终值。kill-early 在首份与数据库均锁定且终态尚未产生时杀专用子进程。no-seal 阻止终态写入并耗尽数据库补写。两者均保留预留和提示。kill-both 在终态已落盘、补写耗尽而锁尚未释放时杀进程，两次冷启均为 36/6、一次结算、一条人物回复。另有真实 EF 提交后丢确认、已清理首份迟到重现的断言。原有 2 秒数据库超时、退出写锁退避 100 毫秒及全程共补一次的策略不变。

## 3. CR-A4P5-B1-002 · P2 · 文件丢失阻断收件

整包 36/6，首份文件可读后仅删除该文件，数据库可写。原包两轮均在 Save 抛 InvalidDataException，跳过 Record，冷启仅一条用户消息、pending、计量空。本轮两轮均为 finished/applied、两条消息、36/6、¥0.0009375，一次传输、无核对误报。

- 不见原文件时按新建尝试，不假定仍可替换。首次创建失败、暂时不可读、只读及内容变化都不阻断独立核对原账并写数据库。只清理本次创建的临时文件。异物或损坏内容保留现场，已提交的业务完成通知不依赖辅助清理。
- 正式回归包括仅删除、只读、共享读、独占、目录不可创建、外来有效文件及损坏内容。后两组核对原始字节仍在，异常进入核对。双介质均不可写时执行器报告失败，重启保留待核对及原预留。完整 Checks 继续覆盖正文已损坏、撤权、旧候选、重生成显式采纳、人工核对、候选过期、双账及跨日原价等。

## 4. CR-A4P5-B1-003 · P2 · 设置页 Agent 试聊

[ModelGateway](./Core/ModelGateway.cs) 原先会把尚在 sent 的临时读数持久化为终态 draft，导致下一轮启动跳过。两份旧样本在第二、三次冷启时均已 finished/candidate、settled，视图仍为结果不明、用量空。

**服务层**　未完成时仅返回临时草稿和解除占用提示，原入口、开始时间与任务号不写回。解锁后按同一任务、来源、账本、Agent、服务配置、用途、当前权限、正文完整性和输出契约复核。只对旧版特征精确相符的未知草稿额外核对已有正文、成功候选、非空计量和已结算用量，其他终态草稿不提升。旧授权不能重用。无占用对照首次即恢复。占用样本首次账本 sent、保留原预留，解锁后二次启动 completed/成功、正文 10 字符、86/7、¥0.001186。恢复增加零传输。

- 原探针在子进程正常 Dispose。第二次启动恢复成功后正常退出清理完成副本，第三次启动视图为空，已结算流水仍在。原包误写的 draft 则一直残留。
- 新增 Checks 另模拟不执行完成清理的异常退出。第二、三次启动均 completed。随后正常完全退出，核对临时入口及分片清理。配置失效、正文损坏、真正取消不提升，超过 24 小时不恢复。取消时已知用量仍只结算一次。角色详情人物试聊另跑原专项。

**实际桌面**　AgentHost.ps1 仅在隔离 GUI 副本增加专用样本生成和自动点击、截屏、退出步骤。AgentUI.ps1 使用独立工程 Debug 核心、真实本机服务、WinForms、WebView2 和原设置页。按设置 → Agent 与试聊走查。宿主 96 DPI，缩放 1。锁定时显示“收件暂时无法核对，请解除占用并完全退出后重启核对，勿重复发送。”解锁后显示“已完成模拟”、原文、已结算、输入 86 与输出 7。异常重开仍完成，正常退出后空白。将旧包探针实际写成 draft 的 sqlite-locked 合成库复制到新目录，页面同样成功恢复。各库 calls 长度保持 1。截图在 ui-57f43f6cdfde4855852089483806a892/，依次见 locked、abnormal、completed、cleared、legacy。宿主原始日志按代码页 936 保存，另存 ui-utf8.log。该观察器未加入产品或候选包。

## 5. 兼容、故障边界与回退

- 旧版无 FirstProof 的收件沿用原 JSON。格式 1 原有摘要算法和字段顺序保留。格式 2 暂定首值与格式 3 终态文件各最多 4096 字节，缺失首份可单独校验有绑定的终态。两者均在时必须互相对应。格式 4 处理固定单值。半写 .new 在独占启动时清理，不作计量证据。未决的暂定文件不随正文过期或试聊退出清理。已确认的副本按任务逐笔清理，被占用时下次再试。
- Legacy.ps1 使用原 ZIP 核心创建三份旧格式未结库，并在同步点真实终止专用进程。新核心各恢复两次。模拟 86/7 仅首份时为 draft、¥0.001186，完整终态为 applied、¥0.001186。旧在线首份没有终态且数据库仍 sent 时无法排除修正，保留 pending、空用量、空金额及用户消息，禁止套用旧值。均为一次传输。见 legacy.log。已结算或已人工核对的原账不重算。旧版已产生且无佐证的错误历史金额无法通过新协议自动判定或修复。
- 控制点在本机传输层交付有效用量之后。强退先于任何持久化、暂定值之后没有可信终值、正文损坏及两种存储同时失败均有恢复上限。无法确认计量时保留预留，不能承诺找回精确值。备份仍不带 Receipts 或 Temp，整库恢复或换机前须先在原库完成核对。校验摘要用于检测错配与损坏，无防同权限恶意改写承诺。
- 旧版试聊误写草稿须满足特定状态、结果不明、空用量和原提示，并有同任务完整证据。记录缺失或冲突时不猜测。已过期或正常退出清理的完成副本不重建。配置失效或正文损坏时底层请求可为成功且已计费，设置页仍为草稿并显示具体原因。
- 回退先完全退出，整体保留本轮专用目录，包括数据库、WAL、Receipts 和未核对记录。旧程序只用独立旧版目录。原程序与本轮版本号相同，务必按 ZIP 摘要区分。不能把新格式未结库交旧程序处理，不能用旧备份消除费用。源码对照可将 before.zip 解压到另一新目录，不覆盖当前工作区。没有新迁移，不需要结构降级。

## 6. 工程与桌面验证

Windows 10.0.26100 x64，PowerShell 7.7.0，Git 2.45.2.windows.1，.NET SDK 10.0.405，Node 24.16.0，npm 11.13.0。全新 final 副本逐文件复制原始工作区，受审及新增文件均在。调试核心 final/Checks/bin/Debug/net10.0/Core.dll 与实际设置页所用核心 SHA-256 均为 `E980F81F8CED78CE1DE182113F136F5FBD8A16BBF064C50AA71C755C22C00908`。

| 项目 | 开发侧实测及证据 |
|---|---|
| 新增专项 | [Checks 入口](./Checks/Program.cs)、[私聊与凭据](./Checks/SqliteRevisionChecks.cs)、[设置页服务](./Checks/AgentReceiptChecks.cs)。26 个场景共 285 项，退出 0，见 receipt-r1.log。阶段版 green1.log 为 246 项，后补已结副本清理、首值未确认提示和首值锁内强退等 39 条断言。new-*.log 保留定向重跑。原断言未删改 |
| 原专项 | 两次独立执行 SQLite 各 273。models 138，executor 64，journal-concurrency 42，online-chat 70，character-trial 51，revisions 51，chat 100，tp01 68，a31 197，schema 61，creation 121。均退出 0，见同名 .log、sqlite-first.log 及 exits.txt |
| 工程 | npm 离线安装 103 个包，Node 107/107，Web 类型检查与构建成功，保留原有大块提示。NuGet 离线缓存锁定还原，本次关闭联网审计。.NET Debug 构建 0 警告、0 错误。均退出 0，见 ci、node、web、restore、build 日志 |
| 原二进制兼容 | preview.3 原版 Core.dll 的 SHA-256 `22A3E41D7F72C05EC2C1938227B0BD2AD8F146D7F2684F2768558D6278BEEBFA` 与 Preview3Checks 固定值相符。54/54，退出 0，见 compat.log |
| 宿主与桌面 | Debug 默认 DreamFlow.Dev.Alpha4Preview5 及显式覆盖均验证独占租约、数据库和 Browser。私聊 182 和完整 559 均退出 0，宿主 96 DPI、Web 1，各宿主脚本异常及未处理拒绝均为 0。见 startup-Debug、desktop-chat-smoke、desktop-smoke 日志及 debug.chat-*.png。屏幕为 96 和 144 DPI，未实测原生 120 DPI，未改系统设置 |

**保留的首次失败**　五个旧版定向失败见第 1 节。设置页隔离宿主首次编译完成后，外层命令在 gui 下查找上层日志失败，未运行界面。回到证据目录后首次生成样本时，额外强退测试改变了注入匹配行，测试副本拒绝 ui-seed 参数，见 ui1.log。修正 AgentHost.ps1 的测试副本定位，仅重新编译独立样本生成器。ui2.log 退出 0，原始输出按 936 解码详见 ui-utf8.log。无产品注入接口，未放宽断言。

**全量与原断言核对**　完整 Checks 1816/1816，退出 0。将本轮单独运行的 285 个通过项与全量中新增区段逐条对齐，再将剩下的 1531 项与原开发日志按序比对，均无差异。原 SQLite、原二进制兼容、私聊与完整桌面四套日志也分别与原结果逐项同序。见 all.log 和 compare.log。

### 验证命令与复现入口

以下以仓库根目录启动 PowerShell 7。旧包原探针及本轮重编探针每次都使用新生成的隔离目录。每轮退出码 0 只表明采样完成。用 ProfileAudit.ps1 复查两组独立库时同时检查任务、流水内容和试聊视图。原探针使用原包，重编副本使用本轮源码。原版断言故意失败，独立运行时请预期非零退出。

```powershell
Set-Location .\artifacts\p5-b1-r1
./Replay.ps1 before
./Replay.ps1 after
foreach ($run in Get-Content replays.txt) { ./ProfileAudit.ps1 $run }
dotnet red/Checks.dll --receipt-r1 up-both
dotnet red/Checks.dll --receipt-r1 down-both
dotnet red/Checks.dll --receipt-r1 up-read
dotnet red/Checks.dll --receipt-r1 remove
dotnet red/Checks.dll --receipt-r1 agent
```

### 解压版桌面

unpacked 中的私聊 182/182、完整桌面 559/559，均退出 0。两轮共 7 次宿主均为 96 DPI、Web 1，无脚本异常或未处理拒绝。重开、最后输入、试聊与费用流程通过。压缩前及解压后完整桌面均通过首次失败的两个检查，未改变首轮失败记录。两轮结束后所有原始文件摘要仍相符。见 unpacked-chat.log、unpacked-smoke.log 和 release-check.log。Compare.ps1 -Packaged 逐条核对原 1531、新增 285、兼容、两套 SQLite、调试与解压版私聊和完整桌面以及压缩前桌面，均同序一致，见 compare-release.log。

## 8. 增量与交接结论

- [本轮增量](./artifacts/p5-b1-r1/increment.csv)按整改前原始字节比较，9 改、3 新。调整 Core 下 ReceiptJournal、ModelCallExecutor、ModelGateway、ModelRequests，Checks/Program.cs 及开发计划、技术设计、README、portable。新增 Checks/SqliteRevisionChecks.cs、Checks/AgentReceiptChecks.cs 和本报告。没有更改迁移、业务定价、重生成规则或权限边界。
- [相对 HEAD 清单](./artifacts/p5-b1-r1/review.csv)共 32 项，24 改、8 份未跟踪。[完整项目清单](./artifacts/p5-b1-r1/project.csv)共 229 项，含工作区和 final 副本的双摘要。原 27 项全部保留，原报告未改。打包后只增补本报告及开发计划末尾交接。原开发证据 120 项、总控审计 29 项及受审快照按原摘要复核。相关入口见 [证据索引](./artifacts/p5-b1-r1/Evidence.md)。
- **建议把本候选送总控独立复验，维持暂缓放行。** 三项反例开发侧均已复现并通过定向与打包后验证。建议复验优先核对双锁下向下修正、终态发布前强退、文件冲突留存、真实旧草稿及两种退出模式，再观察首轮出现的两次桌面失败。没有需要变更原费用规则、核心架构、兼容政策或隐私边界的分歧。
- 未验证真实服务、多计量出现概率、物理断电、原生 120 DPI、家用端、长时运行及复杂长断连。既有 DF-022、DF-025、DF-130、完整 TP-01、C-03 及其他跨阶段事项状态不变。未提交、未推送、未打标签、未发布。仅交接第一批第一轮，等待总控复验。

### 同包核心与总控反例

- 两套核心专项均由 Core2.ps1 在包外独立运行。包内核心与 same-core 运行时哈希一致。原 SQLite 273/273，第一轮专项 285/285，均退出 0。上调、下调及移除首份凭据在两次冷启后均为 finished/applied、settled、36/6、¥0.0009375、两条消息、无核对标记、一次传输。没有终态可证明时保留原预留并提示核对，pending 与冲突隔离标记是两个不同的状态。Agent 占用后解锁在保留临时副本的第二、三次冷启动均为 completed/成功、86/7。失效与损坏对照中 Outcome 保留底层收件结果，State 为 draft，设置页按 State 与 Notice 显示草稿及原因。
- 再用 ZipProbes.ps1 将原探针的重编副本与包内核心组合，运行目录 zip-probes-8cbe973db12a4563947676369ac9337e。三个命令均退出 0。见目录内 cores.txt、initial.log、extra.log 和 gateway.log。在排除核心摘要行后，与本轮工程探针依次逐行相符 43、57、16 行。另用 ProfileAudit.ps1 只读检查，18 行合成库审计记录同序一致。见 audit.log 与上层 zip-probes.log。
- Recheck.ps1 又在 retest-ad3b152140e84229a55502465c8e0083 独立解压，校验 441 项。新 runner 从这份解压目录复制 Core.dll，逐次核对实际加载路径及摘要。上调双锁 13、下调双锁 13、删除 13、试聊 8，四组均退出 0，见 recheck.log。以上重跑不重复计入工程总数。

总控可在项目根目录使用以下入口。运行前按 [Evidence.md](./artifacts/p5-b1-r1/Evidence.md) 核对摘要。每次 Recheck 新建目录，既有样本和解压版不被覆盖。无参数即上述四组快速核验。完整复验用下列命令。

```powershell
Set-Location .\artifacts\p5-b1-r1
./Recheck.ps1 -Full -Desktop
```

完整工程的等价命令如下。需重建时先另复制源码，不要覆盖 final 或已保存的首轮日志。首次只构建 Checks，先复现原包反例。专项验证与全量验证均在合成临时库中执行。工程副本、日志和打包目录相互分开，不需要环境密钥。

```powershell
Set-Location .\final
dotnet restore Checks --locked-mode -p:NuGetAudit=false -m:1
dotnet build Checks --no-restore -m:1 -p:UseSharedCompilation=false
dotnet run --project Checks --no-build -- --receipt-r1
foreach ($suite in 'models','executor','journal-concurrency','online-chat','character-trial','revisions','chat','tp01','a31','schema','creation','sqlite-receipts') {
    dotnet run --project Checks --no-build -- "--$suite"
    if ($LASTEXITCODE) { throw $suite }
}
npm.cmd --prefix Web ci --offline --no-audit --no-fund
node --test Web/tests/*.test.mjs
npm.cmd --prefix Web run build
dotnet restore --locked-mode -p:NuGetAudit=false -m:1
dotnet build --no-restore -m:1 -p:UseSharedCompilation=false
dotnet run --project Checks --no-build -- --preview3-compat "../../a4p23/final/DreamFlow-0.1.0-alpha.4-preview.3-win-x64/Core.dll"
dotnet run --project Checks --no-build
dotnet run --project Desktop --no-build -- --chat-smoke
dotnet run --project Desktop --no-build -- --smoke
```

Desktop.ps1 使用 Debug 目录隔离探针并运行两套桌面测试。AgentHost.ps1 在新目录构建观察器，AgentUI.ps1 分别运行五个真实设置页场景。Legacy.ps1 的旧核心与新核心加载路径及样本生成步骤保留在脚本中。Finalize.ps1 等待工程检查成功，Compare.ps1 复核通过项，Candidate.ps1 调用 final/package.ps1 并执行 VerifyPackage.ps1。Startup.ps1 会拒绝任何已有的默认资料目录。既有输出目录及日志应保留，独立解压使用专门的 Recheck.ps1。

## 7. 打包与同包复验

### 首次失败及重新构建

1. 首次在 final 调用仓库原版 package.ps1，发布到 final/artifacts/10b296dae6b4441ea66095a50a9c36ff。第 108 个通过项之后，online multiline after shrinking again 失败，原脚本退出 1，未生成 ZIP。首帧 Web 为 704×441，尚无估价。末帧宿主为 1366×795，Web 为 1350×756，估价已出现，尺寸与取样开始的客户区不符。详见该目录的 smoke.log、smoke-errors.log 以及 package.log 和 finalize-errors.log。两项预先排队的包内验证因打包失败中止，未加载任何包内核心。
2. RepeatStage.ps1 对同一份发布程序再次运行原 --smoke，独立记录该进程的原生窗口尺寸。上述预览项通过，累计 324 项后在 unsaved outfit text and images remain editable 失败，退出 1。此处同时检查未保存名称、描述和三张图片，未细分具体哪一项。见 repeat-stage.log、repeat-stage-errors.log、repeat-bounds.log。两次均无脚本异常，未确定根因，作为桌面稳定性风险保留。
3. PrepareRepack.ps1 在新的 pack2 目录按 pack2-input.csv 再核对 229 项文件，离线 npm ci 及锁定还原后由 Finalize2.ps1、Repackage.ps1 调用原版 package.ps1。未改产品、冒烟脚本、断言或等待时限。两份发布目录各 441 个文件，437 个逐字节一致，差异为 Core.dll、DreamFlow.dll 及各自的 PDB，见 stage-comparison.csv。以下数据只针对 pack2 的新候选。

### 候选标识与隔离

| 核验项 | 结果 |
|---|---|
| [新 ZIP](./artifacts/p5-b1-r1/pack2/artifacts/DreamFlow-0.1.0-alpha.4-preview.5-win-x64.zip) | 99,669,555 字节，SHA-256 `EC39CA447E42DD788A280BB6D479F52001171A9E4E1E35EE30729CFCD7D74E58` |
| DreamFlow.exe | 0.1.0-alpha.4-preview.5，SHA-256 `B25E25FD7224BD838C9A2B909D685C91EB3472E3D8F36E001FFA99A39FABF4C9` |
| 包内 Core.dll | SHA-256 `C164BCE9E6B695C63CB96396746CE49E2E3DED520A2A3A95A0742D91E036DD91`。独立运行器在 same-core/Checks.dll，实际装载 same-core/Core.dll，见 package-r1.log 首行 |
| 压缩前与解压 | 原版脚本 559/559，退出 0。5 次宿主均为 96 DPI、Web 1、脚本异常和未处理拒绝均为 0。独立解压到 unpacked，441 项文件与发布目录逐字节一致。对照原始启动脚本与便携说明，排查测试程序、数据库、日志、凭据目录、脚本源码和内部样本混入。详见 package2.log、stage-smoke.log、package-files.csv |
| 启动 | Release 直接启动和 Start-Preview.cmd 重开均落在 DreamFlow.Alpha4Preview5。显式 DREAMFLOW_DATA 分别指向各自独立测试目录。四次均验证独占租约、Database、Browser。默认目录仅在确认不存在后创建，专用进程退出后转存到测试临时目录。详见 startup-Release.log。Debug 与 Release 默认路径互相独立 |

安装依赖及打包复现应另建新目录，按 pack2-input.csv 保留目录结构复制每个文件并逐项校验，不能直接覆盖现有候选。PowerShell 7 在新的工程副本中执行以下命令。默认资料目录隔离探针与 --smoke 各自单独运行。

```powershell
$env:NuGetAudit = 'false'
$env:DREAMFLOW_DATA = [IO.Directory]::CreateTempSubdirectory('DreamFlow-R1-').FullName
$env:DREAMFLOW_PREVIEW = $null
$env:DREAMFLOW_SMOKE_DPI = $null
npm.cmd --prefix Web ci --offline --no-audit --no-fund
if ($LASTEXITCODE) { throw 'npm ci' }
dotnet restore --locked-mode -p:NuGetAudit=false -m:1
if ($LASTEXITCODE) { throw 'restore' }
./package.ps1
```
