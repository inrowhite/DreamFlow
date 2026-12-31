# 更新记录 · Changelog

## [v0.2.0 · 主动生活与群聊](https://github.com/inrowhite/DreamFlow/releases/tag/v0.2.0) · 2026-12-31

给人物排一份作息，写下最近牵挂的事，再选出允许主动发言的会话。关窗后 DreamFlow 留在托盘，人物可以分享近况，也可以等到有新话题再开口。

- **分支生活**　一次运行一条生活分支。设定故事时间、作息与离线策略。约定到期后等你选择如何参加。
- **私聊与群聊**　设置主动发言上限、免打扰、冷却与回复节奏。可暂停或撤销授权，已经送达的消息保留。
- **本地模拟**　自动互动默认关闭，只用内置模拟，不调用在线模型。模拟次数与金额单独记账。完全退出后需要重新授权。

升级前请先备份并完全退出旧版。数据库迁移至 28，详见[升级说明](docs/Data-and-Backup.md)。

## [v0.1.0 · 初见](https://github.com/inrowhite/DreamFlow/releases/tag/v0.1.0) · 2026-12-30

DreamFlow 首个公开正式版，面向 Windows x64。

- **第一次体验**　可选导入九州仙途及听雨阁。重复导入有保护，移除前可核对对作者内容和已有引用的影响。
- **世界与角色**　支持原型、世界版本、分支身份、资料知情范围、图片与多套外观。可手写档案或先预览再采纳模型建议。
- **聊天**　支持独立试聊、私聊、同世界与跨世界群聊、沉浸式显示、历史修订及候选比较。
- **模型和费用**　可配置服务商、九种预设和自定义 Agent，预览请求并设置预算。模拟和在线分别记账，中断后未知用量保留待核。
- **本地数据**　支持手动备份、升级保护、归档和依赖检查。临时正文被占用时保留恢复入口。

**升级提示**　数据库迁移至 22。请在旧版创建已校验备份并完全退出，避免用旧版打开升级后的库。参考[数据与备份](docs/Data-and-Backup.md)。

**English** · First public Windows x64 release. Includes an optional sample world, character profiles, private and group dialogue, cross-world chats, model previews, separate usage ledgers and local backups. Back up before upgrading to schema 22. The interface is in Simplified Chinese.
