# DreamFlow v0.1.0-alpha.4-preview.4 第二轮整改和桌面稳定性复验

2026-12-26 · 家用端 Windows x64 · 开发侧记录 · 未提交

## 1. 本轮工程基线

- 开工核对 `main` 的 HEAD 为 `9329213d49fb7d36da1b2e9344abcf536c1011b4`。39 个跟踪文件有修改，12 个未跟踪新文件，暂存区为空。preview.4 主体与第一轮整改均在工作区。
- 开工清单共 214 项，与第一轮 `artifacts/p4-remediation/source-manifest-sha256.txt` 逐项一致。按路径 Ordinal 排序，每行用两个空格分隔 SHA-256 与路径，UTF-8、LF 连接、末尾无换行，综合指纹为 `67FAA6C912962EC03E57519939C3C22B885D530EAF8845EFE8982C0DEA3D345E`。交接时以新清单文件的 SHA-256 为准，避免报告自引用。
- 对照[原开发验收](./DreamFlow-Alpha4-Preview4-Verification.md)、[第一轮整改](./DreamFlow-Alpha4-Preview4-Remediation.md)、总控 `artifacts/p4-qa-67faa6c9/Review.md`、原始探针及失败日志。第一轮、总控和 Kimi 原始目录仅作对照。未改迁移、账本、资料权限、供应商或版本。
- 下文未带前缀的证据路径均相对项目根目录下的 `artifacts/p4-remediation-2/`。开工记录为 `baseline.log`、`before-manifest-sha256.txt` 和 `history.log`。只使用合成资料、隔离临时库、模拟模型和内存传输，未接触个人库、真实凭据和第七笔待核对费用。

## 2. CR-A4P4-003 · P2

### 先复现，再修改

清除当前测试进程的组件覆盖变量，执行 `node --test artifacts/p4-qa-67faa6c9/poll.test.mjs`。未修改探针。旧版 `Web/CharacterTrial.vue` 把 600 ms 后的状态回读、整页读和草稿保存共用同一套票号。查询在途时，下一条输入约 220 ms 后自动保存，推进 readTicket。迟到查询丢弃了过时数据，其 finally 也跳过下一次调度，保存方没有接手。两组失败均为服务端完成、客户端仍等待。重开后能读到回复和下一条草稿，各只发送一次。

| 下一条草稿的回执 | 查询是否重叠 | 动手前 poll-red.log | 修改后 poll-green-v2.log |
|---|---|---|---|
| 正常 | 否 | 通过 | 通过 |
| 正常 | 是 | 停在 waiting | 通过 |
| 丢失 | 否 | 通过 | 通过 |
| 丢失 | 是 | 停在 waiting | 通过 |

### 轮询和草稿的职责

- `Web/CharacterTrial.vue` 中等待操作号和连接状态的同步 watch 管理单条串行查询。约 600 ms 调度一次，当前请求返回后才安排下一次。每次校验弹窗、上下文代次、操作号、连接与绝对期限。只读取现有 page 并合并同一末轮的状态，不替换草稿、已确认版本或当前输入。
- `Web/service.ts` 允许按请求传入取消信号。轮询单次上限 10 秒，失败提示并按 1.2 / 2.4 / 4.8 秒退避，成功后复位。断开取消请求与计时，重连由仍有效的任务或整页恢复结果启动。完成、失败、停止后达到终态、关闭、切换人物或修订及模式、卸载、24 小时绝对到期均结束旧循环。
- 整页回读仍检查票号，保存回执不明仍比对已确认版本、在途快照与持久原文。keepResult 防止核对、冲突选择或重连拿到的旧等待快照覆盖同操作终态。发送回滚凭据和未知发送只读核对保持原有规则。轮询没有发送、批准、写草稿或新建费用入口。
- `Web/tests/character-trial.test.mjs` 在原 21 项之上新增 21 项。真实 Vue 组件配合可控时钟和请求屏障覆盖四种交错、回包先后、丢包、失败、连续编辑、断线、冲突、迟到等待页、退避、终态、关闭重开、切换及到期，另有真实计时器对照。第一批反例 `component-red.log` 40 项中通过 33、失败 6、取消 1，最终 42 项全过。

