using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupRespond(Guid OperationId,Guid ConversationId,Guid InputId,string Proof,bool ConfirmCost=false,Guid? Cost=null,bool Approve=false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupStop(Guid ConversationId,Guid RoundId);
public record GroupPreview(Guid ConversationId,Guid InputId,string Proof,string Target,ChatLine[] Messages,
    decimal Estimate,string Currency,bool ConfirmCost,int Speakers,int Audience,Guid Id,DateTimeOffset Expires,
    string Mode,string Address,string Source,Quote Quote,decimal Reminder,JsonElement Payload,Guid[] Actors,
    string[] Excluded,long[] Sequences);
public record GroupProgress(Guid Id,Guid InputId,string State,int Delivered,int Total,string? Charge,
    decimal? Amount,string? Currency,string Mode,Guid? Rewrite,bool Retryable,string? Service,string? Model,decimal? Estimate);

public sealed partial class GroupChat:IDisposable
{
    readonly ConcurrentDictionary<Guid,Task> work=new();
    readonly CancellationTokenSource shutdown=new();
    internal Action<string,Guid>? Checkpoint {get;init;}
    internal TimeSpan Interval {get;init;}=TimeSpan.FromSeconds(3);
    internal Task Completion(Guid round)=>work.GetValueOrDefault(round,Task.CompletedTask);
    ModelCallExecutor Executor(bool live)
    {
        var engine=live?online:simulation;
        if(engine==null || engine.Profile!=profile || engine.Online!=live)
            throw new CatalogError(live?"本资料库未启用在线服务。":"请使用当前资料库的本地模拟演员。");
        return engine;
    }

    static GroupRound? Latest(Store db,Guid id)
    {
        var latest=db.Set<GroupRequest>().Where(q=>q.ConversationId==id).OrderByDescending(q=>q.Number).FirstOrDefault();
        return latest==null?db.GroupRounds.Where(t=>t.ConversationId==id).OrderByDescending(t=>t.Start).FirstOrDefault():
            db.GroupRounds.Find(latest.Id);
    }

    static bool Retryable(Store db,GroupRound t,long last)
        =>t.Start==last && t.State is "empty" or "invalid" or "stopped" or "stale" or "failed" or "interrupted" &&
            !db.GroupDeliveries.Any(d=>d.RoundId==t.Id) && db.Set<GroupRequest>().Find(t.Id)?.MessageId==null &&
            (t.TaskId==null || db.ModelCalls.Find(t.TaskId) is {Stage:"finished"} job && !CallStore.NeedsReview(db,job.Id));

    static GroupProgress? Progress(Store db,Access a)
    {
        var t=Latest(db,a.Room.Id);
        if(t==null)return null;
        var request=db.Set<GroupRequest>().Find(t.Id);
        bool live=request?.Online==true;
        var job=t.TaskId==null?null:db.ModelCalls.Find(t.TaskId);
        var charge=job==null?null:db.Charges(live).Find(job.ChargeId);
        if(charge!=null && (!CallStore.Matches(job!,charge,live) || !OriginMatches(db,t,job!,charge.Details)))charge=null;
        var quote=charge?.Details.Quote;
        return new(t.Id,t.InputId,t.State,db.GroupDeliveries.Count(d=>d.RoundId==t.Id),t.Total,
            charge?.State,charge?.Amount,quote?.Price.Accounting,live?"online":"demo",request?.MessageId,
            Retryable(db,t,a.Last),quote?.Service,quote?.Request.Model,quote?.Estimate);
    }

    internal static CallOwner Owner(GroupRound t,bool online=false)=>new(online?CallPurpose.OnlineGroup:CallPurpose.LocalGroup,
        "actor",Guid.Empty,t.Basis,t.ConversationId,ObjectRevision:t.Id);

    internal static bool OriginMatches(Store db,GroupRound t,ModelCall job,Attempt attempt)
    {
        bool live=job.OnlineChargeId.HasValue;
        if(job.OperationId!=t.Id || t.TaskId!=job.Id || attempt.Origin?.Owner!=Owner(t,live))return false;
        var req=db.Set<GroupRequest>().Find(t.Id);
        if(req==null)return !live; // 第 18、19 版仅有本机记录
        return req.ConversationId==t.ConversationId && req.InputId==t.InputId && req.Digest==job.Digest &&
            req.Online==live && req.ChargeId==job.ChargeId && req.Quote==CallPlan.Hash(attempt.Quote) &&
            (!live || attempt.Origin.Approval=="explicit" && req.Approval.Length==64 &&
                (!attempt.Quote.NeedsConfirmation || req.Cost?.Length==64));
    }

    internal static void Verify(Store db,CallPlan plan,bool online,Billing? ledger)
    {
        if(ledger==null || plan.Trial!=null || plan.Creation!=null ||
            db.GroupRounds.Find(plan.OperationId) is not {State:"waiting"} t ||
            db.Set<GroupRequest>().Find(t.Id) is not {} q || q.Online!=online ||
            q.Expires<=ledger.Clock || q.Day!=DateOnly.FromDateTime(ledger.Clock.DateTime) ||
            q.Draft!=db.GroupInputs.Find(t.ConversationId)!.Revision || q.ChargeId!=plan.Quote.Request.Id ||
            q.Digest!=plan.Digest || q.Quote!=CallPlan.Hash(plan.Quote) ||
            online && plan.Quote.NeedsConfirmation && q.Cost?.Length!=64)throw Changed();
        var a=Check(db,t.ConversationId,true);
        var built=Build(db,a,Query(q),ledger.Settings(db),t.Id,q.ChargeId,q.Number);
        if(built.Plan.Digest!=plan.Digest || built.Input.Id!=t.InputId || built.Scope!=q.Scope ||
            !Current(db,plan.Owner))throw Changed();
    }

    internal static bool Current(Store db,CallOwner owner)
    {
        if(owner.ObjectRevision is not Guid round || db.GroupRounds.Find(round) is not {} t ||
            db.Set<GroupRequest>().Find(round) is not {} q || Owner(t,q.Online)!=owner ||
            t.State is not ("waiting" or "sending" or "candidate"))return false;
        try
        {
            var a=Check(db,t.ConversationId,true);
            var query=Query(q);
            var route=Selection(db,a,query.Once);
            var delivered=db.GroupDeliveries.Count(d=>d.RoundId==t.Id);
            var scope=Scope(db,a,route);
            return route.View.Problem==null && a.Version.Id==t.RevisionId && scope==q.Scope &&
                Basis(a,route,query,t.Start,q.Number,t.InputId,scope)==t.Basis && a.Last==t.Start+delivered &&
                a.Room.Id==q.ConversationId && q.InputId==t.InputId &&
                (query.Rewrite is {} target?RewriteInput(db,a,target).Id==t.InputId:
                    db.GroupPosts.Find(t.InputId) is {} p && p.Sequence==t.Start && p.ConversationId==a.Room.Id &&
                    p.SenderId==a.Room.UserId && ActiveVersions(db).Any(v=>v.MessageId==p.Id)) &&
                (from x in db.GroupDeliveries join post in db.GroupPosts on x.Id equals post.Id
                 where x.RoundId==t.Id && post.ConversationId==a.Room.Id && post.Sequence==t.Start+x.Ordinal &&
                    post.SenderId==x.SpeakerId && post.OperationId==x.OperationId select x).Count()==delivered;
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return false;}
    }

    static GroupResult Receipt(Store db,GroupRespond cmd)
    {
        if(cmd.OperationId==Guid.Empty || EditedOperation(db,cmd.OperationId) || db.GroupOperations.Find(cmd.OperationId)!=null ||
            db.GroupRevisions.Find(cmd.OperationId)!=null)throw Duplicate();
        if(db.GroupRounds.Find(cmd.OperationId) is not {} prior)return new("unknown");
        if(prior.ConversationId!=cmd.ConversationId)throw Duplicate();
        if(prior.Digest!=CallPlan.Hash(cmd))
        {
            // 第 18、19 版回执未含单独的外发和超额批准。只能查询，不可据此签发新任务。
            if(cmd.Approve || cmd.Cost!=null || db.Set<GroupRequest>().Find(prior.Id)!=null ||
                prior.Digest!=CallPlan.Hash(new {cmd.OperationId,cmd.ConversationId,cmd.InputId,cmd.Proof,cmd.ConfirmCost}))
                throw Duplicate();
        }
        return new("committed",prior.Id);
    }

    public GroupResult ResponseStatus(GroupRespond cmd)=>Read(db=>{
        Check(db,cmd.ConversationId);
        return Receipt(db,cmd);
    });

    public GroupResult Respond(GroupRespond cmd)
    {
        Prepared? accepted=null;
        var receipt=Writes.Run(profile,db=>{
            var prior=Receipt(db,cmd);
            if(prior.Id!=null){Check(db,cmd.ConversationId);return prior;}
            var item=Review(db,cmd.ConversationId,cmd.Proof);
            var live=item.Live;
            var quote=item.Plan.Quote;
            if(cmd.InputId!=item.Input.Id || cmd.Approve!=live || cmd.ConfirmCost!=quote.NeedsConfirmation ||
                (live && quote.NeedsConfirmation ? cmd.Cost==null || cmd.Cost!=item.Cost : cmd.Cost!=null) ||
                db.ModelCalls.Any(c=>c.OperationId==cmd.OperationId))throw Changed();
            var plan=new CallPlan(cmd.OperationId,item.Plan.Owner with {ObjectRevision=cmd.OperationId},item.Plan.Request,quote);
            var a=Check(db,cmd.ConversationId,true);
            var t=new GroupRound(cmd.OperationId,a.Room.Id,item.Input.Id,a.Version.Id,a.Last,plan.Owner.Selection,CallPlan.Hash(cmd),"waiting");
            var q=new GroupRequest(t.Id,a.Room.Id,t.InputId,item.Number,item.Query.Rewrite?.MessageId,
                item.Query.Rewrite?.Version??0,item.Query.Retry,item.Draft,JsonSerializer.Serialize(item.Query),live,item.Scope,
                plan.Digest,quote.Request.Id,CallPlan.Hash(quote),CallPlan.Hash(new {cmd.Approve,operation=t.Digest,plan.Digest,cmd.Proof}),
                cmd.Cost==null?null:CallPlan.Hash(new {cmd.Cost,plan.Digest,quote}),item.View.Expires,item.Day);
            // 先写重建依据，延迟外键与轮次在同一短事务内生效。预览被替换时不能再提交。
            lock(previews)
            {
                if(previews.GetValueOrDefault(a.Room.Id)!=item)throw Changed();
                previews.Remove(a.Room.Id);
            }
            db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO GroupRequests VALUES({q.Id},{q.ConversationId},{q.InputId},{q.Number},{q.MessageId},{q.Version},
                    {q.Retry},{q.Draft},{q.Query},{q.Online},{q.Scope},{q.Digest},{q.ChargeId},{q.Quote},
                    {q.Approval},{q.Cost},{q.Expires},{q.Day})
                """);
            db.GroupRounds.Add(t);
            accepted=item with {Plan=plan};
            return new GroupResult("committed",t.Id);
        });
        if(accepted==null)return receipt;
        try
        {
            var item=accepted;
            var engine=Executor(item.Live);
            var handle=engine.Submit(item.Plan,item.Live || cmd.ConfirmCost,
                text=>Batch(text,item)!=null,e=>Checkpoint?.Invoke(e.Stage,cmd.OperationId));
            var task=Deliver(handle,item);
            work[cmd.OperationId]=task;
            _=task.ContinueWith(completed=>work.TryRemove(cmd.OperationId,out _),TaskScheduler.Default);
        }
        catch(Exception e) when(e is CatalogError or IOException or Microsoft.Data.Sqlite.SqliteException or DbUpdateException)
        {
            End(cmd.OperationId,"failed");
            _=Signal();
            throw;
        }
        _=Signal();
        return receipt;
    }

    async Task Signal()
    {
        if(notify!=null)try{await notify().WaitAsync(TimeSpan.FromSeconds(1));}
        catch(Exception){ /* 通知可丢，状态只从后端恢复。 */ }
    }

    static void Finish(Store db,GroupRound t,string state)
    {
        if(t.State is not ("waiting" or "sending" or "candidate"))return;
        db.Entry(t).Property(x=>x.State).CurrentValue=state;
        if(t.TaskId is Guid key && db.ModelCalls.Find(key) is {ResultState:"candidate"} call)
            db.Entry(call).Property(x=>x.ResultState).CurrentValue=state is "done" or "empty"?"applied":"stale";
    }

    internal static void Invalidate(Store db,Guid id,string state)
    {
        foreach(var t in db.GroupRounds.Where(t=>t.ConversationId==id && (t.State=="waiting" || t.State=="sending" || t.State=="candidate")).ToArray())
            Finish(db,t,state);
    }

    void End(Guid id,string state)=>Writes.Run(profile,db=>{
        var t=db.GroupRounds.Find(id)??throw Changed();
        Finish(db,t,state);
        return true;
    });

    public bool Stop(GroupStop cmd)
    {
        var (key,live)=Writes.Run(profile,db=>{
            Check(db,cmd.ConversationId);
            var t=db.GroupRounds.Find(cmd.RoundId)??throw Changed();
            if(t.ConversationId!=cmd.ConversationId)throw Changed();
            Finish(db,t,"stopped");
            return (t.TaskId,db.Set<GroupRequest>().Find(t.Id)?.Online==true);
        });
        if(key.HasValue)Executor(live).Stop(key.Value);
        _=Signal();
        return true;
    }

    // 计量由 Billing.Recover 先独立收尾。重启不恢复演出，不根据候选或可见前缀补送。
    public void Recover()=>Writes.Run(profile,db=>{
        foreach(var t in db.GroupRounds.Where(t=>t.State=="waiting" || t.State=="sending").ToArray())
            Finish(db,t,"interrupted");
        foreach(var t in db.GroupRounds.Where(t=>t.State=="candidate").ToArray())
        {
            if(t.TaskId is not Guid task || db.ModelCalls.Find(task) is not {ResultState:"candidate"} ||
                CallStore.NeedsReview(db,task) || !Current(db,Owner(t,db.Set<GroupRequest>().Find(t.Id)?.Online==true)))
                Finish(db,t,"stale");
        }
        return true;
    });

    static GroupLine[]? Batch(string text,Prepared item)
    {
        var lines=GroupProtocol.Parse(text,item.Actors);
        return item.Query.Rewrite!=null && lines?.Length!=1?null:lines;
    }

    async Task Deliver(Execution handle,Prepared item)
    {
        var id=item.Plan.OperationId;
        try
        {
            await handle.Finished;
            shutdown.Token.ThrowIfCancellationRequested();
            var result=Executor(item.Live).Store.Read(handle.TaskId);
            var batch=Batch(result.Reply,item);
            if(result.Task.ResultState!="candidate" || batch==null)
            {
                End(id,result.Task.ResultState=="stale"?"stale":
                    result.Receipt?.Usage==null?"interrupted":batch==null?"invalid":"failed");
                return;
            }
            var ready=Writes.Run(profile,db=>{
                var t=db.GroupRounds.Find(id)!;
                if(!Current(db,item.Plan.Owner) || t.TaskId!=handle.TaskId || db.ModelCalls.Find(handle.TaskId)!=result.Task || CallStore.NeedsReview(db,handle.TaskId)){Finish(db,t,"stale");return false;}
                if(batch.Length==0){Finish(db,t,"empty");return false;}
                db.Entry(t).CurrentValues.SetValues(t with {State=item.Query.Rewrite==null?"sending":"candidate",Total=batch.Length});
                return true;
            });
            if(!ready)return;
            if(item.Query.Rewrite!=null)
            {
                Checkpoint?.Invoke("candidate",id);
                await Signal();
                Checkpoint?.Invoke("candidate-notified",id);
                return;
            }
            foreach(var line in batch)
            {
                var delay=LifeService.GroupPace(profile,item.Query.ConversationId,line.Actor,line.Item>1,Interval);
                if(delay>TimeSpan.Zero)
                {
                    Checkpoint?.Invoke("pacing-"+line.Item,id);
                    await Task.Delay(delay,shutdown.Token);
                }
                shutdown.Token.ThrowIfCancellationRequested();
                if(!Commit(id,handle,line,result.Task.Receipt!))break;
                Checkpoint?.Invoke("committed-"+line.Item,id);
                await Signal();
                Checkpoint?.Invoke("notified-"+line.Item,id);
            }
        }
        catch(Exception e) when(e is OperationCanceledException or IOException or InvalidDataException or
            CatalogError or DbUpdateException or Microsoft.Data.Sqlite.SqliteException or JsonException)
        {
            End(id,"interrupted");
        }
        finally {await Signal();}
    }

    bool Commit(Guid id,Execution handle,GroupLine line,string receipt)=>Writes.Run(profile,db=>{
        var t=db.GroupRounds.Find(id)!;
        var call=db.ModelCalls.Find(handle.TaskId)!;
        if(t.State!="sending" || t.TaskId!=call.Id || call.Receipt!=receipt || call.ResultState!="candidate" ||
            call.ResultId!=handle.ResultId || call.OperationId!=id || CallStore.NeedsReview(db,call.Id) ||
            !Current(db,Owner(t,call.OnlineChargeId.HasValue)) || line.Item!=db.GroupDeliveries.Count(x=>x.RoundId==id)+1)
        {
            Finish(db,t,"stale");
            return false;
        }
        var a=Check(db,t.ConversationId,true);
        if(!Selection(db,a,Query(db.Set<GroupRequest>().Find(id)!).Once).Speakers.Contains(line.Actor)){Finish(db,t,"stale");return false;}
        var member=a.Members.Single(m=>m.Id==line.Actor);
        var message=Guid.NewGuid();
        var op=Guid.NewGuid();
        db.GroupOperations.Add(new(op,"send",CallPlan.Hash(new {id,handle.ResultId,line}),a.Room.Id,message));
        db.SaveChanges();
        db.Database.ExecuteSqlInterpolated($"INSERT INTO GroupDeliveries VALUES({message},{id},{handle.ResultId},{line.Item},{line.Actor},{op})");
        db.GroupPosts.Add(new(message,a.Room.Id,a.Last+1,line.Actor,op,DateTimeOffset.UtcNow));
        db.GroupVersions.Add(new(message,1,line.Text,member.Label,member.Avatar));
        db.SaveChanges();
        if(line.Item==t.Total)Finish(db,t,"done");
        return true;
    });

    public void BeginShutdown()=>shutdown.Cancel();

    public void Dispose()
    {
        BeginShutdown();
        Task.WhenAll(work.Values).GetAwaiter().GetResult();
        shutdown.Dispose();
    }
}
