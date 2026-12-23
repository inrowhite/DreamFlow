# DreamFlow v0.1.0-alpha.3-preview.1 / preview.2 数据模型专项独立评审

> 评审对象：`D:\code\DreamFlow` 的完整本地工作区，而非仅 Git HEAD。  
> 评审方式：文档与源码静态审查、完整调用链推演、现有隔离测试、项目外临时库结构及约束探针。  
> 边界：未修复代码，未修改现有测试、迁移、设计文档或 Git 状态，未访问真实资料库、真实备份或真实凭据，未调用真实模型，未产生 API 费用。  
> 分级：P0 致命、P1 重要、P2 一般、P3 优化；E1 隔离实测、E2 结构或完整代码链确认、E3 合理风险、E4 证据不足、E5 可选偏好。处理时间 T0～T5 按任务书定义。  
> 场景证据缩写：**实测**＝现有测试本次通过；**探针**＝本次临时库专项验证；**静态**＝完整代码或结构确认；**推演**＝逻辑推演；**未来**＝对应模块尚未实现。

## 第一部分：执行摘要

### 1. 实际评审基线

- 分支为 `main`，跟踪 `origin/main`；HEAD 为 `ee4099b`，与任务预期一致。
- 最近提交依次为 `ee4099b`、`5cede70`、`9b62b4f`、`5e691a4`、`73adb24`。
- 暂存区为空；工作区有 18 个已跟踪修改文件，普通 diff 统计为 309 行新增、59 行删除。
- 有 15 个未跟踪文件，包含 preview.1 / preview.2 的 Core、Checks、Desktop、Web 源码和样式、SVG；全部纳入评审。
- 当前版本由 README、便携说明和交接记录共同确认是 `v0.1.0-alpha.3-preview.2`；preview.1、preview.2 均未提交。
- 开始检查出现的 LF/CRLF 提示只是 Git 行尾提醒，未据此改动文件。

### 2. 覆盖范围

完整阅读了任务指定的七份现行资料、三份历史评审，以及世界、人物、迁移、写入、工作区、备份、本机服务、桌面宿主、世界和人物页面、布局测试、桌面冒烟。补充追踪了 `Profile`、`Staging`、`service.ts`、工程配置和所有相关表读写点。样式按数据展示与对象辨识相关部分审查；未逐行研究第三方依赖和构建产物。

### 3. 本次实际执行的验证

| 验证 | 结果 | 证据边界 |
|---|---|---|
| `node --test Web/tests/layout.test.mjs` | 6/6 通过 | 工作区格式、旧草稿和对象标签 |
| `npm.cmd --prefix Web run build` | 类型检查、生产构建通过 | 使用现有锁定依赖 |
| `dotnet build --no-restore -m:1 -p:UseSharedCompilation=false` | 0 警告、0 错误 | SDK 10.0.405 |
| `dotnet run --project Checks --no-build` | 266/266 个 PASS 断言通过 | 临时库、模拟响应；不是 266 个独立业务场景 |
| 标准 `Desktop --smoke`，第一次 | 在在线测试目标断言失败 | 已走真实 Kestrel 回环和 WebView2，不是内存传输 |
| 标准 `Desktop --smoke`，第二、三次 | 均在“复制世界并带入分支”断言失败 | 临时库没有副本和对应去重记录，事务未提交 |
| 同一复制操作的 Core 隔离重放 | 新库及失败库副本均成功 | 说明不能据现有证据把失败归咎于复制算法本身 |
| 新建、alpha.2 直升、preview.1 升级结构比较 | 三者 `sqlite_master` 定义逐项一致 | 本次项目外临时库探针 |
| 非法实例约束探针 | 跨世界实例、生活人物无环境、创作分支用户均被数据库接受 | 证明存在数据库兜底缺口；现有业务 API 会拒绝这些情况 |
| `git diff --check`、暂存区检查 | 通过 | 只有既有行尾提醒 |

所有临时复现程序和本次三个失败冒烟资料目录均已清理。没有覆盖已有便携包或历史截图。

### 4. 未执行的验证

- 标准桌面冒烟没有完整通过，因此本轮不能确认标准 Kestrel 链路的 127 项断言。
- 未做 125% 缩放、新便携包、第二台电脑、真实断电、真实关机/休眠、长时运行和合成大库性能测试。
- 未做攻击性测试，未读取真实私人资料，未复核历史真实费用。
- 未实现或验证正式聊天、长期记忆、故事快照、完整权限和 AI 创建；这些只作结构与未来语义推演。

### 5. 总体判断

**当前世界／分支和人物四层模型总体成立，适合个人单机长期维护，不需要推倒重来。最值得肯定的是身份按稳定 ID、实例固定修订、会话与关系按组合外键隔离、复制显式重映射、迁移在候选副本执行。**

本次没有 P0。主要问题不是层次过多，而是少数归属规则仍只存在业务层、EF 模型与实际表结构重复定义后发生漂移，以及正式桌面链路出现尚未定位的复制失败。完成后两项 T0 处理，可进入图片资源开发；实例数据库归属应在 alpha.3 正式验收前补齐。

### 6. 最值得保留的五项设计

1. **CharacterCards → CardRevisions → Instances → ConversationMembers。** 原型、世界版本、固定资料修订、分支人生和会话局部身份各负其责，能表达同名、多时期和多世界同场。
2. **Worlds / WorldRevisions / Branches / LifeEnvironments。** 世界身份与内容修订分离，跨界空间归独立 World，环境固定来源修订，浏览与后台运行解耦。
3. **实例固定修订并显式应用新版。** 默认不影响旧实例，应用时保留别名、备注和关系，未选实例不动。
4. **组合外键保护会话和关系。** `ConversationMembers` 同时约束会话与实例的分支，`InitialRelations` 同时约束两端分支，这是真正落库的关键防线。
5. **候选库迁移与可校验备份。** 旧库不直接迁移，失败保留旧库，费用和工作区原始值保留；未知更高版本有明确拒绝路径。

### 7. 最值得关注的五项风险

1. 标准桌面链路两次复制失败、一次在线目标加载失败，当前没有完整通过证据，见 DM-A3-001。
2. 数据库允许错误世界、错误用途和缺环境的实例，当前完全依赖业务调用方，见 DM-A3-002。
3. EF 模型和迁移 SQL 对 CHECK、组合外键和唯一键的描述不一致，后续迁移容易继续漂移，见 DM-A3-003。
4. 世界复制只识别“最新或被实例使用”的修订；未来消息、记忆和存档直接引用修订后必须扩展依赖范围，见 DM-A3-003 之后的 DM-A3-004。
5. 当前列表读模型全量装载，操作记录永久增长；个人早期规模可接受，但不能把现有测试当作三年大库性能证据。

### 8. 是否建议进入 preview.3

**CONDITIONAL GO。** 先定位并使标准 Kestrel 桌面冒烟稳定通过，同时对齐 EF 模型和迁移定义；资源表设计必须使用独立不可变资源 ID、明确所有者及历史引用。DM-A3-002 可在 preview.3 同期处理，但不应拖过 alpha.3 正式验收。无需等待聊天、记忆或完整 DF-112 完成后才开发图片。

## 第二部分：实际领域模型

### 1. 实际实体关系图

以下依据迁移 SQL 和 `Store`，不是设计文档中的理想化表名。

```mermaid
erDiagram
    Worlds ||--o{ WorldRevisions : "WorldId"
    WorldRevisions |o--o{ Worlds : "SourceRevisionId 派生来源"
    Worlds ||--o{ Branches : "WorldId"
    Branches |o--o{ Branches : "SourceBranchId"
    Branches ||--o{ LifeEnvironments : "BranchId"
    WorldRevisions ||--o{ LifeEnvironments : "SourceRevisionId"
    LifeEnvironments |o--o{ LifeEnvironments : "SourceEnvironmentId"
    Worlds |o--o{ CharacterCards : "WorldId 世界版本"
    CharacterCards |o--o{ CharacterCards : "PrototypeId 根原型"
    CharacterCards ||--o{ CardRevisions : "CardId"
    CardRevisions |o--o{ CardRevisions : "SourceRevisionId"
    CardRevisions ||--o{ ProfileFragments : "RevisionId"
    ProfileFragments |o--o{ ProfileFragments : "SourceFragmentId"
    Branches ||--o{ Instances : "BranchId"
    CardRevisions |o--o{ Instances : "CardRevisionId"
    LifeEnvironments |o--o{ Instances : "EnvironmentId"
    Instances |o--o{ Instances : "SourceInstanceId"
    Branches ||--o{ InitialRelations : "BranchId"
    Instances ||--o{ InitialRelations : "FromId 组合分支约束"
    Instances ||--o{ InitialRelations : "ToId 组合分支约束"
    Branches ||--o{ ConversationScopes : "BranchId"
    ConversationScopes ||--o{ ConversationMembers : "ConversationId 组合分支约束"
    Instances ||--o{ ConversationMembers : "InstanceId 组合分支约束"
    Settings ||--o| Settings : "user.profile / people.revision / workspace"

    Worlds { TEXT Id PK TEXT Revision bool IsSpace bool IsMain bool Archived TEXT SourceRevisionId FK long Created }
    WorldRevisions { TEXT Id PK TEXT WorldId FK int Number TEXT Name TEXT Background TEXT Rules }
    Branches { TEXT Id PK TEXT WorldId FK TEXT Name TEXT Purpose bool IsDefault TEXT SourceBranchId FK TEXT Revision long Generation }
    LifeEnvironments { TEXT Id PK TEXT BranchId FK TEXT SourceRevisionId FK TEXT SourceEnvironmentId FK }
    WorldOperations { TEXT Id PK TEXT Digest TEXT WorldId TEXT BranchId }
    CharacterCards { TEXT Id PK TEXT WorldId FK TEXT PrototypeId FK }
    CardRevisions { TEXT Id PK TEXT CardId FK int Number TEXT Name TEXT SourceRevisionId FK }
    ProfileFragments { TEXT Id PK TEXT RevisionId FK TEXT Section TEXT Text TEXT Visibility bool LocalOnly TEXT SourceFragmentId FK }
    Instances { TEXT Id PK TEXT BranchId FK TEXT CardRevisionId FK TEXT EnvironmentId FK TEXT SourceInstanceId FK TEXT Alias TEXT Notes TEXT Participation TEXT Revision TEXT AuthorizationRevision TEXT Control }
    InitialRelations { TEXT Id PK TEXT BranchId TEXT FromId TEXT ToId TEXT Kind TEXT Description TEXT SourceRelationId FK }
    ConversationScopes { TEXT Id PK TEXT BranchId FK long LastSequence }
    ConversationMembers { TEXT Id PK TEXT ConversationId TEXT BranchId TEXT InstanceId TEXT Nickname }
    PersonOperations { TEXT Id PK TEXT Digest TEXT ResultId }
```