### 真实桌面交错

从角色详情进入 720 × 480 测试窗，在同一次真实 WinForms、WebView2、本机服务会话中，先通过原有预留失败、回滚和已受理丢回包场景。随后完成两轮独立发送。仅 `LocalServer` 的 verify 实例在模拟传输前使用 `ChatSmoke.TrialTransport`，未添加 HTTP 测试入口。放行后仍由原 MockCompletions、模型执行器和数据库完成任务。

1. 暂停模拟传输，等实际轮询取得 waiting 快照但暂不交付。此时输入下一条，等待唯一一次自动保存，核对版本恰好加一。第二组在真实写入后丢弃保存响应，另验同版同文重读。
2. 放行模拟回复，按操作号读取 ModelCalls 确认已 finished，才放回旧 waiting 快照。在原弹窗验证正确回复、完整新输入和下一次预览，核对预览没有额外写入。每组增加一次传输、一轮消息和一笔已结算模拟流水，在线流水为零。finally 释放屏障并恢复 fetch，故障注入仅存在于隔离测试窗口。
3. 证据为 `chat.log` 及 `d2.chat-overlap-normal-waiting.png`、`d2.chat-overlap-normal-done.png`、`d2.chat-overlap-lost-waiting.png`、`d2.chat-overlap-lost-done.png`。实看两张完成图，输入框保留「谢谢」和「试聊草稿」，预览按钮可用。

## 3. 桌面冒烟稳定性

保留五次失败的原始断言及强度。第一轮的日志位于 `artifacts/p4-remediation/`，总控日志位于 `artifacts/p4-qa-67faa6c9/`。以 `Desktop/SmokeCheck.cs` 记录分项布尔值、时间、连接、可见性和焦点。trustedEdits 是浏览器判为可信的 input 事件累计数，测试本身也能触发，不能单凭计数认定人为干预。仅对合成数据比较长度或相等性。

| 观察项 | 历史失败 | 本轮复现与分类 | 处理和回归依据 | 余留风险 |
|---|---|---|---|---|
| S-01 模拟 TP | 第一轮 full96.log 237 项后失败，failed-smoke-audit.log 仅证明账本已结算 | E。未复现同一故障 | Shell.VerifyOnline 拆开启动、无推送补查、流水刷新、页面已返回和已结算、回复严格为 OK、用量 12/2、单笔已结算流水。Web/verification.ts 补查间隔 2 秒，原约 3 秒只覆盖一次。仅该检查以最多 100 次、间隔 50 ms 检查两个周期并留渲染时间。未改产品 | 旧日志缺少末次读和 DOM 状态，无法归因于渲染或机器负载 |
| S-02 二次唤回 | 第一轮 full96-rerun.log 和 unzip-smoke.log 各 252 项，InvalidOperationException 52 | E。原合并断言未复现 | ReopenSmoke.Visible 记录 PID、窗口可见及激活、最小化、原 WebView、可见路径计数、连接变化、reload 次数、输入长度、相等、DOM 挂接和失败提示。唤回后立即断言，保留后续重试。没有产品行为修改 | 旧失败无法分辨重载或内容变化。历史四次诊断提前结束首次流程，workspace restart 失败，均不计入完整通过 |
| S-03 冲突比较 | 总控 smoke.log / errors.log 457 项后未见合并条件成立 | 原事件 E。另有明确关联的 B 类状态同步缺陷，见下 | CreationSmoke 分离写入、修订推进、服务端完成与冲突、可见原文、手稿、建议、直接与批量入口和新输入。受控压住真实结果再释放，另测快捷键 | 总控当次没有阶段快照，不能将新增反例等同于原始失败 |
| S-04 复制世界 | 总控 smoke2.log / errors2.log 279 项后 stale copy retains form 失败 | E。未复现同一故障 | WorldSmoke 核对已选名称和分支、来源版本变更、原版本唯一请求、409 copy_source_changed、同弹窗保留选项和提示。刷新仅供复核，仍仅一个世界，二次确认才按新版本复制，核对名称、范围和分支。未改产品 | 历史缺少表单快照与错误码，保留观察 |

