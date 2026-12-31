using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

internal static partial class PermanentDelete
{
    internal static string Inspect(Store db,string kind,Guid id,List<string> effects,List<string> blockers)
        =>new Impact(db,kind,id,effects,blockers).Read();

    // 只将可见位置和数量交给作者。正文、未发送内容、授权、费用快照等只在本机参与复核。
    sealed class Impact(Store db,string kind,Guid id,List<string> effects,List<string> blockers)
    {
        readonly List<string> fingerprints=[];
        readonly HashSet<Guid> keys=[id];
        void Bind<T>(T value)=>fingerprints.Add(CallPlan.Hash(value));
        void Block(int count,string reason)
        {
            if(count!=0)blockers.Add($"{reason}（{count} 项）。");
        }
        static string Titles(IEnumerable<string> items)
            =>string.Join("、",items.Take(4).Select(n=>$"「{n}」"));
        void LinkedWorlds(IQueryable<Guid> worlds,string source)
        {
            var names=db.WorldRevisions.Where(r=>worlds.Contains(r.WorldId) &&
                !db.WorldRevisions.Any(n=>n.WorldId==r.WorldId && n.Number>r.Number))
                .OrderBy(r=>r.WorldId).Select(r=>r.Name).ToArray();
            if(names.Length>0)Block(names.Length,source+Titles(names));
        }
        void LinkedCards(IQueryable<Guid> cards,string source)
        {
            var names=db.CardRevisions.Where(r=>cards.Contains(r.CardId) &&
                !db.CardRevisions.Any(n=>n.CardId==r.CardId && n.Number>r.Number))
                .OrderBy(r=>r.CardId).Select(r=>r.Name).ToArray();
            if(names.Length>0)Block(names.Length,source+Titles(names));
        }

        public string Read()
        {
            if(db.Database.GetAppliedMigrations().Contains(LifeSchema.Id))
            {
                if(kind=="world")
                {
                    var clocks=db.BranchClocks.Where(c=>c.WorldId==id).Select(c=>c.Id);
                    Block(db.Set<LifeJob>().Count(j=>clocks.Contains(j.BranchId)),"生活任务与历史仍在引用");
                    Block(db.Set<LifeSetting>().Count(s=>clocks.Contains(s.Id)),"仍有作息或生活设置");
                    if(db.Database.GetAppliedMigrations().Contains(LifeEventSchema.Id))
                        Block(db.Set<LifeOccurrence>().Count(e=>clocks.Contains(e.BranchId)),"已有生活经历、候选或约定");
                }
                if(kind is "private" or "group")
                    Block(db.Set<LifeJob>().Count(j=>j.RoomId==id),"仍有关联的生活请求");
            }
            switch(kind)
            {
                case "world": World(); break;
                case "card": Card(); break;
                case "group": case "private": Room(); break;
                default: throw Changed();
            }
            var settings=OwnedSettings(db,kind,id).OrderBy(s=>s.Id).ToArray();
            Bind(settings);
            if(settings.Length>0)effects.Add($"清除本对象的 {settings.Length} 项设置和位置记录，其他会话的偏好不变。");
            Recovery();
            Audit();
            effects.Add("保留原图、费用记录和用于核对操作的回执。删除后无法恢复。");
            return CallPlan.Hash(fingerprints);
        }

