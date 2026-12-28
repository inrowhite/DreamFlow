# DreamFlow · alpha.4-preview.5 第一批第二轮定向整改

2026-12-28 · 办公端 Windows x64 · 开发侧自验 · 待总控独立复验

**范围与裁决**　仅处理 CR-A4P5-B1-004（P2）。[总控独立复验](./artifacts/p5-qa-800bcf55/Review.md)已正式关闭 001、002、003，第一批继续暂缓放行。保留[第一轮报告](./DreamFlow-Alpha4-Preview5-SQLite-Remediation1.md)与[原专项报告](./DreamFlow-Alpha4-Preview5-SQLite-Verification.md)。版本仍为 0.1.0-alpha.4-preview.5，迁移仍为 16。未用真实凭据、模型、个人库或预算。历史第七笔 ¥0.00722000 预留保持不动。以下为合成流水、模拟响应或内存 HTTP 测试。

## 1. 基线与复现

本机目录相对 [artifacts/p5-b1-r2](./artifacts/p5-b1-r2/)。[任务书](./artifacts/office-receive-73cd678/Preview5-Batch1-R2.md) SHA-256 为 `0CDBFF08FB1947B63A5BBF7C6782B27AE4E632985D86FB85637B7F3663168106`。main 的 HEAD 和本地 origin/main 均为 `73cd678f69bccc3255c1bdf3c415a6da4bf51d41`。暂存区空。按 R1 清单逐项核对 24 改、8 未跟踪、229 项完整工程、220 项开发证据、35 项总控审计及 R1 ZIP 内 441 个文件。原工作区先按实际字节复制到 snapshot，再生成含全部未跟踪文件的 before.zip 并反查压缩内容，见 Baseline.ps1 和 baseline.log。

| 受审对象 | SHA-256 |
|---|---|
| R1 review.csv | `800BCF5556EB03947C5D64C487387F2CAFAD2DD1257AA46A048917F5AD216788` |
| R1 ZIP | `EC39CA447E42DD788A280BB6D479F52001171A9E4E1E35EE30729CFCD7D74E58` |
| R1 Core.dll | `C164BCE9E6B695C63CB96396746CE49E2E3DED520A2A3A95A0742D91E036DD91` |
| 总控 audit.csv | `DF834F680A45EE8D685AD7C911144027A7167BE4043DEA655C30B635A36EF30C` |
| R1 源码快照 before.zip | `6BB2CF2D22F6F99F40CE07EDC2716A48D7C425F9AD08549DBAE73A341B306F49` |

**顺序**　产品修改前先运行 Probe.ps1。完整复制总控 runner、ManualQA.cs、CheckManual.ps1 到 before-edf27359a1d141abb0c7bc0b4fb6e4b3。原包核心采样退出 0，判定退出 1，manual.log 和 verdict.log 与总控两份日志逐行相同。三组的 cold1、cold2 都是 review 和 incomplete 为 true、Usage 不可见、Progress=stale、CanRetry=false。原金额与传输次数未变。随后将正式新断言装入 red，替换成旧包核心。三组命中误隔离断言。无文件组按原判定正常，但核对后仍提示“请核对用量”，额外命中提示断言。四次定向失败均为 -532462766，详见 red-*.log。原始结果与后续重跑分开保留。

| 场景 | 人工值 | 结算金额 | R1 核对后两次冷启 | 整改后工程两次冷启 |
|---|---|---|---|---|
| kill-early，首份 36/1 后锁内强退 | 36/1 | ¥0.00015625 | 均误报 | 均正常 |
| no-seal，首份 36/1 后修正且终态与写库受阻 | 36/6 | ¥0.0009375 | 均误报 | 均正常 |
| unknown，无用量无文件 | 36/6 | ¥0.0009375 | 账本与操作正常，提示过时 | 账本与操作正常，提示已更新 |
| kill-early，手工值与首份不同 | 36/6 | ¥0.0009375 | 均误报 | 均正常 |

**工程复核**　初次独立调试构建 final 与最终工程构建 work 分别使用原 runner 副本，只有 Core.dll 被替换。两次采样和判定均退出 0，4/4。运行目录为 after-31dcc99f70234ed2a23e2a43c87df21e 和 work-aadf3c1c6e3047bbb444b547edebbf3a。各自 loaded.txt 对应 manual.log 首行。调试核心 SHA-256 依次为 `79AD525C361FF0E9E7970021E15BBFD95A63E925E994484807BB43551B0F628D`、`550363085C52E8C27C8F910F4E65B599027F80858E6CE429FF92BF9D80FB9EC3`。

