using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ArchiveTarget(string Kind,Guid Id,string Action);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ArchiveCommand(string Kind,Guid Id,string Action,Guid OperationId,string Token);
public record ArchiveImpact(string Kind,Guid Id,string Action,string Name,string Token,bool Allowed,string[] Effects,string[] Blockers);
public record ArchiveReceipt(bool Applied);

public sealed class Archives(Profile profile)
{
    static CatalogError Changed()=>new("对象、权限或依赖已变化，请重新查看影响。");
    static ArchiveState? State(Store db,string kind,Guid id)=>db.HasArchives?db.ArchiveStates.Find(kind,id):null;
    internal static bool Own(Store db,string kind,Guid id)=>State(db,kind,id)?.Archived==true;
    internal static Guid? Epoch(Store db,string kind,Guid id)=>State(db,kind,id)?.Revision;
    internal static bool Paused(Store db,CharacterInstance actor)=>actor.CardRevisionId is Guid key &&
        Own(db,"card",db.CardRevisions.Find(key)!.CardId);
    internal static void RequireCard(Store db,Guid id)
    {
        if(Own(db,"card",id))throw new CatalogError("人物资料已归档，请在角色的「已归档」中恢复。");
    }
    internal static string? Reason(Store db,string kind,Guid id,World world,IEnumerable<CharacterInstance> members)
    {
        List<string> reasons=[];
        if(Own(db,kind,id))reasons.Add(kind=="group"?"群聊已归档":"私聊已归档");
        if(world.Archived)reasons.Add(world.IsSpace?"跨界空间已归档":"所属世界已归档");
        if(members.Any(i=>Paused(db,i)))reasons.Add("当前成员的人物版本已归档");
        return reasons.Count==0?null:string.Join("，",reasons);
    }

    // 旧库未归档的资料保留原摘要。归档又恢复也不会使旧预览、授权或在途结果重新有效。
    internal static string Bind(Store db,string kind,Guid id,string digest)=>
        Epoch(db,kind,id) is Guid epoch?CallPlan.Hash(new{digest,epoch}):digest;

    static void Mark(Store db,string kind,Guid id,bool? own)
    {
        var row=State(db,kind,id);
        var next=new ArchiveState(kind,id,Guid.NewGuid(),own??row?.Archived??false);
        if(row==null)db.ArchiveStates.Add(next);
        else db.Entry(row).CurrentValues.SetValues(next);
    }

    sealed record Affected(Branch[] Branches,Guid[] Cards,ChatThread[] Chats,Guid[] Groups);
    static Affected Targets(Store db,string kind,Guid id)
    {
        var branches=kind=="world"?db.Branches.Where(b=>b.WorldId==id).OrderBy(b=>b.Id).ToArray():[];
        Guid[] cards=kind switch {
            "world"=>db.CharacterCards.Where(c=>c.WorldId==id).OrderBy(c=>c.Id).Select(c=>c.Id).ToArray(),
            "card"=>[id],_=>[]
        };
        var life=branches.Select(b=>b.Id).ToArray();
        var chats=db.ChatThreads.Where(t=>t.Kind=="private");
        var groups=db.GroupRooms.AsQueryable();
        if(kind=="world")
        {
            chats=chats.Where(t=>life.Contains(t.BranchId));
            groups=groups.Where(g=>life.Contains(g.BranchId));
        }
        else if(kind=="card")
        {
            var actors=from i in db.Instances join r in db.CardRevisions on i.CardRevisionId equals r.Id
                where r.CardId==id select i.Id;
            chats=chats.Where(t=>actors.Contains(t.ActorId));
            // 旧成员仍有历史引用，只有最新成员版的在席成员会暂停该群。
            groups=groups.Where(g=>db.GroupEntries.Any(e=>actors.Contains(e.InstanceId) &&
                e.RevisionId==db.GroupRevisions.Where(v=>v.ConversationId==g.Id)
                    .OrderByDescending(v=>v.Number).Select(v=>v.Id).First()));
        }
        else
        {
            chats=chats.Where(t=>kind=="private" && t.Id==id);
            groups=groups.Where(g=>kind=="group" && g.Id==id);
        }
        return new(branches,cards,chats.OrderBy(t=>t.Id).ToArray(),groups.OrderBy(g=>g.Id).Select(g=>g.Id).ToArray());
    }