`WorldOperations`、`PersonOperations` 的 WorldId／ResultId 是结果定位值，不是外键。`Settings` 中 `user.profile` 是全局用户 JSON，不是独立用户表。

### 2. 数据字典

| 实体/表 | 业务含义 | 主键 | 外键及关键约束 | 归属对象 | 生命周期 | 普通编辑是否修改本行 |
|---|---|---|---|---|---|---|
| Worlds | 世界身份、运行外观修订、主世界／跨界／归档标记、派生来源 | Id | SourceRevisionId→WorldRevisions；自引用链 | 独立根对象 | 创建、归档、恢复；无永久删除入口 | 是，Revision、Archived、IsMain 可变 |
| WorldRevisions | 世界名称、背景、规则的不可变修订 | Id | WorldId→Worlds；UNIQUE(WorldId,Number) | 一个 World | 追加保留 | 否，新增修订 |
| Branches | 创作或生活运行边界、默认标记、来源分支、代次 | Id | WorldId→Worlds；SourceBranchId→Branches；UNIQUE(WorldId,Name)；默认部分唯一索引 | 一个 World | 创建、复制、切换默认；无独立归档 | Revision 预留变化；IsDefault 可改 |
| LifeEnvironments | 分支内生活环境及固定世界设定来源 | Id | BranchId；SourceRevisionId；SourceEnvironmentId；UNIQUE(BranchId,SourceRevisionId)；UNIQUE(BranchId,Id) | 一个生活 Branch | 随分支创建／复制 | 当前不变 |
| WorldOperations | 世界命令去重及结果 | Id | 无 | 全局命令命名空间 | 当前永久保留 | 否 |
| CharacterCards | 原型或世界人物版本的身份与分组 | Id | WorldId→Worlds；PrototypeId→CharacterCards；两列同空或同非空；不得自指 | 原型无世界；版本属于 World 并指向根原型 | 当前无归档／删除实现 | 否 |
| CardRevisions | 人物某卡第 N 版姓名和来源 | Id | CardId；SourceRevisionId；UNIQUE(CardId,Number)；Number>0 | 一个 CharacterCard | 追加保留 | 否 |
| ProfileFragments | 某人物修订的资料片段、分类和本地限制 | Id | RevisionId；SourceFragmentId；RevisionId 有索引 | 一个 CardRevision | 随修订保留 | 否 |
| Instances | 分支人物或默认用户；环境、别名、备注、参与方式、控制与修订基线 | Id | BranchId；CardRevisionId；SourceInstanceId；(BranchId,EnvironmentId) 组合外键；默认用户部分唯一索引 | 一个 Branch | 创建、复制；当前无移除入口 | 是，当前状态字段可变 |
| InitialRelations | 分支初始关系事实或单向态度 | Id | (BranchId,FromId)、(BranchId,ToId)→Instances；FromId≠ToId | 一个 Branch 和两个实例 | 创建、复制、编辑描述 | 是，Description 可改 |
| ConversationScopes | 会话分支归属和最后序号预留 | Id | BranchId；UNIQUE(BranchId,Id) | 一个 Branch | 当前仅测试直接创建 | LastSequence 预留给后续消息 |
| ConversationMembers | 会话成员及会话内昵称 | Id | (BranchId,ConversationId)→Scopes；(BranchId,InstanceId)→Instances；UNIQUE(ConversationId,InstanceId) | 一个会话和一个分支实例 | 当前不随分支复制 | Nickname 为会话局部资料 |
| PersonOperations | 人物命令摘要和结果去重 | Id | 无 | 全局人物命令命名空间 | 当前永久保留 | 否 |
| Settings | 全局用户资料、全局人物修订、工作区等键值 | Id | 无 | 应用全局 | 随键覆盖或保留 | 是 |
| Messages / Sources | alpha.1 基础消息和来源链 | 复合键 | RequestId 唯一；来源反向索引 | 旧基础范围 | 保留旧数据 | 与本阶段人物会话表不是同一实现 |
| Providers / SimulationCharges / OnlineCharges | 模型配置及两类独立账本 | Id | 数据库只存凭据引用 | 应用全局 | 保留历史 | 按各自状态机 |

### 3. 身份与归属矩阵

| 分类 | 对象 | 结论 |
|---|---|---|
| 独立身份 | Worlds、WorldRevisions、Branches、LifeEnvironments、CharacterCards、CardRevisions、ProfileFragments、Instances、InitialRelations、ConversationScopes、ConversationMembers | 均有 Guid 主键，姓名和序号不是身份 |
| 世界所有 | WorldRevisions、Branches、世界型 CharacterCards | 通过 WorldId 或 World→Branch 间接归属 |
| 分支所有 | LifeEnvironments、Instances、InitialRelations、ConversationScopes | 成员还引用同分支实例 |
| 可跨世界共享 | 根原型身份；同世界分支可共享不可变 CardRevision；资源未来可按内容共享 | 可共享不可变资料不等于共享可变人生 |
| 必须分支隔离 | 实例状态、用户覆盖、关系、会话、未来记忆／事件／日程／控制权 | 以 BranchId+InstanceId 为边界 |
| 模板 | 原型和当前世界版本提供新实例的资料起点 | 原型不是可直接入分支的实例 |
| 不可变历史 | WorldRevisions、CardRevisions、ProfileFragments | 业务只追加；数据库未加防 UPDATE 触发器 |
| 当前可变运行状态 | Worlds 标记、Branches 默认状态、Instances 别名／备注／参与方式／控制及修订、InitialRelations 描述 | 未来更多状态应归实例和分支 |
| 展示／引用 | World.SourceRevisionId、LifeEnvironment 来源、各 Source*、ConversationMembers | 来源引用保留解释和复制映射，不自动同步 |
| 用户身份 | Settings 的全局 UserProfile + 每生活分支一个 CardRevisionId=null 的 Instances | 用户不依赖人物原型 |

### 4. 稳定标识与生命周期

- 世界、人物和实例改名均不改主键。世界历史名称留在旧 WorldRevisions，环境固定旧修订，因此来源仍可解释。
- 世界恢复保留 World.Id 和 Branch.Id；归档来源不修改跨界环境。
- 世界版本新建会得到新 Card.Id，PrototypeId 指向根原型；修改原型不更新已有版本。
- 同一世界版本可在同一分支建立多个 Instance.Id；别名只存在实例，不污染其他实例。
- 同世界复制分支共享不可变 CardRevision.Id，但重建实例、环境、关系 ID。复制世界则重建卡和被选修订 ID，并用 SourceRevisionId 指向来源。
- 会话成员不随分支复制，避免把旧会话归属带入新人生；未来从存档继续应由快照清单显式重建，而不是复用当前“复制分支”命令隐式推断。
- Card.Number 只负责同一卡内排序，Instance 直接保存 CardRevision.Id，因此旧实例不会因最新版变化而漂移。
- CharacterCard 当前没有 Archived 字段，Branch 没有独立归档状态，快照表尚不存在；这些属于后续任务，不是被遗漏实现的既有承诺。

### 5. 关键数据不变量及保障方式

“调用方”列明确表示仍有裸写或其他未来写入口需要遵守的规则。测试包括本次现有 Checks 与专项探针。