## 2. 根因、判定与改动

[ReceiptJournal](./Core/ReceiptJournal.cs) 先发布暂定流式首值。没有终态和独立数据库收件时，恢复用 FirstProof 绑定首份，形成无计量失败收件，保留文件、pending 和预留。费用页 [BillingApi](./Desktop/BillingApi.cs) 调用 [Billing.Reconcile](./Core/Billing.cs)，只允许合法 pending，按原价计费，设置 Manual=true，原任务、收件和首份保持不变。R1 的 Recover 在证据匹配后仍以 Manual=true 单独判错，早于 CheckMeter，写入通用任务标记和账本异常标记。下次启动跳过该任务，[私聊](./Core/ChatTurns.cs)也会隐藏用量并阻止操作。

| 证据与状态 | 结算与恢复动作 |
|---|---|
| 来源、报价、金额有效，已记账待完成或已结束草稿，在线手动结算 | 仅当文件为未确认首份且能逐字段重建同一份无确定用量收件，保留人工流水和文件。允许手工数值与首值不同 |
| 无确认终态，尚未核对 | 保留 pending、原预留及提示。未核对没有零金额或补发 |
| 无文件、暂时不可读 | 不把辅助文件作为独立数据库结算前提。占用期间不清理，不据此宣布证据一致。解锁后启动重新查验 |
| 终态计量、迟到冲突、错库、错账、错任务、来源不符或损坏 | 不接受为暂定首份，保留现场及金额，逐笔隔离。其他任务照常核验 |
| 原库已有异常标记 | 不推断其历史原因，不清除任务或账本标记 |

- [CallStore](./Core/CallStore.cs) 先执行 ChargeFor、CheckPrice、凭据绑定和 Matches，保留后续 CheckMeter。对手动流水另要求已结算、结果相同、有效时长、无手工推理量，原收件须等于 Evidence.Receipt()，包括首份摘要、正文前缀及结果。格式 2 和旧在线格式 1 非最终可进入此分支。格式 3、格式 4 和确定终态均不适用。Retire 对未确认且收件用量为空的文件继续保留。没有修改凭据格式、数据库结构或人工结算接口。
- [OnlineChat](./Core/OnlineChat.cs) 读取同次查询的已结算流水，已手动核对的失败轮次显示“本轮在线回复未完成，费用已手动核对。未自动重发。”保留数据库原始失败原因。已有隔离、失效、停止、重生成、授权和重试资格判定仍先执行。费用页及私聊组件沿用原接口。未增加按首值重算、重发、自动采纳、延长超时或全局串行读。

## 3. 旧误标留样与不可判定边界

[History.ps1](./artifacts/p5-b1-r2/History.ps1) 仅操作新副本。原总控 manual 四库和本轮 R1 实际生成四库各运行一次初查、两次独立进程冷启和两次复查。两组各三库已有 model.review.<任务> 和 online.review=true，当前首份仍匹配。六库均继续隔离，人工值和金额不动，未新增传输。两个无文件对照均保持正常。各库无模拟账异常、未关联键或第二笔流水，完整性和外键通过。检查范围见 Sample.cs、history.log 和 history-4e72fa31e6834017a680012bcaf35fea 下的逐次日志。

**不可区分的实测对照**　从同一笔已手动核对且尚未被标记的 36/6 合成库复制两份。第一份让 R1 直接启动产生误报。第二份只在隔离实验中放入损坏文件，让 R1 捕获真实冲突，确认损坏字节仍在，另存故障文件并模拟原凭据随后重新出现。两库再由新核心各启动两次。任务、收件、流水、轮次、消息、版本、当前凭据与核对标记的联合摘要相同，均为 `92B2F2BA632732203AC7ABCE7AE036B310E70FA385187CA93D9A27C4F02F64AB`。这是被核验字段的摘要，不代表数据库文件相同。

任务键只有通用说明，未保留首次异常原因和当时的证据摘要。账本键也可能来自 Merge(null)、历史缺失、未关联流水或其他异常。两类账本的 online.review 与 simulation.review 分开检查，另查 model.unpaired.*。可独立验证新流程、未标记的旧格式首份以及无文件对照。**对已误标旧库，没有能凭库内现存记录唯一排除历史真实冲突的自动解标范围。** 即使当前仅剩一笔且文件匹配也继续隔离。建议总控将新流程防误报与旧记录处置分别裁决。对旧记录保留完整原库、原凭据和可独立核对的事件证据，若需解除隔离，另行确定逐笔核查和账本完整性确认办法。未提供清标工具，未修改任何个人资料。

## 4. 正式断言和保护范围