        void World()
        {
            var world=db.Worlds.Single(w=>w.Id==id);
            var revisions=db.WorldRevisions.Where(r=>r.WorldId==id).OrderBy(r=>r.Number).Select(r=>r.Id).ToArray();
            var branches=db.Branches.Where(b=>b.WorldId==id).OrderBy(b=>b.Id).ToArray();
            var branchIds=branches.Select(b=>b.Id).ToArray();
            var places=db.LifeEnvironments.Where(e=>branchIds.Contains(e.BranchId)).OrderBy(e=>e.Id).ToArray();
            var environments=places.Select(e=>e.Id).ToArray();
            var own=db.Instances.Where(i=>i.WorldId==id).OrderBy(i=>i.Id).ToArray();
            var instances=own.Select(i=>i.Id).ToArray();
            keys.UnionWith(revisions);
            keys.UnionWith(branchIds);
            keys.UnionWith(environments);
            keys.UnionWith(instances);
            Bind(new{world,revisions,branches,places,own});
            effects.Add($"删除这个{(world.IsSpace?"跨界空间":"世界")}及 {revisions.Length} 版设定、{branches.Length} 条空分支、{places.Length} 个环境和 {own.Count(i=>i.CardRevisionId==null)} 个分支本人身份。");
            LinkedWorlds(db.Worlds.Where(w=>w.SourceRevisionId!=null && revisions.Contains(w.SourceRevisionId.Value))
                .Select(w=>w.Id),"独立副本仍在引用来源设定");
            LinkedWorlds(db.Branches.Where(b=>b.SourceBranchId!=null && branchIds.Contains(b.SourceBranchId.Value) ||
                db.LifeEnvironments.Any(e=>e.BranchId==b.Id &&
                    (e.SourceEnvironmentId!=null && environments.Contains(e.SourceEnvironmentId.Value) ||
                     b.WorldId!=id && revisions.Contains(e.SourceRevisionId)))).Select(b=>b.WorldId),
                "分支副本或跨界环境仍在引用来源");
            LinkedCards(db.CharacterCards.Where(c=>c.WorldId==id).Select(c=>c.Id),"所属人物版本仍在");
            Block(own.Count(i=>i.CardRevisionId!=null),"分支仍有人物实例和固定稿");
            Block(own.Count(i=>i.CardRevisionId==null && (i.Alias!=null || i.Notes!=null ||
                i.Participation!=(world.IsSpace?"remote":"local"))),"分支仍有单独设置的本人身份");
            Block(db.ConversationScopes.Count(c=>branchIds.Contains(c.BranchId)),"分支仍有会话，包含已归档会话");
            Block(db.Visuals.Count(v=>v.InstanceId!=null && instances.Contains(v.InstanceId.Value)),"本人或人物有独立形象历史");
            Block(db.ChatStates.Count(s=>instances.Contains(s.InstanceId)),"分支仍有控制权记录");
            Instances(instances);
            Visuals(db.Visuals.Where(v=>v.WorldId==id));
            WorkspaceDrafts();
        }

        void Card()
        {
            var card=db.CharacterCards.Single(c=>c.Id==id);
            var versions=db.CardRevisions.Where(r=>r.CardId==id).OrderBy(r=>r.Number)
                .Select(r=>new{r.Id,r.SourceRevisionId,r.Number}).ToArray();
            var revisions=versions.Select(v=>v.Id).ToArray();
            var fragments=db.ProfileFragments.Where(f=>revisions.Contains(f.RevisionId))
                .OrderBy(f=>f.Id).Select(f=>f.Id).ToArray();
            keys.UnionWith(revisions);
            keys.UnionWith(fragments);
            Bind(new{card,versions,fragments,world=card.WorldId.HasValue?db.Worlds.Find(card.WorldId):null});
            effects.Add($"删除这个{(card.WorldId==null?"角色原型":"世界人物版本")}及其全部 {versions.Length} 版资料、{fragments.Length} 个档案片段。");
            LinkedCards(db.CharacterCards.Where(c=>c.PrototypeId==id ||
                c.Id!=id && db.CardRevisions.Any(r=>r.CardId==c.Id &&
                    r.SourceRevisionId!=null && revisions.Contains(r.SourceRevisionId.Value))).Select(c=>c.Id),
                "世界人物版本或独立副本仍在引用");
            Block(db.ProfileFragments.Count(f=>!revisions.Contains(f.RevisionId) && f.SourceFragmentId!=null &&
                fragments.Contains(f.SourceFragmentId.Value)),"副本中的档案片段仍有来源链接");
            Block(db.Disclosures.Count(d=>fragments.Contains(d.FragmentId)),"档案已有披露或撤回记录");
            Block(db.CreationDrafts.Count(d=>d.CardId==id || d.BaseRevision!=null && revisions.Contains(d.BaseRevision.Value)),
                "创作草稿或已关闭手稿的归属回执仍在引用");
            var instances=db.Instances.Where(i=>i.CardRevisionId!=null && revisions.Contains(i.CardRevisionId.Value))
                .Select(i=>i.Id).ToArray();
            Block(instances.Length,"人物固定稿仍由分支实例使用");
            Instances(instances);
            Block(db.ChatVersions.Count(v=>v.CardRevisionId!=null && revisions.Contains(v.CardRevisionId.Value)),
                "私聊消息历史仍在引用固定稿");
            Visuals(db.Visuals.Where(v=>v.CardId==id));
        }