| 不变量 | 数据库 | 业务层 | 界面 | 自动化测试 | 仍依赖调用方 |
|---|---|---|---|---|---|
| 世界修订号在同世界唯一 | 是 | 是 | 不适用 | 实测修订递增 | 裸写仍须给正数；Number>0 未约束 |
| 每世界每用途最多一个默认分支 | 部分唯一索引直接保证 | 是 | 是 | 10 路并发实测 | 否 |
| 分支名在同世界唯一 | 是 | 是 | 是 | 有相关路径 | 否 |
| Purpose 只能 creation/life，跨界只能 life | Purpose CHECK 是；跨界限制否 | 两者均是 | 是 | 实测 | 跨界限制可被裸写绕过 |
| 普通生活分支有一个自身环境 | 只保证环境属于分支，不保证必有 | 是 | 是 | 实测 | 是 |
| 每生活分支最多一个默认用户 | 按 CardRevisionId IS NULL 的部分唯一索引保证“最多一个” | 初始化／迁移保证“恰好一个” | 仅显示生活身份 | 实测及重启 | “恰好一个”和“仅生活”仍靠业务 |
| 创作分支不建默认用户 | 否，探针实际可插入 remote 用户 | 是 | 不显示 | 实测正常路径 | 是 |
| 人物实例的卡与分支属于同一世界 | 否，探针实际接受跨世界组合 | place/apply/copy 均检查或映射 | 选项限制 | 正常及业务拒绝路径 | 是，关键缺口 |
| 生活人物必须有有效环境，创作人物必须无环境 | 组合外键只保证非空环境属于分支 | 是 | 是 | 实测正常与拒绝 | 是，探针接受生活人物空环境 |
| 用户 local 参与必须有环境，remote/independent 必须无环境 | CHECK 直接保证 | 是 | 是 | 实测 | 否 |
| 实例引用的修订不可被普通资料编辑覆盖 | 外键保护存在性；无 UPDATE 防护触发器 | 只追加 | 只追加 | 实测旧实例保持 | 裸 SQL 可改历史，正常 API 无此路径 |
| 应用新版只改同卡、同世界、未在新版的所选实例 | 外键不表达整批业务条件 | 事务逐项检查，整批回滚 | 默认全不选 | 实测错误成员整批回滚 | 是，但当前实现完整 |
| 关系两端属于同一分支且不自指 | 组合外键和 CHECK 直接保证 | 是 | 是 | 实测跨分支拒绝 | 否 |
| 会话和成员实例属于同一分支 | 两个组合外键直接保证 | 当前预留 | 尚未开放 | 实测非法组合拒绝 | 否 |
| 同实例在同会话最多一个成员 | 唯一约束 | 后续沿用 | 尚未开放 | 间接结构确认 | 否 |
| 同实例可加入同分支多个会话 | 无反向唯一限制 | 预留支持 | 尚未开放 | 实测两个会话 | 否 |
| 复制分支重映射实例、环境、关系并重置控制／授权修订 | 外键保证最终引用有效，不保证算法完整 | 是 | 文案明确 | 实测双向映射和独立性 | 是 |
| 复制不带入会话、真实费用、在途任务或旧批准 | 当前无这些故事复制代码 | 是；后三类尚未存在 | 文案明确范围 | 实测会话未复制 | 未来快照须继续保持 |
| 未分类资料仅作者、本地且不外发 | 默认字段无 CHECK，但当前值固定 | 写入固定 unclassified+LocalOnly | 明示 | 实测全部片段满足 | 当前未接 AI；DF-112 必须程序过滤 |
| 操作 ID 重放必须同摘要 | 主键保证唯一 | 两服务均在事务先查摘要 | 保留原操作重试 | 实测及丢响应桌面路径 | 两表分别管理各自命令空间 |
| 迁移失败不污染旧库 | 候选文件与原子替换机制 | 是 | 启动错误提示 | 多阶段实测 | 真实断电仍未验证 |

### 6. 当前模型与设计文档的差异

- 文档中的 Character、WorldCharacter、CharacterInstance 在实际库中分别是 CharacterCards、CardRevisions／CharacterCards、Instances；物理层次与语义基本一致。
- 全局用户资料存于 Settings JSON，不是独立表；当前只有两个文本字段，足够本阶段，不必提前建身份库。
- 当前 ProfileFragments 只有 basic 正文及保守权限标记，不代表七组资料、指定知情和服务授权已经完成。
- ConversationScopes／Members 只有归属基础，没有消息、加入时间、媒介、历史可见范围和归档；聊天前自然扩展。
- 当前“复制分支”是现状复制，不是 v0.5 的时点快照恢复；不能把现有复制测试当作回档验收。
- 世界编辑生成新修订，但现有环境继续固定原修订，代码没有“把世界新版应用到已有分支”的入口。当前无后台运行，不构成数据损坏；需要在正式使用前明确世界修订的选择性应用语义。
- 人物原型／版本归档、永久删除、图片、完整控制权和快照尚未实现，均对应后续任务。

## 第三部分：问题汇总表

| 编号 | 严重程度 | 证据等级 | 处理时间 | 模块 | 问题 | 影响 | 修改成本 |
|---|---|---|---|---|---|---|---|
| DM-A3-001 | P2 | E1 | T0 | 标准桌面链路、复制 | 标准 Kestrel 冒烟三次均未完整通过；两次世界复制未提交，一次在线目标未及时就绪 | 当前完整交付路径不可用或验证不稳定；Core 重放成功，根因仍待定位 | 中，需先取证 |
| DM-A3-002 | P1 | E1 | T1 | Instances 归属 | 数据库接受跨世界人物、生活人物无环境、创作分支默认用户 | 任一未来写入口漏检即可形成身份／分支污染，历史修复困难 | 中，需要一次约束迁移和旧库审计 |
| DM-A3-003 | P2 | E2 | T0 | EF Core / 迁移 | OnModelCreating 与实际 SQL 的 CHECK、组合外键、组合唯一键不一致 | 运行时仍由真实 SQLite 约束兜底，但后续模型验证和迁移生成容易误改结构 | 低到中 |
| DM-A3-004 | P2 | E2 | T4 | 世界复制、历史来源 | CopyCards 只收集最新及被 Instances 使用的修订，不认识未来消息／记忆／存档引用 | 当前符合书面范围；未来直接沿用会漏拷被其他历史对象使用的修订 | 中，随快照依赖模型扩展 |
| DM-A3-005 | P3 | E2 | T5 | 查询与规模 | Worlds.List 和 People.Read 全量读取多表，无分页或分支／世界限定读模型 | 大规模下打开页面和复制前读取成本增加；未实测，不能声称已有性能故障 | 中，按真实测量推进 |
| DM-A3-006 | P3 | E2 | T5 | 操作去重 | WorldOperations、PersonOperations 无保留和清理策略 | 长期小表持续增长；盲目清理又会破坏重启后重放 | 低，长期观察 |

## 第四部分：详细问题分析

### DM-A3-001 标准桌面链路重复失败，世界复制未提交

- **严重程度**：P2。
- **证据等级**：E1。
- **建议处理时间**：T0。
- **对应需求及任务**：DF-016～018、110～111，preview.1／2 遗留的标准 Kestrel 补验；A28。
- **涉及文件和行号**：`Desktop/Shell.cs:200-208,381-429`；`Desktop/WorldSmoke.cs:66-69`；`Desktop/Program.cs:68-72,151-159`；`Web/WorldPage.vue:97-115`；`Core/Worlds.cs:156-183`；`Core/PeopleBranches.cs:6-51`。
- **涉及数据库表、字段及约束**：Worlds、WorldRevisions、Branches、LifeEnvironments、Instances、WorldOperations。
- **当前设计**：桌面 smoke 应通过交付版使用的 Kestrel 回环和统一 Protect 中间件，再驱动真实 WebView2。
- **实际代码行为**：第一次运行停在 `select explicit target`；第二、三次均停在 `copy world with branches`。第三次的临时库只有来源世界及三分支，没有复制世界和对应 WorldOperation，服务日志只有通用 `request_failed`。
- **补充对照**：同一组 Core 操作在全新库成功；对失败数据库的副本重放相同 WorldCommand 也成功。现有 266 项 Checks 中相似复制场景通过。
- **问题根因**：尚未确定。现有证据排除了“只要执行该 Core 数据形状就必然失败”，但不能区分运行中并发／时序、桌面请求状态或其他宿主差异。通用日志有意不记录隐私，当前取证不足以进一步归因。
- **最小触发场景**：执行标准 `dotnet run --project Desktop --no-build -- --smoke`，不需要真实模型或私人数据。
- **可能出现的错误数据状态**：本次观察为事务完整回滚，没有半复制数据；主要影响是操作失败和正式链路未验收。
- **影响范围**：preview.1／2 的实际桌面可用性和后续资源导入验证。
- **已有测试为何没有发现**：交接中的两轮桌面验证使用独立临时工程与内存传输；Checks 不经过 Kestrel、HTTP JSON 和 Vue 完整链。
- **推荐解决方案**：在隔离 smoke 中保留脱敏异常类型、失败请求阶段和必要的 DOM 诊断，给异步装载／刷新增加明确状态断言；定位后修正真实原因，再连续运行完整标准 smoke。不要只延长所有等待来掩盖失败。
- **替代方案**：若证明是当前机器特定回环或 WebView 环境问题，记录环境证据并在可用环境补验；但当前三次失败不能写成已通过。
- **是否需要数据库迁移**：否。
- **是否影响历史数据**：本次没有观察到部分提交；尚未证明所有失败时点都无影响。
- **当前修改成本**：中，主要是诊断和少量路径修复。
- **延后修改成本**：高，资源文件加入后同一链路会同时涉及数据库和文件一致性。
- **建议补充的回归测试**：标准回环连续三轮完整通过；复制后同时核对 API、数据库、页面和去重记录；注入响应丢失时仍保持事务与重试语义。
- **是否阻塞 preview.3**：是，至少应定位并恢复标准链路完整验证。

