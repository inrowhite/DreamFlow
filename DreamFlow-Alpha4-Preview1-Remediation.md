# DreamFlow 人物私聊 · preview.1 独立复核与整改

2026-12-24 · Windows x64 办公端 · 内部版本 `0.1.0-alpha.4-preview.1-fix.1` · 基线 `8567efd49d0083ce3580650355983e785a2f2109`

本轮范围限于 DF-022、025 现有本地模拟私聊、TP-01 和 A31 的相应部分。[首轮验证](./DreamFlow-Alpha4-Preview1-Verification.md)保存原包证据。本机原评审文件 `DreamFlow-PrivateChat-Review-v0.1.0-alpha.4-preview.1-Kimi.md` 的结论为 CONDITIONAL GO，SHA-256 为 `B17E425240AB4B3DB0CC7B501E55D3727A40AC3B8F3E3E9450BE66B6B62561A7`。原文单独保留。下文区分独立复现、静态判断、模拟和实际桌面观察。

## 一、逐项处置

| 编号 | 独立判断、原行为及证据 | 处理范围与回归结果 | 回归风险及后续节点 |
|---|---|---|---|
| CR-A4P1-001 | 采纳。第 13 版直写可显示孤儿结果，预填任务还可绕过只在更新时执行的检查。正常私聊入口未观察到伪造 | [迁移 14](./Core/ChatIntegrity.cs)核对参与者、当前轮、输入与模拟来源。拒绝错挂、无来源、创作结果、其他会话尚未消费的有效候选和替换绑定。正常回复、恢复均通过 | 过严规则会误拒有效历史。已验证带数据升级。preview.2 复查来源契约，preview.3 在线来源必须有独立规则 |
| CR-A4P1-002 | 采纳。旧库直写第二版后页面已变而 History 仍为 0。当前 API 没有编辑入口 | 迁移和 [ChatRooms](./Core/ChatRooms.cs)限第一版，校验轮次序号、历史及代次。停用触发历史推进。非法数字、追加及 REPLACE 被拒，旧候选失效 | 当前约束会拒绝未来合法修订。preview.4 须以显式采纳事务和新迁移开放，复测旧页、恢复与任务 |
| CR-A4P1-003 | 采纳。确定的测试假阳性，未证明原生产停止检查失效。隔离反例见下 | [等待执行结束](./Checks/ChatChecks.cs)覆盖业务回调和通知。[双顺序断言](./Checks/ChatRaces.cs)核对状态、总数、序号及对应结果。原实现通过，错误变体被捕获 | 受控屏障有超时上限，仅用于报错。后续真实群聊、事件及接管需重跑 TP-01 |
| CR-A4P1-004 | 采纳。旧 WebView2 延迟读取期间发生 7 次列表请求，后端 4 条、页面 2 条，释放旧快照后未追平 | [ChatPage](./Web/ChatPage.vue)按选择代次拒绝旧返回，加载和翻页后补读，刷新期间合并通知。延迟 A→B→A、旧回执、草稿与阅读位置均通过 | 额外读请求及长历史合并成本需测。preview.4 用实际修订重复交错测试 |
| CR-A4P1-005 | 采纳。原页缺少连接终止后的恢复入口。旧 503 断言无法证明状态变化，未单独跑原版四次耗尽 | [连接状态及单次启动](./Web/service.ts)和界面恢复按钮。WebView2 实际经历自动恢复、四次失败终止、手动重连、补取与后续独立推送 | 服务持续不可达时仍需重试。preview.3 核对断开后不得重放外发，封版复测长时休眠 |
| CR-A4P1-006 | 提前采纳。旧模板只读发生在等待发送回执阶段，旧脚本可绕开只读。没有据此认定生成阶段无法输入 | [发送快照](./Web/chatSend.ts)与[下一条输入](./Web/chatDrafts.ts)分开。WebView2 原生输入通道产生可信按键及编辑事件，迟到回执保留 abc 和光标。费用取消与拒绝保留原文 | 待确认快照和后续文字需要同时保护。preview.3 重验在线批准，封版补实体中文输入法 |
| CR-A4P1-007 | 采纳。旧分类及把执行命令当作查询的风险由源码确认。直接注入任务预留失败，旧库遗留一条无任务的 waiting | [只读核对与输入事务](./Core/ChatTurns.cs)、[HTTP](./Desktop/LocalServer.cs)、前端与副本分流。网络、500、507、异常体、明确拒绝及提交后错误通过。预留失败无重复消息、任务或费用 | 缺记录也可能仍在途。只有明确选择才可重发原操作。preview.3 需另验在线发送、超额、跨日与旧批准失效 |
| CR-A4P1-008 | 采纳。原检查点分别在迁移成功后、EF 跟踪后且保存前，属于证据缺口 | [结构和升级](./Checks/ChatIntegrityChecks.cs)在第 13、14 次 SQL 内失败。[进程强杀](./Checks/ChatCrash.cs)增加 SaveChanges 内、Commit 前后及通知边界。均通过 | 没有模拟物理介质损坏或数据库引擎内部断电。preview.3 接入前须在实际在线路径复跑收件、结算与业务提交 |
| CR-A4P1-009 | 提前采纳。锁住最后追加，旧收件将已落盘的前缀读成 Corrupt | [执行器](./Core/ModelCallExecutor.cs)和[日志](./Core/CallJournal.cs)仅对追加失败的草稿记录已确认长度和校验值。完整帧、断尾、额外未确认帧、前缀损坏、有无计量及通用草稿检查通过 | 旧收件缺少新边界时不猜测前缀。成功收件仍要求整份有效。preview.3 复测真实断流，保留临时文件原清理期限 |
| CR-A4P1-010 | 采纳。旧异常来源 JSON 直接抛错，任务与流水错配也可在启动读候选时逸出 | [CallStore](./Core/CallStore.cs)、[Billing](./Core/Billing.cs)、私聊按笔校验隔离。[混合库](./Checks/ReceiptChecks.cs)连续两次恢复，正常轮次只应用一次，坏记录保留并提示。缺表异常仍上抛 | 不猜测费用。无法可靠估价时拒绝新预留。旧库和手动核对已回归，preview.3 重验真实供应商收件及待核对流程 |
| CR-A4P1-011 | 提前采纳。原版真实窗口中锁定文件并拒绝草稿保存，旧窗仍被替换，最后输入未出现在重建页 | [宿主](./Desktop/Shell.cs)与[恢复副本](./Core/DraftJournal.cs)保留最新失败快照，冲刷不成功则暂停替换。写入屏障超时和真实文件锁通过。解锁后重建可找回最后一版 | 仅保护已到达宿主的快照。强制关机、断电、消息尚在渲染进程时仍可能丢失，封版前补生命周期实测 |
| CR-A4P1-012 | 采纳。原版任务建立前停止返回 false，数据库实际为 stopped | 停止事务按状态转换返回，任务号仅用于取消。HTTP 区分 stopped、ended 与 forbidden。屏障验证先停无任务、无预留，重复停止及先提交均不改写 | 取消不证明已发调用免费。preview.3 仍按真实用量或待核对处理 |
| CR-A4P1-013 | 采纳。原断言主要看最终 DOM 与 settled，未直接证明锚点、断开、计量及通知 | [桌面检查](./Desktop/ChatSmoke.cs)和 A31 直接检查连接、视口、可信输入、精确用量与来源、通知前后及操作重放。详见下节 | 进程实验观察业务通知回调，桌面另验 SignalR 到达。没有端到端恰好一次传输保证。封版复测系统 DPI、实体输入、休眠和长测 |
| CR-A4P1-014 | 保留观察。旧修订重放按摘要查找缺少索引，未实测出现用户可感知的延迟 | 未加索引，不清理永久操作记录。现有主键去重和重复开聊检查继续通过 | DF-067、069 按规模记录查询计划、延迟和写放大，再决定是否加索引。不阻塞 preview.2 |

