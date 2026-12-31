using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace DreamFlow.Core;

public record LifeRoom(Guid Id,string Label,bool Group,Guid[] Actors,string Stamp);

internal static class LifeChat
{
    internal sealed record Channel(Guid Id,string Label,bool Group,Guid[] Actors,bool Enabled,bool Busy,string Basis);
    static CatalogError Changed()=>new("会话、人物或生活发言来源已变化，未送达这条消息。");

    // 旧库仅用于升级夹具。新库若缺表必须报错，不能退回到没有来源检查的旧路径。
    internal static bool Available(Store db)=>db.Database.GetAppliedMigrations().Contains(LifeDeliverySchema.Id);
    internal static void Invalidate(Store db,Guid room)
    {
        if(!Available(db))return;
        var rows=db.Set<LifeRoomEpoch>();
        if(rows.Find(room) is {} item)db.Entry(item).Property(x=>x.Revision).CurrentValue=Guid.NewGuid();
        else rows.Add(new(room,Guid.NewGuid()));
    }

    static ChatSetting? Dedicated(Store db,Guid actor)=>
        db.Settings.Find($"chat.actor.{actor:N}") is {} row?JsonSerializer.Deserialize<ChatSetting>(row.Value):null;

    internal static bool RequiresSolo(Store db,Guid room,Guid actor)
    {
        if(Dedicated(db,actor)?.Target!=null)return true;
        if(db.ChatThreads.Find(room) is {Kind:"private"} pair)
        {
            if(pair.ActorId!=actor)throw Changed();
            return false;
        }
        var revision=db.GroupRevisions.Where(r=>r.ConversationId==room).OrderByDescending(r=>r.Number).FirstOrDefault();
        if(revision==null || db.GroupEntries.Find(revision.Id,actor) is not {} member)throw Changed();
        return member.Solo;
    }

    // 能发言的人只是听众的子集。接管、独立判断和暂时忙碌都不能放宽转述范围。
    internal static Guid[] Listeners(Store db,Guid room)
    {
        if(db.ChatThreads.Find(room) is not {Kind:"private"} pair)return GroupChat.LifeListeners(db,room);
        if(PrivateChat.LifeChannel(db,pair)==null)throw Changed();
        return [pair.UserId,pair.ActorId];
    }

    internal static LifeRoom[] Rooms(Store db,Guid branch)
    {
        var target=db.ClockTargets.Single();
        if(target.BranchId!=branch || target.Sleeping || db.ClockRecoveryPending ||
            BranchClocks.Current(db,target) is not {Paused:false})return [];
        var channels=new List<Channel>();
        foreach(var pair in db.ChatThreads.Where(t=>t.BranchId==branch && t.Kind=="private" && t.Mode=="demo").ToArray())
            if(PrivateChat.LifeChannel(db,pair) is {} channel)channels.Add(channel);
        foreach(var id in db.GroupRooms.Where(g=>g.BranchId==branch).Select(g=>g.Id).ToArray())
        {
            try {channels.Add(GroupChat.LifeChannel(db,id));}
            catch(CatalogError){ /* 归档、已失去参与资格的群不进入可发列表。 */ }
        }

        // 同一实例在私聊和群聊间共享游标与在途状态。只把摘要带回页面，不公开其他会话内容。
        var busy=channels.Where(c=>c.Busy).SelectMany(c=>c.Actors).ToHashSet();
        var versions=channels.OrderBy(c=>c.Id).Select(c=>new {
            c.Id,c.Actors,c.Basis,epoch=db.Set<LifeRoomEpoch>().Find(c.Id)?.Revision
        }).ToArray();
        var result=new List<LifeRoom>();
        foreach(var item in channels.Where(c=>c.Enabled && !c.Busy).OrderBy(c=>c.Id))
        {
            var actors=item.Actors.Where(a=>!busy.Contains(a)).Order().ToArray();
            if(actors.Length==0)continue;
            var stamp=CallPlan.Hash(new{item.Id,actors,target.Revision,
                related=versions.Where(c=>c.Actors.Intersect(actors).Any())});
            result.Add(new(item.Id,item.Label,item.Group,actors,stamp));
        }
        return [..result];
    }