### DM-A3-002 Instances 的世界、用途和环境归属缺少数据库组合约束

- **严重程度**：P1。
- **证据等级**：E1；现有业务 API 的防护同时为 E2。
- **建议处理时间**：T1；若在 preview.3 新增实例写入口，则该写入口前先处理。
- **对应需求及任务**：DF-018、110、111，技术设计 §3.1～3.2；TP-01 前置身份边界。
- **涉及文件和行号**：`Core/PeopleSchema.cs:74-99`；`Core/People.cs:102-126,129-133,150-188`；`Core/PeopleBranches.cs:25-50`；`Checks/PeopleChecks.cs:42-43,61,95-98`。
- **涉及表和字段**：Instances(BranchId,CardRevisionId,EnvironmentId,Participation,Control)、Branches(WorldId,Purpose)、CharacterCards(WorldId)、CardRevisions(CardId)。
- **当前设计**：业务要求人物卡世界等于分支世界，生活人物选择本分支环境，创作人物不带环境，只有生活分支建默认用户。
- **实际代码行为**：`People.ChangeCard` 和身份操作完整检查这些条件，复制也重映射；但迁移只有单列 CardRevisionId 外键及环境组合外键。
- **本次探针结果**：直接在隔离 Store 写入时，以下三种记录都 `SaveChanges` 成功：B 世界生活分支引用 A 世界卡修订；生活人物 EnvironmentId=null；创作分支存在 Participation=remote 的默认用户。
- **问题根因**：有效单列外键的组合不必然有效；表中没有 WorldId／Purpose 的复合归属键，CHECK 也无法获知 Branch.Purpose。
- **最小触发场景**：未来某个仓储、迁移或异步提交只检查 BranchId 和 CardRevisionId 各自存在，而漏查所属世界／用途。
- **可能出现的错误数据状态**：同一实例被解释为两个世界的人物、生活人物无生活地点、创作分支出现用户身份，继而污染会话、关系、记忆和复制。
- **影响范围**：身份归属和未来所有按分支取材的功能。当前公开 API 未发现可利用这些缺口的正常路径。
- **已有测试为何没有发现**：测试覆盖业务拒绝和 ConversationMembers 的组合外键，没有直接写入上述三种非法实例。
- **推荐解决方案**：做一次小型约束迁移：为 Branches、世界型 CharacterCards、CardRevisions 和 Instances 建立可组合引用的 WorldId／Purpose 键，使用组合外键保证世界和用途；CHECK 保证人物 life 必有环境、creation 必无环境，默认用户仅 life。保留现有业务检查以提供友好错误。迁移前先审计旧库。
- **替代方案**：短期显式接受“实例归属由业务保证”，集中所有写入口并增加非法组合测试；成本较低，但数据库不能作为最终防线。鉴于错误历史难修，推荐前者。
- **是否需要数据库迁移**：推荐方案需要。
- **是否影响历史数据**：正常业务生成的数据应可直接升级；迁移前须扫描错误组合，异常时停止而不是自动改绑。
- **当前修改成本**：中，字段、索引、组合外键和测试一次完成。
- **延后修改成本**：高，聊天、事件、记忆引用实例后再修会扩大审计和迁移范围。
- **建议补充的回归测试**：上述三类非法记录均被 SQLite 拒绝；默认用户迁移、跨界 remote/local、同世界共享修订和复制仍全部通过。
- **是否阻塞 preview.3**：不阻塞纯资源表开发；阻塞 alpha.3 正式验收和任何绕过现有 People 服务的新实例写入口。

### DM-A3-003 EF 运行时模型与迁移实际约束不一致

- **严重程度**：P2。
- **证据等级**：E2。
- **建议处理时间**：T0。
- **对应需求及任务**：DF-003、016～018，技术设计“EF Core 模型、建表 SQL 和迁移一致”。
- **涉及文件和行号**：`Core/WorldSchema.cs:18-35`；`Core/PeopleSchema.cs:26-51,57-107`；`Core/Store.cs:39-53`。
- **涉及数据库表、字段及约束**：CharacterCards CHECK；CardRevisions Number CHECK；Instances CHECK 与 (BranchId,Id)；InitialRelations 两个组合外键、Kind／自指 CHECK；ConversationScopes (BranchId,Id)；ConversationMembers 两个组合外键。
- **当前设计**：迁移用原生 SQL 精确建表，`Configure` 同时向 EF 描述实体关系。
- **实际代码行为**：`PeopleSchema.Configure` 为关系和成员只声明 InstanceId／ConversationId 等单列导航；实际 SQL 只有组合外键。多个 CHECK 和组合唯一键也未在模型声明。ConversationScope 主要依赖约定发现。
- **问题根因**：同一结构在 Migration.Up 和 ModelBuilder 两处手工维护，缺少自动结构等价断言。
- **最小触发场景**：后续根据 EF 模型生成迁移、验证模型或用导航关系推断删除行为。
- **可能出现的错误数据状态**：当前 SQLite 仍执行真实约束，不会仅因模型漂移自动删约束；未来生成迁移时可能遗漏、误建或重建错误外键。
- **影响范围**：preview.3 及之后所有结构演进。
- **已有测试为何没有发现**：现有测试直接操作真实 SQLite，因此能通过；没有比较 `db.Model` 与 `PRAGMA foreign_key_list/table_list/index_list`。
- **推荐解决方案**：让 ModelBuilder 明确表名、CHECK、组合唯一键和组合外键，与实际 SQL 对齐；增加一个轻量结构契约测试，逐表比较关键约束。保留当前手写迁移也可以，但必须验证双定义一致。
- **替代方案**：完全以手写 SQL 为唯一结构源并放弃模型迁移生成；仍需文档化该决定和结构检查，不能假设 EF 自动知道组合规则。
- **是否需要数据库迁移**：仅修 ModelBuilder 不需要；若同步发现真实表缺口则另行迁移。
- **是否影响历史数据**：否。
- **当前修改成本**：低到中。
- **延后修改成本**：每次迁移都增加核对和误迁移风险。
- **建议补充的回归测试**：新库及两条升级路径比较表、索引、外键和 CHECK；EF 模型中的关系数量与方向也纳入断言。
- **是否阻塞 preview.3**：是，宜在新增资源表前完成。

### DM-A3-004 世界复制的修订收集规则不认识未来历史引用

- **严重程度**：P2（当前边界清楚，属于未来必须演进项）。
- **证据等级**：E2；未来影响为推演。
- **建议处理时间**：T4；preview.3 只需避免把外观引用排除在复制契约之外。
- **对应需求及任务**：DF-018、060～062，TP-06。
- **涉及文件和行号**：`Core/PeopleBranches.cs:5-22`；`Core/Worlds.cs:174-179`；`Core/People.cs:31-39`。
- **涉及表**：CardRevisions、ProfileFragments、Instances，未来 Messages、Snapshots、Memories、AppearanceReferences。
- **当前设计**：复制世界并带入分支时，只复制每卡最新修订及被任一实例使用的修订；这是技术设计明确写出的当前范围。
- **实际代码行为**：查询条件为“没有更新修订 OR 存在实例引用”，随后复制这些修订的片段。其他历史修订仍留在来源库，副本不携带。
- **问题根因**：修订使用方被硬编码为 Instances，没有通用“复制时点所需版本清单”。
- **最小触发场景**：未来某消息固定人物展示修订，但该修订已无现存实例；从存档复制世界时仍需要它展示历史消息。
- **可能出现的错误数据状态**：副本缺历史展示资料，或被迫实时回读来源世界，破坏归档独立性。
- **影响范围**：当前没有消息／记忆／存档直接引用，因此不是现役数据丢失。
- **已有测试为何没有发现**：当前测试只验证 latest 和 pinned instance，正好与硬编码条件一致。
- **推荐解决方案**：v0.5 以快照一致边界中的版本清单驱动复制；把实例、消息、记忆、关系、外观和派生来源的引用纳入依赖遍历，仍只复制所需对象。
- **替代方案**：复制全部人物历史，简单但随三年数据增大成本更高；不建议现在采用。
- **是否需要数据库迁移**：当前不需要；未来可能增加引用表和反向索引。
- **是否影响历史数据**：当前否；未来错误复制会缺资料，来源数据仍在。
- **当前修改成本**：现在只做契约成本低。
- **延后修改成本**：若聊天和记忆已直接依赖现状复制，则需集中修复。
- **建议补充的回归测试**：一个不再被实例使用但被旧消息／存档引用的修订，从存档继续后仍可展示，且不包含快照后的未来修订。
- **是否阻塞 preview.3**：否；资源模块应保留稳定历史引用即可。

### DM-A3-005 列表读模型全量装载，缺少长期规模边界

