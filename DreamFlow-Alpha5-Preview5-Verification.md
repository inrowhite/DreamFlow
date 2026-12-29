# DreamFlow v0.1.0-alpha.5-preview.5 · 开发侧验收

**具备开发侧送审条件。** 五轮联合自验通过，已准备 Windows x64 内部便携候选和本机只读快照。真实模型投递 0 次，预算与实际费用均为 ¥0。尚未发起 Kimi 审查，最终放行由总控决定。

[候选 ZIP](artifacts/a5p5/a5p5-build-r4/project/artifacts/DreamFlow-0.1.0-alpha.5-preview.5-win-x64.zip) · [工程摘要](artifacts/a5p5/Summary.md) · [复验入口](artifacts/a5p5/Replay.md) · [证据索引](artifacts/a5p5/Evidence.md) · [本地审查材料](artifacts/a5p5/Kimi-ReadOnly/Review.md)

## 五分钟体验

使用独立测试目录。准备好「九州仙途」里的听雨阁、同游及沈清霜私聊，建群步骤见 [README](README.md)。使用本地模拟即可。普通启动若选择在线并批准，可能实际外发和计费。本次联验的在线入口全部使用隔离内存传输。

1. 在听雨阁邀请多人回应，首条送达后停止，留一条未发文字并调整阅读位置。在会话设置选择归档，查看群名、编号、分支和影响，先取消一次再确认。
2. 回常用列表，在同游和原私聊分别说话。从「已归档」只读查看听雨阁，恢复后对照已送达的第一条、成员称呼、草稿、位置和显示偏好。旧回复不会补发，需要再次邀请才会有新回复。
3. 单独归档私聊，再归档并恢复所属世界。从人物卡或群成员找到原私聊，核对仍须手动恢复。恢复后查原来的消息和输入。不会多出空白私聊。
4. 打开跨界群「两座南门」，归档普通来源世界，在独立空间继续让女骑士和医生用玉佩与手机交谈。可另行归档空间，来源不随之改变。
5. 归档已有固定稿和入群历史的世界人物版本，打开永久删除查看具体依赖。再建无人引用的测试世界，归档后取消一次删除，复核对象仍在。再次核对范围和编号，勾选后确认删除。完全退出重开，核对两个列表及原来的群历史。

## 基线和责任

- 办公端本地 main 及本机记录的 origin/main 为 `e63bbab14168ff54e3bd9af49ca2597aa3057282`，未联网同步。接手核对[第四轮清单](artifacts/a5p4-1229/changes.tsv)全部 91 项，46 项已跟踪修改、45 项未跟踪，另有本轮提示词。清单 SHA-256 为 `2c8ec9abfa8704d2e8f62485aa9ce63247d87507a6005aaf0a015586fa225a08`。修改前保留[227 项工程输入](artifacts/a5p5/pre4.sha256)及[已关闭的第 19、20 版合成库与资源摘要](artifacts/a5p5/validation/baseline.sha256)。
- 主会话先定[状态表与接口](artifacts/a5p5/Contract.md)，负责迁移、事务、写入资格、恢复计量、服务路由、联调、复建与交付。代理 A 负责[依赖清单、删除和反例](artifacts/a5p5/deletion/Dependencies.md)，B 负责 Web 三页、确认弹窗、断连及[前端专项](artifacts/a5p5/ui/final-node.log)，C 负责[留样、在途屏障、升级及真实桌面](artifacts/a5p5/validation/Validation.md)。分目录构建，群桌面逐项串行。
- 交叉复核覆盖选择器、直达、写入、未发输入、人物试聊、创作来源、失效与重开。主会话补了试聊清理和归档后旧批准的回归，复查删除例外和独立回执，并核验最终工程输入、应用画面与持久结果。三位代理均已停止写入。

## 影响与恢复

| 操作层级 | 归档后 | 仍保留或仍可进行 |
|---|---|---|
| 普通世界或跨界空间 | 关闭本世界分支的新操作，预览列出分支、相关会话和待处理任务。选择器排除已归档项 | 独立空间和来源互不连带，其他世界继续工作。恢复本世界不改变人物、群和私聊的自身状态 |
| 人物原型 | 停止从该原型创建版本、试聊或改稿 | 已经独立的世界版本、固定稿与授权历史 |
| 世界人物版本 | 按固定稿所属卡和当前在席成员暂停相关会话 | 同名其他版本、离群后的其他成员、独立副本和原型。历史入群仍计为删除依赖 |
| 普通群、跨界群 | 只停此群。常用、搜索、最近、置顶与未读按可用状态过滤 | 偏好、成员版本和区间、位置、未发文字、封面、已送达前缀。其他群和原私聊仍可显式发言 |
| 正式私聊 | 双方实例对保持唯一。人物和成员入口定位原会话，提示暂停原因 | 模拟和在线草稿、历史修订及原身份。恢复本项仍需满足世界、人物、控制权和许可条件 |