    static (bool Online,string Selection,string BodyHash) Receipt(Store db,ModelCall call,Guid branch,
        Guid actor,bool group,int ordinal,string text,string raw)
    {
        try
        {
            var online=call.OnlineChargeId.HasValue;
            if(call.Stage!="finished" || call.ResultState!="candidate" || CallStore.NeedsReview(db,call.Id) ||
                call.Receipt==null || JsonSerializer.Deserialize<CallReceipt>(call.Receipt) is not {Outcome:"成功"} receipt ||
                receipt.BodyHash!=CallJournal.Hash(raw) ||
                db.Charges(online).Find(call.ChargeId) is not {State:"settled" or "pending"} charge ||
                !CallStore.Matches(call,charge,online))throw Changed();
            var attempt=charge.Details;
            var owner=attempt.Origin!.Owner;
            var request=attempt.Quote.Request;
            if(owner.Purpose!=CallPurpose.Life || owner.ObjectId!=branch || owner.ObjectRevision!=call.OperationId ||
                string.IsNullOrEmpty(owner.Selection) || online!=(request.Provider!=Guid.Empty) ||
                Dedicated(db,actor)?.Target is {} assigned && assigned!=new Target(request.Provider,request.Model) ||
                db.Set<LifeJob>().Find(call.OperationId) is not {} job || !LifeService.OriginMatches(job,call,attempt))
                throw Changed();
            Billing.CheckPrice(charge,attempt);
            using var body=JsonDocument.Parse(raw);
            if(body.RootElement.ValueKind!=JsonValueKind.Object || !body.RootElement.TryGetProperty("lines",out var lines) ||
                lines.ValueKind!=JsonValueKind.Array || lines.GetArrayLength()>(group?3:1) ||
                db.Set<LifeRun>().Find(call.OperationId) is not {} run || lines.GetArrayLength()>run.MaxLines ||
                lines.GetArrayLength()<ordinal || lines[ordinal-1].ValueKind!=JsonValueKind.String ||
                lines[ordinal-1].GetString()!=text)throw Changed();
            return (online,owner.Selection,receipt.BodyHash);
        }
        catch(Exception e) when(CallStore.IsDataError(e)){throw Changed();}
    }

    internal static void Deliver(Store db,Guid branch,Guid room,Guid actor,string stamp,Guid operation,
        Guid taskId,int ordinal,string text,DateOnly day,long storyTicks,string raw)
    {
        if(db.Database.CurrentTransaction==null || ordinal is <1 or >3 || storyTicks<0 ||
            storyTicks>DateTime.MaxValue.Ticks || string.IsNullOrWhiteSpace(text) || text.Length>600 ||
            text.Any(c=>char.IsControl(c) && c is not ('\n' or '\r' or '\t')) || string.IsNullOrWhiteSpace(raw) ||
            !LifeService.MatchesDelivery(db,branch,room,actor,operation,taskId) ||
            Rooms(db,branch).SingleOrDefault(c=>c.Id==room) is not {} channel || channel.Stamp!=stamp ||
            !channel.Actors.Contains(actor) || db.ModelCalls.Find(taskId) is not {} call || call.OperationId!=operation)
            throw Changed();
        var (online,selection,hash)=Receipt(db,call,branch,actor,channel.Group,ordinal,text,raw);
        var scope=db.ConversationScopes.Find(room)!;
        var next=checked(scope.LastSequence+1);
        var previous=db.Set<LifeDelivery>().Where(d=>d.OperationId==operation).OrderBy(d=>d.Ordinal).ToArray();
        if(previous.Length!=ordinal-1 || previous.Any(d=>d.TaskId!=taskId || d.ActorId!=actor ||
            d.RoomId!=room || d.Sequence-d.Ordinal!=next-ordinal || d.BodyHash!=hash))throw Changed();
        var id=Guid.NewGuid();
        Guid? op=channel.Group?Guid.NewGuid():null;
        var delivery=new LifeDelivery(id,branch,room,actor,operation,day,ordinal,taskId,storyTicks,
            call.ResultId,channel.Group,online,next,stamp,selection,hash,channel.Group?null:id,channel.Group?id:null,op);
        if(op is Guid key)db.GroupOperations.Add(new(key,"send",CallPlan.Hash(delivery),room,id));
        db.SaveChanges();
        // 仅允许本连接的这份凭据插入一次。没有这份凭据，私聊与群聊仍只接受原有前台来源。
        var connection=(SqliteConnection)db.Database.GetDbConnection();
        bool allowed=true;
        connection.CreateFunction<string,string,int,string,string,string,bool>("verify_life_delivery",
            (message,task,index,version,basis,body)=>allowed && Guid.Parse(message)==id && Guid.Parse(task)==taskId &&
                index==ordinal && version==stamp && basis==selection && body==hash);
        try
        {
            db.Set<LifeDelivery>().Add(delivery);
            db.SaveChanges();
        }
        finally {allowed=false;}
        if(channel.Group)GroupChat.AppendLife(db,delivery,text);
        else PrivateChat.AppendLife(db,delivery,text);
        db.SaveChanges();
        if(channel.Group)db.Entry(scope).Reload(); // 群聊游标由既有触发器推进。
    }
}

