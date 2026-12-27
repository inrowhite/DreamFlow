# DreamFlow v0.1.0-alpha.4-preview.4 专项评审整改验收

2026-12-26 · 家用端 Windows x64 · 开发会话记录，待项目总控独立复验

## 1. 背景与范围

[开发时的验收记录](./DreamFlow-Alpha4-Preview4-Verification.md)保留原样。Kimi 独立评审后，总控复核原始探针和产品实现，裁定本次只处理 CR-A4P4-001（P1）与 CR-A4P4-002（P2）。本轮没有确认 P0。数据库保持第 16 版，PRD、模型授权、预算、费用、备份及正式私聊的产品规则不变。

## 2. 工程基线与证据身份

- 正式工作区为 DreamFlow 仓库根目录，分支 `main`，HEAD 为 `9329213d49fb7d36da1b2e9344abcf536c1011b4`。开始前核过状态、日志、工作区及暂存差异、未跟踪文件。HEAD 只含上一阶段成果。本轮在 39 个已修改、9 个未跟踪文件之上增量处理，开始时暂存区为空。
- 下文所有路径相对仓库根目录。原始评审目录 K 为 `artifacts/kimi-a4p4/62b5885543534799a0f3c0616a7dc7c5/`。开发证据在 `artifacts/p4-local/`。本次日志、留样副本、探针与产物目录 R 为 `artifacts/p4-remediation/`。这些目录均忽略，留在本机。
- K 中 `source-manifest-sha256.txt` 的 211 行与开始时源码逐文件相符。按文件名进行区分大小写的序号排序（Ordinal），行以 LF 连接、末尾不追加换行的 SHA-256 为 `5EB4765A6C503B5080DF4721DE89215BC2966DFD86269EF3BA32A61C29946D09`。R 中 `baseline.log` 的 baseline 字段是清单文件自身的原始字节摘要 `A252F8F6062C5DE414AC104D7CE5EA288DE98E9AE05FF2E1A825896856875F22`。Git、清单与包分别核对。
- 原送审包 `artifacts/DreamFlow-0.1.0-alpha.4-preview.4-win-x64.zip` 的 SHA-256 为 `A8958FC1A61D3DE608AA72B54E4CDD6ADCB2C0827E10C994A963878311C00B7D`，仅作历史留证。

## 3. 原始评审及总控追加发现

K 中 `DreamFlow-PrivateChat-Review-v0.1.0-alpha.4-preview.4-Kimi.md`、`probe-src/Checks/Program.cs`、`probe-independent.log`、`baseline-runs.txt`、清单和对应专项、桌面日志为只读依据。Kimi 在独占合成索引后，两条清理路径均得到共享冲突。总控将 C-03 中草稿已落盘但客户端停留旧版本的可复现问题追加为 P2。没有据此认定永久丢稿。Kimi 的 96 DPI 记录与上一阶段开发时的 120 DPI 记录各自保留。

## 4. CR-A4P4-001 · 单文件故障隔离

### 复现与根因

在 [TrialRecoveryChecks](./Checks/TrialRecoveryChecks.cs) 创建临时库，写入损坏的 `character-*.json`，以 `FileShare.None` 打开，依次执行启动及退出清理。在修改产品代码前运行 `dotnet run --project Checks --no-build -- --trial-recovery`，两次都得到 `IOException 0x80070020`，断言失败，退出码 -532462766。见 R 中 `red-001.log`。

原 [CharacterTrials](./Core/CharacterTrials.cs) 只隔离 JSON 解析错误。单个读删失败可以越过整个扫描，启动时在两本账恢复前中止，完全退出时从 LocalServer 释放路径逃逸。仅跳过读取又会使有效操作号在保留集合中缺失，错误清掉正文和候选。

### 修改及有效记录保护