- **严重程度**：P3。
- **证据等级**：E2；实际性能影响未测量。
- **建议处理时间**：T5，DF-067 前必须测量。
- **对应需求及任务**：DF-017、019、067，TP-06。
- **涉及文件和行号**：`Core/Worlds.cs:23-39`；`Core/People.cs:23-39`；`Web/WorldPage.vue:14-20`；`Web/PeoplePage.vue:42-64`。
- **涉及表和索引**：Worlds、WorldRevisions、Branches、LifeEnvironments、CharacterCards、CardRevisions、ProfileFragments、Instances、InitialRelations。
- **当前设计**：一次读取全部世界、分支、环境和修订来源；人物页一次读取全部卡、实例、关系及最新／使用中修订。
- **实际代码行为**：EF 的嵌套 Select 通常可翻译为 SQL，不据此认定存在逐行 N+1 请求；真正确定的问题是结果集没有分页和作用域限制。
- **问题根因**：preview 阶段优先保证视图简单和状态一致。
- **最小触发场景**：任务假设的 50 世界、5000 世界版本、20000 实例及大量修订。
- **可能出现的错误数据状态**：无；属于响应、内存和前端渲染成本。
- **影响范围**：世界列表、角色图鉴和复制后的刷新。
- **已有测试为何没有发现**：功能样本很小，没有性能门槛。
- **推荐解决方案**：保留详情稳定 ID，将列表改为服务端分页／搜索和摘要 DTO；人物详情只读当前卡及其实例。先用合成库测量再决定分页大小。
- **替代方案**：个人实际规模长期很小时保留全量读模型，记录已测上限。
- **是否需要数据库迁移**：不一定；现有主要索引能支撑部分查询，按 SQL 计划补充。
- **是否影响历史数据**：否。
- **当前修改成本**：中。
- **延后修改成本**：中，主要是 UI 状态调整，不是身份重构。
- **建议补充的回归测试**：合成大库记录查询 SQL 数、耗时和返回行数，验证同名筛选及归档对象不串绑。
- **是否阻塞 preview.3**：否。

### DM-A3-006 操作去重记录永久增长且没有清理契约

- **严重程度**：P3。
- **证据等级**：E2。
- **建议处理时间**：T5。
- **对应需求及任务**：DF-016、018，技术设计操作去重。
- **涉及文件和行号**：`Core/WorldSchema.cs:13,57-58`；`Core/PeopleSchema.cs:21,100`；`Core/Worlds.cs:138-153`；`Core/People.cs:42-58`。
- **涉及表**：WorldOperations、PersonOperations。
- **当前设计**：操作 ID 永久映射摘要和结果，重启后重放可返回原结果。
- **实际代码行为**：没有创建时间、完成时间或清理任务。
- **问题根因**：优先保证幂等正确性，尚未制定保留策略。
- **最小触发场景**：多年频繁编辑后累计大量操作。
- **可能出现的错误数据状态**：无；若未来无依据清理，才会把已成功重放当成新操作。
- **影响范围**：小规模存储增长。
- **已有测试为何没有发现**：测试目标是正确去重，不是多年保留。
- **推荐解决方案**：目前保留是合理保守默认。未来若实测需要清理，应先定义可证明不再重放的保留窗口及结果存档，不按日期盲删。
- **替代方案**：永久保留，个人文本命令通常成本有限。
- **是否需要数据库迁移**：当前否。
- **是否影响历史数据**：否。
- **当前修改成本**：低。
- **延后修改成本**：低到中。
- **建议补充的回归测试**：任何清理策略实施后，保留期内及边界重放仍不重复建对象，不同摘要保持拒绝。
- **是否阻塞 preview.3**：否。

## 第五部分：复制与继承语义矩阵

### 1. 按操作核对

| 操作 | 共享引用 | 创建副本并重新生成 ID | 保留来源 | 重置／不复制 |
|---|---|---|---|---|
| 复制世界，不带分支 | 根原型不涉及；新世界只引用来源世界修订 | World、首个 WorldRevision | World.SourceRevisionId | 不带 Branches、人物卡、实例、环境、关系、会话、随手记 |
| 复制世界并带分支 | 根 PrototypeId 共享 | 世界、卡、最新／实例使用的修订及片段、全部分支、环境、实例、关系 | 各 SourceRevision／SourceFragment／SourceBranch／SourceInstance／SourceRelation | 新实例 Revision、AuthorizationRevision；人物 Control=agent；不带会话和随手记 |
| 同世界复制分支 | World、CharacterCard、不可变 CardRevision／ProfileFragment | Branch、LifeEnvironment、Instances、InitialRelations | SourceBranch／Environment／Instance／Relation | 新实例修订和授权修订；控制重置；不复制会话、随手记 |
| 跨世界复制人物版本 | 根原型 | CharacterCard、首个 CardRevision、ProfileFragment | PrototypeId、SourceRevisionId、SourceFragmentId | 不复制实例、关系、经历、身份、会话 |
| 同一版本重复加入分支 | Card、选定最新 CardRevision 和片段 | 每次一个新 Instance | 无 SourceInstanceId，表示从版本新加入 | 独立别名、备注、Revision；不复制其他实例关系 |
| 世界人物应用新版 | Instance.Id、关系、别名、备注、环境保持不变 | 无 | 旧 CardRevision 和片段仍保留 | 仅改 CardRevisionId，并换实例 Revision／AuthorizationRevision |
| 复制跨界空间并带分支 | 根原型和来源世界修订引用 | 同“复制世界并带分支”；环境仍固定原来源世界修订 | 保留跨界及原始世界双重来源链 | 来源归档不传播；不同步后续改稿 |
| 未来从存档创建分支 | 可共享不可变消息、正文、资源和历史修订 | 新分支及全部可变状态，重映射实例和关联对象 | 快照边界和全部 Source* | 不复制未来资料、在途任务、待发内容、旧批准、真实费用；后台不自动切换 |

### 2. 按对象核对

| 数据对象 | 同世界复制分支 | 复制世界并带分支 | 跨世界复制版本 | 未来存档分叉 |
|---|---|---|---|---|
| 世界设定 | 普通分支使用当前世界修订建环境；跨界沿用固定源修订 | 新世界新修订；环境重建 | 不复制 | 固定快照版本 |
| 人物原型 | 共享根 ID | 共享根 ID | 共享根 ID | 共享根 ID |
| 世界人物版本 | 共享卡及不可变修订 | 新卡、新修订 | 新卡、新修订 | 按快照所需版本共享或复制，必须可独立 |
| 历史修订 | 共享 | 仅最新和实例使用项 | 来源最新稿产生新修订 | 以快照引用闭包为准，见 DM-A3-004 |
| 资料片段 | 共享 | 新片段并保留 SourceFragmentId | 新片段 | 共享不可变片段；授权按现行规则复核 |
| 人物实例 | 新 ID、新修订、来源保留 | 新 ID，并映射到新修订 | 不复制 | 新 ID，保留来源和时点 |
| 用户身份 | 新默认用户；复制昵称／简介覆盖、参与方式 | 同上 | 不复制 | 新用户实例，重映射环境和控制 |
| 环境 | 新 ID，重映射实例 | 新 ID，重映射实例 | 不复制 | 新 ID，固定快照环境 |
| 初始关系 | 新 ID，两端重映射 | 同上 | 不复制 | 复制到快照时点的关系并重建历史来源 |
| 会话成员／会话 | 不复制 | 不复制 | 不复制 | 未来按快照明确重建，不沿用旧 BranchId |
| 授权 | AuthorizationRevision 重置；当前没有细粒度授权表 | 同左；不得扩大 LocalOnly／知情范围 | 新对象默认重新授权 | 不复制旧批准；资料访问限制仍有效 |
| 控制权 | 人物重置 agent，用户保持 user | 同左 | 不复制 | 从快照恢复控制状态，但不能恢复旧任务批准 |
| 图片资源 | 未来共享不可变资源 ID，不复制原图 | 同左 | 同左 | 固定历史外观和资源版本；原图只存一份 |
| 未来记忆／事件 | 当前无实现 | 当前无实现 | 当前无实现 | 仅复制快照前且目标实例有权知道的内容，重映射知情人 |
| 在途任务／待发内容 | 不复制 | 不复制 | 不复制 | 绝对不复制 |
| 真实费用／预算消耗 | 不复制 | 不复制 | 不复制 | 绝对不回退、不复制 |
| 凭据／全局模型配置 | 不复制 | 不复制 | 不复制 | 绝对不随故事分支变化 |
| 操作去重记录 | 不复制 | 不复制 | 不复制 | 不复制旧批准；业务结果 ID 必须重新生成 |

### 3. 必须重新授权或产品决策的内容

- **指定知情映射**：未来跨分支复制必须按实例映射；找不到目标时默认无人知情，不能因来源公开而扩权。
- **AI 服务授权**：接收服务授权与人物知情分开，复制后默认取更严格范围，旧批准不带入。
- **来源同步**：副本默认独立；未来人工同步必须显示差异，不实时跟随来源。
- **世界新版应用**：现有环境固定旧修订，是否提供逐环境应用世界新版属于需要明确的后续产品决策。
- **未被任何实例使用的历史修订**：当前世界复制不带入是已写明的范围；未来若用户需要完整版本库，需另选“完整复制”，不要悄悄改变现有命令语义。