### S-03 关联缺陷，单独记账

`diag-red.log`、`red.S-03-shortcut.failure.png` 记录了新增反例。草稿已成功保存，真实 results 响应已判冲突，延迟交付时单项和批量入口却仍可点。释放后原断言通过。再改手稿并按 Ctrl+S，第二次写入成功且版本推进，3.68 秒后仍未发起新比较，右侧停留在第一次手稿。未观察到错误采纳或手稿被覆盖。后台 `Core/CreationResults.cs` 仍在写入时核对版本和字段指纹。

`Web/CreationStudio.vue` 原来由防抖定时器在 flush 之后另调 refresh，快捷键先取消定时器，导致只写稿未重算。写入回执还会早于比较回执清掉 dirty。现在最终一版写入成功后统一触发刷新，按对象、请求次序、草稿修订与未保存状态过滤回包。当前比较版本与稿件不符时，阻止填入，保留手动刷新。没有更改后端采纳规则。

### 诊断运行边界

- 专项副本省略独立私聊和首次空库流程，保留主流程和重启。S-03 修复前 diag-red 通过 296 项后退出 1。修复后 diag-1 通过 60 项后在设置页 Agent 重连结果断言失败，退出 1。隔离库显示末笔模拟调用已成功结算（diag-1-audit.log）。故障后查询进程主窗口句柄为零，截图文件为空，最终宿主超时。缺少当时的页面与窗口快照，原因未确定。为此处增补了可见性、连接、当前轮、结算、流水增量诊断，未放宽原等待。
- diag-2 通过 101 项后退出 1。diagshot2.failure.png 显示新建世界名称比脚本给定值多两个字母，仍有封面和表单，合并断言不足以认定取消操作破坏表单。已拆开取消结果和名称相等检查，保留严格比对。额外字符来源没有直接证据。该处在创建世界，早于 S-04 的复制操作。
- diag-3、diag-4 各 376 项，退出 0。两次均验证 S-01 至 S-04 并走完重启，S-03 按 Ctrl+S 后分别在约 60、115 ms 读到新比较。界面截图包括 `diagshot3.creation-conflict.png` 及 `diagshot3.stale-copy.png`。以上所有专项均不计入完整桌面或候选包连过次数。

## 4. 已关闭问题防回退

| 问题 | 本轮实际重测 | 边界 |
|---|---|---|
| CR-A4P4-001 | 28 项临时文件恢复及包含它的 51 项人物试聊。不可读索引与候选正文保护、损坏兄弟文件隔离、退出标记、解锁补清理、分片重试、绝对期限、两本账恢复及无重发均通过。桌面验证另覆盖独占启动与解锁重启 | 继续保持关闭。完整候选的外部持锁另见第 7 节 |
| CR-A4P4-002 | 原 21 项组件测试全部保留，再测草稿丢回包、旧回执、冲突选择、回滚与未知发送核对。桌面对实际写入后丢失响应和预留失败、受理后丢回包分别验证，不替用户重发 | 继续保持关闭，不扩大到复杂长期断连矩阵 |
| HOME-001 | 实际桌面在线私聊最小窗预览与费用对照、工作区随手记、失败输入和退出副本。模拟传输，窄窗几何见第 6 节 | 不涉及真实在线调用 |
| HOME-002 | 复用原生探针源码，在隔离副本中引用本次构建的页面与宿主。96 DPI 三组 10 + 4 + 2 次取消，覆盖系统文件框 Esc 和取消按钮、世界、人物和已有待保存选择的相册。每次均验证同一表单、字段和图片、焦点、按钮可用及无意外退层 | `probe-96.log`、`probe-world-96.log`、`probe-album-96.log`，三个进程退出均 0，错误输出均为空。不把合成冒泡事件计入这 16 次 |