- 对单个索引和分片的 I/O、访问拒绝分开处理。仅明确缺失时按缺失处理。暂不可读时给出可恢复提示，拒绝建空会话覆盖。目录枚举、数据库初始化和查询错误继续上报。未引入后台上报。
- 先扫描索引，再处理分片。可读有效索引保留操作号。暂不可读的路径用已验证流水的用途、卡、修订、模式反推，保守保护可能被引用的操作及候选。可确定无关的损坏索引、过期项、半写入文件和分片继续清理。服务端保留重试标志，即使只剩孤立分片也再扫描。
- 托盘不触发退出清理。完全退出在删除索引前建立同名加 `.closed` 的空目录，位于 Temp，不含正文。删除阻塞时保留意图，读路径和下次启动拒绝将其当成崩溃恢复稿。无退出意图的异常重启仍按原绝对期限恢复。期限由首存决定，阻塞只会推迟物理删除。
- [Checks 入口](./Checks/Program.cs)、[人物试聊检查](./Checks/CharacterTrialChecks.cs)和新增专项覆盖上述根因。[桌面入口](./Desktop/Program.cs)和[桌面交互](./Desktop/ChatSmoke.cs)在独立冒烟资料中持锁启动、解除后重启，核对托盘和正式私聊。常规入口不注入故障。

### 实测与边界

R 中 `trial-recovery.log` 共 28 项。覆盖损坏、只读、有效草稿、带已完成回复、半写入索引、关联分片、不同文件名位置的混合批次，核对被占用时不能覆盖，解除后回复原文、草稿、候选和单笔费用都在。还覆盖运行中清理、超期锁定、只剩分片时重试、正常退出遗留、异常中断连启两次、其他人物、正式会话和双账恢复。首轮修复中间结果另见 `l1-001.log`。进程级验证见下文。持续占用会使明文物理残留至解锁，整个目录无法写入、磁盘损坏等系统故障不属于单文件保证。

## 5. CR-A4P4-002 · 草稿回执与发送回执分别核对

### 复现与根因

[组件故障注入](./Web/tests/character-trial.test.mjs) 编译真实 [CharacterTrial.vue](./Web/CharacterTrial.vue) 的脚本，用 Vue 响应式状态和内存接口控制落盘顺序、丢回包和重连。版本 0 输入，服务端提交为版本 1 后丢弃响应，分别触发重连、预览、切换和关闭。旧页面刷新可能只替换消息，保存仍携带 0。后端拒绝旧版本后，依赖保存的动作均受阻。整改前第一批 17 例通过 6、失败 11，退出 1，正常保存对照通过，详见 R 中 `red-002.log`。后补四例仅计入整改后结果。

### 恢复设计

1. 客户端分别保存已确认正文和版本、发出的快照、仍在编辑的输入。串行提交时只确认对应快照。异常后重读同一上下文的 page。原版加一且文字等于快照才认定已保存，无须重写。未推进时保留输入，可明确重试。外部变化保留两稿，由用户选择采用已保存稿或以核对过的版本保存当前输入，仍执行服务端版本检查。
2. 保存中继续输入时优先保留最新文字。切换、关闭或重开会使旧回执失效。同一上下文的读请求按序核对。断开撤销预览，重连核对。卡、最新稿、模拟及在线隔离。
3. 发送以预览操作号核对。明确业务拒绝按拒绝处理。回执不明时只查询，不调用 send。已建立的原操作须有对应流水。后端在试聊串行区核对无对应任务且无该笔预留，原稿与回滚操作号一起写回 Temp，方可据此解除未知。已回滚的旧预览失效，下一次发送须重新预览及确认。无证据时可以关闭，当前页面运行期只在内存保留未确认操作号及期限，重开同一试聊继续核对。页面重建后以服务端持久记录为准，没有承诺跨崩溃保存尚未到达后端的本地输入或操作号。

### 实测与边界