[Checks 入口](./Checks/Program.cs)可单跑 `--receipt-r2`，同时在原 `--receipt-r1` 之后接入完整 Checks。两份新文件共增加 162 个通过项，包含以下重复流程上的新增核验。原用例和断言均保留，专项单跑次数不叠加到完整成绩。

- [SqliteManualChecks.cs](./Checks/SqliteManualChecks.cs) 复用 StreamCase、Cold、进程同步点和实际在线入口。每笔先两次独立进程恢复，原执行器、业务回调和通知完成后，用新连接检查。核对前一笔 pending、¥0.08 预留，无手工记录，三组暂定凭据与收件绑定，另一组无文件。调用 Billing.Reconcile 后当下和两次独立冷启均为 settled、Manual=true、预留和 pending 数归零、review=false、incomplete=false、Usage 可见、failed、CanRetry=true。校验原任务、流水、日期、报价、金额、日月合计、ResultId、原消息、顺序、首版、历史修订、草稿内容、无采纳、无迟到写入。四库各一笔传输，恢复期间均未调用重试。核对已结算项会被拒绝。no-seal 的核对时钟跨入次日，费用仍回到原日。
- [SqliteManualGuards.cs](./Checks/SqliteManualGuards.cs) 从真实业务流程产生的手工结算复制独立负例。FirstProof 不符、外来任务、文件损坏、库标识不符、账本错误、来源尝试标识错误、数据库已有确定用量、迟到的有效格式 3 终态均继续隔离。原始冲突字节、旧收件和人工金额不变。独占首份后冷启，释放后复核两次。历史合并缺失标记独立保留。修改预算修订令旧请求失效，不能借手工结算恢复旧权限。第二笔真实冲突与第一笔合法人工核对并存时，合法项保留用量和操作，异常项单独隔离，在线账本仍不完整，模拟账不受影响。库完整性与外键通过。
- [原有故障测试](./Checks/SqliteFaultChecks.cs)继续保护手工与确定用量冲突、原价与换算、跨日、文件占用和撤权。原第一轮专项继续保护流式上调与下调、独立收件、试聊解锁和无用量场景。原私聊、修订和执行器用例覆盖取消、权限变更、重生成显式采纳、手工与自动结算竞争。
- 原候选早期格式 1 留样取自第一轮 legacy-run/kill-early，只复制合成目录。另用本轮 seed 产生格式 2 留样。两者从合法 pending 调用正式人工核对，在提交返回后专用子进程立即退出，再冷启并连续两次复查，金额均为 ¥0.0009375，文件绑定不变，无误报。见 history.log 的 legacy 和 immediate 组。

### 保留的失败与调整

1. 首次定向 target.log 把更改预算修订与跨日核对合在同一样本。预算修订使 Fresh 复核失败，核对当下就已 stale，review=false、incomplete=false。保留该行为，拆成跨日和预算修订两组断言，未放宽原授权。第二次 receipt-r2.log 在混合账本创建第二个会话时未明确已有世界，应用按原约束拒绝。修正测试以当前世界、分支和独立实例建第二个会话，green.log 和 work-receipt-r2.log 各 162 项通过。以上均为测试设置问题。
2. 初次专项命令把 PowerShell 字符串按字符展开，executor 和 receipt-r1 误启全量。在核对具体启动时间、进程号及逐字符参数后只停止本次专用测试树，见 malformed-executor.log、malformed-receipt-r1.log 和 exits.txt 的 -1 两行。改为参数数组后重跑两项。Engineering.ps1 各子命令均成功，外层最初在工作副本读取上层日志失败，回到证据根目录复核。
3. 最终编译的 Checks 另复制到 red-final，仅换入 R1 原候选核心。VerifyRed.ps1 确认三组两次冷启的五个错误字段、一组无文件提示错误和各自异常断言。见 red-final-results.log 和 red-final-*.log。无文件对照在总控原脚本始终通过，新增提示检查单列。

## 5. 真实桌面人工核对

使用正常启动流程、真实本机服务、WebView2、原页面及 work 的 Debug Core.dll。仅在 gui 隔离副本增加点击、读屏、截图与正常退出观察器，禁用凭据读取回调并接入内存传输，未改产品和包内宿主。SampleBuild.ps1 在独立测试工程生成暂定 36/1 后锁内强退的 pending 合成留样，复制后启动。ObserveBuild.ps1、Observe.ps1、Observe.cs.txt 和 ui.log 保留操作与界面原文。

