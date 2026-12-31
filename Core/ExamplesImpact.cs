using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public sealed partial class Examples
{
    static Ownership Owned(ExampleBatch batch)
    {
        try
        {
            return JsonSerializer.Deserialize<Ownership>(batch.Manifest) is
                {Roles.Length:3,Members.Length:4,Relations.Length:3,CardRevisions.Length:6,Fragments.Length:36} owned
                ? owned : throw Changed();
        }
        catch(JsonException){throw Changed();}
    }

    sealed record Baseline(string World,string Cards,string Cast,string Group);
    // 只保存稳定排序后的分类摘要。原稿与私密片段不会复制到来源记录或影响预览中。
    static Baseline Fingerprints(Store db,ExampleBatch batch,Ownership owned)
    {
        var id=batch.WorldId;
        var group=batch.GroupId;
        var cards=owned.Roles.SelectMany(r=>new[]{r.Prototype,r.Card}).ToArray();
        var revisions=owned.CardRevisions;
        var members=owned.Members;
        return new(
            CallPlan.Hash(new{
                batch.Id,batch.Manifest,batch.WorldId,batch.BranchId,batch.GroupId,
                world=db.Worlds.Where(w=>w.Id==id).Select(w=>new{w.IsSpace,w.IsMain,w.Created,w.SourceRevisionId}).SingleOrDefault(),
                versions=db.WorldRevisions.Where(w=>w.WorldId==id).OrderBy(w=>w.Number).ToArray(),
                branches=db.Branches.Where(b=>b.WorldId==id).OrderBy(b=>b.Id)
                    .Select(b=>new{b.Id,b.Name,b.Purpose,b.IsDefault,b.SourceBranchId,b.Generation}).ToArray(),
                environments=db.LifeEnvironments.Where(e=>e.BranchId==batch.BranchId).OrderBy(e=>e.Id).ToArray()
            }),
            CallPlan.Hash(new{
                cards=db.CharacterCards.Where(c=>cards.Contains(c.Id) || c.WorldId==id).OrderBy(c=>c.Id).ToArray(),
                versions=db.CardRevisions.Where(r=>cards.Contains(r.CardId)).OrderBy(r=>r.Id).ToArray(),
                fragments=db.ProfileFragments.Where(f=>revisions.Contains(f.RevisionId)).OrderBy(f=>f.Id).ToArray()
            }),
            CallPlan.Hash(new{
                actors=db.Instances.Where(i=>i.WorldId==id).OrderBy(i=>i.Id).Select(i=>new{i.Id,i.Control,
                    i.BranchId,i.EnvironmentId,i.Participation,i.CardRevisionId,i.SourceInstanceId,i.Alias,i.Notes}).ToArray(),
                relations=db.InitialRelations.Where(r=>r.BranchId==batch.BranchId).OrderBy(r=>r.Id).ToArray()
            }),
            CallPlan.Hash(new{
                room=db.GroupRooms.Find(group),
                seats=db.GroupSeats.Where(s=>members.Contains(s.MemberId)).OrderBy(s=>s.MemberId).ToArray(),
                original=db.ConversationMembers.Where(m=>m.ConversationId==group).OrderBy(m=>m.Id).ToArray(),
                versions=db.GroupRevisions.Where(v=>v.ConversationId==group).OrderBy(v=>v.Number).ToArray(),
                entries=db.GroupEntries.Where(e=>e.RevisionId==group).OrderBy(e=>e.InstanceId).ToArray()
            }));
    }

    static bool Notes(Store db,ExampleBatch batch,Ownership owned)
    {
        if(db.Settings.Find("workspace") is not {} state)return false;
        try
        {
            using var doc=JsonDocument.Parse(state.Value);
            var ui=doc.RootElement;
            if(ui.TryGetProperty("drafts",out var notes) && notes.EnumerateObject().Any(n=>
                Guid.TryParse(n.Name.Split('/').ElementAtOrDefault(1),out var world) && world==batch.WorldId &&
                (!n.Value.TryGetProperty("text",out var text) || text.GetString()!="")))return true;
            return ui.TryGetProperty("worldDraft",out var draft) && draft.ValueKind!=JsonValueKind.Null &&
                (draft.TryGetProperty("worldId",out var worldId) && worldId.GetGuid()==batch.WorldId ||
                 draft.TryGetProperty("branchId",out var branch) && branch.GetGuid()==batch.BranchId ||
                 draft.TryGetProperty("sources",out var sources) && sources.EnumerateArray().Any(v=>v.GetGuid()==owned.WorldRevision));
        }
        catch(Exception e) when(e is InvalidOperationException or JsonException or FormatException){return true;}
    }

    // 这些文件不参与业务归档，绝不移动或删除。只在事务外检查，预览和确认分别执行。
    string? RecoveryBlocker(ExampleBatch batch)
    {
        static bool Local(string path)
        {
            try
            {
                if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
                return true;
            }
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        try
        {
            var cards=Owned(batch).Roles.SelectMany(r=>new[]{r.Prototype,r.Card}).ToHashSet();
            var temp=Path.Combine(profile.Root,"Temp");
            if(Local(temp) && Directory.EnumerateFiles(temp,"character-*.json*").Any(path=>
                Guid.TryParseExact(Path.GetFileName(path).Split('-').ElementAtOrDefault(1),"N",out var card) && cards.Contains(card)))
                return "还有本批角色的临时试聊。请先核对需要保留的输入，正常退出会清除临时试聊。";
            var root=Path.Combine(profile.Root,"Recovery");
            if(!Local(root))return null;
            var folder=Path.Combine(root,"Private");
            var room=Path.Combine(folder,batch.GroupId.ToString("N"));
            if(Local(folder) && Local(room) && Directory.EnumerateFiles(room,"*.json*").Any())
                return "原群还有本机输入恢复副本，请先在群聊中核对。";
            foreach(var file in Directory.EnumerateFiles(root,"*.json"))Local(file);
            if(DraftJournal.Read(profile).Any(copy=>copy.Texts.Keys.Any(key=>
                Guid.TryParse(key.Split('/').ElementAtOrDefault(1),out var world) && world==batch.WorldId)))
                return "原世界还有随手记恢复副本，请先在工作区核对。";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {return "暂时无法核对本机输入副本，请检查资料目录后重试。";}
        return null;
    }

    static ExamplePreview Inspect(Store db,ExampleBatch batch)
    {
        var owned=Owned(batch);
        var world=batch.WorldId;
        var group=batch.GroupId;
        var branch=batch.BranchId;
        var cards=owned.Roles.SelectMany(r=>new[]{r.Prototype,r.Card}).ToArray();
        var instances=owned.Roles.Select(r=>r.Instance).Append(owned.User).ToArray();
        var revisions=owned.CardRevisions;
        var fragments=owned.Fragments;
        Guid[] keys=[world,branch,group,owned.Environment,owned.WorldRevision,..instances,..cards,
            ..revisions,..owned.Members,..owned.Relations,..fragments];
        List<string> blockers=[], archived=[];
        void Block(bool condition,string reason){if(condition)blockers.Add(reason);}
        var current=Fingerprints(db,batch,owned);
        var baseline=JsonSerializer.Deserialize<Baseline>(batch.Baseline)??throw Changed();
        var title=db.WorldRevisions.Where(r=>r.WorldId==world).OrderByDescending(r=>r.Number).Select(r=>r.Name).FirstOrDefault();
        var currentWorld=db.Worlds.Find(world);
        var states=db.ArchiveStates.Where(s=>keys.Contains(s.Id)).OrderBy(s=>s.Kind).ThenBy(s=>s.Id).ToArray();
        if(currentWorld?.Archived==true)archived.Add($"世界「{title}」及随世界暂停的会话与人物版本");
        foreach(var state in states.Where(s=>s.Kind=="card" && s.Archived))
        {
            var label=db.CardRevisions.Where(r=>r.CardId==state.Id).OrderByDescending(r=>r.Number).Select(r=>r.Name).FirstOrDefault();
            if(label!=null)archived.Add($"{(owned.Roles.Any(r=>r.Prototype==state.Id)?"原型":"人物版本")}「{label}」");
        }
        string? chat=null;
        bool visit=false;
        if(db.GroupRooms.Find(group)!=null && currentWorld!=null)
        {
            try
            {
                var info=GroupChat.ArchiveVersion(db,group);
                chat=info.Label;
                visit=Archives.Reason(db,"group",group,currentWorld,info.Members)==null;
                if(Archives.Own(db,"group",group))archived.Add($"群聊「{chat}」");
            }
            catch(CatalogError){blockers.Add("当前身份不能核对原群。");}
        }
        Block(batch.Version!=Version,"示例版本已变化，不能套用当前批次的移除规则。");
        Block(db.HasClocks && db.BranchClocks.Any(c=>c.Id==branch),"已设置故事时间。请单独管理世界，保留时钟与进度。");
        Block(db.Database.GetAppliedMigrations().Contains(LifeEventSchema.Id) &&
            db.Set<LifeOccurrence>().Any(e=>e.BranchId==branch),"已有生活经历或约定，请保留关联资料。");
        Block(archived.Count!=0,"已有单独归档的内容，保留原有归档状态。");
        Block(baseline.World!=current.World,"世界设定、分支或生活环境已变化。");
        Block(baseline.Cards!=current.Cards,"新增或修改了角色、固定版本或档案片段。");
        Block(baseline.Cast!=current.Cast || db.Disclosures.Any(d=>d.BranchId==branch) ||
            db.ChatStates.Any(s=>instances.Contains(s.InstanceId)),"身份、实例、关系、知情范围或控制权已变化。");
        Block(baseline.Group!=current.Group,db.GroupRooms.Find(group)==null?"原群已删除，不会自动补建。":"群资料或成员历史已变化。");
        var rooms=db.ConversationScopes.Where(s=>s.BranchId==branch).OrderBy(s=>s.Id).ToArray();
        var input=db.GroupInputs.Find(group);
        Block(rooms.Any(s=>s.Id!=group),"分支中另有私聊或群聊，包括已归档会话。");
        Block(rooms.Any(s=>s.LastSequence>0) || db.GroupRounds.Any(r=>r.ConversationId==group),
            "已有发言、回应或修订历史，须保留原成员和会话。");
        Block(input is not {Text.Length:0} && chat!=null || Notes(db,batch,owned) ||
            db.CreationDrafts.Any(d=>d.CardId!=null && cards.Contains(d.CardId.Value) ||
                d.BaseRevision!=null && revisions.Contains(d.BaseRevision.Value)),
            "有随手记、未发送内容或创作手稿需要核对。");
        Block(db.Visuals.Any(v=>v.WorldId==world || v.CardId!=null && cards.Contains(v.CardId.Value) ||
            v.InstanceId!=null && instances.Contains(v.InstanceId.Value)),"已有图片或外观历史，保留挂接和共享原图。");
        Block(db.Worlds.Any(w=>w.SourceRevisionId==owned.WorldRevision) ||
            db.LifeEnvironments.Any(e=>e.SourceRevisionId==owned.WorldRevision && e.BranchId!=branch) ||
            db.Instances.Any(i=>i.SourceInstanceId!=null && instances.Contains(i.SourceInstanceId.Value)) ||
            db.CharacterCards.Any(c=>!cards.Contains(c.Id) && c.PrototypeId!=null && cards.Contains(c.PrototypeId.Value)) ||
            db.CardRevisions.Any(r=>!cards.Contains(r.CardId) && r.SourceRevisionId!=null && revisions.Contains(r.SourceRevisionId.Value)) ||
            db.ProfileFragments.Any(f=>!revisions.Contains(f.RevisionId) && f.SourceFragmentId!=null && fragments.Contains(f.SourceFragmentId.Value)),
            "跨界空间、独立副本或其他人物版本仍在引用本批来源。");
        var settings=new[]{$"group.display.{group:N}",$"group.immersive.{group}",$"group.target.{group:N}",
            $"chat.world.{world:N}",$"group.revoked.{group:N}",$"group.fence.{group:N}"};
        Block(db.Settings.Any(s=>settings.Contains(s.Id)),"已单独更改会话偏好或模型授权。");
        // 只按归属标识匹配记录，不读取正文或把计量、报价送到界面。
        var json=JsonSerializer.Serialize(keys);
        Block(db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM Sources WHERE lower(SourceVersion) IN (SELECT value FROM json_each({json}))
            OR lower(Target) IN (SELECT value FROM json_each({json}))
            """).Any(),"存在关联的来源或历史引用。");
        Block(db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM (
                SELECT Snapshot FROM SimulationCharges UNION ALL SELECT Snapshot FROM OnlineCharges
            ) c WHERE CASE WHEN json_valid(c.Snapshot)=0 THEN 1 ELSE EXISTS(
              SELECT 1 FROM json_tree(c.Snapshot,'$.Origin.Owner') o
                WHERE o.type='text' AND lower(o.atom) IN (SELECT value FROM json_each({json}))) END
            """).Any() || db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM CreationJobs WHERE CASE WHEN json_valid(Contract)=0 THEN 1
              ELSE upper(json_extract(Contract,'$.Input.WorldId'))={world} END
            """).Any(),"关联任务、授权或费用记录须保留，待核用量不会改动。");
        // 即便恢复归档或重新清空了草稿，也不能沿用变动前的确认。
        var stamp=CallPlan.Hash(new{batch.Id,batch.Version,current,states,rooms,input,blockers,
            worldRevision=currentWorld?.Revision,life=db.Branches.Find(branch)?.Revision,
            people=People.Revision(db),workspace=db.Settings.Find("revision")?.Value});
        return new(stamp,batch.Id,title==null?null:world,db.Branches.Find(branch)?.Id,chat==null?null:group,
            batch.Version,title??"原世界不可用",chat??"原群不可用",Origin,[],[],visit,blockers.Count==0,[..blockers],[..archived]);
    }
}