- R 中 `w2-trial.log` 和统一测试文件行尾后的 `final-component.log` 均为 21/21。含正常、已写丢包、未到达、写失败、版本冲突、后续输入、重连早于回包、逆序读取、卡或稿切换、模拟与在线、核对期间关闭重开、发送已受理、回滚、未知及错误操作号。重复核对不新增模型请求、费用或消息。
- [服务端](./Core/CharacterTrials.cs)和 [Checks](./Checks/CharacterTrialChecks.cs) 验证回滚凭据、原版本、原稿及旧预览不可重用。保留既有 LocalServer 路由。桌面冒烟只在隔离资料中丢弃实际保存及发送回执，并用临时测试触发器拒绝预留，随后移除。真实页面验证从回滚恢复、手动重新预览、连续点击仍只有一笔受理及一条回复。见 `chat.log`、`c96.chat-trial-busy.png`、`c96.chat-trial-rollback.png`。
- 若无法取得可靠状态或连回滚凭据也写不入，不以缺少任务推断允许重发。长时间断线叠加存储故障仍需扩展验证。

## 6. 费用、权限和隐私

全部为虚构数据、隔离库、本地模拟或内存 HTTP。未读取个人凭据、未打开个人库、未发真实模型请求，未修改历史第七笔待核对。核对、重连、清理和重启均不触发补发。已发未获用量保留预留和待核对，已发生的费用不因删除正文而释放。过期后迟到用量可结算，试聊文件不得重建。绝对 24 小时边界用受控时间和真实文件验证。原有模拟与在线分账、授权资料筛选、费用二次批准、备份排除正文、转入私聊不带历史继续验证。依据见 R 中 `character-trial.log`、`trial-recovery.log`、`revisions.log`、`full.log` 和 `chat.log`。

## 7. 锁定还原、构建与自动化

家用端复用本机工具及缓存。Git 2.56.0.windows.4、.NET SDK 10.0.405、Node.js 24.16.0、npm 11.13.0、Windows x64 与 WebView2 Evergreen。运行时前端先构建，后构建桌面端。另在 R 中 `source/` 全新源码副本锁定安装，发布继续使用原脚本。记录以各进程最终退出状态为准，专项存在重叠，不能相加。表中文件均在 R 中，命令摘要另见 `runs.txt`。

| 项目与实际命令 | 原通过数 | 本轮通过数 | 退出码 | 日志 |
|---|---:|---:|---:|---|
| 新副本 `npm.cmd --prefix Web ci --offline --no-audit --no-fund` | — | 103 个依赖 | 0 | ci.log |
| `node --test Web/tests/character-trial.test.mjs` | 新增 | 21 | 0 | w2-trial.log |
| `node --test Web/tests/*.test.mjs` | 47 | 68 | 0 | node.log |
| `npm.cmd --prefix Web exec --offline -- vue-tsc --noEmit -p Web/tsconfig.json` | — | 通过 | 0 | typecheck.log |
| `npm.cmd --prefix Web run build` | — | 通过 | 0 | web.log、copy-web.log |
| `dotnet restore --locked-mode` | — | 通过 | 0 | restore.log、copy-restore.log |
| `dotnet build --no-restore` | — | 0 警告、0 错误 | 0 | build.log、copy-build.log |
| `dotnet run --project Checks --no-build -- --trial-recovery` | 新增 | 28 | 0 | trial-recovery.log |
| `dotnet run --project Checks --no-build -- --character-trial` | 21 | 51 | 0 | character-trial.log |
| `dotnet run --project Checks --no-build -- --revisions` | 51 | 51 | 0 | revisions.log |
| `dotnet run --project Checks --no-build -- --schema` | 61 | 61 | 0 | schema.log |
| `dotnet run --project Checks --no-build -- --v15 artifacts/p4-local/db15` | 26 | 26 | 0 | v15.log |
| 旧估算合成重放 | 54 | 54 | 0 | legacy-sim/replay.log |
| `dotnet run --project Checks --no-build` | 1186 | 1216 | 0 | full.log，292 秒 |