## 二、兼容、故障及恢复边界

### 第 14 版

保留 [第十三次迁移](./Core/ChatSchema.cs) 原文件。第十四次追加 SQLite 视图与触发器，复用现有任务外键，避免重建相互引用的历史表。单独增加结果外键仍不能识别人物、会话、用途和尝试是否匹配。任务关联一经建立禁止换绑。使用已存在的事务，先保存正式消息及版本以核对候选，再保存轮次和结果状态，一并提交。断点测试验证中间状态对事务外不可见。

- 新库和第 1～13 版逐级迁移到 14，对照结构、触发器、外键和完整性。旧创作库尚无 ChatTurns，按迁移记录区分旧结构与已升级后异常缺表。
- 在合成 12 版库预置同名索引 IX_PrivatePair，在带聊天的 13 版库预置同名触发器 Chat14_Source。候选执行 SQL 已开始且尚未返回，SQLite 分别报告冲突。原库可读，备份通过校验且与故障前快照相同。首轮的 migration 和 switch 检查覆盖 SQL 完成后、切换前的中断。
- 去掉合成冲突后，核对 13 版用户与人物消息、消息版本、轮次、操作、草稿、光标、阅读位置、合成图片引用及字节、任务和两个账本。异常第二版触发 invalid_chat_history，阻断切换并保留原数据。没有静默清理、降版或对个人试用库运行迁移。
- 输入已提交而任务建立失败时，按已提交返回核对结果，无任务轮次转失败，用户可单独重试回复。若库本身暂不可用，重启再核对。未找到原操作仍可能处于执行中。查询不产生任何发送、预留或新回执。恢复副本只提供查看、核对及移除。
- 同时检查启动顺序中的模拟账本、在线账本和私聊恢复。来源、任务、尝试、结果、费用及收件异常按笔保留，记录本地诊断，隐藏不可信片段，禁止相关重试及错误补录。没有把数据库系统性错误转成正常启动。合成在线账本只用内存传输和样例数据。

