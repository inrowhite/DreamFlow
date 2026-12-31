using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

// 进程内授权，绑定一个运行代次和限定的一组人物、会话及预算。不会序列化或从任务、配置恢复。
// 用户入口只接受内置的本机模拟器。隔离协议测试另需保留域名与内存传输。
internal sealed class LifeAuthority
{
    readonly ModelCallExecutor engine;
    readonly Guid providerRevision,budgetRevision,agents;
    readonly string participants;
    readonly Dictionary<Guid,Guid?> epochs;
    readonly Dictionary<Guid,Guid[]> members;
    int closed;
    internal Guid Branch {get;}
    internal Guid Generation {get;}
    internal Guid Session {get;}=Guid.NewGuid();
    internal long? Anchor {get;}
    readonly string? binding;
    internal Target Target {get;}
    internal bool Online=>engine.Online;
    internal TimeSpan Interval {get;}
    internal bool Enabled=>Volatile.Read(ref closed)==0;
    internal void Revoke()=>Interlocked.Exchange(ref closed,1);
    internal IEnumerable<Guid> Rooms=>members.Keys;
    internal bool BelongsTo(ModelCallExecutor executor)=>executor==engine;
    static string Participants(LifeScope scope)=>CallPlan.Hash(scope.Actors.Append(scope.User)
        .Select(i=>new{i.Id,i.Revision,i.AuthorizationRevision,i.Control,i.EnvironmentId,i.Participation,i.CardRevisionId}));

    internal LifeAuthority(ModelCallExecutor executor,Guid branch,Guid generation,Target target,
        IReadOnlyCollection<Guid> rooms,TimeSpan interval,bool localSession=false)
    {
        if(!executor.IsIsolated || rooms.Count is <1 or >64 || interval<TimeSpan.FromSeconds(1) ||
            interval>TimeSpan.FromDays(1) || executor.Online==(target==Agents.Demo) ||
            localSession && (!executor.IsLocalSimulation || target!=Agents.Demo))
            throw new CatalogError("缺少有效的隔离调度授权。");
        engine=executor; Branch=branch; Generation=generation; Target=target; Interval=interval;
        using var db=new Store(engine.Profile.Database){ClockTime=engine.Profile.ClockTime,
            ClockRecoveryPending=BranchClocks.RecoveryPending(engine.Profile)};
        using var tx=db.ReadSnapshot();
        var scope=LifeService.Scope(db,branch);
        if(scope.Target.Revision!=generation || scope.Target.Sleeping || scope.Clock.Paused ||
            db.ClockRecoveryPending || scope.Clock.Mode!="real")throw new CatalogError("分支尚未运行。");
        if(Online)
        {
            var row=db.Providers.Find(target.Provider)??throw new CatalogError("模型不可用。");
            if(!new Uri(ModelCatalog.Decode(row).Address).Host.EndsWith(".invalid",StringComparison.OrdinalIgnoreCase))
                throw new CatalogError("禁止后台真实投递。");
            providerRevision=row.Revision;
        }
        agents=Agents.Load(db).Revision;
        budgetRevision=engine.Ledger.Settings(db).Revision;
        participants=Participants(scope);
        members=LifeChat.Rooms(db,branch).Where(r=>rooms.Contains(r.Id)).ToDictionary(r=>r.Id,r=>r.Actors);
        if(members.Count!=rooms.Count)throw new CatalogError("授权会话已变化。");
        epochs=members.Keys.ToDictionary(id=>id,id=>db.Set<LifeRoomEpoch>().Find(id)?.Revision);
        if(localSession)
        {
            binding=LifeService.BindScope(db,scope,members.Keys);
            Anchor=scope.Clock.StoryTicks;
        }
    }