Vite 仍有大于 500 kB 的分块提示。V15 使用 preview.3-fix.1 的四组隔离样本并在副本升级。旧口径另复制原开发验证的合成生产者到 R 中 `legacy-sim/gen`，在 `replica` 用当前消费者复跑原八组检测，专用接线仅在验证副本使用。原工程 `--preview3-compat` 保留原 DLL 摘要检查，缺少整改前 preview.3 Core.dll，本轮未执行原二进制验证。

## 8. WinForms、WebView2、本机服务与系统 DPI

- `dotnet run --project Desktop --no-build -- --chat-smoke` 从 155 到 167 项，退出 0，见 `chat.log`。此前带图中间验证在 `d1.log`，最终 96 DPI 截图取自 `c96.*.png`。
- `dotnet run --project Desktop --no-build -- --smoke` 在 96 DPI、五次宿主记录均为 96 / 1。单独运行从 525 到 537 项，退出 0，见 `full96-solo.log`。本轮该次用进程变量 `DREAMFLOW_PREVIEW` 指向 R 中 c96 截图前缀。
- 保留两次失败记录。与完整 Checks 同期，`full96.log` 在 237 项后等待模拟 TP 结果及用量超时，退出 1。对应临时库仅一笔模拟在线流水，已结算成功，见 `failed-smoke-audit.log`。`full96-rerun.log` 越过前一检查，在 252 项后二次唤回核对可见窗口的输入及重载次数失败，退出 1，位置为 ReopenSmoke.Visible 第 52 行。未取得足以确定具体原因的证据。未更改这两处断言、超时或相关产品逻辑。后续同一构建串行全跑通过，建议总控独立观察稳定性。
- `dotnet run --project Desktop --no-build -e DREAMFLOW_SMOKE_DPI=120 -- --smoke` 在用户手动切换系统 125% 后执行。系统查询为 120，五次宿主采样均为 120 / 1.25。环境变量用于校验。原 525 项，现 537 项，退出 0，见 `full120.log`。已提醒用户可恢复缩放。
- HOME-001 复用此前家用端原生探针，在 R 中 `probes/` 用当前源码和前端构建，仅对测试窗触发原生 Windows 文件对话框。96 DPI 下，角色与外观 10、世界与个人资料 4、相册 2，共 16 次 Esc 或取消后原稿保留，三组退出 0，见 `probe-96.log`、`probe-world-96.log`、`probe-album-96.log`。探针首次准备时路径变量未就绪，构建未开始，见 `probe-build.log`。核对内容和生成时间后，将误生成在盘根和仓库根的本轮辅助文件移回忽略目录，未替换原文件。隔离重建见 `probe-build2.log`。
- HOME-002 复用低窗随手记探针，两档分别退出 0。见 `probe-note-96.log`、`probe-note-120.log` 和同前缀截图。下表尺寸均为真实窗口，消息区与输入框取聚焦多行状态，单位为 CSS 像素。四组最终估算可见，价格和页面均容纳，随手记测量无横向溢出。

| 宿主 DPI | 窗口 | 页面 | 消息区高 | 私聊输入高 | 随手记输入高 |
|---:|---|---|---:|---:|---:|
| 96 | 720×480 | 704×441 | 126 | 88 | 120 |
| 96 | 930×500 | 914×461 | 142 | 92 | 140 |
| 120 | 720×480 | 562×347 | 92 | 69 | 99 |
| 120 | 930×500 | 730×363 | 105 | 73 | 115 |

## 9. 评审整改后的有效内部体验包

