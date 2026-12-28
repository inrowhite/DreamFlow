# DreamFlow · alpha.4-preview.5 第一批 SQLite 收件与费用专项

2026-12-28 · Windows x64 办公端 · 开发侧记录 · 总控独立复验前

本批覆盖 DF-022、DF-025 私聊、DF-130/A31 收件恢复及 C-03 的部分组合故障。SQLite 高频查询单列 P2。CR-A4P4-001～005 沿用关闭裁决，本次只做回归。未开始第二批。全部模型响应来自合成资料、内存传输或桌面冒烟的受控测试服务。没有读取个人库或真实凭据，没有真实模型请求。历史第七笔从未收到可靠计量，¥0.00722000 仍待核对，未触碰原库。

## 1. 接手与复现

- main、HEAD 和本地 origin/main 均为 `73cd678f69bccc3255c1bdf3c415a6da4bf51d41`，上一个提交 `9329213d49fb7d36da1b2e9344abcf536c1011b4`。接手时工作区、暂存区和未跟踪项均空。本轮无远端同步操作，未暂存、提交、推送、打标签或发布。
- 本机证据根目录为 [artifacts/p5-b1](./artifacts/p5-b1/)，以下日志路径相对此目录。`base.zip` 由 git archive 从 73cd678 导出。`base/` 只在 Checks 增加诊断入口和调用端，不改 Core。`ReproduceBaseline.ps1` 会验证归档摘要并使用独立目录重放。`Baseline900.ps1` 单独补测界面的 900 ms 轮询。测试生成九州仙途合成会话，私聊源在执行器实际消费计量后暂停，父进程以独立 Store 取得写事务，再放行最后一段。读取压力从已发送阶段开始。
- `base.log` 中普通回复持锁 2650 ms，Record 在 2039 ms 报 SQLite 主码和扩展码 5/5。重生成同锁在 2032 ms 报 5/5，锁未释放就终止专用进程。完整 10 字符分片可读，库内却只有 sent，两个场景各重启两次后均为 finished/draft、pending、用量空，原预留各 ¥0.01322。普通仅有用户消息。重生成保留原回复、历史修订 0，无候选。普通操作 1 次传输，重生成含首答共 2 次。短锁对照正常。诊断器退出 0 只说明完成采样。
- 真实产品路径中，原 Page、List、Retired 用默认事务，即使仅执行查询也与写者竞争。进度又通过 CallStore.Read 另开连接，外层视图不约束内层任务和账本。另一个问题在执行器，先保存正文再调用 Record，进程已收到的计量在 Record 前可能仅存内存。整包原来先交付正文，下一步才交付计量。上述问题与 Windows 正文追加的共享冲突分开。

### 页读取对照

每组包含普通和重生成。无间隔各跑两组。观测量是实际完整 Page 次数，另穿插 List、另一会话及停用记录。最长读耗时包括交错查询，写耗时从放行尾段到任务、业务回调及最终通知结束。详见 `base.log`、`baseline900.log`、`sqlite-final.log`。压力结果是限时观察，独立占锁及提交事件才是确定性故障点。

| 读取方式 | 修复前读次数 | 修复前 Record 失败 | 修复后读次数 | 修复后最长读 / 完成耗时 ms | 修复后失败 |
|---|---|---|---|---|---|
| 无读者 | 0、0 | 0/2 | 0、0 | — / 160 | 0/2 |
| 1000 ms | 2、2 | 0/2 | 2、2 | 17 / 101 | 0/2 |
| 900 ms | 2、2 | 0/2 | 2、2 | 13 / 78 | 0/2 |
| 300 ms | 3、2 | 0/2 | 3、3 | 167 / 98 | 0/2 |
| 单读者连续 | 18、117、111、20 | 2/4 | 70、48、91、43 | 233 / 550 | 0/4 |
| 两读者连续 | 130、87、120、40 | 1/4 | 88、58、48、70 | 324 / 386 | 0/4 |