    internal bool Current(Store db,LifeScope scope)=>Enabled && Matches(db,scope);
    internal bool Matches(Store db,LifeScope scope)=>scope.Target.Revision==Generation &&
        scope.Branch.Id==Branch && !db.ClockRecoveryPending && !scope.Target.Sleeping && !scope.Clock.Paused &&
        scope.Clock.Mode=="real" && Agents.Load(db).Revision==agents && Participants(scope)==participants &&
        engine.Ledger.Settings(db).Revision==budgetRevision &&
        (binding==null || binding==LifeService.BindScope(db,scope,members.Keys)) &&
        (!Online || db.Providers.Find(Target.Provider)?.Revision==providerRevision);
    internal bool Allows(Store db,LifeScope scope,Guid room,Guid actor)=>Current(db,scope) &&
        members.TryGetValue(room,out var actors) && actors.Contains(actor) &&
        db.Set<LifeRoomEpoch>().Find(room)?.Revision==epochs[room] &&
        !db.Set<LifeOccurrence>().Any(e=>e.BranchId==scope.Branch.Id &&
            (e.State=="active" || e.State=="planned" && e.StoryTicks<=scope.Clock.StoryTicks &&
                e.StoryTicks>scope.Clock.StoryTicks-TimeSpan.TicksPerHour) &&
            db.Set<LifeExperience>().Any(k=>k.EventId==e.Id && k.ActorId==actor && k.ToldBy==null)) &&
        LifeChat.Rooms(db,Branch).Any(r=>r.Id==room && r.Actors.Contains(actor));
    internal bool Covers(Store db,Billing ledger,Quote q)=>Enabled && engine.IsIsolated &&
        ledger==engine.Ledger && q.Request.Background && q.Request.Test==null && !q.NeedsConfirmation &&
        new Target(q.Request.Provider,q.Request.Model)==Target && q.ProviderRevision==providerRevision &&
        q.BudgetRevision==budgetRevision && Current(db,LifeService.Scope(db,Branch));
}

public sealed partial class LifeService
{
    LifeAuthority? authority;
    Task? worker;
    readonly SemaphoreSlim changed=new(0,1);
    string? held;
    Guid? previousSource;

    internal LifeService(Profile p,ModelCallExecutor local,ModelCallExecutor? remote,LifeAuthority grant,
        Func<Task>? notify=null) : this(p,local,remote,notify)
    {
        if(!grant.Enabled || !grant.BelongsTo(grant.Online?remote!:local))
        {
            Dispose();
            throw new CatalogError("后台授权不属于本资料库。");
        }
        lock(Writes.Gate)Launch(grant);
    }

    // 一项来源在一个故事时段只占一个批次。新起点只安排未来工作，旧批准与错过的时段不重放。
    static Guid BatchKey(Guid generation,long planned)=>new(Convert.FromHexString(CallPlan.Hash(new{generation,planned}))[..16]);

    static void ScheduleNext(Store db,LifeScope scope,LifeAuthority grant,Guid source,string kind,long now)
    {
        long interval=grant.Interval.Ticks*(kind=="note"?4:1);
        long start=grant.Anchor??0;
        long next=start+((Math.Max(now,start)-start)/interval+1)*interval;
        if(next>DateTime.MaxValue.Ticks)return;
        var batch=BatchKey(grant.Session,next);
        if(db.Set<LifeJob>().Any(j=>j.BranchId==grant.Branch && j.Kind==kind && j.Source==source && j.Batch==batch))return;
        var id=Guid.NewGuid();
        db.Add(new LifeJob(id,grant.Branch,null,kind=="opportunity"?source:null,kind,source,batch,next,next,
            db.ClockTime.GetUtcNow().UtcTicks,kind=="note"?4:3,"ready",Guid.NewGuid(),scope.Target.Revision,Background:true));
    }