### TP-01 受控反例

在两个隔离源码副本保留第 13 版数据库，只将当前轮次判定故意放宽至可接受 stopped。在业务提交前挂起，等待停止完成后放行。原测试退出 0 且 42 项均通过，附加观察得到 `state=stopped result=applied replies=1`。仅换入补强等待和断言后，前 31 项通过，第 32 项抛出 `TP01 stop wins without commit, observed (21, 21, 1, stopped, applied)`。两次都没有依赖第 14 版的保护。隔离副本已撤销错误条件，工作区始终要求 waiting。

正向测试等待对应任务的执行、业务回调及通知结束，重新打开数据库检查。先停必须保持原序号和消息总数，对应人物消息零条，轮次 stopped、结果 stale。先提交必须只增加一个序号和一条消息，轮次与结果均 applied。任务建立前停止通过独立屏障验证。保留三会话六种提交顺序及权限撤销等回归。日程、获知、群组和控制切换仍有替身，不能据此关闭跨阶段 TP-01。

### A31 及桌面

- 每处强杀独立进程，每次连续两轮恢复，重放原始 ChatSend。共 14 个私聊断点。input、reserved、sent、streaming 应分别为无流水、已释放、待核对、待核对，轮次 failed。received、accounted、finished、before-chat、writing-chat、saving-chat、saved-chat、committed-chat、notifying-chat、notified-chat 都应恢复到已应用且只有一条人物回复。
- writing-chat 只到 EF 变更跟踪。saving-chat 用临时 SQLite AFTER INSERT 触发器在 SaveChanges 内停住。saved-chat 位于所有 SaveChanges 后与 Commit 前。committed-chat 在提交返回后。恢复前直接读库，前两者仅有用户消息及候选，提交后为完整已应用态。未在 SQLite 内部提交指令或实际磁盘写入时断电。
- 核对输入 40、输出 5、缓存 0，按原价快照计算金额。对照消息、操作摘要、轮次、任务、尝试、结果、来源用途和流水身份。检查传输计数、消息序号及第二轮快照。通知回调写入前后强杀，未写入为零次、已写入为一次，恢复与重放不补发重复通知。窗口重新读取持久状态，不依赖遗漏的推送。
- 桌面在独立临时库运行。WebView2 通过浏览器输入协议产生三次可信 keydown 与 input，回执挂起时输入 abc，回执返回后文字和光标仍在。组合输入状态另用合成事件验证。服务器已提交后改回 HTTP 507，双击核对只有一笔原发送和一笔只读查询，命令相同。
- 拦截真实长轮询。一次自动重连成功，再断开并让四次协商均失败。观察到断开状态、发送不可用和手动入口。断开期间插入第 5、6 条，双击恢复仅新增一次成功协商，页面主动补齐。延迟两次选择读取并逆序释放，期间加入第 7～94 条及五次后台通知。向前分页时第 55 条位置误差小于 2 CSS 像素，切回时第 15 条与容器顶部误差小于 2 像素。跳至最新后独立追加第 95 条并通过真实 Hub 推送，最新行可见，距底小于 5 像素。