首轮基线单读者连续查询最长一次 182 ms、完成最长 2028 ms，两读者分别为 1715 和 2434 ms。用交接脚本从归档再生成一份独立基线，两个长锁分别在 2039 和 2040 ms 命中，四次冷启均待核对，连续读取再命中 3/8，失败落在不同轮次。参见 repeat.log 和其中指向的 reproduction.log。修复后主目录专项、隔离副本专项、全量和同包核心各有 8 轮连续读取，合计 32 轮，无读异常或收件失败。不能用这些样本推算实际故障率。

常规频率本轮未命中，若再现按阶段阻塞上报。`LongRead.ps1` 仅扩展隔离副本的 Checks。六个持续读快照、两个并行读者，实际 783 次 Page 和 List、240 个独立写入，另有完整模型任务完成。单次探测写入最长 59 ms，六次采样句柄 344～350，强制回收后托管堆约 8.4～8.6 MB，采样 WAL 峰值 741632 字节，关闭后为 0。通过完整性和外键检查。详见 `long.log`，不外推至长时间运行或大库。

## 2. 实现与取舍

实测 Microsoft.Data.Sqlite / EF Core 10.0.16、SQLite 3.54.0、WAL，连接与命令超时均 2 秒。`Store.ReadSnapshot` 在同一连接使用 `BeginTransaction(deferred:true)` 和 `UseTransaction`。专项核对 EF 当前事务的底层连接，持同一视图期间另一连接连续提交 12 次，旧视图内容不变，释放后见全部变更。写事务仍走原 Writes.Gate 和默认事务。私聊页、列表、停用、历史与影响预览、状态及授权查询改用读快照。进度、人物试聊及创作结果在同一 Store 核对正文引用、任务、来源和账本。整页返回临时文字前在同一连接检查 data_version，交错提交重读一次，再变动时暂隐片段，等待刷新。测试使用 EF 命令事件在读页中途真实撤权，验证原来可见的片段被隐去。

保留正文按路径的读写协调，页面遇排队写者不等文件锁。分片追加、收件文件刷盘、模型等待、通知及退避都在数据库写事务之外。未下调轮询频率，未扩大超时，未全局串行化查询。只改查询无法应对独立写者，同库第二次写入或只做内存重试无法覆盖解锁前进程退出，因此同时使用独立最小凭据和有界本地补写。

提交时先进入执行器 sync，再经 Writes.Gate 进入 SQLite 写事务。查询中判断任务是否仍运行只尝试立即取得 sync，失败就等下次刷新，避免在持有写锁时反向等待。文件表短锁只负责管理每条路径的读写锁。正文读取尝试立即加读锁，写者沿用最多 5 秒的本地等待。发出前、收件、结算、结束及后续业务各自提交，执行器的完成句柄覆盖最后一次业务回调及通知。

| 边界 | 持久证据与动作 | 中断恢复 |
|---|---|---|
| reserved | 用户输入和轮次先提交。再用短事务建立任务、尝试、ResultId 及原价预留 | 证实未外发才释放 |
| sent | 复核原计划、预算和权限，同事务置外发状态并绑定本库标识，提交后才调用传输 | 无可靠证据时保留草稿、pending 和原预留，禁止自动重发 |
| 首次可靠计量 | 整包正文与计量一起通过敏感回显检查。SSE 可先交付独立用量。执行器在检查取消或追加本段前先保存计量及此前确认的前缀摘要 | 只认已发布凭据。只有前缀凭据时可结算，不能恢复成功候选 |
| 最终凭据 | 按正文落盘结果、状态、摘要和必要的前缀边界替换。正文仍在原 Temp 文件 | 完整性、可见性、业务资格和计量独立审核 |
| received | Record 在短事务内重核任务来源、流水和凭据绑定，写收件 | 已提交先复用。冲突不替换 |
| accounted | Account 同事务写原账和任务阶段。按预留时的计费日、单价、币种、汇率及实际用量计算 | 已结算不再扣款，人工核对不覆盖，未知不补零 |
| finished | Complete 校验结果资格。核对一致后删除辅助凭据。业务另用短事务检查消息、分支、人物、历史修订、轮次与控制权 | 普通结果符合条件才采用，重生成留待对比。未采纳保持第一版。ResultId 防重复 |