    (LifeJob? Job,TimeSpan Wait) Claim(Store db,LifeAuthority grant)
    {
        if(authority!=grant || !grant.Enabled)return (null,Timeout.InfiniteTimeSpan);
        var rows=db.Set<LifeJob>().Where(j=>j.BranchId==grant.Branch && j.Background &&
            (j.Kind=="opportunity" || j.Kind=="note") && j.State=="ready").ToArray();
        var target=db.ClockTargets.Single();
        if(target.BranchId!=grant.Branch || target.Revision!=grant.Generation ||
            !grant.Current(db,Scope(db,grant.Branch)))
        {
            foreach(var job in rows)LifeQueue.State(db,job,"skipped");
            grant.Revoke();
            return (null,Timeout.InfiniteTimeSpan);
        }
        var scope=Scope(db,grant.Branch);
        var now=scope.Clock.StoryTicks;
        foreach(var source in grant.Rooms.Append(grant.Branch))
        {
            var kind=source==grant.Branch?"note":"opportunity";
            if(!rows.Any(j=>j.Source==source && j.Kind==kind))ScheduleNext(db,scope,grant,source,kind,now);
        }
        db.SaveChanges();
        var scheduled=db.Set<LifeJob>().Where(j=>j.BranchId==grant.Branch && j.Background &&
            j.State=="ready" && (j.Kind=="opportunity" || j.Kind=="note")).ToArray();
        var due=scheduled.Where(j=>j.Wake<=now).ToArray();
        if(due.Length==0)
        {
            var wake=scheduled.Select(j=>j.Wake).DefaultIfEmpty(DateTime.MaxValue.Ticks).Min();
            return (null,TimeSpan.FromTicks(Math.Clamp(wake-now,TimeSpan.TicksPerMillisecond*50,TimeSpan.TicksPerDay)));
        }
        if(db.Set<LifeJob>().Any(j=>!j.Background && j.Kind!="appointment" &&
            (j.State=="ready" || j.State=="running" || j.State=="delivering")))
            return (null,TimeSpan.FromMilliseconds(300));
        var item=LifeQueue.Pick(due,previousSource,db.ClockTime.GetUtcNow().UtcTicks)!;
        previousSource=item.Source;
        bool missed=item.ClockRevision!=grant.Generation || now-item.Wake>grant.Interval.Ticks;
        LifeQueue.State(db,item,missed?"skipped":"running");
        ScheduleNext(db,scope,grant,item.Source,item.Kind,now);
        return (missed?null:item,TimeSpan.Zero);
    }