## 5. 构建和完整自动化

环境为 .NET SDK 10.0.405、Node.js 24.16.0、npm 11.13.0、Windows x64 和本机 WebView2。使用项目锁文件及家用端缓存。前端每次变化后先运行类型检查和 Vite 构建，再构建 .NET。Checks 与 Core 在本轮没有源代码变化。命令和时间见 `runs.txt`，其中 passes 只统计行首 PASS，Node 数量取各日志末尾的 pass / fail。各行互有包含，不求和。

| 测试或命令 | 第一轮 | 本轮通过 | 退出码 | 证据 |
|---|---:|---:|---:|---|
| 总控 poll.test.mjs | 2/4 | 4/4 | 1 → 0 | poll-red.log、poll-green-v2.log |
| Node 人物试聊组件 | 21 | 42 | 0 | component-v2.log |
| Node 全量 | 68 | 89 | 0 | node-v2.log |
| vue-tsc、npm.cmd --prefix Web run build | — | 成功 | 0 | typecheck-v2.log、web-v2.log |
| dotnet restore --locked-mode、dotnet build --no-restore | — | 成功，构建 0 警告和 0 错误 | 0 | restore-v2.log、desktop-build2.log |
| --trial-recovery | 28 | 28 | 0 | trial-recovery.log |
| --character-trial（含恢复） | 51 | 51 | 0 | character-trial.log |
| --revisions | 51 | 51 | 0 | revisions.log |
| --schema | 61 | 61 | 0 | schema.log |
| --v15 artifacts/p4-local/db15 | 26 | 26 | 0 | v15.log |
| --synthetic-estimate 隔离旧估算合成兼容 | 54 | 54 | 0 | legacy-sim/replay.log |
| 完整 Checks | 1216 | 1216 | 0 | full.log，286 秒 |
| Desktop --chat-smoke | 167 | 179 | 0 | chat.log，110 秒 |

- 以 `dotnet run --project Checks --no-build` 运行全量，专项在 `--` 后附对应参数。合成兼容使用 `legacy-sim/Checks` 隔离消费者和 `legacy-sim/gen/Checks.dll` 合成生成器。旧库留样、合成比对均不代替原 preview.3 二进制验证。
- 首次类型检查在读取末轮时给出 TS2322，补足空值判断。诊断副本首编译的 CS9007 已修正。留存 `typecheck.log`、`diag-build.log`。Vite 仍提示主块超过 500 kB。未为消除提示调整构建策略。


## 6. 真实桌面与 DPI

v0.1.0-alpha.4-preview.4，WinForms 和真实 WebView2。执行 `dotnet run --project Desktop --no-build -e DREAMFLOW_SMOKE_DPI=96 -- --smoke`。由用户实际调整 Windows 缩放后再用 120 执行，变量只核对系统读数。每档五次启动均记录宿主 DPI 和 devicePixelRatio。WebView 的 ZoomFactor 保持 1。

| 环境 | 第一轮 | 本轮 | 退出码 | 证据 |
|---|---:|---:|---:|---|
| 96 DPI / 100% / 网页像素比 1 | 537 | 556 | 0 | full96.log，128 秒 |
| 120 DPI / 125% / 网页像素比 1.25 | 537 | 556 | 0 | full120.log，127 秒 |
| 独立副本 Release 压缩前 / 96 DPI | 537 | 556 | 0 | 第 7 节 smoke.log |
| 独立解压 / 96 DPI | 537 | 最后连续三次各 556 | 各 0 | 第 8 节，含之前中止的两组 |

