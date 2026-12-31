using System.Text;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record LifeStatus(Guid? BranchId,Guid Revision,int Pending,LifeUsage Usage,bool Automatic,string Reason,
    LifeQueueStatus Queue,LifeControl Control);

public sealed partial class LifeService
{
    public LifeStatus Status()
    {
        lock(Writes.Gate)return ReadStatus();
    }

    LifeStatus ReadStatus()
    {
        using var db=new Store(profile.Database){ClockTime=profile.ClockTime,
            ClockRecoveryPending=BranchClocks.RecoveryPending(profile)};
        using var snapshot=db.ReadSnapshot();
        var target=db.ClockTargets.Single();
        int pending=0;
        LifeScope? scope=null;
        LifeQueueStatus queueStatus=new(0,0,0,null);
        if(target.BranchId is Guid id)
        {
            scope=Scope(db,id);
            pending=Events(db,scope,scope.User.Id).Pending;
            queueStatus=QueueStatus(db,scope);
        }
        var day=DateOnly.FromDateTime(profile.ClockTime.GetLocalNow().DateTime);
        var control=Control(db,scope,target,day,out string reason);
        return new(target.BranchId,target.Revision,pending,new(Totals(db,false,day),Totals(db,true,day)),
            control.Generation!=null && !paused,reason,queueStatus,control);
    }

    internal sealed record SocialChoice(Guid Actor,LifeRoom Room,Guid Topic,string Kind,int Round,int Score);
    sealed record LatestInput(Guid Id,long Sequence);

    static LatestInput? LastInput(Store db,LifeRoom room,Guid me)
    {
        if(!room.Group)return db.ChatMessages.Where(m=>m.ConversationId==room.Id && m.SenderId==me && !m.Disabled)
            .OrderByDescending(m=>m.Sequence).Select(m=>new LatestInput(m.Id,m.Sequence)).FirstOrDefault();
        var revision=db.GroupRevisions.Where(r=>r.ConversationId==room.Id).OrderByDescending(r=>r.Number).First();
        long first=db.GroupEntries.Where(e=>e.RevisionId==revision.Id).Max(e=>e.Joined);
        return db.GroupPosts.Where(m=>m.ConversationId==room.Id && m.SenderId==me && m.Sequence>=first &&
            db.Set<GroupActive>().Any(v=>v.MessageId==m.Id)).OrderByDescending(m=>m.Sequence)
            .Select(m=>new LatestInput(m.Id,m.Sequence)).FirstOrDefault();
    }