## 第六部分：数据库迁移专项结论

### 1. 升级路径一致性

| 路径 | 代码与实测结论 |
|---|---|
| 全新安装直接到 7 | `Store.Initialize → Migrate` 顺序执行 1～7；本次结构探针通过 |
| alpha.2(5) → preview.1(6) → preview.2(7) | 先在候选库迁移；本次结构探针通过，现有 Checks 验证原始工作区和费用保留 |
| alpha.2(5) 直接到 preview.2(7) | EF 仍依次执行 6、7；与逐版路径最终 `sqlite_master` 完全一致 |
| preview.1(6) → preview.2(7) | 第七次迁移为所有旧 life 分支补用户；普通 local、有环境，跨界 remote、无环境；重启不重复 |
| 已是最新重复启动 | `Inspect` 确认版本序列相同后不再迁移；现有重启检查通过 |
| 未知更高版本 | `Backup.Inspect` 要求已应用迁移是当前已知序列的完整前缀；数量更多或顺序不符均拒绝，不会继续写库 |

### 2. 数据约束和历史资料保护

- 第六、七次迁移均使用真实 SQLite 外键；现有组合外键拒绝测试证明连接已启用外键执行。
- 世界／人物历史表均使用 Restrict 删除，普通业务没有级联删除历史修订的路径。
- alpha.2 的 Providers、SimulationCharges、OnlineCharges、Settings 没被 6／7 改写；合成待核对费用、online.budget 和旧 workspace 原样保留。
- 第七次 INSERT 只发生在新建且为空的 Instances；迁移历史保证正常重复启动不重复补用户。
- 若旧普通生活分支缺环境，local 用户会因 CHECK 失败而整次迁移失败，而不是悄悄生成无效用户；旧库仍在。
- 本次结构一致性是专项探针结果，尚未成为仓库内的永久自动化断言。

### 3. 失败恢复

`Backup.Upgrade` 的顺序是：检查旧库版本和完整性 → 创建并校验备份 → 复制候选 → 候选迁移 → 再检查 → 切换日志模式 → `File.Replace`。迁移 SQL 冲突、迁移后异常、切换前异常均已有旧库不变测试。备份包含数据库与 Resources，不含 Credentials、Temp、Recovery，符合既有边界。

尚未证明真实断电、文件替换完成的瞬间、磁盘真实耗尽和第二机恢复。当前“保留旧库或完整备份”的代码证据较强，但不能扩大为所有物理故障已实测。

### 4. 缺失的迁移验证

- 把本次“三种路径结构完全一致”固化为自动测试，并比较外键、CHECK、索引，而不只比较迁移数。
- 增加未知更高版本数据库和工作区格式的端到端拒绝测试，确认不会覆盖原值。
- 对 preview.1 多生活分支、多跨界环境、空库和异常旧数据分别补用户，并验证迁移失败后的完整旧业务读回。
- 使用真实 alpha.2 发布物生成合成旧库，再由新发布物升级；当前手工迁移到指定版本是有效近似，但不是安装包级验证。
- 在副本上核查两笔历史待核对费用仍保持原状态；本次只验证合成 pending 记录，未访问真实流水。

### 5. 是否允许继续新增资源相关表

**允许，条件是 DM-A3-001、003 先关闭。** 资源迁移应为 additive，不改历史修订 ID；导入文件先进入临时区，校验后发布不可变资源，数据库引用与文件清理统一经过 Writes 协调。DM-A3-002 可在同批或 alpha.3 正式验收前完成。

## 第七部分：40 个复杂场景推演结果

表中“数据库可表达”指能否保存正确结果，不等于所有非法结果均被拒绝。现有测试通过与本次探针分开标记。

| # | 预期、当前处理与数据库能力 | 实体及实际代码路径 | 证据／已有测试 | 风险与是否现在调整 |
|---:|---|---|---|---|
| 1 | 同一原型进入两个世界，应产生两个世界卡和独立修订；数据库可表达 | Cards/Revisions；`People.ChangeCard(version)` | 实测 `independent world version` | 正确，无需调整 |
| 2 | 同一世界版本产生两个同名实例，ID 不同、可同分支同环境 | Instances；`place` | 实测及桌面同名双实例 | 正确，无需调整 |
| 3 | 修改原型不改已有世界版本 | 新原型修订，世界卡无指针跟随 | 实测 | 正确，无需调整 |
| 4 | 修改世界人物后只更新一个实例，另一个固定旧修订 | `edit` 后 `apply(Selected)` | 实测、桌面 | 正确；整批校验保留 |
| 5 | 人物改名后关系仍指向实例而非姓名 | InitialRelations.FromId/ToId | 静态、关系保留实测 | 正确，无需调整 |
| 6 | 复制世界不带分支，得到独立世界和首修订，无人物／分支 | `Worlds.Execute(copy)` | 静态；有相近复制测试 | 符合当前定义 |
| 7 | 复制世界带分支和人物，全部映射独立，历史来源保留 | `CopyCards`、`Initialize` | 实测 | 正确；标准桌面链有 DM-A3-001 |
| 8 | 同世界复制生活分支，共享不可变修订但重建运行对象 | `AddBranch(origin)` | 实测 | 正确，无需调整 |
| 9 | 归档来源世界后跨界副本可用，来源修订仍可读取 | World.Archived、固定 SourceRevision | 实测 | 正确，无需调整 |
| 10 | 同世界分别建创作和生活默认分支，不重复建世界 | `EnsureDefault`、默认部分唯一索引 | 10 路并发实测 | 正确，无需调整 |
| 11 | 全局昵称修改，继承分支跟随、覆盖分支保持 | Settings+Instances.Alias；`profile` | 实测 | 正确，无需调整 |
| 12 | 分支简介主动设空，空字符串不被当作继承 | Notes='' 与 null 分离 | 实测 | 正确，无需调整 |
| 13 | 恢复昵称继承同时保留简介覆盖 | 两列分别置 null | 实测 `reset inheritance` | 正确，无需调整 |
| 14 | 同时接管不同分支中同原型人物，控制权按实例隔离 | Instances.Control | 静态；接管未来 | 当前字段可表达；v0.5 实现跨会话提交检查 |
| 15 | A 喜欢 B、B 不喜欢 A，应各存一条 attitude | InitialRelations Kind=attitude、方向 From→To | 静态 | 可表达不对称态度，无必需修改 |
| 16 | 同对人物不同分支关系不同 | BranchId+实例组合外键 | 实测复制映射 | 可表达且隔离 |
| 17 | 复制分支后只改新分支关系，不影响旧分支 | 新 Relation.Id、SourceRelationId | 实测映射；双向编辑由静态确认 | 正确，无需调整 |
| 18 | 同实例存在私聊和三个群聊，成员均指同实例 | Scopes/Members 唯一键只限会话内 | 两个会话实测；更多为结构推演 | 可表达；聊天连续协议属 TP-01 |
| 19 | 同名不同实例共同入同会话，成员键不冲突 | (ConversationId,InstanceId) | 实测 siblings coexist | 正确，显示用别名／短 ID |
| 20 | 两个世界人物进入同一跨界空间，先复制成空间世界卡，再建两个实例 | `version` 到 space、`place` 到对应环境 | 实测 | 身份独立；数据库仍需 DM-A3-002 兜底 |
| 21 | 两标签同时改同一人物，全局人物修订使旧表单失败 | PersonCommand.Revision、`Writes.Run` | 实测并发只成功一项 | 保守但正确；不必现在细分字段修订 |
| 22 | 保存成功响应丢失，再点保存，同操作摘要返回原结果 | PersonOperations／WorldOperations | 实测及桌面丢响应 | 正确，无需调整 |
| 23 | 同操作 ID 携带不同内容，拒绝且不执行第二次 | SHA-256 Digest | 实测 | 正确，无需调整 |
| 24 | 批量应用新版时一个实例失效，整批回滚 | 单事务逐项 Require 和归属检查 | 实测 | 正确，无需调整 |
| 25 | 编辑人物时世界归档，全局修订失效且 Active 拒绝 | People.Changed、`Active` | 实测 | 正确，无需调整 |
| 26 | 编辑期间来源版本变化，旧全局修订和 apply OtherId 双重失效 | `Revision(db)`、latest、OtherId | 实测 stale/outdated | 正确，无需调整 |
| 27 | 第七次迁移异常，原 preview.1 库不升级且保留分支 | 候选库 Migrate、备份和替换 | 实测 | 当前保护成立；真实断电待验 |
| 28 | 旧生活分支无默认用户，第七次补齐且重启不重复 | PeopleSchema.Up INSERT SELECT | 实测普通和跨界 | 正确，无需调整 |
| 29 | 旧随手记与新建人物同名，仍按独立键保存，不自动绑定 | layout drafts、显式复制目标 | Node 实测及桌面 | 正确，无需调整 |
| 30 | 升级前大量世界资料与费用，迁移不改配置和流水 | 候选迁移、Charges 不动 | 小样实测；大量为未来规模验证 | 无结构冲突；需 DF-067/069 大库验证 |
| 31 | 换装后历史消息仍引用旧外观 | 未来 Resource／AppearanceVersion／Message 引用 | 未来 | 当前实例／修订 ID 可承载；preview.3 必须保存历史引用 |
| 32 | 私聊得知秘密后进群聊，只带实际公开内容 | 实例共享经历，会话知情另存 | 未来；当前仅有成员归属 | 需要 DF-049～053 的获知记录，不能把实例资料全部共享 |
| 33 | 秘密仅三个指定人物知道 | 未来 FragmentGrant(InstanceId,FragmentId) | 未来 | ProfileFragment.ID 足够作来源；缺失映射默认拒绝 |
| 34 | AI 补全时用户手改同字段，旧候选不得覆盖 | 全局 Revision、未来字段／组修订和候选来源 | 当前全局冲突实测；局部 AI 未来 | preview.4～6 做组级基线；当前不必拆所有字段表 |
| 35 | 原作人物死亡，生活副本仍存在 | 创作／生活分支、独立实例 | 分支隔离实测；死亡事件未来 | 模型方向正确，不实时互写 |
| 36 | 自主生活与私聊同时改状态，迟到结果失效 | Instance.Revision、Branch.Generation、未来任务基线 | 未来；字段已预留 | v0.2 前落实 TP-01；Generation 当前从未递增，届时必须实现 |
| 37 | 复制跨界空间后部分知情人不存在，授权不得扩大 | 未来 Grant 映射；现有实例映射 | 当前复制实测；权限未来 | DF-112 默认移除无效授权并提示，不自动公开 |
| 38 | 回档到得知秘密之前，新分支不能含未来获知 | 快照版本清单、实例／获知重映射 | 未来 | 需要完整快照；现有复制不等于回档 |
| 39 | 同存档创建两条剧情分支，二者独立 | SourceBranchId、全新实例和可变状态 | 当前普通复制实测；快照未来 | 当前身份基础可复用，需 TP-06 |
| 40 | 原图被用户删除后恢复旧存档，受管副本仍可读 | 不可变 Resources、备份清单 | 备份基础实测；图片未来 | preview.3 导入即复制、保留历史引用；不得引用用户原路径 |