## 三、复验与改动清单

命令见 [README](./README.md)。本机使用 .NET SDK 10.0.405、Node.js 24.16.0、npm 11.13.0，所有资料均为临时库中的合成样例。以下日志链接仅在本机忽略目录中可用，不随源码或程序包分发。专项已计入完整测试，不累加。

| 验证 | 本机记录 |
|---|---|
| 故障复现 | [旧版数据及任务探针](./artifacts/a4p1-fix-80e689a3/old-probe.log)、[旧桌面探针](./artifacts/a4p1-fix-80e689a3/old-desktop.log)、[反例未被旧断言发现](./artifacts/a4p1-fix-80e689a3/mut-old.log)、[补强后按预期失败](./artifacts/a4p1-fix-80e689a3/mut-strengthened.log) |
| 锁定还原和构建 | 新目录按工作区清单复制工程、依赖锁和图标，含未跟踪源码。离线 npm ci、[前端测试 40/40](./artifacts/a4p1-fix-80e689a3/node.log)、[vue-tsc 和 Vite](./artifacts/a4p1-fix-80e689a3/web.log)、dotnet restore --locked-mode、完整构建通过。.NET 零警告零错误。Vite 保留主包体积提示，未做联网依赖审计 |
| 私聊及底层 | [私聊 100](./artifacts/a4p1-fix-80e689a3/verify-chat.log)、[TP-01 42](./artifacts/a4p1-fix-80e689a3/verify-tp01.log)、[结构升级 49](./artifacts/a4p1-fix-80e689a3/verify-schema.log)、[执行器 64](./artifacts/a4p1-fix-80e689a3/verify-executor.log) |
| 崩溃恢复 | [A31 94](./artifacts/a4p1-fix-80e689a3/verify-a31.log)，包括原有网关、多任务、创作及新增私聊断点。结果均来自模拟源或内存 HTTP |
| 既有能力 | [模拟模型与账本 138](./artifacts/a4p1-fix-80e689a3/verify-models.log)、[AI 创作 121](./artifacts/a4p1-fix-80e689a3/verify-creation.log)。[完整 Checks 843](./artifacts/a4p1-fix-80e689a3/clean-full.log) 覆盖世界、人物、权限、图片、草稿、工作区、备份、并发和进程恢复，退出码 0 |
| WinForms 与 WebView2 | [Debug 433](./artifacts/a4p1-fix-80e689a3/ui04.log)、[自包含目录 433](./artifacts/439e040c14d14bb2ad68752bd849cba3/smoke.log)。本机 96 DPI、六档窗口及 WebView2 内部 125% 缩放。[1366 窗口](./artifacts/a4p1-fix-80e689a3/ui04.chat-1366.png) |
| 桌面验收中的发现 | 首次自包含运行在改选方向后提前点击留稿。补验又在撤回后过早点击放弃。CreationStudio 先替换文字，再等待任务刷新和解锁。桌面脚本需等到对应按钮实际可用。仅改测试条件，保留放弃后原型数不变、留稿可恢复等原断言，未调整创作交互或增加固定等待 |

