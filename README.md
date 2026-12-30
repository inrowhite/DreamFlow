# DreamFlow

DreamFlow 是面向个人的 Windows 小说创作与角色聊天应用。v0.1.0 支持手写人物、AI 辅助设定、世界与形象管理、私聊和多人群聊。当前聊天由用户发起。主动生活、小说正文工作台、故事接管和回档按后续里程碑开发。

**当前正式版 · v0.1.0**　[封版记录与验证边界](./DreamFlow-v0.1.0-Release.md) · [便携说明](./portable.md) · [开发计划](./DreamFlow-Development-Plan.md)。Windows x64，迁移 22。升级前请在旧版完成备份并从托盘完全退出。解压至新文件夹，运行 `DreamFlow.exe`。若只想体验，请先把 `DREAMFLOW_DATA` 指向程序目录外的全新绝对路径。

**从九州仙途开始**　在空库「世界」页点「体验『九州仙途』」。已有资料时点「九州仙途示例」。先看人物、分支、同名提示和费用，取消后仍可从空白创作。确认后进入听雨阁，发一句「明天谁先过河？」，再点「模拟回应」。从成员卡进入私聊，可返回原群。导入、查看和本人在群内单发均不调用模型。

**移除或保留**　回到世界列表打开示例，点「预览移除影响」。纯净批次可以归档移出日常使用，重导会创建新批次。若已修改、写入消息或存在引用，整个批次保留，界面列出受阻原因。通过世界、角色和聊天列表可分别管理归档。移除不会清除原图、费用和既有备份。手工创建的同名世界、旧示例随手记和试运行素材不会被认领。

**开发历程**　[alpha.6 集中计划](./DreamFlow-Alpha6-Development-Plan.md) · [示例与联合验收](./DreamFlow-Alpha6-Verification.md) · [冷启动恢复整改](./DreamFlow-Alpha6-Remediation.md) · [alpha.5 封版](./DreamFlow-Alpha5-Release.md) · [归档](./DreamFlow-Alpha5-Preview5-Verification.md) · [群聊与费用](./DreamFlow-Alpha5-Preview4-Verification.md) · [跨界建群](./DreamFlow-Alpha5-Preview3-Verification.md) · [多人回应](./DreamFlow-Alpha5-Preview2-Verification.md) · [建群与单发](./DreamFlow-Alpha5-Preview1-Verification.md)。

**五分钟体验 · 收起听雨阁**

1. 依照下方「听雨阁」步骤准备两群和原私聊。在听雨阁留一条未发草稿，滚到想保留的消息，打开会话设置，选择归档并核对影响。回到常用列表，在「同游」和原私聊分别发送一句。
2. 从「已归档」查看听雨阁，恢复后核对称呼、草稿、阅读位置及已送达的消息。失效的回复不会补发。新邀请需另行发起。
3. 单独归档私聊，再归档并恢复世界。从人物或群成员进入原私聊，确认仍需单独恢复。另建「两座南门」后，归档来源世界，核对独立空间内仍能使用玉佩和手机。
4. 在角色页查看已有实例的世界版本的删除影响，确认历史依赖受到保护。手工新建无人使用的原型，归档后先取消永久删除，核对仍在。再次查看范围，勾选确认后删除，完全退出再打开核对。
5. 请在独立测试目录使用本地模拟。真实在线服务会产生外发和费用。迁移前请备份并退出原程序，勿将新版数据库交给旧程序。使用方法见[便携说明](./portable.md)。

**五分钟体验 · 邀请、改答和查账**

1. 按下方步骤建「听雨阁」或「两座南门」。直接发「明天去山门吗？」只保存本人原话。「模拟回应」可展开请求，取消后原话仍在。确认模拟后，在第一条回应出现时发「等等」，核对后面的旧回复没有送达。
2. 再发一句并邀请回应，等本轮结束。点人物消息的「•••」重生成，对比原答与候选。候选使用保留 24 小时的临时正文，请及时处理。先放弃一次，另起一次再采纳。核对影响后打开版本面板，旧版可回看，原序号及后续消息保留。停用的消息可从「会话设置」查看。
3. 在会话设置调整靠左排列、置顶、免打扰，在群标题切换沉浸式。点成员进入同实例私聊，留一份草稿后返回原群。两处设置、位置与文字独立。完全退出重开不会续发。
4. 「群设置」可关闭回应或指定默认目标。「在线回应」显示接收方、可发言人物、原话、参数、历史、金额及最终请求。**普通运行时批准在线外发会向所选服务传输内容，可能收费。** 超出提醒还须单独批准费用。取消或拒绝时本次不发。用量不明时在在线账本按群号和轮次核对。
5. 本轮不需要真实服务或密钥。按[第四轮记录](./DreamFlow-Alpha5-Preview4-Verification.md)运行专用桌面验收，可用隔离内存响应体验在线流程，普通启动不注入测试传输。