| 实测阶段 | 页面及持久化结果 |
|---|---|
| 设置 → 在线调用 → 在线预算与流水 | 一笔失败、未结算，今日和本月各预留 ¥0.08。在“核对用量”输入 36 和 6，缓存留空，点击“确认结算”一次 |
| 核对完成 | 手动核对、输入 36、输出 6、已结算 ¥0.0009375、已知 42 Token、未结算 0 笔、预留 ¥0.00，无历史异常提示 |
| 私聊 → 药商 → 在线私聊 | 仍仅一条合成用户消息。失败状态提示已手动核对，右侧最近在线金额和用量一致。“核对重试”可用，未点击。未生成或采纳回复 |
| 两次完全退出重开 | 三个独立进程 32884、376、29968 均正常退出，逐次独占打开租约确认释放。两次均复查费用页和原私聊。任务、流水、凭据与消息摘要一致，完整性和外键通过，传输总数保持 1 |

宿主实测均为 96 DPI、Web 1，客户区 1264×761。截图、日志与每次查库结果位于 [ui-2b60bc158f974364902438e9ecd245c2](./artifacts/p5-b1-r2/ui-2b60bc158f974364902438e9ecd245c2/)。可直接查看[核对表单](./artifacts/p5-b1-r2/ui-2b60bc158f974364902438e9ecd245c2/pay-form.png)、[重开两次后的汇总](./artifacts/p5-b1-r2/ui-2b60bc158f974364902438e9ecd245c2/second-totals.png)、[流水](./artifacts/p5-b1-r2/ui-2b60bc158f974364902438e9ecd245c2/second-paid.png)和[原私聊](./artifacts/p5-b1-r2/ui-2b60bc158f974364902438e9ecd245c2/second-chat.png)。原始宿主日志按代码页 936 保存，ui.log 是转码后的汇总。

## 6. 工程回归与内部候选

Windows x64 10.0.26100、PowerShell 7.7.0、.NET SDK 10.0.405、Node 24.16.0、npm 11.13.0。独立源码副本恢复 npm 锁文件与 NuGet 锁定依赖，使用本机缓存，未做联网依赖审计。各行均为本轮实际执行。比对基准复用 R1 日志，未用历史通过数替代本轮运行。

| 验收项 | 实测及交叉核对 |
|---|---|
| 工程 | npm ci、Node 107/107、vue-tsc、Vite、dotnet restore --locked-mode、dotnet build --no-restore 通过。.NET 0 警告 0 错误。Vite 仍有压缩后分块超过 500 kB 的提醒 |
| 完整 Checks | [1978 项](./artifacts/p5-b1-r2/all.log)，退出 0。按首条新增断言定位并连续比对 162 项，再逐条同序比对原 1816 项，数量、名称、顺序均一致 |
| 相关专项 | SQLite 273、第一轮 285、第二轮 162。执行器 64、模型 138、在线私聊 70、私聊 100、修订 51、角色试聊 51、流水并发 42、TP-01 子集 68、A31 子集 197、结构 61、创作 121 均通过。旧专项和 R1 对应日志逐条同序一致 |
| 二进制兼容 | preview.3 存档原 Core.dll，SHA-256 为 `22A3E41D7F72C05EC2C1938227B0BD2AD8F146D7F2684F2768558D6278BEEBFA`，兼容检查 54 项通过 |
| 启动 | Debug、Release EXE 分别验证专属默认目录、显式 DREAMFLOW_DATA 以及租约、数据库、浏览器目录。Release 的 Start-Preview.cmd 重开默认目录及显式覆盖通过。实际默认路径事先不存在，专为本轮新建并在验证后迁入测试目录 |
| 包内核心 | 原 SQLite 273、R1 285、R2 162 全部通过。各专项只在独立 Checks 副本加载与解压件字节相同的 Core.dll。观察器记录实际加载路径及摘要，子进程之前撤销环境设置。原总控探针使用单独的 runner 副本，采样与判定退出 0，4/4 通过。另在新目录再次解压校验并重放，4/4 通过 |

### 同版本重打包

[内部 ZIP](./artifacts/p5-b1-r2/pack/artifacts/DreamFlow-0.1.0-alpha.4-preview.5-win-x64.zip) 共 99,670,185 字节，441 个文件。使用新建的 pack 源码副本，打包前校验 232 项，再执行工程原 package.ps1。未覆盖前两次交付及总控证据。对照 R1，包内文件名完全一致，只有 Core 与 DreamFlow 的 DLL、PDB 及 portable.md 五份内容改变。压缩前目录和解压内容逐文件一致。文件路径、类型及变化文件的探针、密钥、库、测试与个人路径标记检查未发现夹带。原有桌面冒烟入口保留。未将本轮验证工程、故障注入、观察器、合成数据、凭据或日志装包。