完整 Checks 在独立目录运行，最后两条针对实际费用外键和异常来源的断言已计入。此后仅调整 Desktop/CreationSmoke.cs 的按钮可用条件，已同步并重建该目录的桌面工程。工程、锁文件和图标共 144 份文件逐一与当前工作区相符。Vite 主包 500.23 kB，保留现有体积提示。

### 相对本次整改开始的改动

依据接手时工作区文件 SHA-256 比对，包含首轮已有但未跟踪的文件。Git HEAD 仍为 alpha.3，直接查看 git diff 会漏掉未跟踪内容。已存在的两份原评审材料未修改。

| 分类 | 文件 |
|---|---|
| 新增 6 份 | [Checks/ChatIntegrityChecks.cs](./Checks/ChatIntegrityChecks.cs)、[Checks/ReceiptChecks.cs](./Checks/ReceiptChecks.cs)、[Core/ChatIntegrity.cs](./Core/ChatIntegrity.cs)、[DreamFlow-Alpha4-Preview1-Remediation.md](./DreamFlow-Alpha4-Preview1-Remediation.md)、[Web/chatSend.ts](./Web/chatSend.ts)、[Web/tests/chat-flow.test.mjs](./Web/tests/chat-flow.test.mjs) |
| 修改 · Core | [Core/Billing.cs](./Core/Billing.cs)、[Core/CallJournal.cs](./Core/CallJournal.cs)、[Core/CallStore.cs](./Core/CallStore.cs)、[Core/ChatRooms.cs](./Core/ChatRooms.cs)、[Core/ChatTurns.cs](./Core/ChatTurns.cs)、[Core/DraftJournal.cs](./Core/DraftJournal.cs)、[Core/ModelCallExecutor.cs](./Core/ModelCallExecutor.cs)、[Core/ModelGateway.cs](./Core/ModelGateway.cs)、[Core/ModelRequests.cs](./Core/ModelRequests.cs)、[Core/Writes.cs](./Core/Writes.cs) |
| 修改 · Desktop | [Desktop/ChatSmoke.cs](./Desktop/ChatSmoke.cs)、[Desktop/CreationSmoke.cs](./Desktop/CreationSmoke.cs)、[Desktop/LocalServer.cs](./Desktop/LocalServer.cs)、[Desktop/Program.cs](./Desktop/Program.cs)、[Desktop/Shell.cs](./Desktop/Shell.cs) |
| 修改 · Web | [Web/App.vue](./Web/App.vue)、[Web/ChatPage.vue](./Web/ChatPage.vue)、[Web/chat.css](./Web/chat.css)、[Web/chat.ts](./Web/chat.ts)、[Web/chatDrafts.ts](./Web/chatDrafts.ts)、[Web/service.ts](./Web/service.ts)、[Web/workspace.ts](./Web/workspace.ts) |
| 修改 · Checks | [Checks/ChatChecks.cs](./Checks/ChatChecks.cs)、[Checks/ChatCrash.cs](./Checks/ChatCrash.cs)、[Checks/ChatRaces.cs](./Checks/ChatRaces.cs)、[Checks/Program.cs](./Checks/Program.cs)、[Checks/SchemaChecks.cs](./Checks/SchemaChecks.cs) |
| 修改 · 文档与版本 | [Directory.Build.props](./Directory.Build.props)、[DreamFlow-Alpha4-Preview1-Verification.md](./DreamFlow-Alpha4-Preview1-Verification.md)、[DreamFlow-Development-Plan.md](./DreamFlow-Development-Plan.md)、[DreamFlow-PRD.md](./DreamFlow-PRD.md)、[DreamFlow-Technical-Design.md](./DreamFlow-Technical-Design.md)、[DreamFlow-UI-Design.md](./DreamFlow-UI-Design.md)、[README.md](./README.md)、[portable.md](./portable.md) |