### 重点场景展开

- **场景 20 的两个沈清霜**：世界 A／B 的版本即使根 PrototypeId 相同，也有不同 Card.Id 和 CardRevision.Id；进入空间时再生成独立卡。最终 ConversationMembers 指向不同 Instance.Id，关系和经历按分支实例隔离。数据库当前可表达正确结果，DM-A3-002 是防止错误组合的最后一道缺口。
- **场景 21 的整份资料锁**：不同人物也互相冲突是当前有意的保守策略。它能减少误覆盖，不代表未来 AI 多任务也应全局串行；preview.5 拆通用执行器时再按对象／资料组细化。
- **场景 32、38**：Instance 连续经历与 Conversation 知情范围必须分离。共享一个实例可以共享“本人经历过什么”，但不能让其他会话自动看到私密内容；回档还需时点边界。
- **场景 40**：备份当前能校验资源文件，但没有图片导入实现。资源必须入库复制并保留无引用原图，才能满足源文件删除和历史恢复。

## 第八部分：未来架构承载能力

| 后续版本 | 可复用设计 | 正常扩展项 | 结构性风险 | 是否需要提前修改 |
|---|---|---|---|---|
| preview.3 | 稳定世界／卡／实例 ID、不可变修订、Writes 与备份清单 | Resource、AppearanceVersion、用途／顺序引用、受管文件和缩略图 | 若只存用户路径或当前图片，历史无法恢复 | 是：先完成 DM-A3-001、003；资源引用契约同步落地 |
| preview.4～6 | ProfileFragment 来源、修订固定、默认 LocalOnly、全局冲突保护 | 七组 Section、公开／私有／作者设定、指定知情、服务授权、分组候选 | 旧授权沿用到新修订、AI 局部覆盖手改 | 是，在对应开发时做组级修订和授权映射；无需现在建完整权限系统 |
| alpha.4 | Instance 固定资料、ConversationScope 序号、成员组合外键 | 消息版本、发言人实例、展示昵称／外观快照、草稿与重生成 | 历史消息若只读当前资料会漂移；迟到结果覆盖 | 聊天前完成 TP-01 和展示来源，不必现在实现消息表 |
| alpha.5 | 同实例多会话、同名多实例、跨界环境 | 群设定、媒介、会话局部属性、归档 | 共享请求泄密、跨环境线下接触 | 权限过滤和环境交集必须后端执行 |
| v0.2 | Branch.Generation、Instance.Revision／Control、环境 ID | 时钟、日程、事件、任务状态机、当前状态 | Generation 当前只占位；跨会话并发协议未完成 | v0.2 前必须实现 TP-01 和通用执行器 |
| v0.3 | 创作分支独立、不可变来源思想、现有 Sources 基础 | 作品／章节／正文块版本、定稿事实 | 正文块授权和稳定来源是另一项高风险原型 | 按 TP-02 前置，不要求改人物四层 |
| v0.4 | 分支实例归属、CardRevision 来源、InitialRelations 的事实／态度区分 | 客观事实、获知、认知、摘要、来源依赖闭包 | 把 InitialRelations 当完整关系历史或把实例资料当知情权限 | 记忆应绑定 Instance；旧记忆保留来源修订和获知时间 |
| v0.5 | SourceBranch／Instance／Relation、不可变修订、浏览后台分离 | 一致快照、版本清单、写时复制、控制权和资源历史 | 当前 CopyCards 范围不足、未来资料泄漏、复制成本 | DF-060 前完成 TP-06；扩展复制闭包，不推翻现有身份层 |

**长期记忆结论**：当前模型提供正确的归属锚点，但并未已经实现长期记忆。未来客观事实属于 Branch，个人记忆／认知属于 Instance，消息／事件／资料分别携带来源版本和获知时间。只有这样才能支持误解、秘密和回档。

**故事回档结论**：Branch 和 Source* 是合适基础；现有复制只覆盖当前已有对象，不是完整快照。需要快照版本清单和依赖闭包，不建议为提前准备而现在建立复杂通用事件溯源。

## 第九部分：测试质量与补充建议

### 1. 已充分或较充分覆盖的规则

- 空库不建世界、10 路并发默认入口、每用途默认分支唯一、显式分支优先、归档恢复不改 ID。
- 世界不可变修订、来源旧修订拒绝、跨界环境固定来源、来源归档独立。
- 原型与世界版本独立、同名多实例、实例固定修订、选择性应用、整批回滚、实例别名和关系保留。
- 用户逐项继承、主动空简介、创作分支正常路径无用户、旧生活分支补齐且重启稳定。
- 关系跨分支业务拒绝、会话成员组合外键拒绝、同实例跨会话复用。
- 重复操作和不同摘要、过期表单、并发人物编辑、备份与重启稳定。
- alpha.2 与 preview.1 模拟升级、迁移 SQL 冲突和多个故障点旧库保护。

### 2. 覆盖不足和解释边界

- 266 是 PASS 断言数，不是 266 个相互独立的数据模型场景；多个断言共同证明一个操作。
- 复制测试验证了来源和目标的一些字段，但还缺“所有应复制对象逐类计数 + 所有不应复制对象为零”的完整清单。
- “历史修订不可变”目前证明正常编辑产生新行，不是数据库防 UPDATE 测试；对个人应用保留业务层不可变即可，无需为测试引入触发器。
- 会话测试直接写 Store，适合验证数据库约束，但没有会话服务 API，因为聊天尚未开发。
- 旧升级样本很小，未覆盖大量世界、多片段、多历史修订和真实发布包。
- 当前交接中的 127 项桌面断言来自内存传输；本次标准 Kestrel 三次未完整通过，两者不能互相替代。
- 未实测性能，不将全量查询标记为已发生故障，也不把小型临时库上的瞬时结果当作三年容量结论。

### 3. 最优先新增的自动化测试