- 发生本地事务异常先换连接回读已提交阶段和原收件。只有 SQLite BUSY / LOCKED 且未推进时，退出 Writes.Gate 后等待 100 ms，三个阶段共至多补写一次。重试仍抛错时再回读。停止不撤销费用。退出等待本地工作结束，不重入外发、批准或预留。超过限额时执行句柄报告故障，私聊和试聊显示检查磁盘、重启核对及勿重复发送的提示。2 秒是提供程序单次等待配置，不是整个退出过程的时限。
- [ReceiptJournal](./Core/ReceiptJournal.cs) 在现有 Settings 首次外发时生成随机库标识。`Receipts/{任务N}.json` 绑定库、账本、任务、操作、尝试、结果、请求摘要、发送时间、流水、原计费日和含来源及报价的原始快照。文件仅含格式、任务、账本、用量、阶段、状态、摘要、可选前缀边界和校验值。无提示、自由文本、聊天正文、凭据和原始供应商响应。校验用于防串库、错配和损坏，不能防同时控制数据库和文件的恶意改写。
- 同目录独占新建 `.new`，Flush(true) 后改名发布，后续替换前核对原内容。首次改名前只是进程内已知，不能承诺恢复。半写未发布文件在独占启动时清理。已发布凭据限制 4096 字节，严格解码并核对摘要。暂时独占的已发凭据不提前转未知，保留预留待解除占用重启。冲突、损坏、错库逐笔隔离，保留原账和证据。删除失败下次重新核对，无法配对的文件不据此造任务。
- 启动顺序为资料库租约、初始化、人物试聊清理、模拟与在线 Billing.Recover 各自先经 CallStore.Recover 再处理孤立流水、恢复业务。清理只影响临时正文，不能删除未结凭据。试聊正常退出在执行器停止后清理，原 24 小时期限不延长。第 16 版结构和历史迁移不变，旧库没有凭据按原阶段恢复。备份仍只含数据库及资源，不附带临时正文或凭据。旧备份恢复演练先在原库恢复、捕获流水，再向候选库合并，未配对及冲突按原规则标记。整库恢复界面与跨机合并仍属后续范围。
- RAM 已知而文件尚未发布且数据库尚未提交时，强退仍可能丢失计量。目录和数据库均不可写也可能丢失。若只有首次凭据，之后尾段即使物理上可见也不推断完成。未验证物理断电、存储控制器缓存、真实供应商扣款或人为篡改。

## 3. 故障与回归证据

[专项入口](./Checks/SqliteReceiptChecks.cs)、[冷启动和事务探针](./Checks/SqliteCrashChecks.cs)、[组合故障](./Checks/SqliteFaultChecks.cs) 只在 Checks 工程。有限压力以外的持锁、计量、EF 提交和回调均有独立同步点。传输计数写入合成库的 calls 文件。重新启动使用新进程和可计数的拒绝出网传输。逐轮比对任务、账本、预留、金额、操作、尝试、结果键、消息顺序和版本、历史、正文摘要及候选。关键阶段两次冷启动比较持久数据摘要，代表库执行 integrity_check 与 foreign_key_check。