修改 35 份，新增 6 份。工作区相对 HEAD 另含首轮私聊开发内容。进入 Git 操作前应核对所有未跟踪项并单独判断原始评审材料是否适合共享。本机日志、截图、临时源码、发布目录、安装包、数据库及备份均不属于源码清单。


## 四、内部整改包

- [Windows x64 自包含 ZIP](./artifacts/DreamFlow-0.1.0-alpha.4-preview.1-fix.1-win-x64.zip)，99,316,734 字节。SHA-256 为 `EF09E3D3EF80D9C97531DB0CCA4B4D965B9A0B0CB90D921682FE42905229467A`。
- [发布目录](./artifacts/439e040c14d14bb2ad68752bd849cba3/DreamFlow-0.1.0-alpha.4-preview.1-fix.1-win-x64/) 与[独立解压清单](./artifacts/a4p1-fix-80e689a3/unpacked-16fe02389bda48d9af73253e47774afc/inventory.sha256)共 441 个文件，逐一核对相对路径和 SHA-256。只有 deps 与 runtimeconfig 两个程序 JSON，未打包本机资料、恢复副本、数据库、凭据、日志或依赖缓存。EXE 产品版本为 `0.1.0-alpha.4-preview.1-fix.1`，附带的 Git 元数据指向旧 HEAD，单凭该提交无法重建此次未提交的程序。
- [原 preview.1](./artifacts/DreamFlow-0.1.0-alpha.4-preview.1-win-x64.zip) 的 SHA-256 仍为 `B0E3EBE5CBD74A364B10307C6FF631EE2A1BAA778515BA8605BB50D27B33610F`。[alpha.3](./artifacts/DreamFlow-0.1.0-alpha.3-win-x64.zip) 仍为 `8706D9017527431960AE61C0D5788A62EDD2F2327787051BAE496CAB5ED925EB`。
- 试用前在原版备份，从托盘完全退出。解压到新目录，通过 `Start-Preview.cmd` 继续使用 `%LOCALAPPDATA%\DreamFlow.Alpha4Preview`。完成迁移后不要再用旧程序打开该库。需要回到旧程序时保留升级后的数据，使用升级前的独立备份。冒烟运行使用临时目录，启动脚本只核对内容与哈希，没有用脚本打开已有试用数据。


### 验收结论与停止位置

[独立解压后的桌面实测](./artifacts/a4p1-fix-80e689a3/unpacked-16fe02389bda48d9af73253e47774afc/smoke.log)通过 433 项，退出码 0。解压后从隔离目录运行程序，退出后再次逐文件比对，未改变应用目录。Debug、自包含和解压版三次最终运行均通过方向留稿、撤回、放弃不建原型、两人多轮模拟聊天及历史恢复。独立解压包仅用于本轮内部试用。

具备建立 preview.1 本地模拟阶段性基线的技术条件。当前没有需要改变 D1～D6、数据兼容策略、隐私或付费规则的待决问题。作者验收后，可单独授权 Git 操作和 preview.2 上下文核对。跨阶段任务仍开放，节点见[开发计划](./DreamFlow-Development-Plan.md#alpha4-已确认路线与独立复核)。未做真实联网生成、实体输入法、系统 120 DPI、真实关机断电、第二机和长期性能验收。未开启 preview.2、alpha.5 或正式发布。