- **仅此路径为本轮新包**　`artifacts/p4-remediation/DreamFlow-0.1.0-alpha.4-preview.4-win-x64.zip`，99,625,281 字节，SHA-256 为 `747BEDF080754E3B52B31AC1B6F33E52044018DFE807625CF0BC1714B65C9B2A`。版本仍为 0.1.0-alpha.4-preview.4。程序版本元数据中的提交号是基线 HEAD，本机未提交的修复以工作区清单和 ZIP 摘要为准。
- R 中 `source-match.log` 对照 非文档文件及随包说明共 178 项，差异 0。只在该副本内执行 `pwsh -NoProfile -File ./package.ps1`，使用原脚本、自包含 win-x64、Release、锁定还原，退出 0。压缩前 `DreamFlow.exe --smoke` 从 525 到 537，退出 0，五次采样 120 / 1.25。见 `package.log` 和 `source/artifacts/a75f247c27c044358b7a4ec1c8b208d7/smoke.log`、同目录 `smoke-errors.log`。
- 解压前验证 443 个条目，均在预期单一根目录，无绝对路径、回退、跨盘、大小写重复及可疑数据路径。独立解压至 R 中 `expanded/DreamFlow-0.1.0-alpha.4-preview.4-win-x64/`。441 个文件逐个与发布目录比对 SHA-256 全部相同。核对扩展名、路径、两个运行时 JSON、14 个明文文件及常见凭据特征。未见数据库、日志、私人资料、用户配置、密钥、备份或临时试聊内容。见 `zip-files.txt`（部分类型清单）、`hash.log`、`unpacked-manifest.txt`、`package-audit.log`。
- 核对 Release 默认目录为 `%LOCALAPPDATA%\DreamFlow.Alpha4Preview4`，只取配置值。实际脚本演练指定 R 中 `launch-1/local` 作为该进程的 LOCALAPPDATA，故意继承一个冲突的 DREAMFLOW_DATA 目录，验证该目录未创建。普通启动只用本次生成的合成资料。
- R 中 `verify-launch.ps1` 通过独立 PowerShell 进程持有真实独占锁，调用解压版 `Start-Preview.cmd`。外置测试钩子 `launcher-test/StartupHook.cs` 仅对本次子进程生效，观察真实 WinForms 窗口 Ready，触发关窗及托盘菜单「完全退出」，不替换业务、清理或服务代码，不写入包。第二进程在进入主程序前短暂停留，供探针取得进程句柄。GUI 进程单独等待并取退出码。
- `launcher-1.log` 中，`seed/` 先建一条已完成模拟回复和草稿。有效索引、损坏索引及 .new 同时被锁时进程 15852 就绪，关窗到托盘保留分片。再运行脚本，第二个 GUI 进程 37824 退出 0，原进程 15852 恢复且无双开。退出前另锁分片，完全退出 0，留下符合预期的待删标记。解锁后 30716 启动，索引、损坏文件、半写入、分片和标记均清除，随后完全退出 0。三次脚本均退出 0。只读复查为 16 次迁移、1 笔预置模拟任务、0 条正式会话、0 笔在线流水。
- 独立解压的 `DreamFlow.exe --smoke` 直接使用 `Start-Process -WindowStyle Hidden -PassThru -Wait`，分别保留 stdout、stderr，等实际进程退出。首跑失败见下。相同解压目录、不带测试钩子、不改程序及断言复跑，五次采样 120 / 1.25，原 525 项，现 537 项，退出 0，见 `unzip-rerun.log`、`unzip-rerun-errors.log`。

### 桌面稳定性观察