已归档和上级暂停均禁止新增发言或修改历史。获准历史、账本和收件可查。预览、命令和回执分别通过 `POST /api/archive/preview`、`apply`、`status` 核对，以类型、稳定标识、动作、影响摘要及操作号定位。重连查原回执，不自动重复写入。操作发生后重新查询当前状态。直接提交旧预览、异目标和异参复用操作号均被拒绝。

第 21 次迁移 `20261229000021_ArchiveManagement` 追加 ArchiveStates、ArchiveOperations、DeletedGroupOperations、PausedConversations 及相关保护触发器。世界继续使用原 Archived 标志。原迁移文件 1～20 保持第四轮字节。升级不会补造批准。原已归档世界仍须显式恢复。先关闭旧程序，仅在完整合成库副本上升级，升级后的库不得交回旧版程序。

归档推进受影响对象和草稿的修订，保留原文与阅读偏好。未采纳候选失去采纳资格，正式消息和既有版本继续按原许可查看。试聊临时草稿仍按原时限和退出规则管理。旧预览、重试、拟采纳内容及迟到结果即使碰到立即恢复也需重新验证。恢复不会启用后台生活、发出邀请、继续旧送达或恢复批准。

## 永久删除与资源

只允许已单独归档的确切对象进入删除。展示范围与阻断原因后另行勾选确认。写事务内重新检查控制、修订、引用及摘要，失败全部回滚。外键保持开启，受保护表仅允许同一连接就本笔目标解除必要的自有行。对象永久删除不会清除独立回执或备份。

| 类别 | 已验证可删除 | 拒绝或保留 |
|---|---|---|
| 普通世界、跨界空间 | 空世界、仅有空分支、环境与默认本人身份的空间 | 来源修订、普通副本、跨界环境、人物和实例、关系披露、手稿、随手记、恢复文字、历史或费用 |
| 原型、世界版本 | 没有外部依赖的卡与自有稿、档案、外观挂接 | 其他版本、来源片段、固定稿、实例、独立副本、历史形象、全部入群区间与关联创作或试聊 |
| 正式私聊 | 空会话、空输入及其偏好、位置 | 草稿和恢复副本、停用后的底表、历史、改答、许可、调用和账本。双方身份不删 |
| 普通群、跨界群 | 仅有初始成员版、没有输入正文和发言的空群。保留建群与输入回执，防止重放 | 后续群修订和入退群、已停用消息、历史版本、请求、送达、重试、候选、原报价、收件、已结及待核记录。共享实例和独立空间保留 |
| 图片 | 只解除被删对象自己的安全挂接 | 被引用的外观仍保护。保留共用封面、头像、立绘和原图。最后一次解除挂接后仍由作者单独核对并手工清理 |

取消不产生删除。预览后新增引用、确认前修订变化、重复提交、丢回包和同名重建均有反例。文件系统和 SQLite 不共享原子事务，删除过程不会顺手清理外部恢复副本、原图或旧备份。无法安全解耦的资料可保留归档，消息停用也不会解除其历史依赖。详见[依赖与复验样本](artifacts/a5p5/deletion/Dependencies.md)。

## 五轮联合验收

| 任务 | 开发侧判断 | 不在本次结论内 |
|---|---|---|
| DF-023 | 同一生活分支建群、成员增退与再入、媒介、封面、缘起、共享实例和新建、沿用、复制跨界空间按现有路径联验 | 任意完整存档开群及独立剧情演进 |
| DF-024 | 本人单发零调用，邀请一次由单演员返回多位合法发言人。共同披露、接收方、结构与逐条资格均复核。在线用隔离传输 | 供应商实际质量、扣费、后台主动生活、多 Agent 自主交流 |
| DF-025 群聊部分 | 列表、普通与沉浸式、私聊往返、未读偏好、草稿、位置、通知、插话、停用、改答比较和显式采纳按现有路径联验 | 完整接管、后台节奏、长期记忆和主动活动 |
| DF-113 | 本轮已支持对象的归档、暂停、恢复、单独删除与依赖保护。大部分有历史的对象应保留归档 | 未来作品、记忆及完整存档的新引用 |
| DF-026、DF-129、DF-130 | 阶段联验、历史直接派生失效、付费任务中断和单次结算按当前子集记录 | DF-026 整体留给 alpha.6。跨层事实与计划重算、真实收费中断及全范围恢复仍待后续 |
| TP-01、TP-08 | 同一实例两群一私聊交错、控制和撤权、有效前缀、重复投递防护、合成用量与报价 | 真实日程冲突、长期事件、不同模型质量和成本、多职责对照 |