| 文件 | SHA-256 |
|---|---|
| ZIP | `25FE7F28937B8EB9FEBFEBE4941F165614AC496E3C13BE504B283C150E778112` |
| Core.dll | `11038876D2BF52D6AC20D91D05A8FF638C8811475B553348077B7F9E29497027` |
| DreamFlow.exe | `B25E25FD7224BD838C9A2B909D685C91EB3472E3D8F36E001FFA99A39FABF4C9` |

包内核心在 same-core 和 zip-d0d797371fd647e5b4762444541f5099/runner 独立加载。路径与实际摘要分别见 [原 SQLite](./artifacts/p5-b1-r2/zip-sqlite-receipts.log)、[第一轮](./artifacts/p5-b1-r2/zip-receipt-r1.log)、[第二轮](./artifacts/p5-b1-r2/zip-receipt-r2.log)及[总控输出](./artifacts/p5-b1-r2/zip-d0d797371fd647e5b4762444541f5099/manual.log)。[留样索引](./artifacts/p5-b1-r2/sample-files.csv)覆盖五轮四组探针、十二组历史实验、桌面核对及初始种子共 34 份合成库。

### 桌面首跑和观察项

Debug 私聊 182、完整桌面 559。压缩前原脚本首次 559。解压到独立目录后依次完整 559、私聊 182、完整 559，三次合成数据和临时目录分别隔离，退出码全为 0。每次运行后重新核对 441 个文件的数量与摘要，未增删和改写。六组桌面共 24 次宿主，均为 96 DPI、Web 1，脚本错误和未处理拒绝均为 0。各组名称、顺序与对应基线逐条一致，见 [compare-release.log](./artifacts/p5-b1-r2/compare-release.log)。

此前观察的 `online multiline after shrinking again` 在六组均通过，`unsaved outfit text and images remain editable` 在四组完整流程均通过。保留各组首跑日志，未调整等待或删除断言。未能复现，无法判定 R1 早期失败原因，继续观察。两台显示器实测 96 和 144 DPI，**原生 120 DPI 未验**。物理断电、家用端长时间运行、复杂长断连及供应商真实扣费亦未验证。

## 7. 交接和建议

相对 R1 受审现场 8 改、3 新。产品修改限 Core/CallStore.cs、Core/ChatTurns.cs、Core/OnlineChat.cs，测试改 Checks/Program.cs 并新增两份正式 Checks。文档改技术设计、README、portable.md 和开发计划，新增本报告。相对 HEAD 24 改、11 未跟踪，保留原 32 项。完整工程与 work 逐字节核对，pack 只少最后补录的报告和计划内容。原件、暂存区和 git diff --check 复核见 [review.log](./artifacts/p5-b1-r2/review.log)。Git 提示 5 份已有 LF 文件将按本机配置转换为 CRLF，未做全文件换行改写。

- [本机证据索引和命令](./artifacts/p5-b1-r2/Evidence.md) 提供 [R1 增量](./artifacts/p5-b1-r2/increment.csv)、[HEAD 变更](./artifacts/p5-b1-r2/review.csv)、[完整工程](./artifacts/p5-b1-r2/project.csv)、[打包输入](./artifacts/p5-b1-r2/pack-input.csv)、[包内文件](./artifacts/p5-b1-r2/package-files.csv)、[证据](./artifacts/p5-b1-r2/evidence.csv)和同名 SHA-256 文件。报告本身也参与清单计算，摘要单独存放。
- 从具有本机验收材料的工程根目录用 PowerShell 7 执行 `pwsh -NoProfile -File '.\artifacts\p5-b1-r2\Recheck.ps1' -Full -Desktop`。省略开关只运行候选解压、文件核验和总控四组原探针。工程编译后可用 `dotnet run --project Checks --no-build -- --receipt-r2`，可选末尾追加 kill-early-1、no-seal-6、unknown-6、kill-early-6 中的一项。
- **建议送总控独立复验。** 新流程防误报达到本轮开发侧预期。历史已标记项无法仅靠现状安全解隔离，建议保持原样，若需处置再由总控和负责人明确历史证据要求及逐笔处理授权。未改变计费语义、授权范围、隐私边界、数据兼容性与核心架构。
- 001–003 已由总控关闭，004 待总控复验。第一批暂缓放行。未暂存、提交、推送、打标签、发布或外发。DF-022、DF-025、DF-130、完整 TP-01、C-03 长断连等跨阶段任务状态不变。停止于本轮交接，未开始第二批或 preview.6。