| 优先级／测试 | 前置数据 | 执行操作 | 预期结果与关键断言 | 防止的回归 |
|---|---|---|---|---|
| T0 标准回环完整链 | 全新临时目录、假密钥、内存模型 | 连续三轮 Desktop --smoke | 三轮完整通过；复制前后数据库与 DOM 一致；无真实请求 | DM-A3-001 及“内存通过、交付失败” |
| T0 模型／表结构契约 | 新库、5→7、6→7 三个临时库 | 比较表、索引、外键、CHECK 和 EF 模型 | 三库结构完全相同；组合外键方向和列序一致 | DM-A3-003、升级路径漂移 |
| T1 跨世界实例拒绝 | A／B 各有卡和生活分支 | 直接尝试 B.BranchId+A.CardRevisionId | SQLite 约束拒绝，事务无新增 | DM-A3-002 身份串界 |
| T1 用途与环境矩阵 | 同世界 creation/life、普通／跨界 | 分别插入人物、local／remote 用户 | life 人物必须有环境；creation 无环境且无用户；remote 用户无环境 | DM-A3-002 用途污染 |
| T1 复制完整性清单 | 两世界、两用途、同卡两修订、同名双实例、双向关系、用户覆盖 | 同世界克隆及世界复制，再双向编辑 | ID 映射一一对应；来源与副本互不影响；会话／费用／任务未复制 | 漏映射、双向污染 |
| T1 历史修订读取 | 世界卡连续三次编辑，只让实例使用第 1／3 版 | 编辑、应用、复制、重启 | 每版文本仍准确；实例引用不漂移；无意外 UPDATE | 历史覆盖和错误 latest |
| T1 迁移业务不变量 | preview.1 多个普通／跨界 life、creation、多环境 | 升级、重复启动、迁移中断后重试 | 每 life 恰好一个用户；creation 为零；所有环境／费用／原稿不变 | 重复补齐、部分迁移 |
| T2 非法组合矩阵 | 有效世界、分支、卡、环境、会话 | 对每个外键逐列替换为其他归属 ID | 所有错误组合均被拒绝，合法控制组成功 | “各列有效但组合错误” |
| T2 同实例跨会话冲突 | 同实例进入私聊和两群，记录 Revision | 模拟响应交错、接管、插话 | 只有基线仍有效的结果提交；消息／获知／日程至多一次 | TP-01 跨会话矛盾 |
| preview.3 历史资源引用 | 两外观共享原图，实例切换并产生历史引用 | 移走源文件、复制世界、备份恢复 | 旧引用读旧资源；新实例独立；原图只一份 | 换装污染历史、源文件依赖 |
| preview.4 权限复制 | 公开、本人私有、作者设定、三个指定知情人混合样本 | 复制分支时缺一个知情人映射 | 缺失授权默认移除；文本和派生摘要均不扩大权限 | 秘密扩散 |
| T4 快照依赖闭包 | 一个仅被旧消息／记忆使用、已无实例使用的修订 | 从快照创建两条分支 | 两分支均可展示旧资料，均无快照后资料；来源不变 | DM-A3-004 历史缺引用 |
| T5 合成规模 | 50 世界、200 分支、5000 世界卡、20000 实例及更多历史 | 列表、搜索、详情、复制、备份 | 记录 SQL 数、返回行数、耗时和磁盘；按预先门槛判断 | 全量读模型和无索引退化 |
| T5 去重保留边界 | 已提交操作及重启后的旧请求 | 执行任何未来清理后重放 | 保留范围内不重复创建，不同摘要始终拒绝 | 清理破坏幂等 |

### 4. 必须补做的实际环境验证

1. 标准 Kestrel 回环完整桌面验证，当前仍有 DM-A3-001。
2. 125% 缩放、真实鼠标／键盘、中文输入法、长名称和窄窗。
3. 新 preview 便携包生成、独立解压、另一台机器及数据目录迁移。
4. 真实进程终止、关机、休眠和迁移／备份故障；不需要真实私人数据。
5. 合成大库与长时运行分开测量，再做组合测试；SQLite 目前仍是合适选择。

## 第十部分：替代架构与设计权衡

### 方案 A：保留当前设计并局部修正（推荐）

- 内容：保留 World／Branch／Environment 和 CharacterCards／CardRevisions／Instances／ConversationMembers；补实例组合约束、对齐 EF、明确复制依赖清单。
- **业务表达能力**：已覆盖同名、多时期、多世界、跨会话和用户继承。
- **数据一致性**：补 DM-A3-002 后，关键身份边界可同时由数据库和业务保证。
- **后续扩展**：资源、消息、获知、记忆、快照均可作为关联对象自然增加。
- **复杂度**：少量字段和约束增加，没有新平台或通用框架。
- **迁移成本**：一次小到中型的 additive／约束迁移和旧库审计。
- **长期维护**：规则靠近数据，适合个人项目。
- **适用性**：最高。

### 方案 B：调整部分实体关系

可把“用户实例”和“人物实例”拆表，或把 CardRevision 与 WorldCharacter 合并成带版本字段的单表。前者会让统一发言、关系和接管出现两套路径；后者会混淆世界身份与历史内容。只有在实际查询或权限复杂度证明现模型不合适时才考虑，目前没有这种证据。

### 方案 C：较大规模重构

例如通用事件溯源、统一 Node/Edge 表、每字段独立实体、世界与人物全部共享一张版本表。理论表达力强，但会显著增加约束、查询和恢复成本，降低个人项目开发效率。当前没有 P0 或必须整体重构的根因，不推荐。

**最终取舍：方案 A。** 当前四层人物模型是必要复杂度，不是过度设计；真正需要补的是组合不变量，而不是减少层次。

## 第十一部分：最终决策

### 1. 对十五个直接问题的回答

1. **当前世界与分支模型是否成立？** 成立。世界身份、内容修订、运行分支和生活环境职责清晰，跨界归属闭合。
2. **人物原型、世界版本、修订和实例划分是否合理？** 合理且必要。会话成员作为第五种引用关系也有独立价值。
3. **当前模型是否存在过度设计？** 未发现明显过度设计。全局人物修订较保守，但现阶段比字段级并发更可靠。
4. **是否缺少关键身份层次？** 未发现缺少核心人物层次。未来需要增加的是记忆、事件、外观和快照关联对象，不是再造一层人物身份。
5. **跨世界与跨分支复制是否可靠？** 核心算法和现有隔离测试可靠，标准桌面链仍需关闭 DM-A3-001；数据库归属兜底见 DM-A3-002。
6. **当前关系模型能否支撑后续业务？** 能支撑初始事实和单向态度；长期变化需事件历史和认知模型，不能把 InitialRelations 直接当完整关系账本。
7. **会话归属模型能否支撑多人聊天？** 能。组合外键正确，同实例跨会话和同名多实例均可表达；消息、知情和并发提交按后续任务实现。
8. **当前数据模型能否支撑长期记忆？** 能作为正确基础。记忆归实例、事实归分支、来源归确定版本；完整获知和依赖表仍需 DF-049～054。
9. **能否支撑故事回档和分支？** 身份基础能支撑；当前复制不是完整回档，必须加快照版本清单、资源引用和任务失效。
10. **是否存在未来必须大规模重新迁移数据库的问题？** 未发现不可避免的大规模重迁移。DM-A3-002 越早补越便宜，DM-A3-004 在未来历史引用接入时扩展即可。
11. **如果只能修改三个地方：** ①定位并修复标准桌面复制链；②补 Instances 组合归属约束；③对齐 EF 与迁移并加入结构契约测试。复制依赖闭包作为下一项架构契约同步记录。
12. **哪些设计无论如何应保留？** 四层人物模型、实例固定修订、创作／生活隔离、跨界独立 World、组合分支外键、用户 null 继承语义、候选迁移、操作幂等。
13. **哪些问题必须在 preview.3 前解决？** DM-A3-001、DM-A3-003。DM-A3-002 最迟 alpha.3 正式验收，新增实例写入口时提前。
14. **是否适合继续图片、外观和资源管理？** 满足上述条件后适合。资源独立、原图不可变、历史引用稳定，换装不修改人物经历。
15. **是否建议把 preview.1 和 preview.2 作为后续开发基线？** 建议作为“带已知条件的开发基线”，不建议在标准链失败未说明时标记正式验收完成。源码、迁移和测试应作为一个完整基线保存，不能只依赖 ee4099b。

### 2. 分项 GO 结论

| 事项 | 结论 | 原因与验收条件 |
|---|---|---|
| 当前世界数据模型 | **GO** | 世界／修订／分支／环境关系成立，默认约束和来源独立性已有实测；世界新版如何应用到已有环境需后续明确 |
| 当前人物数据模型 | **CONDITIONAL GO** | 四层设计正确，现有业务链完整；alpha.3 正式验收前关闭 DM-A3-002，并用非法组合测试验收 |
| 数据库迁移与历史资料保护 | **CONDITIONAL GO** | 三条结构路径本次一致，旧库候选迁移和备份有效；补真实发布物、未知更高版本和故障验证，标准桌面升级链须通过 |
| 复制与实例独立性 | **CONDITIONAL GO** | Core 复制及双向独立测试通过；关闭 DM-A3-001，未来快照按 DM-A3-004 扩展依赖范围 |
| preview.3 图片资源开发 | **CONDITIONAL GO** | 先关闭 DM-A3-001、003；资源 ID 独立、文件受管、历史引用不可变、清理与 Writes／备份互斥 |
| 后续聊天与记忆系统架构基础 | **GO（基础）** | 实例、分支、会话和来源锚点正确；这不表示聊天或记忆已完成，TP-01、DF-049～054、TP-06 仍按阶段验收 |

### 最终结论

**没有发现需要推翻当前数据模型的根本性错误。假设软件运行三年，现有稳定身份、修订固定、分支隔离和来源链仍是合适的根基；最容易造成长期历史修复负担的是实例组合归属没有落库，应在数据量增长前处理。**

当前最适合的行动是小范围补约束和验证，不是增加更多理论层。标准桌面失败必须如实关闭，之后可以继续 preview.3；preview.1／2 的设计价值明确，工程基线可用性以这些条件完成为准。

---

评审结束后再次核对：18 个已跟踪修改及 309 行新增、59 行删除的 diff 统计与评审前一致，暂存区仍为空；原有 15 个未跟踪文件保持不变，仅新增本报告。构建和测试没有产生其他未忽略的项目文件。