### 可复验的场景证据

- A10、A25、A28 分别核对两套外观和移走合成源文件后的原图、归档及独立副本、升级与回退。文字传输按预览与内存实际请求逐项比较。应用备份校验不覆盖完整故事存档、作品、旧存档视觉回放及整库恢复切换。
- A23、A29、A30、A31 在同实例不同群和私聊之间变更控制与权限，覆盖送达和通知前后、撤销、候选读取中途、重试与采纳。有效历史保留，失效后缀未回写。旧批准不能再用。预览和归档自身零模型调用。
- A16、A27 覆盖提醒阈值上下及相等、零价、未知价、预算不足、排队取消、换价、写锁、暂定计量、断流和人工核对。现有群在线路径无终态时保留待核。本轮没有扩大既有其他模型用途的流式结算规则。
- [在线群及历史对照](artifacts/a5p5/replay/r2-directed-trace.log)核对 43 加 5 组内存 HTTP。分别为 41 已结、2 待核和 4 已结、1 待核。另有 6 笔发出前释放。[中断专项](artifacts/a5p5/replay/r2-group-online-crash.log)包含 14 个位置各重开两次及 6 项计量、写锁和重试检查。
- [归档屏障对照](artifacts/a5p5/replay/r2-directed-archive.log)另核 8 组内存 HTTP 与 12 笔预留。7 笔可靠终态、1 笔归档期间人工核对、2 笔可证明未发释放、2 笔已写发送标记而未进传输保守待核。首条提交及通知后各保留一条前缀，后续未补发。上述为各自合成场景，不能与全量、专项和桌面复跑累计。

## 工程验证与首次失败

办公端使用 .NET 10.0.405、Node.js 24.16.0、npm 11.13、WebView2 和 x64 自包含目标。独立目录从工作区清单复制，覆盖未跟踪文件，原 227 个路径全部保留，另增 16 个构建输入。仓库外的服务没有参与模型验收。

| 验证 | 证据及结果 |
|---|---|
| 最终独立复建 | [243 项输入](artifacts/a5p5/replay/r4-inputs.sha256)，[npm ci 离线缓存](artifacts/a5p5/replay/r4-ci.log)、[NuGet 锁定还原](artifacts/a5p5/replay/r4-restore.log)、[Node 156 项](artifacts/a5p5/replay/r4-node.log)、[Web 构建](artifacts/a5p5/replay/r4-web.log)。Vite 主块 524.99 kB 仍有体积提示 |
| 双配置 | [Debug](artifacts/a5p5/replay/r4-Debug.log)、[Release](artifacts/a5p5/replay/r4-Release.log) 均零警告零错误，版本、默认路径及显式覆盖见[启动检查](artifacts/a5p5/replay/r4-build.log)。Debug 为 DreamFlow.Dev.Alpha5Preview5，Release 为 DreamFlow.Alpha5Preview5，示例目录为 DreamFlow.Example.Alpha5Preview5，显式 DREAMFLOW_DATA 优先 |
| [独立定向入口](artifacts/a5p5/replay/r2-suite.log) | schema 84，groups 63，group-replies 85，group-crash 12，cross 76，group-online 224，group-history 119，group-online-crash 34，archive 88，delete 48，archive-upgrade 5。后续同一 Core 工程，仅修订桌面布置、去掉重复提示并修正重试测试。[最终 TP-01](artifacts/a5p5/replay/r4-tp01.log) 69 项 |
| 结构与故障 | [schema](artifacts/a5p5/replay/r2-schema.log) 比较空库及迁移 1～20 升到 21 的模型、外键、索引、视图与触发器，含迁移 16 私聊修订、历史形象、费用待核、草稿和锚点。[archive-upgrade](artifacts/a5p5/replay/r2-archive-upgrade.log) 覆盖第 20 版已有归档世界、同名表导致的 SQL 失败、切换故障、四份可校验备份、重试与显式恢复 |