**五分钟体验 · 两座南门**

1. 用下面的构建命令运行桌面，使用全新测试库。先在「世界」建普通世界「白塔城」「海州市」。在「角色」手动保存女骑士、医生。可直接用原型，在下一步选各自的来源世界。
2. 「聊天 → 跨界建群 → 新建跨界空间」填「星桥」。选现实身份远程，女骑士选白塔城、医生选海州市。核对称呼和时期。已有世界人物按其来源固定环境。
3. 群名填「两座南门」，缘起填「陌生的文字通道意外接通」，分别用传音玉佩、手机。看过公开范围和动机后点「预览影响 → 确认建群」。发送「你们在哪里？明天南门见？」。点「模拟回应」，展开请求后确认。两人各说自己的南门。点标题栏「普通」切换为沉浸式。
4. 从右栏群成员点女骑士，确认私聊称呼后进入，写一份草稿，再点「返回群聊」。用「沿用已有空间与分支」再建「异乡见闻」，选标为沿用的两人，核对女骑士的原群和私聊。新群不会带入旧消息。
5. 「复制独立副本」选星桥的默认生活，另取分支名，改用独立参与者，在新群里称女骑士为「银甲」。从托盘彻底退出再开，核对原私聊、两群和副本。窄窗通过标题栏展开列表与群空间。升级只用已关闭测试库的副本，不可用旧版打开升级库。

**五分钟体验 · 听雨阁**

1. 在下方完成构建，先将 `DREAMFLOW_DATA` 指向程序目录外的全新测试目录，运行 `dotnet run --project Desktop --no-build`。也可在旧版完全退出后使用第一轮合成库的独立副本。请勿使用个人资料、历史验收专库或真实密钥。
2. 空库先在「世界」创建普通世界「九州仙途」，在「角色」手动保存沈清霜、林远和白夜。可从前两位的详情分别打开同一生活分支的本地私聊。「聊天 → 新建群聊」选择前两位，核对沿用的实例、称呼和媒介，建立「听雨阁」。按 Ctrl+Enter 发送「明天还在山门见吗？」。升级副本直接核对原话和草稿，重开不会补答。
3. 在听雨阁标题栏打开「群设置」，改称呼及媒介，选「指定本地模拟」，核对后保存。新发「明天几时出发？」。点「模拟回应 → 查看本次模拟请求」，核对后开始模拟。第一条出现时立即发送预先打好的「等等」。已送达的保留，余下的失效。也可另起一轮点停止。
4. 邀请白夜，核对从哪一条起可见。发送「不用回复」后模拟可看到无人回应。移出白夜，发一句暗号，再请他回来，重新发「明天去山门吗？」。展开请求核对没有旧约或离群暗号，再开始模拟并等待三条送达。单发「谢谢」再模拟可看一条回应。
5. 点击成员返回原私聊，再回群。另建「同游」可对照两群。留下草稿，从托盘完全退出后重开，核对消息、称呼、位置、模拟进度和草稿。窄窗从标题栏展开列表或群空间。请勿用旧程序打开已升级的库。

**历史基线 · v0.1.0-alpha.4**　[封版范围、验证与保留风险](./DreamFlow-Alpha4-Release.md)。支持人物私聊、独立试聊、历史修订与中断恢复。群聊随 alpha.5 开放，后台主动生活留待 v0.2。

**alpha.4-preview.5 验收记录**　[集中整改、最终候选与复验](./DreamFlow-Alpha4-Preview5-Final-Remediation.md) · [长聊成本、人物问题与桌面专项](./DreamFlow-Alpha4-Preview5-SelfCheck.md) · [3B 真实停止与重生成](./DreamFlow-Alpha4-Preview5-RealAPI-Reliability.md) · [3A 人物样本](./DreamFlow-Alpha4-Preview5-RealAPI-Verification.md) · [人物私聊质量与上下文](./DreamFlow-Alpha4-Preview5-ChatQuality.md) · [九州仙途台本与评分](./DreamFlow-Alpha4-Preview5-ChatQuality-Script.md)。3B 按停止规则收束。封版复验仅使用隔离资料和模拟传输，历史预留未核销。

**私聊入口**　从「角色 → 角色详情 → 私聊」确认生活分支、身份、称呼及形象。默认本地模拟，Ctrl+Enter 发送，Enter 换行。页顶可切换在线私聊，输入区展开接收方、模型、档案授权、实际请求及估算费用。在线发送可能产生真实费用。见[三项整改及复验](./DreamFlow-Alpha4-Preview2-3-Remediation.md)、[原联合验收](./DreamFlow-Alpha4-Preview2-3-Verification.md)、[前一轮整改](./DreamFlow-Alpha4-Preview1-Remediation.md)和[首轮验收](./DreamFlow-Alpha4-Preview1-Verification.md)。

