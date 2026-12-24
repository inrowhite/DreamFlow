# DreamFlow v0.1.0-alpha.3-preview.7 创作体验验收与综合评审入口

2026-12-23 · Windows x64 · 内部预览

## 评审范围

本次评审由用户另行安排。Git 基线为 `c9fa5e57d7dc81d7e507fca1d0e6955fb36e0010`，对应 preview.5。工作区和本地源码包包含尚未提交的 preview.6 业务实现与 preview.7 界面调整。仅查看远端 main 或仅查看已跟踪文件的差异会漏掉新增源码。正式版本仍为 v0.1.0-alpha.2。

| 内容 | 入口 |
|---|---|
| 产品范围、已确认决定及未完成任务 | [需求 §4、§10](./DreamFlow-PRD.md)、[开发计划 §04 及末尾交接](./DreamFlow-Development-Plan.md) |
| 世界版本、分支实例、角色档案、资料知情和历史引用 | [世界](./Core/Worlds.cs)、[角色](./Core/People.cs)、[档案片段](./Core/CharacterProfiles.cs)、[图片](./Core/Images.cs) |
| 预览、传输、费用、正文恢复和分组采纳 | [技术设计 §5.7、§5.8](./DreamFlow-Technical-Design.md)、[执行器](./Core/ModelCallExecutor.cs)、[请求](./Core/CreationRequests.cs)、[结果](./Core/CreationResults.cs)、[草稿事务](./Core/CreationDrafts.cs) |
| 先前评审和验收证据 | [联合评审原文](./DreamFlow-Joint-Review-v0.1.0-alpha.3-preview.3-5-Kimi.md)、[preview.5 验收](./DreamFlow-Preview5-Verification.md)、[preview.6 五十个场景与四笔授权样本](./DreamFlow-Preview6-Verification.md) |
| 本轮改动 | [创作窗口](./Web/CreationStudio.vue)、[方向和差异](./Web/CreationResult.vue)、[状态判断](./Web/creation.ts)、[窗口样式](./Web/creation.css)、[界面设计](./DreamFlow-UI-Design.md) |
| 复验 | [桌面走查](./Desktop/CreationSmoke.cs)、[前端用例](./Web/tests/creation.test.mjs)、[创作专项](./Checks/CreationChecks.cs)、[进程中断](./Checks/CreationCrash.cs)、[命令与依赖](./README.md) |

## 试用发现与修改

旧界面选方向后仍突出「继续细化方向」，而且方向记录也显示「已采纳到草稿」。多次构思后，作者容易以为左侧七组档案应该已经有文字。改动保持选择、外发、填入、保存四个动作独立。

1. **构思方向**。可直接生成，也可勾选一个或多个方向。选择后明确提示尚未填入档案，回到可改写的构思。此时没有新请求。
2. **生成档案**。有方向时主按钮为「根据方向生成角色档案」，「继续细化方向」降为次按钮。旧角色默认不勾选修改项。选择方向不会扩大修改范围，没有可改项时引导作者选择范围。请求先预览，确认后仅发一次。
3. **预览填入**。分项展示建议，点「填入此项」展开对应资料组。批量按钮注明可用项数，出现冲突时跳过冲突项。服务端仍会复核整批提交。助手只展示当前任务，其他任务和累计费用从「记录」查看。重开优先显示待处理结果。
4. **保存角色**。填入后显示已更新的资料组，提醒核对手稿并在右上角保存。世界沿用相同交互，省去构思方向。不会因全部填入自动正式保存。

步骤和操作区位于滚动内容之外。小窗口下方操作仍可点击，网页宽度不超过 680 像素时改用「查看手稿」和「AI 助手」切换。选方向后可以编辑要求再探索。多轮对话式助手仍为候选，未接入正式私聊。

## 验证与已知边界

首次走查时，快速完成的方向请求曾只出现「待选方向」入口。现按启动时返回的任务号等待最新状态。用模拟传输和真实 Kestrel 制造首次读取仍为空的场景，后续读取能自动打开原任务，记录中仅一笔。另测直接生成预览后返回、融合、从历史返回、已有角色未选修改项、部分填入后手改、留稿重开、冲突、世界保存与窗口重建。

| 检查 | 结果 |
|---|---|
| 前端 | Node 17 项、vue-tsc、Vite 生产构建通过 |
| .NET | SDK 10.0.405 全量构建零警告零错误。创作专项 66 项、完整 Checks 562 项通过，完整计数包含专项 |
| 真实 WinForms 与 WebView2 | Debug、自包含发布目录、独立解压目录各 241 项通过。检查按钮中心可命中、没有被滚动层覆盖 |
| 窗口 | 1366×768、930×650、930×500、1100×500。另在 WebView2 125% 下检查普通窗口和 720×480 最小窗口、手稿与助手切换。宿主实测 96 DPI，未在系统 120 DPI 屏幕验证 |

本轮只使用独立测试库、模拟回复与内存 HTTP，未追加真实在线请求。未改变第十二版数据库、用户自定输出上限、服务授权、费用规则和已有两笔待核对中断的处理方式。第二台机器、长期运行、游戏并行、真实多人会话及完整恢复均未验收。

Windows x64 自包含包 `artifacts/DreamFlow-0.1.0-alpha.3-preview.7-win-x64.zip`，99,174,788 字节。SHA-256 为 `CF9B97BB59D5FC4A7BE72E42FAF42A506806FDE3532AC1054FA600213DBAC747`。新目录解压的 436 个文件按相对路径和 SHA-256 与发布目录逐一一致。试用前请阅读 [portable.md](./portable.md)。

本地审查包 `artifacts/DreamFlow-0.1.0-alpha.3-preview.7-source.zip` 保持仓库布局，包含现有受控文件和本阶段新增文件。未包含 Git 元数据、运行数据库、临时工具、凭据、日志、截图或构建产物。未发送审查包，未执行 Kimi 评审。
