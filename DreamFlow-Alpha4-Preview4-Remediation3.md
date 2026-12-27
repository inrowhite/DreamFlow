# DreamFlow v0.1.0-alpha.4-preview.4 第三轮整改与回归

2026-12-26 · 家用端 Windows x64 · CR-A4P4-004（P2）· 开发侧交接，待总控复验

## 1. 工程基线与证据

- 正式工程 `E:\Code\DreamFlow`，分支 `main`，HEAD `9329213d49fb7d36da1b2e9344abcf536c1011b4`。HEAD 是 HOME 修补基线。preview.4 主体与历轮整改仍在工作区。开工时 45 个已跟踪文件修改、14 个新增，暂存为空。与第二轮清单比较 216 项，变更、新增、缺失都是 0。
- 开工综合 SHA-256 为 `D071EECE2DE803C5D4EF758B40EEFBB4F2246D87684FDFD3899312DD060203C1`。清单按仓库相对路径 Ordinal 排序，每行 SHA-256、两个空格和路径，用 LF 连接，末尾无换行。最终清单包含本报告，故其摘要单列在交接输出和 final-check.log，避免自引用。
- 总控材料在 `artifacts/p4-qa-d071eece/`。依据 Review.md、JournalProbe2.cs.txt、journal-read2.log、SinglePageProbeV2.cs.txt、isolated-hook.diff、single-page.log 和首跑 run-1 系列、receipt.log。复核了原 checks、审计、series 与 series-b。保留 preliminary 及早期诊断，不计为最终结果。轮询反例取自 `artifacts/p4-qa-67faa6c9/poll.test.mjs`。
- 下文没有前缀的日志均相对 `E:\Code\DreamFlow\artifacts\p4-remediation-3\`。baseline.log、before-manifest-sha256.txt、history.log 记录开工核对。历史材料见[主体](./DreamFlow-Alpha4-Preview4-Verification.md)、[第一轮](./DreamFlow-Alpha4-Preview4-Remediation.md)、[第二轮](./DreamFlow-Alpha4-Preview4-Remediation2.md)，原始文件及三个历史包均保留。
- 只使用合成数据、临时库、本地模拟、内存 HTTP 和回环服务。没有接入个人库、读取真实凭据、请求供应商或产生真实费用。第七笔真实调用仍保留原先的未知用量及待核对状态。

## 2. 根因及证据边界

正式聊天页经 `PrivateChat.Page → Progress → CallStore.Read → Inspect → CallJournal.Read` 打开临时正文。试聊的 `CharacterTrials.Page → Part` 也会走同一读取实现。Windows 下 File.OpenRead 只共享读，重叠的写请求需要写访问并指定 FileShare.None。读句柄尚未关闭时，写者打开同一路径就会得到 IOException，HRESULT 为 `0x80070020`。即使只有一次正常刷新也足以触发。

`ModelCallExecutor.Generate → Save → CallJournal.Append` 捕获 I/O 故障后停止推进，按最后确认的字符数截取前缀，将失败收件交给 Record、Account 和 Complete。发生在流中且尚未收到用量时，任务为 draft，页面显示 failed，流水 pending。此时继续保护原正式回复，不能拿内存中未确认正文生成候选。真实存储故障必须继续经过这条保护路径。

总控首次桌面在 48 项通过后停在 `candidate leaves current response in place`。四条正式消息、一次重生成、没有新修订，任务 finished/draft，失败收件 SavedChars=3，用量缺失，模拟待核对，在线 0。现场能确认正文追加失败，但未留下该次异常的 HRESULT。后续实验单独证明存在内部竞争，无法反推首次失败的唯一原因。

## 3. 旧版本反例

先复验再修改产品。第二轮 ZIP 中实际加载的 Core.dll 为 `8652B42750473A7132C4FCDCF8FE07AC57B418649555EFE92EEA1C48AE18BCE0`。red-dll-identity.log 与 red-dll.log 同时标识程序集。原始单页探针在当时同源的独立编译副本中，仅在真实 File.OpenRead 之后控制时序，保持 240 ms，不注入 I/O 失败、不改账本。差异见 red-page-hook.diff 和 red-page-identity.log。

| 旧程序集轮次 | 读者 | Read 次数 | Append HRESULT | 任务 / 页面 | SavedChars | 模拟账 |
|---|---:|---:|---|---|---:|---|
| 1 | 0 | 0 | 无 | candidate / candidate | 空 | settled |
| 2 | 1 | 2768 | 0x80070020 | draft / failed | 9 | pending |
| 3 | 2 | 4100 | 0x80070020 | draft / failed | 9 | pending |
| 4 | 1 | 3479 | 0x80070020 | draft / failed | 9 | pending |
| 5 | 2 | 1183 | 0x80070020 | draft / failed | 3 | pending |
| 6 | 0 | 0 | 无 | candidate / candidate | 空 | settled |

单页四轮的详细结果见第 5 节。两组每轮均保留原回复，任务数均为 2（原回复和重生成各一），在线流水 0。旧版进程退出码虽为 0，实际分别有 4/6、2/4 轮失败。Read 次数是含暂不可读返回的调用次数。SavedChars 仅在写入失败时使用，正常成功时为空。

## 4. 改动和安全边界

1. [CallJournal](./Core/CallJournal.cs) 用进程级路径表覆盖所有服务实例。Path.GetFullPath 后按 OrdinalIgnoreCase 匹配，文件名由资料目录和任务 ID 确定。每个路径一个 ReaderWriterLockSlim。表锁只保护登记、引用计数和最后释放，等待者取得文件锁前已计入引用，不会同时生成两把有效锁。流先关闭，再释放读写锁，异常也会回收引用。不同路径的 I/O 可并行。
2. 读者可并行，写入或清理已持锁或排队时读者立即得到 Unavailable，不等待写锁，也不把锁竞争判为损坏。写者只等当前同步文件操作，5 秒仍取不到锁时在打开文件前按 I/O 故障处理。锁内不访问数据库、不等待传输、不执行回调或通知。写锁释放后才进行收件、记账和业务处理。没有延长 SQLite 超时或取消一致性事务。
3. 保留独占写、16 字节任务标识、4 字节小端字节数、UTF-8 分片和 Flush(true)。首帧 CreateNew，续帧仅打开已有文件并定位末尾，避免清理后用迟到的续帧重建文件。没有重试已开始的写入。读取仍检查任务、期限、完整帧、字符上限和收件摘要。失败按最后确认的完整帧和摘要恢复。旧分片、数据库版本 16 和账本协议保持兼容。
4. 过期删除在写锁内重查时间。[人物试聊](./Core/CharacterTrials.cs)保留不可读索引的保护范围，结束账本游标后逐项删正文，再短事务作废失效候选。删除异常仍能触发重试。[旧试聊](./Core/ModelGateway.cs)的分片也经同一入口。绝对期限仍以试聊创建时间计算，生成前后检查及退出意图标记不变。取消和退出沿用执行器原流程。
5. [正式并发专项](./Checks/CallJournalConcurrencyChecks.cs)接入 [Checks 入口](./Checks/Program.cs)及全量运行。用信号和独立线程控制真实读句柄，先确认写者排队，再放开读者，最后等待完成。没有跨 await 持有线程关联锁。桌面仅在已有 verify 宿主中暂停本地模拟传输，未对普通用户开放诊断入口。

## 5. 修复前后对照

| 单页顺序 | 读取 / 打开 | 旧版结果、保存、费用 | 修复后结果、字符、费用 | HRESULT 前 → 后 |
|---|---|---|---|---|
| 对照一 | 读取结束再追加 / 1 | candidate、空、settled | candidate、18、settled | 无 → 无 |
| 交错一 | 读中发起追加 / 1 | draft、3、pending | candidate、18、settled | 0x80070020 → 无 |
| 交错二 | 读中发起追加 / 1 | draft、3、pending | candidate、18、settled | 0x80070020 → 无 |
| 对照二 | 读取结束再追加 / 1 | candidate、空、settled | candidate、18、settled | 无 → 无 |

- 对照 red-page.log、final-page.log 和 final-page-hook.diff。两版原始探针 Program.cs 摘要相同。读中放行生产写者，读取线程不等待写者完成。audit-page.log 另用同一时序加断言，见 audit-page/audit.diff。逐字核对完整候选、原回复、摘要、历史版本、唯一重生成、两条结算和零在线账。附加审计首次编译发生局部变量重名，保留 checked-page-build.log，更名后重新建立独立副本。
- 原程序集探针 red-dll.log 与最终源码构建 final-dll.log 使用相同 Program.cs。源码副本 Core.dll 为 `9A0AD02C1F99FED2727EF18B0916C1083D1FC0B2DF372DBBD8A329D7940CDDCD`。六轮读者 0、1、2、1、2、0，读次数 0、5710、7841、6262、9931、0，均为 candidate / settled，追加共享冲突 0。较早的 green-page、green-dll 也保留，最终包另测。

| 内部包程序集对照轮次 | 读者 | 第二轮 → 本轮读取次数 | 第二轮结果 | 本轮结果 | 本轮追加冲突 |
|---|---:|---|---|---|---:|
| 1 | 0 | 0 → 0 | candidate / settled | candidate / settled | 0 |
| 2 | 1 | 2768 → 5413 | draft / pending | candidate / settled | 0 |
| 3 | 2 | 4100 → 8822 | draft / pending | candidate / settled | 0 |
| 4 | 1 | 3479 → 6559 | draft / pending | candidate / settled | 0 |
| 5 | 2 | 1183 → 9889 | draft / pending | candidate / settled | 0 |
| 6 | 0 | 0 → 0 | candidate / settled | candidate / settled | 0 |

新包原探针见 package-dll.log 与 package-dll-identity.log。再用同一实际 DLL 加逐字与账本断言，六轮读取 0、5609、8576、6001、10092、0 次，均为完整 18 字，SavedChars 空，原回复不变，两任务、两笔模拟结算、一条重生成、零在线流水，未观察到超时、资源异常或重复发送。见 package-audit-dll.log、package-audit-dll/audit.diff 和 probe-verification.log。原始与附加审计是两次运行。原始探针按持久任务计数，独立正式测试和桌面另直接计传输次数。

## 6. 生成、恢复和计量

- journal-concurrency.log 的 42 个断言使用生产分片、私聊、试聊和执行器。覆盖无交错、多读者、写中读、并发清理、续帧、末帧、收到未结算时的查询、重复读取、切换会话、一个任务被阻挡时另一个完成、原回复保护、放弃、双采纳及下一条草稿丢回包。三次 300 ms 间隔刷新没有增加请求。四次正式模拟调用只结算四笔。
- 子进程以 FileShare.None 真实独占，另测 Windows 只读文件造成拒绝写入。一项有可靠用量仍结算，一项缺失用量仍 pending。并行任务成功。中途取消、持读取消、退出、两次恢复后五任务五笔，2 settled、3 pending，外发次数不增加。128 次创建和移除后再完成各场景，登记表归零。早期测试夹具误在已有世界时按首次创建方式开第二间会话，保留 journal-concurrency-initial.log。明确选择已有世界后通过，未修改产品选择规则。
- disk-inject.diff 只应用于 disk/ 隔离副本。真实写出长度及 1 字节后抛出模拟磁盘已满的 IOException（0x80070070），另在完整 Flush 后模拟确认失败（0x8007001D）。各测用量已知和未知。两次恢复后正确保留 7 或 8 字符前缀，即使实际文件已可读到 10 或 11 字符也没有采纳、补写或重发。4 项通过，见 disk-fault.log。未实际填满磁盘、破坏权限或物理断电。
- private-chat.log、executor.log、a31.log、revisions.log 和 tp01.log 补充真实进程中断、两次重启、跨账本来源、错误任务和摘要、已保存字符数、成功收件与文件不一致、失效及授权变化等场景。character-trial.log 和 trial-recovery.log 另测绝对期限及迟到响应。模拟在线链只使用内存响应，不能据此推断供应商计费行为。

## 7. 已关闭问题及历史观察

| 编号 | 核对范围 |
|---|---|
| CR-A4P4-001 | 临时恢复 28 项，人物试聊共 51 项，含前者。启动两账恢复、单文件隔离、不可读索引与完整候选保护、.closed、孤立分片后续重试、绝对到期、解锁后清理和不重发。新包外部持锁另见第 10 节。 |
| CR-A4P4-002 | 实际 Vue 组件和桌面覆盖保存响应丢失、版本及后续输入、冲突选择、发送回滚、未知结果只读核对、关闭切换和重开。 |
| CR-A4P4-003 | 原始 poll.test.mjs 四项保留。桌面保留正常保存与保存响应丢失两组交错，核对原窗自动显示、下一条文字和调用数。 |
| S-01～S-04 | 保留 TP 模拟回复和 12/2 用量、二次唤回与原输入、创作冲突比较和 Ctrl+S 后刷新、复制来源改变保留表单和再确认。分项输出见 stability.log。第二轮五次失败、相册预览和 Agent 重连观察仍见第二轮报告及原始日志，不改历史归因。 |
| HOME-001、002 | 保留完整桌面在线私聊布局和选图相关覆盖。未改布局或原生选图，系统选图取消 16 次沿用既有实测，本轮不重复计数。 |

## 8. SQLite 整页高频读取单独处置

**建议总控独立登记。** 普通定时查询和受控单次交错未见 Error 5。regular-page.log 在 0、1、2、1、2、0 个读者下每次查询后间隔 300 ms，实际整页查询 0、3、4、2、6、0 次，六轮逐字、摘要、原回复与账本断言全过。无间隔地在独立线程持续调用完整 PrivateChat.Page 则可再次影响收件。旧版也能触发，因此不能归为这次文件锁带来的回归。

| 实验 | 观察结果 |
|---|---|
| sqlite-high.log | 原 JournalProbe2 的 page 模式。对照正常，其后 Record 开始事务报 SQLite Error 5，进程退出 -532462766。 |
| pressure-old.log、pressure-fixed.log | 进一步区分时点。旧包有一轮 draft / released，修复中间版有整页读者自身在 BeginTransaction 失败，后者进程退出 -532462766。均保留，不并入分片压力通过数。 |
| sent-old.log、sent-final.log | 在 sent 后才启动紧密查询，记录读方错误及写者失败前、恢复一次和恢复两次的状态。旧包与最终源码各 6 轮，分别在单读者 195、172 次查询后出现一次 Record 开始事务失败。其余各 5 轮正常。sent-fixed.log 中间版另见三轮收件异常及读方锁等待。诊断捕获异常后可以退出 0，按业务状态判定。 |

复现可在独立副本运行 `dotnet artifacts/p4-remediation-3/sent-final/Checks/bin/Debug/net10.0/Checks.dll`，旧包对照目录为 sent-old，探针差异见各目录 instrument.diff。失败时完整 18 字已在文件，但任务仍为 sent，收件和用量未入库。停止压力后模拟启动恢复两次，均为 finished / draft、结果不明、用量空、pending，原回复有效，任务和模拟账各 2、在线 0。未把未落库的计量补零，也不能据此恢复为可采纳候选。这和收件已持久化后的恢复是两个阶段。

现有 Page 使用数据库事务取一致快照，Record 也需开始事务。实测冲突出现在 SQLite BeginTransaction，分片追加共享异常为 0。页面不会等待排队文件写锁，写者也不带文件锁进入数据库。本轮没有证据表明存在锁顺序反转或新增数据库等待。建议总控区分高频读者抢占、已发送但收件未持久化的风险和真实用户频率，另行评估优先级。本轮没有改全局事务策略、重试发送或扩大数据库超时。

## 9. 工程与真实桌面

实际工具为 Git 2.56.0.windows.4、.NET SDK 10.0.405、Node 24.16.0、npm 11.13.0、Windows x64 和 WebView2。主要命令、开始时间、耗时及退出码见 runs.txt。前端通过数以各日志末尾的 Node 汇总为准，runs 中按 PASS 行计数的字段仅适用于 .NET。各专项与完整套件存在包含关系，不相加。未标旧数字表示没有单列同口径的第二轮基准。

| 验证 | 第二轮 | 本轮 | 退出码 | 秒 | 证据 |
|---|---:|---:|---:|---:|---|
| 原始轮询 | 4 | 4 | 0 | 10 | poll-green.log |
| 试聊组件 | 42 | 42 | 0 | 2 | component.log |
| Node 全量 | 89 | 89 | 0 | 2 | node.log |
| 类型检查 / Vite 正式构建 | 通过 | 通过 | 0 / 0 | 5 / 5 | typecheck.log、web.log，保留资源块大小提示 |
| 锁定还原 / .NET 构建 | 通过 | 通过 | 0 / 0 | 1 / 3 | restore.log、build-initial.log，0 警告 0 错误 |
| --journal-concurrency | 新增 | 42 | 0 | 7 | journal-concurrency.log |
| 隔离存储故障 | 新增 | 4 | 0 | 3 | disk-fault.log |
| --executor | — | 64 | 0 | 7 | executor.log |
| --a31 | — | 197 | 0 | 191 | a31.log |
| --chat | — | 100 | 0 | 15 | private-chat.log |
| --trial-recovery | 28 | 28 | 0 | 10 | trial-recovery.log |
| --character-trial | 51 | 51 | 0 | 13 | character-trial.log |
| --revisions | 51 | 51 | 0 | 14 | revisions.log |
| --schema | 61 | 61 | 0 | 13 | schema.log |
| --v15 | 26 | 26 | 0 | 13 | v15.log，artifacts/p4-local/db15 留样 |
| 旧估算合成 | 54 | 54 | 0 | 44 | legacy-sim/replay.log，旧生产器身份见 legacy-origin.log |
| --tp01 | — | 68 | 0 | 19 | tp01.log，仅本阶段自动化子集 |
| 完整 Checks | 1216 | 1258 | 0 | 291 | full.log |
| --chat-smoke | 179 | 182 | 0 | 108 | chat.log |
| 96 DPI 完整桌面 | 556 | 559 | 0 | 125 | full96.log |
| 压缩前完整桌面 | 556 | 559 | 0 | 147（含打包） | package.log，source/artifacts/34fea1644a784457a4d6d11aa8efbd14/smoke.log |
| 120 DPI 完整桌面 | 556 | 559 | 0 | 127 | full120.log |

两档桌面均使用实际 Windows 缩放，五次宿主和 WebView 采样分别为 96 / 1、120 / 1.25。DREAMFLOW_SMOKE_DPI 仅指定应检查的实际值。完整 Checks 的原 1216 项、私聊桌面原 179 项和完整桌面原 556 项均按原顺序保留。覆盖比对见 coverage.log，分项诊断见 stability.log。

[桌面冒烟](./Desktop/ChatSmoke.cs)使用新建隔离资料库、WinForms、WebView2、本机 HTTP 及 SignalR。创建虚构人物并问答，停止、重试后共四条正式消息。首帧落盘后由当前页面读回，发起第二次真实 GET 时放行模拟后续帧。桌面可确认查询与生成交错。精确到持有读句柄的时序由独立单页探针证明。

chat.log 中 journal-start 记录 267 ms 时任务 sent、页面已有片段。journal-candidate 独立计时，65 ms 时已完成再查询，522 ms 时正文齐但任务仍 sent，711 ms 时后端 finished、candidate、摘要匹配、settled，页面返回并可比较。保留原断言 `candidate leaves current response in place`，另验证采纳前后各一次任务和流水增量。双击采纳只增一版。私聊专项和修订专项共同核对后续上下文、放弃及重启。720 × 480 截图 d2.chat-candidate.png 与 d2.chat-impact.png 可见完整候选、原答、影响范围和确认按钮。正常与丢响应两组人物试聊均一请求、一消息、一结算。

## 10. 最终内部候选

- `E:\Code\DreamFlow\artifacts\p4-remediation-3\DreamFlow-0.1.0-alpha.4-preview.4-win-x64.zip`，99,648,420 字节。
- ZIP SHA-256 为 `0CAF7D3A457AFC961176B233C8AB43AC27ACF0E9C00F994AE79A4C3061B59469`。
- 包内 Core.dll SHA-256 为 `4E3D5171A70608681E4260BF42591DE92C6936D6175E4158789E85FADEF9D1FB`。
- EXE 产品版本为 `0.1.0-alpha.4-preview.4+9329213d49fb7d36da1b2e9344abcf536c1011b4`。构建元数据指向现有 HEAD，包内包含本机未提交的实现，须同时核对源码清单与包摘要。
- 根据 Git 共享清单建立 source/ 副本。离线 npm ci、前端构建、锁定还原及构建通过，见 ci.log、copy-web.log、copy-restore.log、copy-build.log。runs.txt 这四行的秒数是自副本安装开始累计 21、26、28、30 秒。排除不随包的 Markdown 后，生产和测试源码、项目、脚本、依赖清单、锁文件、portable.md 等共 180 项逐文件相符，见 source-match.log。仅在副本执行原 package.ps1，Release 自包含发布和压缩前完整桌面通过，错误输出为空。
- hash.log、package-audit.log、zip-files.txt 与 unpacked-manifest.txt 记录 443 个归档条目（含两目录），独立解压 441 文件，与发布目录逐文件 SHA-256 一致。启动说明也与工作区相同。检查路径穿越、重复路径、扩展名、配置、文本敏感模式、库、日志、备份、临时正文和探针。初筛 Checks 名称误命中微软 HealthChecks 三个组件，逐项与第二轮运行库摘要相同，见 diagnostic-audit.log。未发现 Checks 测试程序集、隔离钩子、诊断副本或用户资料。保留原有隔离桌面冒烟入口。
- verify-launch.ps1 从独立测试进程传入冲突的 DREAMFLOW_DATA，经 Start-Preview.cmd 仍指向隔离 LOCALAPPDATA 下 DreamFlow.Alpha4Preview4。外部独占有效、损坏、未完成索引，关到托盘后再启动唤回同进程。完全退出前再锁正文，退出保留 .closed 与正文，解锁重启补清理。verify-visible.ps1 另验可见窗口五次唤回，原 480 字输入不丢。两次最终检查均为迁移 16、预置任务 1、正式会话 0、在线 0。launcher-1.log（11 项、12 秒）、launcher-v1.log（20 项、11 秒）均退出 0，外部启动观察器未入包。

| 历史 ZIP 所在目录（同名） | 保留的 SHA-256 |
|---|---|
| artifacts | A8958FC1A61D3DE608AA72B54E4CDD6ADCB2C0827E10C994A963878311C00B7D |
| artifacts/p4-remediation | 747BEDF080754E3B52B31AC1B6F33E52044018DFE807625CF0BC1714B65C9B2A |
| artifacts/p4-remediation-2 | A53A3222048437BE09E13AD98EBC69F3F6E8088359BA84D17290F4E3011186E9 |

## 11. 同一候选包连续三轮

第三轮证据目录中的 verify-three-c.ps1 沿用第二轮脚本，以本轮 96 DPI 通过数及 5 次 DPI 采样为基准。固定三次，每次开始前重算 ZIP 和 441 个文件摘要。共用同一 expanded 解压目录，应用为每轮创建新临时库。等待每个真实 GUI 进程完整退出。没有并行运行其他桌面、构建或完整 Checks。各轮独立保存标准输出、同名前缀的 -err.log 和 -progress.log，只记录测试进程窗口是否存在及输出字节数。原始时间、完整摘要及最终文件复核见 candidate-runs.txt。

| 轮次 | ZIP 摘要前 12 位 | DPI / Web | PASS | 退出码 | 耗时（秒） | 标准输出 |
|---|---|---|---:|---:|---:|---|
| 1 | 0CAF7D3A457A | 96 / 1 × 5 | 559 | 0 | 125.819 | candidate-1.log |
| 2 | 0CAF7D3A457A | 96 / 1 × 5 | 559 | 0 | 124.509 | candidate-2.log |
| 3 | 0CAF7D3A457A | 96 / 1 × 5 | 559 | 0 | 126.306 | candidate-3.log |

三次错误输出均为 0 字节，首组完整通过，没有替换候选或补跑。最后 441 个文件复核未变化。此前各包及总控早期失败均保留。

## 12. 风险、交接和复验建议

- **开发侧建议将 CR-A4P4-004 交总控复验后关闭。** 两个原反例在旧版成立，在新实现及新包上满足预期，001～003 保持通过。未发现由这次文件协调引入的 P0、P1 或确定性 P2。无间隔整页查询可独立导致 SQLite 收件失败，建议由总控单列风险、判级并决定是否影响 Git 基线。不能把极端压力下的收件失败算作通过，也不能据此推断普通用户必然遇到。
- 总控先核对 HEAD、最终清单和两个包内外摘要。优先复跑原始程序集及单页探针、--journal-concurrency、原始轮询及同包桌面。可从 sent-old 与 sent-final 分别独立复核高频压力。每次用全新证据目录，避免覆盖历次运行。
- 文件协调范围为单进程内使用同一规范路径的访问者。不同进程对文件的真实独占、异常慢盘超过等锁上限或存储损坏仍可能触发失败保护。本轮未做真实物理磁盘满、断电或长期压力。没有证据可将首跑和全部历史桌面波动归为同一根因。
- 延期不变。C-01 真实模型与费用、C-02 原 preview.3 二进制、C-03 更复杂的扩展断线与故障组合、C-04 其他环境与长时间专项，DF-141 实体中文输入法与真实位图粘贴、物理断电休眠、实际 24 小时、完整 TP-01、TP-07、CR-A4P1-014 大库、DF-129、DF-130 均未提前关闭。旧估算合成对照不替代 C-02。没有同步办公端或变更 PRD。
- 相对第二轮修改 Core/CallJournal.cs、Core/CharacterTrials.cs、Core/ModelGateway.cs、Checks/Program.cs、Desktop/ChatSmoke.cs、README.md、portable.md、DreamFlow-Technical-Design.md、DreamFlow-Development-Plan.md，新增 Checks/CallJournalConcurrencyChecks.cs 和本报告。原始证据、合成库、脚本、截图和包均留在忽略目录。未暂存、提交、推送、打标签或发布。保持 preview.4，等待总控决定，不启动 preview.5。