**历史基线**　保留 preview.4 的[原开发验收](./DreamFlow-Alpha4-Preview4-Verification.md)与[评审整改、复验及交接](./DreamFlow-Alpha4-Preview4-Remediation.md)。第一批 [SQLite 收件与费用专项](./DreamFlow-Alpha4-Preview5-SQLite-Verification.md)已通过内部阶段验收。

**preview.3 真实私聊验收**　用合成人物和 DeepSeek `deepseek-flash` 完成 5 笔普通回复和 1 笔流式回复，验证短期历史、指定披露及撤销。第 7 笔流中停止后保留草稿，缺少用量，费用待核对。未继续重试或插话。详见[逐笔记录与计费边界](./DreamFlow-Alpha4-Preview3-RealAPI-Verification.md#真实验收结果)。上一正式版仍为 alpha.3。

**第一批第一轮整改**　[三项收件及试聊整改记录](./DreamFlow-Alpha4-Preview5-SQLite-Remediation1.md)。三项缺陷已由总控关闭。在线流中的累计用量可能修正，按停止接收时最后可核实的值结算。无法确认终值时保留预留，提示核对。设置页 Agent 试聊出现收件占用提示时，请先解除占用，完全退出后重开核对，勿重复发送。

**第一批第二轮整改**　[人工核对后冷启动误报](./DreamFlow-Alpha4-Preview5-SQLite-Remediation2.md)已由总控复验关闭。按原计费日和价格补录用量后，失败回复仍作草稿。已手动核对的流水无需重复结算。旧候选已标异常的记录继续隔离，请保留原库和凭据。

**生成与恢复**　收到可靠用量后先在本机记录计量，再核对正文和流水。若提示收件中断，保留原资料目录，检查磁盘和文件占用，完全退出后重启核对。恢复不会自动重发。见[第四轮冒烟稳定性与交接](./DreamFlow-Alpha4-Preview4-Remediation4.md)、[正文并发专项与交接](./DreamFlow-Alpha4-Preview4-Remediation3.md)及[第二轮桌面稳定性记录](./DreamFlow-Alpha4-Preview4-Remediation2.md)。生成中可以查看消息进度、切换会话。重生成完成后可比较候选，采纳前原回复仍有效。生成期间可以提前输入下一条，上一轮回复会在原弹窗内更新。人物临时试聊支持独占文件解锁后恢复及保存丢回包核对。遇到两份不同草稿请先对照，发送结果未确认时不要重复发送。

**升级与回退**　默认使用 `%LOCALAPPDATA%\DreamFlow`，首次启动时按需升级至迁移 22。请保留升级前独立备份与旧程序。旧程序不能打开升级后的库。内部候选库不会自动合并。应用备份不含凭据、临时正文和独立收件凭据。回退前保留现有资料并核对新增内容、流水和待核费用。

**alpha.4 变化**　角色详情可直接临时试聊，转入私聊时不带历史。消息旁「•••」可查看版本、删除或重生成人物回复。先对照候选，再决定是否采纳。会话设置可切换排列与沉浸式、置顶、免打扰和查看已停用记录。完全退出清理人物试聊，关闭到托盘保留，异常恢复最长 24 小时。

**估算与兼容**　新在线私聊按完整 UTF-8 字节及协议开销估算输入，预留最大输出。预估可能提高，选入的历史可能缩短，实际用量仍看服务回传。已保存的旧任务按原口径重建核对，保留原始价格与流水。未使用的旧批准失效。

**发送与恢复**　同一会话为两种模式分别保存输入。模拟记录留在本机。在线请求只用双方共同知情且可向当前服务直接表达的资料。发送只批准本轮，预估严格超过提醒另核对费用。发出后可继续输入。结果未知先点「核对发送」，只查询原操作。查不到可继续核对，在线可作废未提交的请求后重新预览，模拟可明确按原操作重发。断线后补取，自动恢复耗尽可点「重新连接」。副本不会自动导入或重新发出。

**上一个正式版 · v0.1.0-alpha.3** 可用一句灵感构思世界和角色。支持七组档案、带图草稿、独立外观、指定实例知情、多人共享预览和分组填入。该版未开放正式聊天与小说正文，后台模拟保持关闭。见[本版更新与升级说明](./portable.md)、[封版记录](./DreamFlow-Development-Plan.md#alpha3-封版范围)、[preview.9 体验验收](./DreamFlow-Preview9-Verification.md)、[preview.8 整改与验收](./DreamFlow-Preview8-Verification.md)、[创作流程](./DreamFlow-Preview7-Verification.md)和[业务验收](./DreamFlow-Preview6-Verification.md)。

**快速开始** 在空资料库选择「先写一个角色」或「创建第一个世界」。无需配置模型。先看手稿标题下的保存目标，再选择参考范围。填入建议后可撤回最近一次填入的文字。后续手改只供对照，离开编辑器结束撤回。搜索可同时找回草稿和已保存的角色。详情中的「秘密与知情」按分支管理。同库、同账户和同一登录会话再次启动会尝试打开原窗口。见[试用说明](./portable.md)、[联合评审处置](./DreamFlow-UX-Review-Consolidated-alpha.3.md)和[设计系统](./design/design-system/MASTER.md)。

**第一次体验** 在「角色 → 从灵感创建」写下“外冷内热、背负灭门之仇的女剑仙”。默认使用本地固定示例，不联网。助手下方始终显示当前操作。

1. 点「探索三个方向」，核对预览后开始模拟。勾选一条并点「选择此创作方向」，或勾选多条再融合。这一步只保留构思，左侧手稿不变。
2. 想写档案时点「根据方向生成角色档案」，另行预览并确认。「继续细化方向」会再提一轮构思。也能跳过第一步直接生成。
3. 对比原文和建议，点「填入此项」或「全部填入角色档案」。冲突项不会覆盖手稿。点「记录」可以查看本稿各次结果和费用。
4. 检查手稿，继续编辑。点右上角「保存角色」才建立原型或追加新版。已有实例仍需另行选择应用。

**想换个方向** 在右侧「记录」打开本稿的构思，重新勾选并确认替换。原文在本机最多可回看 24 小时。改选和重新融合不发请求、不产生费用，也不改动七组档案。保存角色或放弃整稿会结束回看。旧版已经清理的原文无法找回。

**只想记下一句灵感** 新建角色时，七组资料都空着也可以点「保存角色」。核对文字后选「将灵感填入基础资料并保存」，该片段默认未分类、仅本地。也可以选「继续编辑」或用「留稿关闭」保留构思。写过档案的角色不会自动追加提示词。

**恢复最后输入** 关机或注销时若有文字尚未暂存，下次打开可在工作区展开未确认的角色或世界草稿，核对后自行复制需要的文字。副本不会自动覆盖手稿。详见[试用说明](./portable.md)。

**补全已有角色** 在详情点「AI 补全」。先选择允许修改的资料组，参考资料与修改范围分开。默认不引用档案、姓名或世界。每组只改首个片段。

**世界与费用** 在世界列表点「从灵感创建」。人物、关系、共同往事和冲突作为背景建议，点「保存世界」仅保存普通世界。每次在线确认只发一笔，可能计费。请先核对服务地址、展开的提示、资料、上限和价格。方向与后续细化分别计费。草稿会在本机暂存，「留稿关闭」后可继续。原始回复是 24 小时临时副本，不随备份迁移。

**通用模型执行器** 隔离试聊和 TP-03 已共用独立任务、预算预留、流式接收与中断恢复。正式创作和在线私聊共用上述执行器，独立演练仍仅限本地。DeepSeek deepseek-flash 已完成[四笔创作流程验证](./DreamFlow-Preview6-Verification.md)、[六类真实质量补测](./DreamFlow-Preview8-Quality.md)、[提示词优化前后对比](./DreamFlow-Preview8-Prompt-Comparison.md)和[核心与路人分档复测](./DreamFlow-Preview8-Level-Comparison.md)。生成档案后，请重点核对指定的事件、取舍和长期目标。修改范围不会隐含读取权限，模型也可能改变未提供的旧事实，采纳前请对照预览。设置里的 Agent 试聊仍只显示最近一轮。切换页面、托盘和重建窗口后可补取结果。不能确认是否已发送时请先核对用量，应用不会自动重发。详见[技术设计 §5.7](./DreamFlow-Technical-Design.md#57-任务恢复与独立结算)和[验收记录](./DreamFlow-Preview5-Verification.md)。

**preview.5 联合评审整改** 正文副本丢失、过期或损坏时保留原费用并禁止采纳。若恢复试聊时提示暂时无法读取，请保留当前轮，解除占用后重启重读。旧备份合并演练会标记无法配对的流水并拦截原操作号，整库恢复界面尚未开放。参见 [Kimi 原报告](./DreamFlow-Joint-Review-v0.1.0-alpha.3-preview.3-5-Kimi.md)和[七项处置](./DreamFlow-Development-Plan.md#preview5-联合评审处置)。

**本机图片** 可在世界编辑中设置封面，在个人资料中设置头像，在角色详情中添加多套外观和相册。创建时固定上级选择，后续手动换装。文件选择、拖放或在图片框粘贴，支持静态 PNG、JPEG、WebP。上限及手动核对见[试用说明](./portable.md)。原图纳入备份，缩略图可重建，图片不会随文字发给模型。

**升级** 从 alpha.5 或更早版本更新前请先备份，右键托盘图标完全退出，在新文件夹解压。当前源码升级至第二十二版，保留原流水与旧 Messages，不自动将旧消息归入新私聊。不要用旧程序打开升级后的数据库。复制生活分支保留环境的原设定版本。复制来源已变化时，先点「重新核对来源」，核对后再确认。仅响应丢失时直接重试原操作。

**试用角色** 进入「角色 → 手动创建」，用一句灵感、姓名或立绘建立原型。路人到核心共用七组资料。建立世界版本后选择「加入分支」，设置别名、备注和初始关系。修改世界版本后，点「对比差异」逐个勾选要更新的实例。原型改名不改已有世界版本。

**试用秘密** 在世界版本编辑时添加「本人秘密」或「隐藏设定」，确认知情范围并保存。在「秘密与知情」中核对分支身份，选定设定和知情人，再确认允许看见的连续原文。用「知情预览」选一个或多个人，核对共同可知的内容。服务授权独立设置。作者创作时只有另行勾选并通过该接收服务授权检查的档案片段才可发出。应用新版后需重新披露。

**试用身份** 在「设置 → 个人资料」修改全局昵称和简介。每条生活分支可以分别继承或覆盖昵称、头像和简介。跨界空间默认远程参与，可改为独立参与者，或选择所属世界和生活环境。

**试用世界** 使用独立测试目录。打开「我的世界 → 创建世界」，保存后添加分支，或先不建分支。再次创建时选择「跨界空间」，勾选已有普通世界作为环境。不同世界可同时打开，标题栏只切换浏览对象。原有示例笔记可从「旧示例随手记」复制到空白目标，原稿保留。升级后请勿用旧程序打开新库。

**上一版** v0.1.0-alpha.2 已接入 Chat Completions 在线试聊和 TP-03 兼容性测试，默认在线额度为零。DeepSeek deepseek-flash、Gemini gemini-4-neon 已通过普通、流式和 JSON 实测，本次 Gemini 测试使用免费 API，DeepSeek 费用按本机配置估算，未与供应商账单核对。供应商页与在线页共用验证记录。

**在线试聊的思考设置** 内置 deepseek-flash 默认关闭思考，可手动开启。Gemini 4 Neon 等强制思考模型可勾选「增强思考」在低、高之间切换。未适配型号显示服务默认设置。模型上限约束 Agent 单次输出，预设单次为 512 Token，推理和正文共享此额度。DeepSeek 两种模式均已用固定示例验证，其他供应商的开关仅做离线验证。

**在线验收** 请先阅读[试用说明](./portable.md)。核实价格、模型能力和密钥后，在「设置 → 在线调用」设置日、月和 TP-03 每家累计限额。选择明确的目标，分别预览并确认普通、流式和 JSON 三条固定请求。每次确认都可能计费，测试记录按模型和供应商配置版本展示。在线试聊会发送展开的上下文，请逐条核对。仅体验模拟流程无需配置在线预算。

**添加常用供应商** 打开「设置 → 模型供应商」，点 OpenAI、Gemini、Grok、DeepSeek 或 Kimi，在原生窗口输入 API Key。选择「保存并联网获取模型列表」，筛选、勾选并点击「添加并保存所选模型」。也可选择「仅保存」，之后点击「联网获取模型」并确认。Kimi 采用国内站，其他站点可用自定义配置手动添加。不会自动切换站点。

模型目录由当前账号权限决定，可能包含非聊天模型。仅导入 ID，价格初始为未知，能力未经验证。选择已导入模型进行试算时，需另行核实价格和能力。使用「本地示例」无需密钥。目录读取只向选定官方地址发送鉴权请求，不携带作品、提示词或聊天历史。

**首次试聊** 打开「设置 → Agent 与试聊」，沿用群聊演员和本地示例。点击「预览完整请求」查看展开后的提示词、资料、目标和预估费用，再点击「开始试聊」。回复是固定示例，不代表模型效果。可继续追问、停止、清空或模拟超时。流式过程中切换页面，返回后从后端补取最近状态。

**修改模板** 点击「复制」，更换名称、职责、模板及生成参数，保存后返回试聊。支持 `{{world}}`、`{{characters}}`、`{{user_identity}}` 和 `{{selected_text}}`。前两项需要勾选示例资料，最后一项需要填写本次参考文字。Agent 设置随备份迁移，试聊恢复副本不随备份迁移。试聊不进入正式经历，清空不会撤销已发生的模拟流水。

**试用 DF-011** 使用独立开发目录，添加供应商（例如 `https://example.com/v1`）和模型（例如 `demo`），保存后点击「模拟测试」。无需密钥，模拟结果不证明服务兼容。价格以每百万 Token 为单位。修改后请在离开设置前保存。

**试用 DF-109、DF-015** 在「设置 → 模拟用量与预算」选择本地示例，无需先配置供应商。默认模拟日限额 ¥2、月限额 ¥10、单次提醒 ¥0.10、后台次数 0。可修改预算、手动填写汇率，或选用已保存模型的价格。模拟额度与流水不会授权或计入真实服务。

选择「超时，结果不明」，预估后开始模拟，在调用记录中查看未结算预留。点「核对用量」填写模拟返回的输入和输出，确认后检查原计费日的结算金额。也可模拟发送前取消，对比释放预留后的剩余预算。供应商页的连接模拟只验证消息格式，不写入费用流水。

密钥仅通过桌面原生窗口录入，由 Windows 当前用户保护，不随应用备份迁移。请勿在名称、地址、说明或随手记中粘贴密钥。更换服务地址后须重新设置凭据。自动化验证仅使用假密钥和内存目录。数据库会升级，请勿让旧版本直接打开已升级的开发资料。

## 阅读顺序

| 文档 | 用途 |
|---|---|
| [产品需求 v0.8](./DreamFlow-PRD.md) | 第 2 章确定首版边界，第 10 章列出 32 组、36 项验收 |
| [技术设计 v0.6](./DreamFlow-Technical-Design.md) | 运行结构、分支与身份、并发提交、来源权限、付费任务和恢复 |
| [界面与交互 v0.3](./DreamFlow-UI-Design.md) | 六个页面、关键操作与[视觉原型](./design/preview-v1/) |
| [开发计划 v0.5](./DreamFlow-Development-Plan.md) | v0.1 至 v1.0 路线、双机约定、TP-01～TP-08、评审处置和交接记录 |
| [Kimi 独立评审原文](./DreamFlow-Independent-Review-Kimi.md) | 基于提交 bb9ad1d 的历史评审。后续决定以四份现行文档为准 |

## 首版边界

- 创作分支与生活分支独立。跨界空间可以复用，同一人物实例可在多个群和私聊中延续经历。后台只运行一个选定的生活分支。
- 「从存档继续」创建并打开新分支，切换后台需另行确认。整库恢复独立处理，故事回档不回退真实费用。
- AI 使用在线服务。仅本地内容不外发，真实调用受授权和预算约束。开发期间提供便携版，手动更新。
- 首版仅供 Windows 本机使用。手机远程、账号订阅接入、绘图、语音和视觉小说演绎留待后续。

## 开发环境与交接

采用 Windows x64、.NET 10 SDK、ASP.NET Core、WinForms、WebView2 Runtime、Vue 3、TypeScript、Node.js 24、npm 11、SQLite、EF Core 和 Git。具体依赖版本随工程建立锁定。

接手前核对工作区、当前分支、远端提交和开发计划末尾的交接记录。办公端以示例世界和模拟响应为主，家用端验证长期运行及游戏并行。两端使用独立资料库。凭据、私人创作与聊天、数据库、日志和备份不得提交到仓库。

## 在 Windows 上构建与验证

使用 .NET SDK 10.0.405、Node.js 24 和 npm 11。办公端实测 Node.js 24.16.0、npm 11.13.0。在仓库根目录用 PowerShell 运行以下命令。

```powershell
npm.cmd --prefix Web ci
node --test Web/tests/*.test.mjs
npm.cmd --prefix Web run build
dotnet restore --locked-mode
dotnet build --no-restore
dotnet run --project Checks --no-build
dotnet run --project Desktop --no-build -- --group-smoke
dotnet run --project Desktop --no-build -- --group-reply-smoke
dotnet run --project Desktop --no-build -- --cross-smoke
dotnet run --project Desktop --no-build -- --smoke
dotnet run --project Desktop --no-build
```

可在构建后单独运行下列检查。每次使用独立临时资料库。A31 只终止本次检查启动的专用子进程。完整 Checks 已包含下列 Checks 专项。Desktop 冒烟需要另外串行运行。

```powershell
dotnet run --project Checks --no-build -- --modern-cold
dotnet run --project Checks --no-build -- --legacy-cold
dotnet run --project Checks --no-build -- --recovery-edges
dotnet run --project Checks --no-build -- --recovery-views
dotnet run --project Checks --no-build -- --examples
dotnet run --project Checks --no-build -- --model-audit
dotnet run --project Checks --no-build -- --backup-audit
dotnet run --project Desktop --no-build -- --journey-smoke
dotnet run --project Desktop --no-build -- --example-smoke
dotnet run --project Desktop --no-build -- --example-clean-smoke
dotnet run --project Checks --no-build -- --archive
dotnet run --project Checks --no-build -- --archive-upgrade
dotnet run --project Checks --no-build -- --delete
dotnet run --project Desktop --no-build -- --archive-smoke
dotnet run --project Checks --no-build -- --groups
dotnet run --project Desktop --no-build -- --group-online-smoke
dotnet run --project Checks --no-build -- --group-online
dotnet run --project Checks --no-build -- --group-history
dotnet run --project Checks --no-build -- --group-online-crash
dotnet run --project Checks --no-build -- --group-replies
dotnet run --project Checks --no-build -- --group-crash
dotnet run --project Checks --no-build -- --cross
dotnet run --project Checks --no-build -- --chat-quality
dotnet run --project Checks --no-build -- --long-chat
dotnet run --project Checks --no-build -- --sqlite-receipts
dotnet run --project Checks --no-build -- --receipt-r1
dotnet run --project Checks --no-build -- --receipt-r2
dotnet run --project Checks --no-build -- --schema
dotnet run --project Checks --no-build -- --models
dotnet run --project Checks --no-build -- --executor
dotnet run --project Checks --no-build -- --creation
dotnet run --project Checks --no-build -- --chat
dotnet run --project Checks --no-build -- --revisions
dotnet run --project Checks --no-build -- --character-trial
dotnet run --project Checks --no-build -- --context
dotnet run --project Checks --no-build -- --estimates
dotnet run --project Checks --no-build -- --preview-order
dotnet run --project Checks --no-build -- --http-crash
dotnet run --project Checks --no-build -- --online-chat
dotnet run --project Checks --no-build -- --tp01
dotnet run --project Checks --no-build -- --a31
```

- `--examples`、`--model-audit`、`--backup-audit` 已注册到完整 Checks。各自建立合成资料库，在线路径只使用内存传输。三个新桌面入口依次核对无密钥手工创作、示例使用与保护、纯净移除再导入。每个入口启动两个先后独立的进程。实际迁移 21 样本由本机复验工具另外准备。
- `--archive` 核对多层暂停、恢复、在途、候选及试聊和创作来源。`--archive-upgrade` 故意制造迁移失败，核对原库和备份。`--delete` 使用隔离库执行拒绝、实际删除、重开和中途回滚。三者均计入完整 Checks。实际桌面 `--archive-smoke` 使用独立进程，与其他桌面检查串行。
- `--group-online` 核对实际 HTTP 消息和双账，`--group-history` 核对候选、删除与版本，`--group-online-crash` 覆盖独立进程中断并包含 `--group-meter` 的断流、写锁与重试。均计入全量 Checks。`--group-online-smoke` 是两个独立桌面进程，使用虚构群与内存 HTTP。与下方专项串行运行。
- `--cross` 验证三条建群路径、同名两时期、环境必要条件和模拟送达时的变更，已计入完整 Checks。`--cross-smoke` 从空库经真实桌面建立四群和三个私聊，再另起进程重开。每轮给 `DREAMFLOW_PREVIEW` 设置新的截图前缀，见[跨界验收](./DreamFlow-Alpha5-Preview3-Verification.md)。
- `--groups` 覆盖群权限、原子写入、重放、两群一私聊隔离与零费用增量，已包含在全量 Checks 中。`--group-smoke` 单独运行，启动两个先后独立的桌面进程，使用合成库和本地模拟。`--group-reply-smoke` 在此基础上再启动两个桌面进程，检查成员修订、插话、多条回应和恢复。截图前缀 `DREAMFLOW_PREVIEW` 每轮必须使用新路径。完整 Checks 和各桌面冒烟请串行运行。
- `--group-replies` 验证群内知情、整批校验、逐条提交和会话竞争，`--group-crash` 在六个阶段中断专用子进程，各重开两次。两项均已计入完整 Checks，使用合成资料及内存传输。
- `--chat-quality` 使用独立临时库、假凭据与内存 HTTP 运行 B2-01～10，包含于完整 Checks。可附一组编号，例如 `--chat-quality B2-06`。按失败场次、变体和轮次定位。需要逐轮证据时将 `DREAMFLOW_QUALITY_TRACE` 指向不存在的新 JSONL 文件，运行后清除该变量。见[离线复跑与评价表](./DreamFlow-Alpha4-Preview5-ChatQuality.md#离线复跑)。
- `--long-chat` 单独运行 3C 长聊及协商，使用合成单价、内存传输和隔离库。可同样指定新轨迹路径。离线复算用 `node Checks/long-chat-report.mjs 轨迹.jsonl 新结果.json`。两份完整人物轨迹的报表单列作者处置，旧版 426 行轨迹需在命令末尾加 `--legacy`。见[自验和反例入口](./DreamFlow-Alpha4-Preview5-SelfCheck.md)。
- `--sqlite-receipts` 使用独立库和专用子进程，核对整页读取、独立写锁、收件中断、双账和恢复。测试目录须允许原子改名。随完整 Checks 运行。旧二进制校验单独执行 `dotnet run --project Checks --no-build -- --preview3-compat "<原版 preview.3 Core.dll 路径>"`。
- `--receipt-r1` 补测累计计量、文件丢失、冲突、双重占锁、进程中断及设置页试聊恢复。可附加单例名，例如 `up-both`、`remove`、`agent`。随完整 Checks 运行。
- `--receipt-r2` 覆盖人工核对前后冷启、暂定凭据、终态冲突及混合账本。可选单例 `kill-early-1`、`no-seal-6`、`unknown-6`、`kill-early-6`。不附加单例时也运行冲突对照，随全量执行。
- `node --test Web/tests/regeneration-probe.test.mjs` 在仓库根目录运行。用真实冒烟观察脚本、请求与刷新逻辑，验证迟到响应、乱序、清理和失败传播。桌面实际点击和视口边界另由 `--chat-smoke` 与 `--smoke` 检查。
- `dotnet run --project Checks --no-build -- --journal-concurrency` 使用独立临时库和模拟传输，验证同一正文的读写和清理、多会话并行、候选与试聊、子进程独占、只读、取消和重复恢复。已包含在完整 Checks。
- `node --test Web/tests/character-trial.test.mjs` 用实际 Vue 组件脚本注入保存和发送回包故障。`dotnet run --project Checks --no-build -- --trial-recovery` 覆盖试聊锁定、清理重试和账本恢复，已包含在人物试聊专项内。
- `--revisions` 覆盖采纳竞争、真实历史变更及中断恢复，`--character-trial` 验证人物试聊资料和清理。额外的 `--v15 <合成样本根目录>` 使用基线留样副本，见[复验说明](./DreamFlow-Alpha4-Preview4-Verification.md)。
- `--estimates`、`--preview-order`、`--http-crash` 分别包含在 `--context`、`--online-chat` 和 `--a31` 中。旧版二进制兼容验证单独运行，见[所需原包与命令](./DreamFlow-Alpha4-Preview2-3-Remediation.md#旧版任务兼容性)。
- `--context` 覆盖固定稿、共同知情与最终 POST，`--online-chat` 使用内存 HTTP 覆盖在线批准、费用、收件和撤销。两者均无需真实密钥。
- `--chat` 验证私聊服务、非法直写、收件与账本隔离，`--schema` 验证升级、真实 SQL 故障和备份，`--tp01` 验证跨会话交错，`--a31` 验证子进程中断与恢复。单独运行 `dotnet run --project Desktop --no-build -- --chat-smoke` 可复验桌面私聊，完整 `--smoke` 已包含。设置 `DREAMFLOW_PREVIEW` 为独立新路径前缀可留截图。
- `--executor` 包含[候选恢复与旧备份合并](./Checks/CallRecoveryChecks.cs)，`--models` 使用内存 HTTP 处理器复核在线账本与模拟账本隔离。两项均不请求真实服务。
- 前端源码改动后重新构建前端，再运行 dotnet build。Checks 使用独立临时库和 [模拟剧本](./Checks/sample.json)。桌面冒烟测试会在系统临时目录生成独立资料，打开真实窗口，验证界面、备份、托盘与宿主重建后自动退出。
- Debug 默认目录为 `%LOCALAPPDATA%\DreamFlow.Dev`，Release 为 `%LOCALAPPDATA%\DreamFlow`。点源 `. ./example.ps1` 可在未设置 `DREAMFLOW_DATA` 时改用独立示例目录。显式指定时应使用程序目录外的绝对路径。
- 运行 `./package.ps1` 生成 Windows x64 自包含便携包，压缩前自动冒烟。同名 ZIP 已存在时停止，请使用全新构建副本。正式包只通过 `DreamFlow.exe` 启动，不包含内部预览脚本。
- 本次正式版在独立源码目录用本机缓存核对锁文件。离线时可用 `npm.cmd --prefix Web ci --offline --no-audit --no-fund`、`dotnet restore --locked-mode -p:NuGetAudit=false -m:1` 和 `dotnet build --no-restore -p:UseSharedCompilation=false -m:1`。缓存必须完整。离线参数关闭该次 NuGet 审计。自包含包可直接运行 `.\DreamFlow.exe --smoke`，使用独立临时目录。
- 125% 实测时先将 Windows 测试屏设为 125%，在该屏启动新的测试进程。PowerShell 中可用 `dotnet run --project Desktop --no-build -e DREAMFLOW_SMOKE_DPI=120 -- --smoke`。每次宿主启动均须输出 `DPI host=120 web=1.25`，不匹配时测试失败。常规回归不设置该变量和截图前缀。