| 故障输入 | 开发侧核验 |
|---|---|
| 锁 240 / 2650 ms 后释放 | 锁内验证库仍 sent 且最终凭据已发布。短锁直接完成，长锁首次约 2 秒报 5/5，补写后采用一次。每笔 86 输入、7 输出、缓存 3、推理 2，原价 ¥0.001186，预留归零 |
| 锁 2650 ms、解锁前杀重生成子进程 | 两次冷启均为 candidate，原版不变、历史 0。含首答共两笔 ¥0.002372，两次传输，恢复新增零次 |
| 锁 5100 ms | 执行器约 4181 ms 报有界补写耗尽，页面显示中断风险。解锁后冷启只入账和应用一次。日志 busy 是首次机会异常事件，同一异常跨层可重复出现 |
| 首次计量前 / 发布后、Record 提交前 / 后、确认丢失、Account 后、Complete 后 | 首次交付前只有 4 字符前缀及 pending，交付并发布初证后为相同前缀及 settled。提交前停在真实 EF 事务，已提交丢确认用 EF 提交后异常验证回读。每一处均核对两次冷启 |
| 断流、取消、独占、只读、半写、过期、文件缺失 | 已知用量独立结算，无计量 pending。正文失败仅显示可信前缀，损坏或缺失不能成为成功候选。双介质失败有明确提示，无重发、零值或虚报 |
| 删除、插话、旧候选、流中撤权、人物试聊 | 正式历史无越权追加。另用内存 HTTP 整包在撤权、正文追加失败、试聊退出时叠加长锁。模拟账仍独立，在线测试每次一笔 36/6，按原价 ¥0.0009375，重启不再传输 |
| 重复、错库、错任务、损坏、冲突、人工项及备份 | 改库标识、改流水日、复制别笔凭据、残缺 JSON、已结算冲突、人工核对均有断言。跨年至 1 月后仍沿用 12 月 31 日及汇率 7.2，原价 ¥0.00072。独占解锁后补录，健康任务不受连累。备份校验通过 |
| C-03 对应范围 | 通知故障叠加写锁、提交丢回执、桌面轮询中断、自动重连耗尽、手动恢复、试聊保存回包丢失保留下条草稿。复杂长期断网仍需后续独立验收 |

## 4. 工程验收

办公端 Windows 10.0.26100 x64，Git 2.45.2.windows.1，.NET SDK 10.0.405，Node 24.16.0，npm 11.13.0，WebView2 Runtime 159.0.4402.78。原始源码保留于主工作区，独立构建在证据根目录的 `work/`。从基线归档复制，覆盖本批修改和新增文件，未改动旧包。两目录按原始 SHA-256 及换行统一后的内容分别核对，详见 project.csv。离线缓存还原，关闭本次 NuGet 网络审计。

| 检查 | 开发侧结果与证据 |
|---|---|
| 前端、还原与构建 | npm ci 离线安装 103 包。Node 107/107，类型检查及 Vite 通过，主块 513.28 kB，保留原有体积提示。三工程锁定还原，Debug 构建 0 警告、0 错误。见 ci-host.log、node.log、web.log、restore.log、build-office.log |
| 新专项 | 主工作区与独立副本各 273/273，退出 0。见 sqlite-root.log、sqlite-final.log。已接入全量 |
| 受影响专项 | 分项运行的执行器 64、正文并发 42、在线私聊 70、人物试聊 51、修订 51、私聊 100、TP-01 当前范围 68、结构 61、模型 138、创作 121。分别见 *-dev.log 和修正后的 models.log。开发中间版各项由最终全量再次覆盖 |
| A31 与全量 | 1531/1531，原有 1258 加本批 273。A31 随全量运行，all.log 第 1350～1546 行共 197 条 PASS，含真实子进程终止、HTTP 已收请求无回包、旧业务回调落库与推送阶段。未将整个 DF-130 或 TP-01 标完成 |
| C-02 原二进制 | `artifacts/a4p23/final/DreamFlow-0.1.0-alpha.4-preview.3-win-x64/Core.dll` 的 SHA-256 为 `22A3E41D7F72C05EC2C1938227B0BD2AD8F146D7F2684F2768558D6278BEEBFA`。与 Checks/Preview3Checks.cs 固定值一致，原包核心生成样本，当前程序恢复，54/54。见 original-core.sha256 和 preview3-compat.log |
| 桌面 | Debug 真实 WinForms + WebView2，私聊 182/182、完整 559/559，均退出 0，各宿主脚本异常和未处理拒绝为 0。核查空白开聊、停止、费用确认与取消、候选对比显式采纳、断线与重连、试聊保存回包丢失、托盘和重开。见 desktop-chat-smoke.log、desktop-smoke.log 和 debug.chat-*.png，尤其 candidate、settled、overlap-lost-done |
| 显示与启动隔离 | 屏幕有效 DPI 为 96 和 144。实测 host=96、web=1，另有 WebView 125% 缩放，不等于原生 120 DPI。未更改系统设置。Debug 直接启动默认 DreamFlow.Dev.Alpha4Preview5，显式覆盖另建库。见 startup-Debug.log |