        // 同时查首版成员、历次入群及已经退出的成员，不以当前列表代替历史。
        void Instances(Guid[] instances)
        {
            if(instances.Length==0)return;
            Block(db.Instances.Count(i=>i.SourceInstanceId!=null && instances.Contains(i.SourceInstanceId.Value)),
                "其他实例仍有复制来源");
            Block(db.InitialRelations.Count(r=>instances.Contains(r.FromId) || instances.Contains(r.ToId)),
                "分支关系或关系副本仍在引用");
            Block(db.Disclosures.Count(d=>instances.Contains(d.ViewerId) || instances.Contains(d.SubjectId)),
                "本人或人物仍有披露历史");
            var chats=db.ChatThreads.Where(t=>t.Kind=="private" &&
                (instances.Contains(t.UserId) || instances.Contains(t.ActorId)) &&
                db.Instances.Any(u=>u.Id==t.UserId && u.Control=="user" && u.CardRevisionId==null))
                .OrderBy(t=>t.Id).Select(t=>t.Label).ToArray();
            if(chats.Length>0)Block(chats.Length,"私聊双方仍在引用"+Titles(chats));
            var groups=db.GroupRevisions.Where(v=>db.GroupEntries.Any(e=>e.RevisionId==v.Id && instances.Contains(e.InstanceId)))
                .Select(v=>v.ConversationId).Distinct().OrderBy(group=>group).ToArray();
            if(groups.Length>0)
            {
                var labels=new List<string>();
                foreach(var group in groups.Take(4))
                    try {labels.Add(GroupChat.ArchiveVersion(db,group).Label);}
                    catch(CatalogError){labels.Add("不可见会话");}
                Block(groups.Length,"群成员历史仍在引用"+Titles(labels));
            }
        }

        void Visuals(IQueryable<Visual> owned)
        {
            var images=owned.OrderBy(v=>v.Number).ToArray();
            if(images.Length==0)return;
            var ids=images.Select(v=>v.Id).ToArray();
            keys.UnionWith(ids);
            var album=db.AlbumItems.Where(a=>ids.Contains(a.VisualId)).OrderBy(a=>a.VisualId).ThenBy(a=>a.Position).ToArray();
            Bind(new{images,album});
            var media=images.SelectMany(v=>new[]{v.Avatar,v.Portrait}).OfType<Guid>()
                .Concat(album.Select(a=>a.AssetId)).Distinct().Count();
            effects.Add($"解除 {images.Length} 条历版外观或封面、{album.Length} 项相册挂接。{media} 张原图仍保留，闲置后可另行手动清理。");
            var linked=owned.Where(v=>db.Visuals.Any(n=>n.SourceId==v.Id && !ids.Contains(n.Id)) ||
                db.ChatVersions.Any(m=>m.VisualId==v.Id)).OrderBy(v=>v.Number).Select(v=>new{v.Name,v.Number}).ToArray();
            if(linked.Length>0)Block(linked.Length,"副本或消息历史仍在引用图片"+
                Titles(linked.Select(v=>$"{(v.Name==""?"封面":v.Name)} · 第 {v.Number} 版")));
        }