    static (string Name,bool Own,object Version) Identify(Store db,string kind,Guid id)
    {
        if(id==Guid.Empty)throw Changed();
        switch(kind)
        {
            case "world":
                var w=db.Worlds.Find(id)??throw Changed();
                return (db.WorldRevisions.Where(r=>r.WorldId==id).OrderByDescending(r=>r.Number).First().Name,w.Archived,w.Revision);
            case "card":
                var card=db.CharacterCards.Find(id)??throw Changed();
                var latest=db.CardRevisions.Where(r=>r.CardId==id).OrderByDescending(r=>r.Number).First();
                return (latest.Name,Own(db,kind,id),new{latest.Id,card.WorldId});
            case "private":
                if(db.ChatThreads.Find(id) is not {Kind:"private",Mode:"demo"} t ||
                    db.Instances.Find(t.UserId)?.Control!="user")throw Changed();
                return (t.Label,Own(db,kind,id),t);
            case "group":
                var v=GroupChat.ArchiveVersion(db,id);
                return (v.Label,Own(db,kind,id),v.Stamp);
            default:throw Changed();
        }
    }

    static ArchiveImpact Inspect(Store db,ArchiveTarget target,out Affected scope)
    {
        var (kind,id,action)=target;
        var (name,own,version)=Identify(db,kind,id);
        scope=Targets(db,kind,id);
        List<string> effects=[], blockers=[];
        Guid? clockRevision=null;
        if(kind=="world" && db.HasClocks)
        {
            var clock=db.ClockTargets.Single();
            if(clock.BranchId is Guid active && scope.Branches.SingleOrDefault(b=>b.Id==active) is {} branch)
            {
                clockRevision=clock.Revision;
                effects.Add($"将停止后台时钟「{branch.Name}」。恢复后需重新选择。");
            }
            if(action=="delete" && db.BranchClocks.Any(c=>c.WorldId==id))
                effects.Add("同时删除本世界的故事时间与时钟设置。");
        }
        string? dependencies=null;
        if(action=="delete")
        {
            if(!own)blockers.Add("请先单独归档此对象，再核对永久删除范围。");
            dependencies=PermanentDelete.Inspect(db,kind,id,effects,blockers);
        }
        else if(action is "archive" or "restore")
        {
            if(own!=(action=="restore"))throw Changed();
            var restoring=action=="restore";
            if(kind=="world")
            {
                effects.Add($"涉及 {scope.Branches.Length} 个分支、{scope.Cards.Length} 个世界人物版本。独立副本与其他空间不变。");
                effects.AddRange(scope.Branches.Select(b=>$"分支 · {b.Name}"));
            }
            if(kind=="card")
            {
                var card=db.CharacterCards.Find(id)!;
                effects.Add(card.WorldId==null?"只影响原型的新使用，已有世界版本独立保留。":
                    "只影响使用此世界版本的实例及其当前会话。原型、其他版本和独立副本不变。");
                if(card.WorldId is Guid parent && db.Worlds.Find(parent)!.Archived)effects.Add("所属世界仍已归档。");
            }
            if(kind is "private" or "group")
            {
                effects.Add("只影响本会话，其他群和私聊不变。");
                var branch=kind=="private"?scope.Chats.Single().BranchId:db.GroupRooms.Find(id)!.BranchId;
                var b=db.Branches.Find(branch)!;
                effects.Add($"所属分支 · {b.Name} · {id.ToString("N")[..8]}");
                CharacterInstance[] members=kind=="private"?[db.Instances.Find(scope.Chats.Single().ActorId)!]:GroupChat.ArchiveVersion(db,id).Members;
                if(Reason(db,kind,id,db.Worlds.Find(b.WorldId)!,members) is string reason && restoring && reason.Contains('，'))
                    effects.Add("恢复后仍暂停，"+reason[(reason.IndexOf('，')+1)..]+"。");
            }
            effects.Add(restoring?"只恢复本项。仍已归档的会话、世界或人物不会一并恢复，不会启动模拟、补答或恢复旧批准。":
                "停止相关发言，作废旧批准和未采纳候选。已送达消息、草稿、外观、阅读位置及费用记录保留。");
        }
        else throw Changed();

        // 预览与确认使用相同快照投影，不回传正文、动机、身份备注和任务凭据。
        var details=new List<object>();
        foreach(var room in scope.Chats)
        {
            var last=db.ConversationScopes.Find(room.Id)!.LastSequence;
            var turn=db.ChatTurns.SingleOrDefault(t=>t.ConversationId==room.Id && t.Number==room.Turn);
            details.Add(new{room.Id,last,room.History,turn,epoch=Epoch(db,"private",room.Id),
                input=db.ChatInputs.Find(room.Id)!.Revision,online=PrivateChat.OnlineDraft(db,room).Revision});
            if(action!="delete")
                effects.Add($"私聊 · {(db.Instances.Find(room.UserId)?.Control=="user"?room.Label:"不可见会话")}"+
                    (turn?.State=="waiting"?"（有待处理回复或候选）":""));
        }
        foreach(var group in scope.Groups)
        {
            var v=db.GroupRevisions.Where(r=>r.ConversationId==group).OrderByDescending(r=>r.Number).First();
            var tasks=db.GroupRounds.Where(t=>t.ConversationId==group &&
                (t.State=="waiting" || t.State=="sending" || t.State=="candidate")).OrderBy(t=>t.Id).ToArray();
            details.Add(new{group,v.Id,last=db.ConversationScopes.Find(group)!.LastSequence,tasks,
                epoch=Epoch(db,"group",group),input=db.GroupInputs.Find(group)!.Revision});
            if(action!="delete")
            {
                string label;
                try {label=GroupChat.ArchiveVersion(db,group).Label;}
                catch(CatalogError){label="不可见会话";}
                effects.Add($"群聊 · {label}"+(tasks.Length>0?$"（{tasks.Length} 个待处理轮次或候选）":""));
            }
        }
        if(kind is "world" or "card" && action!="delete")
        {
            var related=RelatedCalls(db,scope.Cards,kind=="world"?id:null);
            details.Add(related);
            if(related.Length>0)effects.Add($"关联试聊或创作任务 {related.Length} 项，旧结果不再自动写入。");
        }
        var token=CallPlan.Hash(new{target,name,own,version,epoch=Epoch(db,kind,id),people=People.Revision(db),
            scope.Branches,scope.Cards,details,dependencies,effects,blockers,clockRevision});
        return new(kind,id,action,name,token,blockers.Count==0,[..effects],[..blockers]);
    }