以上成功记录均为退出码 0。完整命令见第 6 节，另保留 exits.txt。按实测范围解释，旧模型验收文字不构成本批真实服务结果。

### 保留的首次失败与修正

1. 初版库标识和任务标识字段只在大小写上区分，匿名对象序列化导致外发前中止。专项与执行器等待超时，退出 -532462766。单独生成样本可见 released、无传输。改用 Library 和 Id 后独立子进程通过。见 special-1.log、diag-executor.log、isolated-child*。诊断进程结束时一次构建有两次 MSB3026 文件占用重试，见 build-2.log，最终构建无此警告。
2. 沙箱允许写入临时文件但不允许在临时库内原子改名。special-2.log 诊断退出 0，强杀后仍 pending，按业务判失败。独立文件探针同样拒绝改名。在有正常文件权限的隔离临时目录复验，先见 352 字节计量凭据，再见恢复为待选且已结算。special-3.log 为修正环境的对照。随后将持锁时的已发布凭据、SQLite 状态和两次重启都改为硬断言。special-4.log、special-5.log 分别为扩展过程的 251 和 259 项，最终为 273 项。没有以放宽锁定或跳过检查处理。
3. 沙箱内 npm 离线缓存缺 ws-7.5.16 并有目录权限限制，首次退出 1，见 ci.log。独立副本使用本机完整缓存重新执行 npm ci --offline，见 ci-host.log，未改锁文件。
4. 原 --models 在第 130 个通过项后触发 online leak no retry，退出 -532462766。原因是将计量先于整包敏感回显检查交给执行器。修正为同段先通过传输检查，再在执行器内部先保存计量。模拟密钥回显仍拒绝且 pending，合法整包追加失败保留用量。见 models-dev.log、models.log 和 all.log。原断言未删改。

## 5. 内部候选与回退

独立副本由 Candidate.ps1 检查前置结果后调用仓库原有 package.ps1，Release 自包含 win-x64，压缩前真实桌面 559 项。仅供总控复验，未在原目录重打包。脚本遇同名 preview.5 ZIP 提前退出。未生成 Git 提交，二进制版本后的 73cd678 是构建时基线，完整受审内容以本批文件清单为准。

| 核对项 | 结果 |
|---|---|
| [内部 ZIP](./artifacts/p5-b1/work/artifacts/DreamFlow-0.1.0-alpha.4-preview.5-win-x64.zip) | 99,666,862 字节，SHA-256 `F3F135FF7C71932F82B755320601A95FA65939A9C9FCF5DFE36C68ABFAEFFDD2` |
| Release Core.dll | SHA-256 `1A55E563D76E0357B9529C3AEEF994BE036890CC55067FA7F34CB2E9C203832E` |
| DreamFlow.exe | SHA-256 `B25E25FD7224BD838C9A2B909D685C91EB3472E3D8F36E001FFA99A39FABF4C9` |
| 独立解压 | VerifyPackage.ps1 解压至 unpacked，441 个文件逐项比对压缩前 SHA-256，数量和内容相符。核对版本、启动脚本及 portable.md，检查文件清单未发现 Checks、专项探针、资料库、凭据文件、日志、备份或临时收件。见 package.log、package.sha256、package-files.csv、stage-smoke.log |
| 实际启动 | 空白专用默认目录，直接 EXE 与 Start-Preview.cmd 重开均为 DreamFlow.Alpha4Preview5，两种入口均接受显式 DREAMFLOW_DATA。核对新进程、独占租约、数据库及 Browser。预先拒绝已有目录，探针只结束自身专用进程，核验标记后将自建目录移至临时区。见 startup-Release.log。正常退出另由冒烟检查 |