        void Room()
        {
            var scope=db.ConversationScopes.Single(c=>c.Id==id);
            var branch=db.Branches.Single(b=>b.Id==scope.BranchId);
            var world=db.Worlds.Single(w=>w.Id==branch.WorldId);
            var seats=db.ConversationMembers.Where(m=>m.ConversationId==id).OrderBy(m=>m.Id).ToArray();
            var members=seats.Select(m=>m.InstanceId).ToArray();
            var participants=db.Instances.Where(i=>members.Contains(i.Id)).OrderBy(i=>i.Id).ToArray();
            Bind(new{scope,branch,world,seats,participants});
            if(kind=="private")
            {
                var chat=db.ChatThreads.Single(t=>t.Id==id && t.Kind=="private");
                var draft=db.ChatInputs.Single(t=>t.ConversationId==id);
                var online=db.Settings.Find($"chat.online.input.{id:N}")?.Value;
                var ops=db.ChatOperations.Where(o=>o.Target==id).OrderBy(o=>o.Id).ToArray();
                Bind(new{chat,draft,ops});
                if(participants.Length!=2 || !members.Contains(chat.UserId) || !members.Contains(chat.ActorId))
                    blockers.Add("无法核对私聊双方。");
                if(scope.LastSequence!=0 || chat.Turn!=0 || chat.History!=0 ||
                    db.ChatMessages.Any(m=>m.ConversationId==id))
                    blockers.Add("私聊已有正式消息或修订历史，停用的消息及历版记录也必须保留。");
                Block(db.ChatTurns.Count(t=>t.ConversationId==id),"回复、重试或改答轮次与任务、结果和费用相关联");
                Block(db.ChatPermits.Count(t=>t.ConversationId==id),"已有在线批准及收件核对依据");
                bool text=draft.Text.Length>0;
                if(online!=null)
                {
                    try { text|=JsonSerializer.Deserialize<ChatInput>(online) is not {Text.Length:0}; }
                    catch(JsonException) { text=true; }
                }
                if(text)blockers.Add("仍有模拟或在线草稿，请恢复私聊后核对并清空。");
                effects.Add("删除这条空私聊、双方在此处的称呼、草稿栏和阅读位置。保留双方实例和其他会话。");
                return;
            }
            var room=db.GroupRooms.Single(r=>r.Id==id);
            var input=db.GroupInputs.Single(t=>t.ConversationId==id);
            var seatIds=seats.Select(m=>m.Id).ToArray();
            var initial=db.GroupSeats.Where(s=>seatIds.Contains(s.MemberId)).OrderBy(s=>s.MemberId).ToArray();
            var versions=db.GroupRevisions.Where(v=>v.ConversationId==id).OrderBy(v=>v.Number).ToArray();
            var entries=db.GroupEntries.Where(e=>e.RevisionId==id).OrderBy(e=>e.InstanceId).ToArray();
            var intros=db.GroupIntroductions.Where(i=>i.RevisionId==id).OrderBy(i=>i.InstanceId).ToArray();
            var receipts=db.GroupOperations.Where(o=>o.ConversationId==id).OrderBy(o=>o.Id).ToArray();
            Bind(new{room,input,initial,versions,entries,intros,receipts});
            if(!receipts.Any(o=>o.Kind=="open") || receipts.Any(o=>o.Kind!="send" && o.Result!=id) ||
                scope.LastSequence==0 && receipts.Any(o=>o.Kind=="send") ||
                initial.Length<3 || initial.Length!=seats.Length || !members.Contains(room.UserId) ||
                !entries.Select(e=>e.InstanceId).ToHashSet().SetEquals(members) ||
                versions.Length==0 || versions[0].Id!=id || versions[0].Number!=0 ||
                world.IsSpace && intros.Length!=entries.Length)
                blockers.Add("无法核对群首版成员、建群回执或发言记录。");
            if(versions.Length>1)blockers.Add("已有群设置或成员变更历史，必须保留每次入群区间和历版形象。");
            if(scope.LastSequence!=0 || db.GroupPosts.Any(m=>m.ConversationId==id) ||
                db.Set<GroupMessageChange>().Any(c=>c.ConversationId==id))
                blockers.Add("群内已有发言或修订历史，包括停用的消息、历版正文与头像。");
            Block(db.GroupRounds.Count(r=>r.ConversationId==id),"群轮次关联任务、收件、候选或送达历史");
            Block(db.Set<GroupRequest>().Count(r=>r.ConversationId==id),"原报价、批准、重试或改答请求仍需核对");
            if(input.Text.Length>0)blockers.Add("群内还有未发草稿，请恢复群聊后核对并清空。");
            effects.Add($"删除这个空群及其封面挂接、{initial.Length} 个初始席位、群内称呼和阅读位置。保留成员实例及其他会话。");
        }

        bool MatchesNote(string key)
        {
            var parts=key.Split('/');
            return parts.Length>=2 && Guid.TryParse(parts[1],out var world) && world==id;
        }

