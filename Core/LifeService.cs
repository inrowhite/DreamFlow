using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record LifeSlot(Guid Id,string Kind,string? Date,string Start,string End,string Activity,string Place,int Busy);
public record LifePersonal(string Mood="",string? Until=null,string Focus="",string Goal="",string Ongoing="",
    int Initiative=1,int Sharing=1,string Preference="any",Target? Model=null,
    int ReplySpeed=1,int Tone=1,int Openness=1,int Length=1);
public record LifePolicy(Guid RoomId,bool Enabled=true,bool Quiet=false,int Limit=60,string Pace="mixed",int CooldownMinutes=15);
public record LifeNow(string Activity,string Place,int Busy,string Mood);
public record LifeActor(Guid Id,string Name,string? Environment=null,string? Control=null,LifeNow? Now=null,
    LifePersonal? Profile=null,LifeSlot[]? Slots=null);
public record LifeDaily(int Requests,int Limit,int Delivered,decimal Settled,int Pending,string Currency);
public record LifeUsage(LifeDaily? Simulation,LifeDaily? Online);
public record LifeView(Guid BranchId,string World,string Branch,string Story,string Stamp,bool Paused,bool Author,
    Guid? ViewerId,Guid UserId,LifeActor[] Actors,LifeRoom[] Rooms,LifeEventsView Events,LifePolicy[] Policies,
    Target? Director,Target? ActorModel,LifeUsage? Usage,int Pending,LifeRound[] Rounds,bool Observer=false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LifeEdit(Guid BranchId,string Stamp,string Action,Guid? ActorId=null,LifePersonal? Profile=null,
    LifeSlot[]? Slots=null,LifePolicy? Policy=null,Target? Director=null,Target? ActorModel=null);
public record LifeEventEdit(Guid BranchId,string Stamp,string Viewer,LifeEventCommand Command);
public record LifeNotice(string Notice);
internal sealed record LifeScope(Branch Branch,World World,BranchClock Clock,ClockTarget Target,
    CharacterInstance User,CharacterInstance[] Actors,string Stamp);
internal record LifeDue(Guid Id,long StoryTicks,Guid Revision);

public sealed partial class LifeService : IDisposable
{
    readonly Profile profile;
    readonly ModelCallExecutor simulation;
    readonly ModelCallExecutor? online;
    readonly Func<Task>? notify;
    readonly LifeQueue queue;
    const string Calendar="yyyy-MM-dd'T'HH:mm:ss";
    static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
    static CatalogError Outdated()=>new("分支、参与者或生活资料已变化，请重新读取后核对。");

    public LifeService(Profile p,ModelCallExecutor simulation,ModelCallExecutor? online=null,Func<Task>? notify=null)
    {
        if(simulation.Profile!=p || simulation.Online || online!=null && (!online.Online || online.Profile!=p))
            throw new ArgumentException("生活服务和执行器必须使用同一资料库。");
        profile=p;
        this.simulation=simulation;
        this.online=online;
        this.notify=notify;
        // 在恢复旧任务以前先检查本库的调度所有者。另一服务不能把在途任务误认成崩溃。
        lock(Writes.Gate)
        {
            CheckOwner();
            queue=new(p,Notify);
        }
    }

    async Task Notify()
    {
        if(notify!=null)try {await notify();} catch(Exception){ /* 已提交结果可通过重读获取。 */ }
    }

    public void Wake()
    {
        queue.Wake();
        lock(changed)if(!disposed && worker!=null && changed.CurrentCount==0)changed.Release();
    }
    public void Dispose()
    {
        lock(Writes.Gate)
        {
            if(disposed)return;
            disposed=true;
            authority?.Revoke();
        }
        queue.Shutdown();
        try{worker?.GetAwaiter().GetResult();}
        finally
        {
            lock(Writes.Gate)ReleaseOwner();
            queue.Dispose();
            lock(changed)changed.Dispose();
        }
    }

    sealed record Book(Dictionary<Guid,LifePersonal> Profiles,Dictionary<Guid,LifeSlot[]> Slots,
        Dictionary<Guid,LifePolicy> Policies);
    static Book Settings(Store db,Guid branch)=>db.Set<LifeSetting>().Find(branch) is {} row?
        JsonSerializer.Deserialize<Book>(row.Content)??throw new InvalidDataException():new([],[],[]);
    static ChatSetting? Model(Store db,string key)=>db.Settings.Find(key) is {} row?
        JsonSerializer.Deserialize<ChatSetting>(row.Value):null;
    static LifePersonal Personal(Store db,Book book,Guid actor)=>
        (book.Profiles.GetValueOrDefault(actor)??new()) with {Model=Model(db,$"chat.actor.{actor:N}")?.Target};

    internal static LifeScope Scope(Store db,Guid branchId)
    {
        var target=db.ClockTargets.Single();
        if(target.BranchId!=branchId || BranchClocks.Current(db,target) is not {} clock ||
            db.Branches.Find(branchId) is not {Purpose:"life"} branch ||
            db.Worlds.Find(branch.WorldId) is not {Archived:false} world || clock.WorldId!=world.Id)
            throw new CatalogError("请先在后台时钟中选择这个生活分支。");
        var rows=db.Instances.Where(i=>i.BranchId==branchId).OrderBy(i=>i.Id).ToArray();
        var valid=rows.Where(i=>LifeContact.Valid(db,world,branch,i) && !Archives.Paused(db,i)).ToArray();
        var user=valid.SingleOrDefault(i=>i.CardRevisionId==null)??throw Outdated();
        var actors=valid.Where(i=>i.CardRevisionId!=null).ToArray();
        var ids=actors.Select(i=>i.Id).ToArray();
        var stamp=CallPlan.Hash(new {
            target,branch,world.Revision,user,roster=People.Revision(db),
            actors=actors.Select(i=>new{i.Id,i.Revision,i.AuthorizationRevision,i.EnvironmentId,i.CardRevisionId,i.Control}),
            epochs=db.ChatStates.Where(s=>ids.Contains(s.InstanceId)).OrderBy(s=>s.InstanceId).ToArray(),
            dialogs=db.ConversationScopes.Where(c=>c.BranchId==branchId).OrderBy(c=>c.Id).ToArray(),
            contacts=db.InitialRelations.Where(r=>r.BranchId==branchId).OrderBy(r=>r.Id).ToArray(),
            settings=db.Set<LifeSetting>().Find(branchId)?.Revision,
            models=actors.Select(i=>Model(db,$"chat.actor.{i.Id:N}")?.Revision),
            director=Model(db,$"life.director.{world.Id:N}")?.Revision,actor=Model(db,$"chat.world.{world.Id:N}")?.Revision,
            events=EventStamp(db,branchId),agents=Agents.Load(db).Revision,
            opportunities=db.Set<LifeTopic>().Count(t=>t.BranchId==branchId),
            rooms=LifeChat.Rooms(db,branchId).OrderBy(r=>r.Id).Select(r=>new{r.Id,r.Stamp})
        });
        return new(branch,world,clock,target,user,actors,stamp);
    }

    static void RequireRunning(LifeScope scope)
    {
        if(scope.Clock.Paused || scope.Target.Sleeping)
            throw new CatalogError("后台已暂停。请先恢复，已有资料和手动聊天不受影响。");
    }
    static LifeScope Checked(Store db,Guid id,string stamp)
    {
        if(db.ClockRecoveryPending)throw Outdated();
        var scope=Scope(db,id);
        if(scope.Stamp!=stamp)throw Outdated();
        return scope;
    }

    static int Minutes(string text)
    {
        if(text=="24:00")return 1440;
        if(!TimeOnly.TryParseExact(text,"HH:mm",Invariant,DateTimeStyles.None,out var t))
            throw new CatalogError("请使用 24 小时时间，例如 08:30。");
        return t.Hour*60+t.Minute;
    }
    static bool Date(string? text)=>DateOnly.TryParseExact(text,"yyyy-MM-dd",Invariant,DateTimeStyles.None,out _);
    static bool Text(string? value,int max)=>value!=null && value.Length<=max && !value.Contains('\0');

    static LifeSlot[] ValidSlots(LifeSlot[]? input)
    {
        if(input==null || input.Length>128 || input.Any(x=>x==null || x.Id==Guid.Empty) ||
            input.Select(x=>x.Id).Distinct().Count()!=input.Length)throw new CatalogError("每人最多 128 段安排，请核对各段编号。");
        foreach(var slot in input)
        {
            if(slot.Kind is not ("work" or "rest" or "date" or "temporary") ||
                (slot.Kind is "date" or "temporary"?!Date(slot.Date):slot.Date!=null) ||
                slot.Busy is <0 or >2 || !Text(slot.Activity,80) || string.IsNullOrWhiteSpace(slot.Activity) ||
                !Text(slot.Place,80) || Minutes(slot.Start)>=Minutes(slot.End))
                throw new CatalogError("请核对日期、活动和时段，跨午夜的安排需要分开填写。");
        }
        foreach(var group in input.GroupBy(s=>(s.Kind,s.Date)))
        {
            int end=0;
            foreach(var slot in group.OrderBy(s=>s.Start,StringComparer.Ordinal))
            {
                if(Minutes(slot.Start)<end)throw new CatalogError("同一层的安排发生重叠。请调整时间或撤销冲突安排。");
                end=Minutes(slot.End);
            }
        }
        return input.OrderBy(s=>s.Date).ThenBy(s=>s.Start).ToArray();
    }

    static bool LiveMood(LifePersonal p,DateTime at)=>p.Until==null ||
        DateTime.TryParseExact(p.Until,Calendar,Invariant,DateTimeStyles.None,out var end) && end>at;
    internal static LifeNow Now(Store db,LifeScope scope,Guid actor)
    {
        var book=Settings(db,scope.Branch.Id);
        var p=Personal(db,book,actor);
        return At(book,p,actor,new DateTime(scope.Clock.StoryTicks));
    }

    static LifeNow At(Book book,LifePersonal p,Guid actor,DateTime at)
    {
        string day=at.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday?"rest":"work";
        int minute=at.Hour*60+at.Minute;
        var active=(book.Slots.GetValueOrDefault(actor)??[]).Where(s=>
            (s.Date==null?s.Kind==day:s.Date==at.ToString("yyyy-MM-dd",Invariant)) &&
            Minutes(s.Start)<=minute && minute<Minutes(s.End))
            .OrderByDescending(s=>s.Kind=="temporary"?2:s.Kind=="date"?1:0).FirstOrDefault();
        return new(active?.Activity??"自由安排",active?.Place??"",active?.Busy??0,LiveMood(p,at)?p.Mood:"");
    }

    static Guid? Viewer(LifeScope scope,string? viewer)
    {
        if(viewer=="author")return null;
        if(viewer is null or "me")return scope.User.Id;
        if(Guid.TryParse(viewer,out var id) && scope.Actors.Any(i=>i.Id==id))return id;
        throw Outdated();
    }

    // 管理名称不等于可见称呼。只有同一会话当前双方可见的称呼可以用于参与者视角。
    static string VisibleName(Store db,LifeScope scope,Guid actor,Guid viewer)
    {
        if(viewer==scope.User.Id)
        {
            var direct=db.ChatThreads.SingleOrDefault(t=>t.Kind=="private" && t.BranchId==scope.Branch.Id &&
                t.UserId==viewer && t.ActorId==actor);
            if(direct!=null && !Archives.Own(db,"private",direct.Id))return direct.Label;
        }
        var revisions=db.GroupRevisions.Where(v=>db.GroupRooms.Any(g=>g.Id==v.ConversationId &&
            g.BranchId==scope.Branch.Id) && !db.GroupRevisions.Any(n=>n.ConversationId==v.ConversationId &&
                n.Number>v.Number)).OrderBy(v=>v.ConversationId).Select(v=>new{v.Id,v.ConversationId}).ToArray();
        foreach(var revision in revisions)
            if(!Archives.Own(db,"group",revision.ConversationId) && db.GroupEntries.Find(revision.Id,viewer)!=null &&
                db.GroupEntries.Find(revision.Id,actor) is {} entry)return entry.Label;
        return "人物 · "+actor.ToString("N")[..6];
    }

    static LifeDaily? Totals(Store db,bool live,DateOnly day)
    {
        try
        {
            var budget=Billing.ReadSettings(db,live);
            var rows=db.Charges(live).Where(c=>c.Day==day && c.State!="released").ToArray();
            var sent=rows.Count(c=>c.State!="reserved" && c.Details.Quote.Request.Background);
            return new(sent,budget.BackgroundLimit,db.Set<LifeDelivery>().Count(d=>d.Day==day && d.Online==live),
                rows.Sum(c=>c.Amount??0),rows.Count(c=>c.State=="pending"),budget.Currency);
        }
        catch(Exception e) when(e is JsonException or InvalidDataException or CatalogError){return null;}
    }

    public LifeView Read(Guid branchId,string viewer="me")
    {
        using var db=new Store(profile.Database){ClockTime=profile.ClockTime,ClockRecoveryPending=BranchClocks.RecoveryPending(profile)};
        using var snapshot=db.ReadSnapshot();
        var scope=Scope(db,branchId);
        if(viewer=="observer")
        {
            // 旁观不是本人身份。只能读取已对本人的明确转述片段，不读取作者勾选为可公开的原文。
            var disclosed=Events(db,scope,scope.User.Id).Items.Where(e=>e.Kind=="heard").ToArray();
            var world=db.WorldRevisions.Where(r=>r.WorldId==scope.World.Id).OrderByDescending(r=>r.Number).First().Name;
            return new(branchId,world,scope.Branch.Name,new DateTime(scope.Clock.StoryTicks).ToString(Calendar,Invariant),
                CallPlan.Hash(disclosed),scope.Clock.Paused || scope.Target.Sleeping || db.ClockRecoveryPending,false,null,
                Guid.Empty,[],[],new(disclosed,0),[],null,null,null,0,[],true);
        }
        var who=Viewer(scope,viewer);
        bool author=who==null;
        var book=Settings(db,branchId);
        var date=new DateTime(scope.Clock.StoryTicks);
        var today=DateOnly.FromDateTime(profile.ClockTime.GetLocalNow().DateTime);
        var actors=scope.Actors.Select(i=>{
            if(who is Guid viewerId)return new LifeActor(i.Id,VisibleName(db,scope,i.Id,viewerId));
            var name=db.CardRevisions.Find(i.CardRevisionId!.Value)!.Name;
            var env=db.LifeEnvironments.Find(i.EnvironmentId!.Value)!;
            var place=db.WorldRevisions.Find(env.SourceRevisionId)!.Name;
            var p=Personal(db,book,i.Id);
            if(!LiveMood(p,date))p=p with {Mood="",Until=null};
            return new(i.Id,name,place,i.Control,Now(db,scope,i.Id),p,book.Slots.GetValueOrDefault(i.Id)??[]);
        }).OrderBy(a=>a.Name).ToArray();
        var rooms=author?LifeChat.Rooms(db,branchId):[];
        var title=db.WorldRevisions.Where(r=>r.WorldId==scope.World.Id).OrderByDescending(r=>r.Number).First().Name;
        var events=Events(db,scope,who);
        return new(branchId,title,scope.Branch.Name,date.ToString(Calendar,Invariant),scope.Stamp,
            scope.Clock.Paused || scope.Target.Sleeping || db.ClockRecoveryPending,author,who,scope.User.Id,actors,rooms,events,
            rooms.Select(r=>book.Policies.GetValueOrDefault(r.Id)??new LifePolicy(r.Id)).ToArray(),
            author?Model(db,$"life.director.{scope.World.Id:N}")?.Target:null,author?Model(db,$"chat.world.{scope.World.Id:N}")?.Target:null,
            author?new(Totals(db,false,today),Totals(db,true,today)):null,events.Pending,
            author?Rounds(db,scope,rooms):[]);
    }

    static void SetModel(Store db,string key,Target? target)
    {
        if(target!=null && target!=Agents.Demo && (db.Providers.Find(target.Provider) is not {} row ||
            !ModelCatalog.Decode(row).Models.Any(m=>m.ModelId==target.Model)))throw new CatalogError("目标模型不可用，请重新选择。");
        if(Model(db,key)?.Target!=target)Workspace.Write(db,key,JsonSerializer.Serialize(new ChatSetting(Guid.NewGuid(),target)));
    }

    public LifeNotice Edit(LifeEdit edit)
    {
        var result=Writes.Run(profile,db=>{
            var scope=Checked(db,edit.BranchId,edit.Stamp);
            var book=Settings(db,edit.BranchId);
            Guid Actor()=>edit.ActorId is Guid id && scope.Actors.Any(i=>i.Id==id)?id:throw Outdated();
            switch(edit.Action)
            {
                case "check":
                    RequireRunning(scope);
                    LifeQueue.Check(db,scope.Target,scope.Clock);
                    return new LifeNotice("已核对到期安排。未选择的活动保留待办，不会自动参与。");
                case "profile" when edit.Profile is {} p:
                    if(new[]{p.Initiative,p.Sharing,p.ReplySpeed,p.Tone,p.Openness,p.Length}.Any(n=>n is <0 or >2) ||
                        p.Preference is not ("any" or "private" or "group") ||
                        !Text(p.Mood,80) || !Text(p.Focus,500) || !Text(p.Goal,500) || !Text(p.Ongoing,500) ||
                        p.Until!=null && (!DateTime.TryParseExact(p.Until,[Calendar,"yyyy-MM-dd'T'HH:mm"],Invariant,
                            DateTimeStyles.None,out var until) || until.Ticks<=scope.Clock.StoryTicks))
                        throw new CatalogError("请核对人物状态。临时情绪的失效时间应晚于当前故事时间。");
                    SetModel(db,$"chat.actor.{Actor():N}",p.Model);
                    book.Profiles[Actor()]=p with {Model=null,Until=p.Until is {Length:16}?p.Until+":00":p.Until};
                    break;
                case "slots":
                    book.Slots[Actor()]=ValidSlots(edit.Slots);
                    break;
                case "policy" when edit.Policy is {CooldownMinutes:>=0 and <=1440} policy && policy.Limit is >=0 and <=1000 &&
                    policy.Pace is "mixed" or "instant" && LifeChat.Rooms(db,edit.BranchId).Any(r=>r.Id==policy.RoomId):
                    book.Policies[policy.RoomId]=policy;
                    break;
                case "models":
                    SetModel(db,$"life.director.{scope.World.Id:N}",edit.Director);
                    SetModel(db,$"chat.world.{scope.World.Id:N}",edit.ActorModel);
                    break;
                default:throw Outdated();
            }
            var next=new LifeSetting(edit.BranchId,Guid.NewGuid(),JsonSerializer.Serialize(book));
            if(db.Set<LifeSetting>().Find(edit.BranchId) is {} old)db.Entry(old).CurrentValues.SetValues(next);
            else db.Add(next);
            return new LifeNotice("已保存生活设置。");
        });
        Wake();
        _=Notify();
        return result;
    }

    public LifeNotice Event(LifeEventEdit edit)
    {
        var result=Writes.Run(profile,db=>{
            var scope=Checked(db,edit.BranchId,edit.Stamp);
            var who=Viewer(scope,edit.Viewer);
            if(edit.Command==null || who!=null && (who!=scope.User.Id ||
                edit.Command.Action is not ("enter" or "act" or "finish" or "summary")))throw Outdated();
            if(edit.Command.Action is "simulate" or "enter" or "act" or "finish" or "summary" or "approve" or "choice")
                RequireRunning(scope);
            var notice=EventAction(db,scope,edit.Command,who);
            db.SaveChanges();
            LifeQueue.Reconcile(db,scope,Appointments(db,edit.BranchId));
            return new LifeNotice(notice);
        });
        Wake();
        _=Notify();
        return result;
    }
}