首次同包专项调度早于解压完成，测试入口尚不存在，退出 1、0 项，保留 premature-runner.log。首次 Release 启动脚本在检查显式覆盖时过早读取进程路径，退出 1，见 startup-initial.log。随后在宿主核实时间和路径，结束该专用测试进程，只改外部 Startup.ps1，增加至多 4 秒的身份复核。后续验收使用原 ZIP。

回退仅切换程序及其独立目录。先退出本批，保留 preview.5 整个测试目录，尤其数据库、WAL、Receipts 与历史流水，解除文件占用后在同版完成恢复和核对。恢复旧程序只指向此前未改的旧版目录。即使数据库版本号相同也不要用旧程序恢复待处理的 preview.5 库。保留候选及原始证据，可从 73cd678 另建对照，禁止用旧备份回滚实际费用或删除未结凭据。

同包专项将独立 Checks 运行目录复制到 same-core，仅替换为从 ZIP 解出的 Core.dll。核对摘要相同后跑 273/273，退出 0。解压私聊 182/182、完整桌面 559/559，均退出 0，实测 96 DPI，错误输出为空，各轮脚本异常和未处理拒绝均为 0。验证试聊退出与残留清理、托盘、会话和创作重开、退出期间拒绝重复唤回。两套测试后重新校验解压文件摘要，无变化。见 package-sqlite.log、unpacked-chat.log、unpacked-smoke.log、exits.txt。

## 6. 总控复验

使用 Windows 上的 PowerShell 7 独立会话，具有临时目录写入、同目录改名及启动专用子进程的权限。下列为本轮命令及可复验入口，复验可先直接使用现成副本和同包核心。库及传输由 Checks 创建，无需填入任何服务凭据。工作区路径均从仓库根解析。

```powershell
$root = (Get-Location).Path
$b = Join-Path $root 'artifacts/p5-b1'
$old = Join-Path $root 'artifacts/a4p23/final/DreamFlow-0.1.0-alpha.4-preview.3-win-x64/Core.dll'
$name = 'DreamFlow-0.1.0-alpha.4-preview.5-win-x64'
Set-Location $b
Get-FileHash "work/artifacts/$name.zip", "unpacked/$name/Core.dll", 'same-core/Core.dll', $old
foreach ($item in Import-Csv review.csv) {
    if ((Get-FileHash -LiteralPath (Join-Path $root $item.Path)).Hash -ne $item.SHA256) { throw $item.Path }
}
./ReproduceBaseline.ps1
dotnet same-core/Checks.dll --sqlite-receipts
if ($LASTEXITCODE) { throw '同包专项失败' }
Set-Location "$b/work"
dotnet run --project Checks --no-build -- --sqlite-receipts
dotnet run --project Checks --no-build -- --preview3-compat $old
dotnet run --project Checks --no-build
```

基线脚本还原独立归档、替换两份 Checks 诊断文件，要求两个受控长锁均报 5/5，四次冷启均见 pending。压力失败次数不作固定断言。完整构建与回归命令如下，需复建时建议另取独立副本，保留 work 的原始二进制。前端离线安装需要已有本机缓存。