    // 决策只使用已授权的标识和本地条件。禁止把动机文本和参与者的私密状态拼入共享提示词。
    internal static SocialChoice? Decide(Store db,LifeScope scope,LifeRequest input,DateOnly day,out string reason,
        LifeAuthority? grant=null)
    {
        var settings=Settings(db,scope.Branch.Id);
        var now=db.ClockTime.GetUtcNow().UtcTicks;
        var history=db.Set<LifeTopic>().AsNoTracking().Where(t=>t.BranchId==scope.Branch.Id)
            .OrderByDescending(t=>t.Posted).ThenByDescending(t=>t.Boundary).ToArray();
        var rooms=LifeChat.Rooms(db,scope.Branch.Id);
        var choices=new List<SocialChoice>();
        reason="没有合适的会话，或人物正在处理其他消息。";
        foreach(var room in rooms.Where(r=>grant==null?input.RoomId==null || input.RoomId==r.Id:grant.Rooms.Contains(r.Id)))
        {
            var policy=Policy(db,scope,room);
            var audience=LifeChat.Listeners(db,room.Id);
            var last=history.Where(t=>t.RoomId==room.Id).OrderByDescending(t=>t.Boundary)
                .ThenByDescending(t=>t.Round).FirstOrDefault();
            var inputLine=LastInput(db,room,scope.User.Id);
            foreach(var id in room.Actors.Where(a=>input.ActorId==Guid.Empty || a==input.ActorId))
            {
                if(!Allowed(db,scope,room,id,day))
                {
                    reason=!policy.Enabled || policy.Quiet?"会话已关闭主动互动或开启免打扰。":"会话已达今日主动消息上限。";
                    continue;
                }
                var person=Personal(db,settings,id);
                var state=Now(db,scope,id);
                if(person.Initiative==0 || person.Sharing==0 || state.Busy==2 || state.Busy==1 && person.Initiative<2)
                {
                    reason="当前忙碌或没有分享意愿。";
                    continue;
                }
                var previous=history.FirstOrDefault(t=>t.ActorId==id);
                if(previous!=null && now-previous.Posted<TimeSpan.TicksPerMinute*policy.CooldownMinutes)
                {
                    reason="人物仍在冷却期，稍后再试。";
                    continue;
                }
                bool known=db.InitialRelations.Any(r=>r.BranchId==scope.Branch.Id &&
                    (r.FromId==id && audience.Contains(r.ToId) || r.ToId==id && audience.Contains(r.FromId)));
                if(!known && person.Openness==0)
                {
                    reason="尚不熟悉，人物暂时选择旁听。";
                    continue;
                }
                var fact=Shareable(db,scope,id,audience);
                var focused=!string.IsNullOrWhiteSpace(person.Focus) || !string.IsNullOrWhiteSpace(person.Ongoing)
                    || !string.IsNullOrWhiteSpace(person.Goal);
                // 冷却结束不等于有新话题。新输入按实际消息序号判断，重开、改偏好与 AI 接话不重置。
                Guid topic;
                string kind;
                int round=1;
                if(fact is Guid source && !history.Any(t=>t.Kind!="legacy" && t.Topic==source) &&
                    !db.Set<LifeRun>().Any(r=>r.LegacyEvent==source))
                {
                    topic=source;
                    kind="event";
                }
                else if(inputLine!=null && inputLine.Sequence>(last?.Boundary??0) && person.Tone>0)
                {
                    topic=inputLine.Id;
                    kind="input";
                }
                else if(room.Group && last is {Silent:false,Round:<3} && last.ActorId!=id &&
                    last.Kind!="legacy" && person.Tone>0 && (known || person.Openness==2) &&
                    !history.Any(t=>t.Topic==last.Topic && t.ActorId==id) && (person.Tone==2 || focused))
                {
                    topic=last.Topic;
                    kind="reply";
                    round=last.Round+1;
                }
                else if(previous==null && last==null && focused)
                {
                    topic=id;
                    kind="interest";
                }
                else
                {
                    reason=previous!=null || last!=null?"当前话题已分享或已结束，等待新输入或独立事件。":"暂无适合分享的近况。";
                    continue;
                }
                // 自动机会不重试已实发但失效、失败或被打断的同一来源。前台另行预览不沿用旧授权。
                if(grant!=null && (!grant.Allows(db,scope,room.Id,id) ||
                    db.Set<LifeJob>().Any(j=>j.Background && j.Kind=="speak" && j.BranchId==scope.Branch.Id &&
                        j.Source==topic && j.ActorId==id && db.ModelCalls.Any(c=>c.Id==j.TaskId && c.Sent!=null))))continue;
                int score=person.Initiative+person.Sharing+(known?2:0)-state.Busy+
                    ((room.Group?"group":"private")==person.Preference?6:0)+
                    (kind=="event"?4:kind=="input"?3:kind=="reply"?person.Tone:0);
                choices.Add(new(id,room,topic,kind,round,score));
            }
        }
        var ranked=choices.OrderByDescending(c=>c.Score).ThenBy(c=>c.Room.Id).ThenBy(c=>c.Actor);
        if(grant==null)return ranked.FirstOrDefault();
        // 按人物和动机先选渠道，再由到期的会话领取。不会让高频群消费另一个群的机会。
        return ranked.DistinctBy(c=>(c.Actor,c.Topic)).FirstOrDefault(c=>c.Room.Id==input.RoomId);
    }

    static void RecordTopic(Store db,Ticket ticket,LifeScope scope,bool silent)
    {
        var pick=ticket.Choice??throw Outdated();
        var selected=Decide(db,scope,ticket.Input,ticket.Day,out _);
        if(selected==null || selected.Actor!=pick.Actor || selected.Room.Id!=pick.Room.Id ||
            selected.Topic!=pick.Topic || selected.Round!=pick.Round || selected.Kind!=pick.Kind)throw Outdated();
        var last=db.ConversationScopes.Find(pick.Room.Id)!.LastSequence;
        db.Add(new LifeTopic(ticket.Plan.OperationId,scope.Branch.Id,pick.Room.Id,pick.Actor,pick.Topic,pick.Kind,
            pick.Round,last+(silent?0:1),db.ClockTime.GetUtcNow().UtcTicks,silent));
        db.SaveChanges();
    }

    static void TrackLine(Store db,LifeJob job,int ordinal,string text)
    {
        var normalized=new string(text.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c) &&
            !char.IsPunctuation(c)).ToArray()).ToUpperInvariant();
        if(normalized.Length==0)throw new CatalogError("发言没有有效内容。");
        var key=CallPlan.Hash(normalized);
        var posted=db.ClockTime.GetUtcNow().UtcTicks;
        var from=posted-TimeSpan.TicksPerDay;
        if(db.Set<LifeLine>().Any(l=>l.BranchId==job.BranchId && l.Fingerprint==key &&
            l.RoomId!=job.RoomId && l.Posted>=from))throw new CatalogError("相同内容已在其他会话分享，未重复送达。");
        var sent=db.Set<LifeDelivery>().Single(d=>d.OperationId==job.Id && d.Ordinal==ordinal);
        db.Add(new LifeLine(sent.Id,job.BranchId,sent.RoomId,key,posted));
    }

    async Task WaitForLine(Ticket ticket,bool following)
    {
        if(ticket.Room is not Guid room)return;
        TimeSpan delay;
        using(var db=new Store(profile.Database){ClockTime=profile.ClockTime})
        using(db.ReadSnapshot())
            delay=Pace(db,ticket.Input.BranchId,room,ticket.Input.ActorId,following);
        if(delay>TimeSpan.Zero)await Task.Delay(delay,queue.Closing);
    }
}