public sealed partial class PrivateChat
{
    internal static LifeChat.Channel? LifeChannel(Store db,ChatThread room)
    {
        var dependencies=Dependencies(db,room);
        if(dependencies=="")return null;
        var last=db.ConversationScopes.Find(room.Id)!.LastSequence;
        var muted=Setting<ChatDisplay>(db,DisplayKey(room.Id))?.Muted==true;
        var busy=db.ChatTurns.Any(t=>t.ConversationId==room.Id && t.State=="waiting");
        var settings=db.Settings.Find($"chat.actor.{room.ActorId:N}")?.Value;
        var access=db.Settings.Find(AccessKey(room.Id))?.Value;
        var basis=CallPlan.Hash(new{dependencies,last,room.Turn,room.History,settings,access,muted});
        return new(room.Id,room.Label,false,[room.ActorId],!muted,busy,basis);
    }

    internal static void AppendLife(Store db,LifeDelivery d,string text)
    {
        var room=db.ChatThreads.Find(d.RoomId)!;
        Append(db,room,d.Id,text,d.ResultId,d.Online?"online":"demo",d.StoryTicks);
    }
}

public sealed partial class GroupChat
{
    internal static Guid[] LifeListeners(Store db,Guid id)=>Check(db,id,true).Instances.Select(i=>i.Id).ToArray();

    internal static LifeChat.Channel LifeChannel(Store db,Guid id)
    {
        var a=Check(db,id,true);
        var muted=Preferences(db,id).Muted;
        var busy=db.GroupRounds.Any(t=>t.ConversationId==id &&
            (t.State=="waiting" || t.State=="sending" || t.State=="candidate"));
        var actors=a.Instances.Where(i=>i.Id!=a.Room.UserId && i.Control=="agent").Select(i=>i.Id).Order().ToArray();
        var basis=CallPlan.Hash(new{a.Stamp,muted,route=Selection(db,a).Key,
            requests=db.Set<GroupRequest>().Where(r=>r.ConversationId==id).Max(r=>(long?)r.Number)});
        return new(id,a.Version.Label,true,actors,!muted && a.Version.Model!="off",busy,basis);
    }

    internal static void AppendLife(Store db,LifeDelivery d,string text)
    {
        var member=Check(db,d.RoomId,true).Members.Single(m=>m.Id==d.ActorId);
        db.GroupPosts.Add(new(d.Id,d.RoomId,d.Sequence,d.ActorId,d.GroupOperationId!.Value,DateTimeOffset.UtcNow));
        db.GroupVersions.Add(new(d.Id,1,text,member.Label,member.Avatar));
    }
}