### 全量对照和升级实物

最终 r4 独立工程 [Release Checks 4,517 项](artifacts/a5p5/replay/r4-checks.log) 全部通过，[用时 23 分 41 秒](artifacts/a5p5/replay/r4-full.log)。[逐项顺序比对](artifacts/a5p5/replay/r4-compare.log)保留第四轮全部 4,373 项。模型检查数 31 增至 33，迁移目标 20 改为 21，共 7 条标签相应调整。新增 2 条第 20 版起始迁移对照、141 条归档、删除和升级检查、1 条过期重试拒绝。实际全量的[在线与历史](artifacts/a5p5/replay/r4-trace.log)、[归档](artifacts/a5p5/replay/r4-full-archive.log)和[独立复审](artifacts/a5p5/replay/r4-full-audit.log)均已核对。专项、桌面和审计计数独立，不加到全量。

[第 19 版与两份第 20 版混合库](artifacts/a5p5/validation/upgrade-r4.log)分别在完成迁移及替换原库前注入故障。原库保留，重试成功，各自两次跨进程重开。逐行比对 50、52、52 张旧表、各 1、1、2 张原图及共 9 份已核验备份，完整性通过，外键错误为零。强化样本含普通及跨界群、私聊、入退再入、草稿、位置、改答、候选、待核与双账。造样曾走 6 次内存 HTTP，升级与重开无请求。原地升级保留未过期候选临时分片，常规备份不包含 Temp，不承诺恢复临时正文。

### 首次失败与修正

- [接手基线首跑](artifacts/a5p5/base-groups.log)的临时备份目录原子移动受沙箱限制，获准在独立合成目录[重验](artifacts/a5p5/base-groups-recheck.log)。[前端初次离线还原](artifacts/a5p5/ui/ci.log)缺少缓存，切换到本机现有锁定缓存后通过。没有更新依赖。
- 集成时删除测试尚未写完，首次构建中的Rooms 和 History 缺少实现，并有 SQL 检查警告，见[日志](artifacts/a5p5/replay/pilot-build.log)。代理副本曾缺少同步的 ArchiveVersion，沙箱中的恢复文字刷盘检查受阻，跨界测试的表名校验也曾误拒。保留[首构建](artifacts/a5p5/deletion/build-01.log)、[刷盘失败](artifacts/a5p5/deletion/run-02.log)、[表名首错](artifacts/a5p5/deletion/run-04-open.log)与[重验](artifacts/a5p5/deletion/run-05-open.log)。归档后最近项不在常用列表，[初次删除联验](artifacts/a5p5/replay/pilot3-delete.log)仍按可见最近项断言。改查持久偏好并核对恢复和删除，[48 项复验](artifacts/a5p5/replay/r2-delete.log)通过。
- 交叉复核发现试聊清理可能把暂时归档当作永久失效。将稿件仍否存在、是否可继续试聊和保留期限分开判断。按原期限清理，验证在归档期间运行清理和冷恢复仍能保留有效草稿。同步绑定演练、创作和试聊的来源修订，归档又恢复不能复用原批准。见[专项](artifacts/a5p5/replay/r2-archive.log)。
- [桌面首构建](artifacts/a5p5/replay/r1-Debug.log)误用了 Checks 专用成员，改为公开通知与停止。首次空世界删除后，测试布置在 UI 线程等待异步群任务结束，专项卡住。仅终止核实过的合成进程，保留[现场](artifacts/a5p5/validation/desk1-closed.log)，把合成数据布置移到工作线程。未采集线程转储，无法确定阻塞的唯一原因。首次只读审计把仍存在的归档状态标记视为活跃世界，改查实际世界表并对同一关闭库[复核](artifacts/a5p5/validation/desk2-check1.log)。
- [首轮完整 Checks](artifacts/a5p5/replay/r2-checks.log)在 2,458 项通过后因模拟重试仍固定使用修订 0 被拒。前端已使用当前草稿修订。保留后端校验，调整测试先拒绝过期修订，再以实时修订重试并重放。[唯一输入差异](artifacts/a5p5/replay/r4-delta-corrected.log)为 Checks/ChatRaces.cs。原始 r4-delta.log 误将同一清单自比，空文件保留，已明确用 r3 与 r4 两份独立清单重算。