    async Task Direct(LifeAuthority grant)
    {
        var stop=queue.Closing;
        try
        {
            while(grant.Enabled && !stop.IsCancellationRequested)
            {
                var (job,wait)=Writes.Run(profile,db=>Claim(db,grant));
                if(!grant.Enabled)break;
                if(job!=null)await HandleDue(job,grant);
                else if(wait!=TimeSpan.Zero)await changed.WaitAsync(wait,stop);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){ }
        catch(Exception e) when(e is CatalogError or InvalidDataException or IOException or
            Microsoft.Data.Sqlite.SqliteException or DbUpdateException)
        {
            lock(Writes.Gate)if(authority==grant)held="调度状态待核，已停止本次后台运行。";
        }
        finally
        {
            lock(Writes.Gate)grant.Revoke();
            try
            {
                Writes.Run(profile,db=>{
                    if(authority==grant)StopBackground(db,grant);
                    return true;
                });
            }
            catch(Exception e) when(e is IOException or Microsoft.Data.Sqlite.SqliteException or DbUpdateException)
            {lock(Writes.Gate)if(authority==grant)held="调度已停止，重开后请核对任务状态。";}
            lock(Writes.Gate)if(authority==grant && !paused && !disposed)ReleaseOwner();
            await Notify();
        }
    }

    async Task HandleDue(LifeJob item,LifeAuthority grant)
    {
        var started=profile.ClockTime.GetUtcNow().UtcTicks;
        string outcome="静默";
        int events=0,delivered=0;
        bool skip=false;
        try
        {
            if(item.Kind=="note")
            {
                // 只汇总已发生的结构化事实，不从候选或未分享的正文中提取内容。
                (events,delivered)=Writes.Run(profile,db=>{
                    var scope=Scope(db,item.BranchId);
                    if(!grant.Current(db,scope))throw Outdated();
                    long from=item.Planned-grant.Interval.Ticks*4;
                    return (db.Set<LifeOccurrence>().Count(e=>e.BranchId==item.BranchId && e.State=="occurred" &&
                        e.StoryTicks>=from && e.StoryTicks<item.Planned),
                        db.Set<LifeDelivery>().Count(d=>d.BranchId==item.BranchId &&
                            d.StoryTicks>=from && d.StoryTicks<item.Planned));
                });
                outcome="本地批量记账";
            }
            else
            {
                var input=Writes.Run(profile,db=>{
                    var scope=Scope(db,item.BranchId);
                    if(!grant.Current(db,scope))throw Outdated();
                    events=RecordRoutine(db,scope,item.RoomId!.Value,grant);
                    db.SaveChanges();
                    return new LifeRequest(scope.Branch.Id,Scope(db,item.BranchId).Stamp,"speak",Guid.Empty,item.RoomId,grant.Online);
                });
                var preview=Prepare(input,grant,out var ticket);
                if(ticket==null)outcome=preview.Notice;
                else
                {
                    var job=Writes.Run(profile,db=>{
                        var request=ticket.Input;
                        var scope=Checked(db,item.BranchId,request.Stamp);
                        if(!grant.Allows(db,scope,item.RoomId!.Value,request.ActorId) ||
                            db.Set<LifeJob>().Find(item.Id) is not {State:"running"} ||
                            db.Set<LifeJob>().Any(j=>j.Batch==item.Id && j.Kind=="speak"))throw Outdated();
                        var row=new LifeJob(ticket.Plan.OperationId,item.BranchId,request.ActorId,item.RoomId,"speak",
                            ticket.Source,item.Id,item.Planned,item.Wake,started,2,"ready",Guid.NewGuid(),
                            scope.Target.Revision,ticket.Plan.Digest,ticket.Plan.Owner.Selection,Background:true);
                        db.Add(row);
                        db.Add(new LifeRun(row.Id,null,ticket.Plan.Request.MaxLines,scope.Stamp));
                        return row;
                    });
                    OnStage?.Invoke("queued",job.Id);
                    var result=await Execute(ticket,job);
                    delivered=result.Round?.Delivered??0;
                    outcome=delivered>0?"主动发言已送达":"保持沉默";
                }
            }
        }
        catch(CatalogError e)
        {
            skip=true;
            if(e is BudgetExceeded limit)
                lock(Writes.Gate)if(authority==grant)blockedEstimate=limit.Estimate;
            outcome=e.Message.Length<=80?e.Message:"运行条件变化，未继续。";
        }
        finally
        {
            Writes.Run(profile,db=>{
                if(db.Set<LifeJob>().Find(item.Id) is not {State:"running"} current)return false;
                if(item.Kind=="opportunity")delivered=db.Set<LifeDelivery>().Count(d=>
                    db.Set<LifeJob>().Any(j=>j.Batch==item.Id && j.Id==d.OperationId));
                LifeQueue.State(db,current,skip?"skipped":"done");
                db.Add(new LifeBatch(item.Id,started,events,delivered,outcome));
                return true;
            });
            lock(Writes.Gate)if(authority==grant && grant.Enabled && item.Kind=="opportunity")
            {
                lastActivity=delivered>0?$"已送达 {delivered} 条。":outcome;
                if(delivered>0)blockedEstimate=0;
            }
            await Notify();
        }
    }

    // 普通生活变化只依赖当前时段和未完事项，不代替用户完成约定或生成不可逆变化。
    static int RecordRoutine(Store db,LifeScope scope,Guid room,LifeAuthority grant)
    {
        var channel=LifeChat.Rooms(db,scope.Branch.Id).SingleOrDefault(r=>r.Id==room);
        if(channel==null)return 0;
        var book=Settings(db,scope.Branch.Id);
        var time=scope.Clock.StoryTicks;
        var today=new DateTime(time).Date.Ticks;
        foreach(var actor in channel.Actors.OrderByDescending(a=>Personal(db,book,a).Initiative).ThenBy(a=>a))
        {
            var p=Personal(db,book,actor);
            var at=Now(db,scope,actor);
            if(at.Busy!=0 || !grant.Allows(db,scope,room,actor) ||
                (at.Place=="" && p.Ongoing=="" && p.Goal=="") ||
                db.Set<LifeOccurrence>().Any(e=>e.BranchId==scope.Branch.Id && e.State=="occurred" && e.StoryTicks>=today &&
                    e.StoryTicks<=time && e.Kind=="daily" && db.Set<LifeExperience>().Any(k=>k.EventId==e.Id && k.ActorId==actor)))continue;
            var subject=p.Ongoing!=""?"继续处理手边的未完事项。":p.Goal!=""?"整理了与个人目标有关的计划。":"结束了一段日常安排，稍作休息。";
            EventAction(db,scope,new("simulate","daily",[actor],Place:at.Place,Text:subject),null);
            return 1;
        }
        return 0;
    }
}