```powershell
npm.cmd --prefix Web ci --offline --no-audit --no-fund
node --test Web/tests/*.test.mjs
npm.cmd --prefix Web run build
dotnet restore --locked-mode -p:NuGetAudit=false -m:1
dotnet build --no-restore -p:UseSharedCompilation=false -m:1
dotnet run --project Checks --no-build -- --sqlite-receipts
foreach ($test in 'executor','journal-concurrency','online-chat','character-trial','revisions','chat','tp01','schema','models','creation') {
    dotnet run --project Checks --no-build -- "--$test"
    if ($LASTEXITCODE) { throw $test }
}
dotnet run --project Checks --no-build -- --preview3-compat $old
dotnet run --project Checks --no-build
dotnet run --project Desktop --no-build -- --chat-smoke
dotnet run --project Desktop --no-build -- --smoke
```

A31 本轮从全量获取，独立入口为 `dotnet run --project Checks --no-build -- --a31`。证据目录下的 `./Startup.ps1 -Build Debug`、`./Startup.ps1 -Build Release` 分别验证实际默认和覆盖路径。仅在默认目录不存在时使用。打包调用 `./Candidate.ps1`，其中使用 `$env:NuGetAudit='false'` 后执行 `./work/package.ps1` 和 `./VerifyPackage.ps1`。同名包和解压目录不得覆盖。原解压冒烟使用 `./ExtractedSmoke.ps1`，保留原日志，独立复验可在新目录按以下方式运行。

```powershell
Set-Location $b
$testDir = [IO.Directory]::CreateTempSubdirectory('DreamFlow-P5-Review-').FullName
$zip = "work/artifacts/$name.zip"
if ((Get-FileHash $zip).Hash -ne 'F3F135FF7C71932F82B755320601A95FA65939A9C9FCF5DFE36C68ABFAEFFDD2') { throw 'ZIP 不符' }
Expand-Archive -LiteralPath $zip -DestinationPath $testDir
$app = Join-Path $testDir $name
foreach ($item in Import-Csv package-files.csv) {
    if ((Get-FileHash -LiteralPath (Join-Path $app $item.Path)).Hash -ne $item.SHA256) { throw $item.Path }
}
$env:DREAMFLOW_DATA = Join-Path $testDir 'synthetic'
$env:DREAMFLOW_SMOKE_DPI = $null
foreach ($mode in 'chat-smoke','smoke') {
    $log = Join-Path $testDir "$mode.log"
    $p = Start-Process "$app/DreamFlow.exe" -ArgumentList "--$mode" -WorkingDirectory $app -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $count = (Select-String -Path $log -Pattern '^PASS ').Count
    "$mode exit=$($p.ExitCode) count=$count log=$log"
    if ($p.ExitCode -or $count -lt $(if ($mode -eq 'smoke') {559} else {182})) { throw $mode }
}
```

**审查范围**　[review.csv](./artifacts/p5-b1/review.csv) 包含 22 份已跟踪改动和 5 份未跟踪文件。新增为 Core/ReceiptJournal.cs、Checks/SqliteReceiptChecks.cs、Checks/SqliteCrashChecks.cs、Checks/SqliteFaultChecks.cs 和本报告。完整目录见 [project.csv](./artifacts/p5-b1/project.csv)。status.txt 和 tracked.patch 记录工作区及已跟踪差异，新增文件原文也保留在 work。各项哈希在工作区最终更新后生成，证据目录不入 Git。

## 7. 开发侧结论

建议送总控独立复验，重点复核锁内杀进程、首次凭据只恢复计量、错配隔离、两次冷启动的消息与费用、撤权中读页及从 ZIP 重新解压。第一批已实现的持久化边界内通过开发自验。首次发布前的进程内计量、双介质均不可写时的强退没有恢复保证，这两项不记作可恢复通过。真实断电、原生 120 DPI、家用端长期运行、复杂长断连和供应商实际扣款未验。当前没有需负责人先裁决的方案分歧。缺陷关闭、阶段放行由总控决定，DF-022、DF-025、DF-130 及完整 TP-01 等继续开放。到本批为止。