- `probe-note-96.log`、`probe-note-120.log` 分别记录 930 × 500、720 × 480、930 × 650。随手记编辑区可用高度为 140 / 120 / 290 和 115 / 99 / 163 CSS 像素，header、main、shell、footer 横向溢出均为零。120 DPI 最小窗实际 562 × 347 CSS 像素，在线私聊费用、请求和操作区几何检查通过。
- `coverage.log` 按测试名称和顺序对照第一轮。两档正式工程和最终三轮均保留原 537 项，增加私聊 12 项和稳定性 7 项。组件、Node、Checks 及其他专项旧项也全部保留。
- `stability.log` 对照两轮专项、两档正式工程、压缩前及四次完整解压运行。九次 S-01 同时看到准确回复和 12/2 用量，约 2.077 至 2.407 秒。S-02 全部为同一输入框、480 → 480、完全相等、0 重载、0 连接状态变化，失败提示仍在。S-03 阻止早填，Ctrl+S 后约 55 至 118 ms 可见新比较，输入保留。S-04 约 67 至 74 ms 出现可复核提示，复核前未复制。计时取检查点开始至断言首次成立，包含检查间隔，不代表性能保证。

## 7. 唯一推荐的内部候选包

- 本机交付路径为 `E:\Code\DreamFlow\artifacts\p4-remediation-2\DreamFlow-0.1.0-alpha.4-preview.4-win-x64.zip`。此路径只记录本次交付位置，构建、启动和测试均无需该绝对路径。
- SHA-256 为 `A53A3222048437BE09E13AD98EBC69F3F6E8088359BA84D17290F4E3011186E9`。共 99,641,342 字节，ZIP 443 个条目，含两个目录条目和 441 个文件。版本 0.1.0-alpha.4-preview.4，程序集附加的提交号仍指向 HOME 基线，不代表本轮工作区已提交。
- 在 `source/` 独立副本执行 npm ci 离线还原、前端构建、.NET 锁定还原和构建，均退出 0。正式工程与副本逐一核对非 Markdown 输入及随包 portable.md，合计 179 项，差异 0。仅在该副本执行 `package.ps1`，重新打包前端，发布自包含 win-x64 Release，等待 GUI 完整退出，压缩前 556 项、退出 0、stderr 为空。见 `ci.log`、`copy-web.log`、`copy-restore.log`、`copy-build.log`、`source-match.log`、`package.log`、`source/artifacts/0c7297572fa649afbda1db26284c12e9/smoke.log` 及同目录 smoke-errors.log。
- 限定 ZIP 顶级目录，检查路径穿越、重复名称及敏感路径。独立解压到 `expanded/DreamFlow-0.1.0-alpha.4-preview.4-win-x64/`，441 个文件与发布目录逐文件 SHA-256 一致。核对扩展名、配置白名单及 14 份文本，未检出数据库、日志、备份、用户配置、试聊正文或密钥迹象。未将外部探针装入包内。见 `hash.log`、`zip-files.txt`、`unpacked-manifest.txt`、`package-audit.log`。
- 启动与持锁探针沿用第一轮方法，在子进程中隔离 LOCALAPPDATA，故意传入冲突的 DREAMFLOW_DATA。用外部钩子观测测试窗口，运行解压包 Start-Preview.cmd，验证落在隔离的 DreamFlow.Alpha4Preview4。外部进程在启动前独占有效、损坏和临时索引，启动、关到托盘、二次唤回原进程均成功。完全退出前再独占正文分片，程序仍正常退出。保留 .closed 和受保护正文，释放锁重启后补清理。另验可见窗口连续唤回 5 次，未重载且 480 字输入不变。脚本、二次 GUI 和完全退出码均为 0，重启后两次审计均为 16 次迁移、1 个预置模型任务、0 个正式会话、0 笔在线账。见 `verify-launch.ps1`、`verify-visible.ps1`、`launcher-1.log`、`launcher-v1.log`。

## 8. 同包连续稳定性记录

程序固定为第 7 节同一份 ZIP 的同一个解压目录。每次运行前重新核验 ZIP 摘要和完整解压清单，退出后核对真实 GUI 退出码、PASS 数量、五次 DPI 输出和单独 stderr。每次以 `DreamFlow.exe --smoke` 新进程调用，Program.Main 的私聊、首次空库、主流程分别通过 CreateTempSubdirectory 建立新资料，同一轮的重启才重用对应目录。无加载钩子，无真实外部模型传输，未并跑完整 Checks、编译或其他桌面自动化。未改变包、程序或断言。