- 解压版首跑在 120 DPI 通过 252 项后出现与 `full96-rerun.log` 相同的 `InvalidOperationException 52`。见 `unzip-smoke.log`、`unzip-errors.log`，进程退出 1。该次未同时运行 Checks，不能据并行负载解释。第 52 行把「重载次数为零」和「输入与启动前完全相同」作为一个断言。原始失败记录不能确定哪一项不满足，也不能据此断言已丢稿。
- 为区分两种情况，在 R 中 `diag/` 单独复制并只诊断相关一般桌面流程，记录连接变更、窗口状态、刷新次数及输入长度，不记录输入正文。四次均看到窗口可见、未重载、输入仍关联且前后相同，长度都是 480。见 `diag-1.log` 至 `diag-4.log`。该诊断在核对后提前结束首次窗口，后续重启检查缺少其前置写入，四次均报 `FAIL workspace restart`。只用唤回处的采样，不计为完整回归或通过次数。所有正式回归和交付包均使用原断言与原流程。
- 另在真实解压版用 `verify-visible.ps1` 和外置 `visibility-test/StartupHook.cs` 只对合成库注入随手记保存失败，在原窗口可见时连续五次运行 Start-Preview.cmd。原窗口 37480，五个二次 GUI 进程均退出 0。每次重载计数 0、输入长度 480、原编辑框仍在、字符完全相同、保留失败提示且已连接。之后恢复保存接口，托盘退出及解锁重启均退出 0。详见 `launcher-v1.log`。该组验证未能确定原失败的原因，建议总控保留独立复查。
- R 中 `coverage.log` 对比原开发通过项名称和相对顺序。Node、完整 Checks、相关专项、两档桌面及解压版的原有通过项全部保留。新包压缩前和解压复跑的 537 项顺序相同。所有运行结束后解压目录仍为 441 个文件，摘要变化 0。

## 10. 未验证与延期

| 类别 | 保留事项 |
|---|---|
| 整改范围 | 两项正式缺陷的最小矩阵均已复验。两次 96 DPI 和一次 120 DPI 解压版失败保留为独立观察项，不能据后续通过排除全部时序风险。 |
| 实际环境 | C-02 缺原 preview.3 Core.dll，不能用合成 54 项取代原包验证。此轮只在家用端执行，未做办公端同步。文件期限使用受控时间，未连续跑满 24 小时。 |
| 费用和隐私 | C-01 未获得真实模型授权。历史第七笔未知用量保持待核对。未执行真实计费、真实重试、插话或更换真实供应商。 |
| 总控延期 | C-03 更长断连、多故障交错与扩展压力。C-04 保留 DF-141 实体中文输入法剩余场景、真实位图粘贴、实际物理断电、休眠、24 小时持续运行、TP-01 全阶段、TP-07 长跑、CR-A4P1-014 大库性能及 DF-129、DF-130 跨阶段事项。 |

## 11. 最终工作区与复验建议

- HEAD、分支与暂存状态不变。对 Git 基线共 39 个修改、12 个新增，包含原 preview.4 全部未提交工作。当前可共享清单 214 项。相对送审清单更改 11 个文件，新增 3 个，移除 0 个。新文件为本报告、`Checks/TrialRecoveryChecks.cs` 和 `Web/tests/character-trial.test.mjs`。
- 本轮其余改动为 `Core/CharacterTrials.cs`、`Web/CharacterTrial.vue`、`Desktop/Program.cs`、`Desktop/ChatSmoke.cs`、`Checks/Program.cs`、`Checks/CharacterTrialChecks.cs` 及[开发计划](./DreamFlow-Development-Plan.md)、[技术设计](./DreamFlow-Technical-Design.md)、[界面设计](./DreamFlow-UI-Design.md)、[README](./README.md)、[试用说明](./portable.md)。原开发验收、Kimi 材料、原 ZIP、迁移及锁文件未修改。
- 已检查工作区和暂存区差异、未跟踪文件类型、空白、冲突标志、常见密钥及个人路径特征，忽略目录不入 Git。最终对照及逐项摘要见 R 中 `final-check.log`、`source-manifest-sha256.txt`。未暂存、提交、推送、打标签、发布或启动 preview.5。
- 建议总控复核当前工作区指纹及新 ZIP，再独立运行两项反例、完整桌面和持锁启动退出。优先检查不可读索引与分片同时被锁、正常退出标记、后续输入、回滚凭据、未知时只读核对及两处桌面不稳定点。开发端建议进入基线复验。是否建立 Git 基线及后续阶段放行由总控决定。