    static Guid[] RelatedCalls(Store db,Guid[] cards,Guid? world)
    {
        if(cards.Length==0 && world==null)return [];
        var ids=new List<Guid>();
        foreach(var call in db.ModelCalls.Where(c=>c.Stage!="finished" || c.ResultState=="candidate").OrderBy(c=>c.Id).ToArray())
        {
            if(db.CreationJobs.Find(call.Id) is {Dismissed:false,Invalidated:false} job)
            {
                if(db.CreationDrafts.Find(job.DraftId)?.CardId is Guid card && cards.Contains(card) ||
                    world!=null && JsonSerializer.Deserialize<CreationContract>(job.Contract)?.Input.WorldId==world)ids.Add(call.Id);
            }
            else if(db.Charges(call.OnlineChargeId.HasValue).Find(call.ChargeId)?.Details.Origin?.Owner
                is {Purpose:CallPurpose.CharacterTrial,ObjectId:Guid target} && cards.Contains(target))ids.Add(call.Id);
        }
        return ids.ToArray();
    }

    public ArchiveImpact Preview(ArchiveTarget target)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        return Inspect(db,target,out _);
    }

    static bool Recorded(Store db,ArchiveCommand cmd)
    {
        if(cmd.OperationId==Guid.Empty || cmd.Token is not {Length:64})throw Changed();
        if(db.ArchiveOperations.Find(cmd.OperationId) is not {} saved)return false;
        if(saved.Digest!=CallPlan.Hash(cmd))throw new CatalogError("此操作号已用于另一份确认，请刷新核对。");
        return true;
    }
    public ArchiveReceipt Status(ArchiveCommand cmd)
    {
        using var db=new Store(profile.Database);
        return new(Recorded(db,cmd));
    }

    public ArchiveReceipt Apply(ArchiveCommand cmd)=>Writes.Run(profile,db=>{
        if(Recorded(db,cmd))return new ArchiveReceipt(true);
        var impact=Inspect(db,new(cmd.Kind,cmd.Id,cmd.Action),out var affected);
        if(cmd.Token!=impact.Token)throw Changed();
        if(!impact.Allowed)throw new CatalogError(string.Join(" ",impact.Blockers));
        if(cmd.Action=="delete")PermanentDelete.Execute(db,cmd.Kind,cmd.Id);
        else if(cmd.Kind=="world")
            Worlds.Execute(db,new(cmd.OperationId,cmd.Action,cmd.Id,db.Worlds.Find(cmd.Id)!.Revision));
        else Change(db,cmd.Kind,cmd.Id,cmd.Action=="archive",affected);
        People.Changed(db);
        db.ArchiveOperations.Add(new(cmd.OperationId,CallPlan.Hash(cmd)));
        return new ArchiveReceipt(true);
    });

    internal static void ArchiveCard(Store db,Guid id)=>Change(db,"card",id,true,Targets(db,"card",id));

    internal static void WorldChanged(Store db,Guid id,bool archive)
    {
        if(archive)BranchClocks.Archive(db,id);
        if(db.HasArchives)Change(db,"world",id,archive,Targets(db,"world",id));
    }

    static void Change(Store db,string kind,Guid id,bool archive,Affected affected)
    {
        Mark(db,kind,id,archive);
        if(!archive)return;
        if(kind=="world")
            foreach(var card in affected.Cards)Mark(db,"card",card,null);
        foreach(var room in affected.Chats)
        {
            if(kind!="private")Mark(db,"private",room.Id,null);
            var input=db.ChatInputs.Find(room.Id)!;
            db.Entry(input).Property(i=>i.Revision).CurrentValue=checked(input.Revision+1);
            var other=PrivateChat.OnlineDraft(db,room);
            PrivateChat.SaveOnline(db,other with {Revision=checked(other.Revision+1)});
            foreach(var turn in db.ChatTurns.Where(t=>t.ConversationId==room.Id && t.State=="waiting").ToArray())
                PrivateChat.Invalidate(db,turn);
        }
        foreach(var room in affected.Groups)
        {
            if(kind!="group")Mark(db,"group",room,null);
            var input=db.GroupInputs.Find(room)!;
            db.Entry(input).Property(i=>i.Revision).CurrentValue=checked(input.Revision+1);
            GroupChat.Invalidate(db,room,"stale");
        }
        // 只撤销业务资格，收件与账本仍由统一执行器完成。
        if(kind is "world" or "card")
            foreach(var key in RelatedCalls(db,affected.Cards,kind=="world"?id:null))
            {
                if(db.CreationJobs.Find(key) is {} job)db.Entry(job).Property(j=>j.Invalidated).CurrentValue=true;
                if(db.ModelCalls.Find(key) is {ResultState:"candidate"} call)
                    db.Entry(call).Property(c=>c.ResultState).CurrentValue="stale";
            }
    }
}