### 最终计入的 C 组

用户留出独立桌面时段后，按 `verify-three-c.ps1` 顺序执行，未自动补跑。各轮完整结束并且 stderr 均为 0 字节。下表为本机时间，2026-12-26 UTC+8。秒数用单调计时器测量，原始高精度时间和逐次摘要见 `series-c-runs.txt`。每次还保留同前缀 -progress.log。第 3 次后再次核对全部解压文件，无变化。

| 次数和时间 | SHA-256 | DPI / WebView | 通过 | 退出码 | 耗时 | 标准输出和错误日志 |
|---|---|---|---:|---:|---:|---|
| 1 · 17:25:09.844 至 17:27:14.022 | `A53A3222048437BE09E13AD98EBC69F3F6E8088359BA84D17290F4E3011186E9` | 96 / 1 | 556 | 0 | 124.171s | series-c-1.log、series-c-1-err.log |
| 2 · 17:27:14.569 至 17:29:18.812 | `A53A3222048437BE09E13AD98EBC69F3F6E8088359BA84D17290F4E3011186E9` | 96 / 1 | 556 | 0 | 124.238s | series-c-2.log、series-c-2-err.log |
| 3 · 17:29:19.325 至 17:31:24.236 | `A53A3222048437BE09E13AD98EBC69F3F6E8088359BA84D17290F4E3011186E9` | 96 / 1 | 556 | 0 | 124.905s | series-c-3.log、series-c-3-err.log |

### 候选包首组中止和相册专项

`candidate-runs.txt`、`candidate-1.log`、`candidate-1-err.log` 保留首次尝试。17:15:08.677 至 17:16:50.599，96 DPI，101.916 秒，已记录 319 项，退出 1，stderr 50 字节。此前 S-01、S-02、S-04 均通过，在 PeopleSmoke 的 album picker 失败，尚未到 S-03，立即中止该组。

- 原步骤在 WebP 拖入和 JPEG 合成粘贴后，以 WorldSmoke.addArt 通过 canvas.toBlob 生成 PNG、向第三个文件输入框派发 change，再等待相册操作区的 img。该 PNG 与本轮世界封面相同。Images.Import 按哈希复用原图，成功路径仍尝试改写缩略图缓存。
- 现场和压缩前成功库对照见 `candidate-1-image-audit.log`。失败库的 WebP、JPEG 在 17:16:45、46 有写入，PNG 缩略图时间仍是 17:16:43 的封面步骤。该时间段无新的服务异常记录。缓存本身允许写失败，无法单凭此证据确认请求是否发出、响应结果或 DOM 状态。该轮没有打开截图选项。
- 新建隔离计时探针沿用真实页面、addArt、上传与缩略图路径，记录合成图片回调、change、控件连接、请求、响应和原选择器。第一版计时探针三次上传均成功，但组间清空选项的选择器不正确，`probe-canvas.log` 退出 1，未计通过。修正探针清空步骤后，`probe-canvas2.log` 与 `probe-canvas3.log` 分别执行 12 和 9 组，均退出 0。覆盖可见、同进程遮挡、WebView 隐藏和恢复，不模拟系统休眠。63 次上传均返回 200，21 次相册预览在 56 至 61 ms 观察到，未超过原断言上限。见 `image-repeat-summary.log`。与 16 次原生选择器取消分开计数。
- 此次相册失败归 E。没有证据支持改动正式选图行为或扩大超时。保留包、解压目录及所有原断言，另开固定三次 B 组。仅在进程外记录主窗口句柄有无与 stdout 长度变化，便于对照停滞阶段。新组任一次失败即停，没有在循环中补跑。

### B 组中止和 Agent 重连对照

同一 SHA-256 下的 B 组见 `verify-three-b.ps1`、`series-b-runs.txt` 和 `series-b-{1,2}.log` 及对应的 -err.log、-progress.log。