        void WorkspaceDrafts()
        {
            if(db.Settings.Find("workspace") is not {} state)return;
            try
            {
                using var doc=JsonDocument.Parse(state.Value);
                var root=doc.RootElement;
                if(root.TryGetProperty("drafts",out var notes) && notes.EnumerateObject().Any(n=>
                    MatchesNote(n.Name) && (!n.Value.TryGetProperty("text",out var text) || text.GetString()!="")))
                    blockers.Add("这个世界仍有随手记，请先转存并核对原文。");
                if(root.TryGetProperty("worldDraft",out var draft) && draft.ValueKind!=JsonValueKind.Null &&
                    (draft.TryGetProperty("worldId",out var world) && world.GetGuid()==id ||
                     draft.TryGetProperty("branchId",out var branch) && keys.Contains(branch.GetGuid()) ||
                     draft.TryGetProperty("sources",out var sources) && sources.EnumerateArray().Any(v=>keys.Contains(v.GetGuid()))))
                    blockers.Add("未完成的世界编辑或复制仍以此处为来源，请先处理草稿。");
            }
            catch(Exception e) when(e is InvalidOperationException or JsonException or FormatException)
            { blockers.Add("无法核对工作区草稿，请先恢复工作区。"); }
        }

        void Recovery()
        {
            var library=new Profile(Directory.GetParent(Path.GetDirectoryName(db.Database.GetDbConnection().DataSource)!)!.FullName);
            try
            {
                if(kind is "group" or "private")
                {
                    string path=Path.Combine(library.Root,"Recovery","Private",id.ToString("N"));
                    try
                    {
                        if(Directory.EnumerateFiles(path,"*.json*").Any())
                            blockers.Add("还有本机输入恢复副本，请先核对。");
                    }
                    catch(DirectoryNotFoundException){ /* 从未保存过恢复副本 */ }
                }
                if(kind=="world" && DraftJournal.Read(library).Any(copy=>copy.Texts.Keys.Any(MatchesNote)))
                    blockers.Add("本机仍有对应的随手记恢复副本，请先核对。");
                if(kind=="card" && Directory.EnumerateFiles(Path.Combine(library.Root,"Temp"),$"character-{id:N}-*.json*").Any())
                    blockers.Add("本机还有临时试聊，请完全退出并重开后再核对。");
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            { blockers.Add("无法核对输入恢复副本，请检查目录后重试。"); }
        }

        void Audit()
        {
            // 操作、计费和结果只读。Owner 的正式归属、引用的固定稿和参与者均可能指向本对象。
            // 不能用「仍有待核」或「当前没有任务」推断历史是否存在。
            var ids=JsonSerializer.Serialize(keys);
            var charges=db.Database.SqlQuery<string>($"""
                SELECT c.State AS Value FROM (
                  SELECT Snapshot,State FROM SimulationCharges UNION ALL SELECT Snapshot,State FROM OnlineCharges
                ) c WHERE CASE WHEN json_valid(c.Snapshot)=0 THEN 1 ELSE EXISTS(
                    SELECT 1 FROM json_tree(c.Snapshot,'$.Origin.Owner') AS o
                    WHERE o.type='text' AND lower(o.atom) IN (SELECT value FROM json_each({ids}))) END
                """).ToArray();
            Block(charges.Length,"模拟或在线账本仍有来源、原报价或无法核对的记录"+
                (charges.Any(s=>s is "pending" or "reserved")?"，包含待核或预留":""));
            Block(db.Database.SqlQuery<int>($"""
                SELECT 1 AS Value FROM Sources WHERE lower(SourceVersion) IN (SELECT value FROM json_each({ids}))
                    OR lower(Target) IN (SELECT value FROM json_each({ids}))
                """).Count(),"来源或目标仍在被引用");
            if(kind=="world")Block(db.Database.SqlQuery<int>($"""
                SELECT 1 AS Value FROM CreationJobs WHERE CASE WHEN json_valid(Contract)=0 THEN 1
                  ELSE upper(json_extract(Contract,'$.Input.WorldId'))={id} END
                """).Count(),"创作任务或历史授权仍以这个世界为参考");
            // 单纯的手工创建回执只保留稳定标识，外键、进行中的手稿和模型来源必须保留。
            Block(db.CreationDrafts.Count(d=>d.SavedId==id && (d.Data!=null ||
                db.CreationJobs.Any(j=>j.DraftId==d.Id))),"创作任务、草稿或采纳回执仍在引用");
        }
    }
}