## 真实桌面和旧库

在 WinForms 与 WebView2 159.0.4402.78 的真实窗口使用合成控件事件、键盘事件及 Ctrl+Enter，实测 96 DPI，Web 缩放比为 1。强制时点、历史造样和中断种子用本地测试布置，随后通过正式页面操作，另做直调接口和关闭库只读核对。桌面走查不等于物理鼠标、键盘或输入法测试。

| 入口 | 结果与核对 |
|---|---|
| [Release 原桌面](artifacts/a5p5/replay/r4-Release-full.log) | 562 项，其中 182 项私聊。原 560 项顺序保留，另等世界归档和恢复影响预览就绪。覆盖空库、无服务手工编辑、原有世界、人物、创作、私聊及重开 |
| [独立 Release 与 Debug](artifacts/a5p5/replay/r4-desktop.log) | 两种配置各通过普通群 109、跨界群 124、隔离在线群 67、归档 130。原标签仅随版本和目录调整。[逐项比对](artifacts/a5p5/replay/r4-source-compare.log)与页面异常审计通过。每种配置核实普通群 3、跨界 4、在线 5、归档 1 张窄窗图，均为 704×441 |
| [空库删除与九州仙途](artifacts/a5p5/validation/r4-Release-archive.log) | 空库新世界取消、归档、丢回包查回执、恢复、独立删除并冷启动。听雨阁归档后同游及原私聊可说话。恢复后保留草稿和前缀。私聊自身归档跨世界恢复仍存在，人物入口找到原会话。普通来源归档后两座南门继续交流。世界人物删除提示固定稿及历史依赖 |
| [关闭库复验](artifacts/a5p5/validation/r4-Release-archive-audit.log) | 两私聊、三群、13 个管理回执。听雨阁已停止，送达 1/3，同游和两座南门分别送达 3/3 与 2/2。六笔模拟结算，在线零笔，原图摘要、外键、完整性通过 |
| [隔离在线群](artifacts/a5p5/replay/r4-Release-group-online-audit.log) | 4 次内存 HTTP 匹配面板、接收方、原报价、批准、任务、收件与送达，3 笔已结、1 笔待核，另有 1 笔独立模拟。合成已结 ¥0.000402、保留 ¥0.003912。中断后缀未出现，改答只替换一条有效版本，后继消息保留 |
| [第 17、18 版桌面升级](artifacts/a5p5/replay/r4-upgrade.log) | 用原版本生成关闭后的独立样本，复制数据库和资源后由新版升级。分别核对 21、25 张原表，未填造请求或批准。重开后继续验证，未见曾报告的升级后 IOException |

第四轮的 Debug 缩窗首错本轮未复现。核对了[实际窄窗](artifacts/a5p5/replay/r4-Debug-group-reply.round-small.png)、[恢复确认](artifacts/a5p5/validation/r4-Release-archive.archive-narrow.png)与[只读提示](artifacts/a5p5/validation/r4-Release-archive.archive-readonly.png)。旧缩窗与升级后 IOException 的根因仍未确定，保留原记录。

## Windows x64 内部候选

[DreamFlow-0.1.0-alpha.5-preview.5-win-x64.zip](artifacts/a5p5/a5p5-build-r4/project/artifacts/DreamFlow-0.1.0-alpha.5-preview.5-win-x64.zip) · [文件清单](artifacts/a5p5/replay/r4-package.tsv) · [打包日志](artifacts/a5p5/replay/r4-package.log) · [压缩前原桌面](artifacts/a5p5/a5p5-build-r4/project/artifacts/46cac959042545e39ef40667ba1d40e2/smoke.log)

| 项目 | 字节 | SHA-256 |
|---|---:|---|
| ZIP | 100,049,505 | `8a8b3af4a0d294ef7082aa64a6494aead398aa774ae3e96a5fb01f12e1022a74` |
| 包内 Core.dll | 1,553,408 | `94443d43138425e2d57bd5914c344a43ca52e72714c89a7d1a7a639200d073a3` |

从通过联验的 r4 副本运行仓库 package.ps1，在全新产物目录执行自包含发布。压缩前 562 项通过。包含 Start-Preview.cmd、portable.md 与 8 个 Web 文件。共 441 个程序文件，展开 278,719,613 字节。核查相对路径、大小、逐文件摘要、原 Web 构建、配置、凭据特征及本机用户名，未发现个人数据、真实密钥、数据库、日志、备份、独立测试样本或额外探针。保留原构建的符号文件和桌面内置的显式冒烟入口。普通运行仅在用户选择真实在线服务并批准时发起相应在线操作。