| 本机时间 | 项数 | 退出码 | 秒 | 结果 |
|---|---:|---:|---:|---|
| 17:20:25.383 至 17:22:33.236 | 556 | 0 | 127.847 | 完整通过，96 DPI 五处，stderr 空 |
| 17:22:33.788 至 17:24:07.952 | 239 | 1 | 94.160 | 在设置页 Agent 重连断言失败，96 DPI 四处，stderr 70 字节，未启动第三次 |

`series-b-2-audit.log` 表明，第 2 次在 90,258 ms 已打印「连接中断前的预览」，90,585 ms 起没有监测到可见主窗口，直至退出。后台最后任务 17:24:05.339 已 finished，末笔模拟结算成功。此时断言要求 MutationObserver 看到 data-ready 消失并恢复，不能用后台结算替代。在同一位置，第 1 次的窗口仍可见，并顺利读到了前端终态。本轮未记录用户按键、桌面其他窗口或系统事件，不能据此判定是谁或什么触发了窗口状态变化。

`tray-check/` 是单独的中断实验。保持真实连接和模拟任务，在点击发送后调用宿主原有的关到托盘路径。`tray-interrupt.log` 显示 suspended=True、visibility=hidden、interrupted=False，原 SignalR 断言失败。恢复原窗口后才发生拦截，并观察到断线、重连、结算以及恰好一笔流水。实验捕获预期断言失败以便继续观察恢复，进程最终退出 0，绝不计入完整回归。由此确认挂起可导致此断言的前置条件不成立。B 组有可见句柄消失的旁证，但没有当时的 IsSuspended 与拦截标志。将 B 组和 diag-1 原始成因保留为 E，不把它们归为已修复产品缺陷。后续复验建议给前台测试留出独立时段，保留可见性、暂停与恢复时间记录。
## 9. 未完成、延期和风险

- 001、002 沿用总控关闭结论。003 原始反例已消失，建议总控复验后关闭。S-03 新增的两处编辑同步缺陷已修复。未发现本轮仍可重复的错误采纳、永久丢稿、重复模型调用、重复计费或新的 P0 / P1。
- 继续观察 S-01 至 S-04 五次历史失败、相册预览和 Agent 重连。额外的窗口挂起实验能解释一种失败路径，无法追溯全部事件。三次连过只证明本机、该 ZIP、该时段和运行条件下的结果。建议后续失败时先记录屏幕 DPI、窗口可见、挂起、连接、操作号对应状态和表单比较结果，保留原日志，避免只记录最后一次通过。
- C-01 真实重生成及人物在线试聊、C-02 原 preview.3 二进制、C-03 长断连及叠加故障、C-04 真实系统和长时间场景仍延期。DF-141 实体中文输入法、真实位图粘贴、断电休眠、真实 24 小时、完整 TP-01、TP-07、CR-A4P1-014、DF-129 / DF-130 保持原状态。群聊、长期记忆、分支存档等后续开发均未启动。不计入其他机器或真实在线验收。

## 10. 交接建议

1. 在完整未提交工作区核对 `source-manifest-sha256.txt`、`final-check.log`、`coverage.log`、`stability.log` 和 `runs.txt`。第二轮增量为修改 16 个文件，新增 Desktop/SmokeCheck.cs 及本报告，共享清单 216 项。相对 HEAD 合计 45 个跟踪文件修改、14 个未跟踪新增文件，暂存区为空。路径扫描的唯一命中是本报告第 7 节的交付路径，已人工核对。包输入复核不包含后补的报告和开发计划。原始送审包和第一轮整改包摘要见 final-check.log，保留不变。
2. 建议总控按原始 poll.test.mjs、两条桌面交错、S-03 自动暂存与 Ctrl+S、相册及 Agent 重连现场、外部持锁与同包连续运行记录做 Git 基线前独立复验。正常界面无法触发新增的测试故障注入。额外探针留在忽略的证据目录。
3. 开发侧认为具备再次复验条件，未发现新的确定性工程阻塞。保留对偶发失败的判断边界。未暂存、提交、推送、打标签、发布、同步办公端或启动 preview.5。等待总控独立复验与放行。