[静态扫描首轮](artifacts/a5p5/replay/r4-candidate.log)由 Skia 的 sk_ 函数名触发。8 个依赖文件含 Skia 图形函数及 .NET 运行时符号等匹配项。[第一次复核](artifacts/a5p5/replay/r4-candidate-recheck.log)误将 NuGet 内容摘要直接对比签名后整包的 SHA-512。改为通过本机 SDK 取得内容摘要，另比对完整归档 SHA-512，最后逐字节核对每个命中文件与原始依赖包内对应成员。五个依赖包的内容和 8 个成员均一致。两次均在解压前停止，保留同一 ZIP，仅修正包外审计工具，源码和包未变。详见[核查与复验](artifacts/a5p5/replay/r4-verified.log)。

### 独立解压与普通启动

独立解压后直接运行包内 EXE，[五条桌面流程](artifacts/a5p5/replay/r4-portable-compare.log)逐项匹配源版 Release。原桌面 562 项含私聊 182、普通群 109、跨界 124、在线群 67、归档 130。脚本错误与未处理拒绝为零。另核[归档冷库](artifacts/a5p5/validation/r4-zip-Release-archive-audit.log)、[群内历史及送达](artifacts/a5p5/replay/r4-zip-Release-group-reply-audit.log)、[两个时期与跨界副本](artifacts/a5p5/replay/r4-zip-Release-cross-audit.log)、[费用与收件](artifacts/a5p5/replay/r4-zip-Release-group-online-audit.log)和[实际删除阻断画面](artifacts/a5p5/validation/r4-zip-Release-archive.archive-dependency.png)。

普通启动未带冒烟参数。用进程级 LOCALAPPDATA 重定向验证脚本默认目录，另以含空格的 DREAMFLOW_DATA 启动 EXE 和脚本。未打开真实默认资料库。检查 LocalServer 的测试传输只由专门验证模式启用。原始启动记录已证进程结束和租约释放，但退出码为空。补采原进程句柄后，[固定等待 4 秒后结束](artifacts/a5p5/replay/r4-boot-final.log)有一次返回 1，当时尚未验证页面就绪，不能据此断言唯一原因。改用同库二次激活确认原窗 Ready 后再向核实过的窗口单独发送结束会话通知。三种启动均获[激活与原进程退出码 0](artifacts/a5p5/replay/r4-boot-ready.log)，租约释放、空库 21、无服务、无模型任务和流水、完整性与外键通过。这是合成窗口事件，未执行系统注销或物理断电。

压缩前、ZIP 内、首次解压和[运行后程序文件](artifacts/a5p5/replay/r4-after.tsv)逐项核对大小及 SHA-256，补测后再次核对，441 个文件全部一致，无运行数据写入程序目录。测试脚本、日志和探针均在包外。

## 冻结边界与交接

- [完整改动](artifacts/a5p5/inventory/changes.tsv)相对 HEAD 共 121 项，62 项已跟踪修改、59 项未跟踪，删除 0 项。[相对第四轮](artifacts/a5p5/inventory/increment.tsv)共 75 项，61 修改、14 新增，含提示词。检查暂存区为空，git diff --check 通过。未暂存、提交、推送、打标签、封版或发布。
- [独立输入](artifacts/a5p5/inventory/inputs.tsv)、[可共享材料清单](artifacts/a5p5/inventory/share.tsv)、[本机证据清单](artifacts/a5p5/inventory/evidence.tsv)及[清单摘要](artifacts/a5p5/summaries.sha256)分开保存。五份启动提示词仅在送审副本中替换本机路径。工作区原件不改，未上传或发送任何材料。
- 未读取真实费用专库或凭据，未继承授权，未探测供应商。历史待核 ¥0.00722000、¥0.00622200 本次未操作，也未复查。实测金额均为合成账。供应商响应与真实费用、高 DPI、物理输入法、休眠、断电、长时共存、家用端、完整存档及整库恢复未验。大库依赖查询的延迟和外部恢复文件并发变化仍需专项观察。
- 本次只冻结开发侧内容。下一步由负责人发起一次独立审查，总控逐项核实，再由开发会话集中整改实质问题，最终由总控独立验收并决定是否封版。未启动 alpha.6。
