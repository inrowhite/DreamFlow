using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

// 仅重算本地到期状态，不从本地唤醒、重启或恢复中取得任何模型发送权限。
internal sealed class LifeQueue : IDisposable
{
    readonly Profile profile;
    readonly Func<Task> notify;
    readonly SemaphoreSlim signal=new(0,1);
    readonly CancellationTokenSource closing=new();
    readonly Task runner;
    internal CancellationToken Closing=>closing.Token;
    readonly object gate=new();
    readonly Dictionary<Guid,TaskCompletionSource> callers=[];
    Guid? executing,lastSource;

    internal LifeQueue(Profile p,Func<Task> notify)
    {
        profile=p;
        this.notify=notify;
        Writes.Run(p,db=>{
            foreach(var job in db.Set<LifeJob>().Where(j=>j.State=="ready" || j.State=="running" || j.State=="delivering").ToArray())
                Stop(db,job,"stale");
            return true;
        });
        runner=Task.Run(Watch);
    }

    internal static void State(Store db,LifeJob job,string state)
        =>db.Entry(job).CurrentValues.SetValues(job with {State=state,Revision=Guid.NewGuid()});

    internal static void Stop(Store db,LifeJob job,string state)
    {
        State(db,job,state);
        if(job.TaskId is Guid key && db.ModelCalls.Find(key) is {ResultState:"candidate"} call)
            db.Entry(call).Property(c=>c.ResultState).CurrentValue="stale";
    }

    internal static void Reconcile(Store db,LifeScope scope,LifeDue[] current)
    {
        var id=scope.Branch.Id;
        var prior=db.Set<LifeJob>().Where(j=>j.BranchId==id && j.Kind=="appointment").ToArray();
        foreach(var job in prior.Where(j=>j.State is "waiting" or "pending"))
            if(!current.Any(a=>a.Id==job.Source && a.Revision==job.Batch))State(db,job,"cancelled");
        foreach(var due in current)
        {
            if(prior.Any(j=>j.Source==due.Id && j.Batch==due.Revision))continue;
            db.Add(new LifeJob(Guid.NewGuid(),id,null,null,"appointment",due.Id,due.Revision,
                due.StoryTicks,due.StoryTicks,db.ClockTime.GetUtcNow().UtcTicks,1,
                due.StoryTicks<=scope.Clock.StoryTicks?"pending":"waiting",Guid.NewGuid(),scope.Target.Revision));
        }
    }

    internal static bool Check(Store db,ClockTarget target,BranchClock clock)
    {
        if(target.Sleeping || clock.Paused || db.ClockRecoveryPending || target.BranchId!=clock.Id)return false;
        var due=db.Set<LifeJob>().Where(j=>j.BranchId==clock.Id && j.State=="waiting" &&
            (j.Wake<=clock.StoryTicks || j.Kind!="appointment" && j.ClockRevision!=target.Revision)).ToArray();
        foreach(var job in due)State(db,job,job.Kind=="appointment"?"pending":"skipped");
        return due.Length!=0;
    }

    TimeSpan Next()
    {
        using var db=new Store(profile.Database){ClockTime=profile.ClockTime};
        using var tx=db.ReadSnapshot();
        var target=db.ClockTargets.Single();
        var clock=BranchClocks.Current(db,target);
        if(clock==null || target.Sleeping || clock.Paused || BranchClocks.RecoveryPending(profile))
            return Timeout.InfiniteTimeSpan;
        var waiting=db.Set<LifeJob>().Where(j=>j.BranchId==clock.Id && j.State=="waiting");
        if(waiting.Any(j=>j.Kind!="appointment" && j.ClockRevision!=target.Revision))return TimeSpan.Zero;
        var wake=waiting.Min(j=>(long?)j.Wake);
        if(wake==null)return Timeout.InfiniteTimeSpan;
        if(wake<=clock.StoryTicks)return TimeSpan.Zero;
        if(clock.Mode=="frozen")return Timeout.InfiniteTimeSpan;
        return TimeSpan.FromTicks(Math.Clamp(wake.Value-clock.StoryTicks,TimeSpan.TicksPerMillisecond*50,TimeSpan.TicksPerDay));
    }

    async Task Watch()
    {
        while(!closing.IsCancellationRequested)
        {
            try
            {
                var wait=Next();
                if(wait!=TimeSpan.Zero && await signal.WaitAsync(wait,Closing))continue;
                bool changed=Writes.Run(profile,db=>{
                    var target=db.ClockTargets.Single();
                    return BranchClocks.Current(db,target) is {} clock && Check(db,target,clock);
                });
                if(changed)await notify();
            }
            catch(OperationCanceledException) when(closing.IsCancellationRequested){ break; }
            catch(Exception ex) when(ex is Microsoft.Data.Sqlite.SqliteException or DbUpdateException or IOException)
            {
                // 只重读本地队列，不投递模型、不补发。
                try { await Task.Delay(2000,Closing); }
                catch(OperationCanceledException){break;}
            }
        }
    }

    internal void Wake()
    {
        lock(gate)if(!closing.IsCancellationRequested && signal.CurrentCount==0)signal.Release();
    }

    internal static LifeJob? Pick(IEnumerable<LifeJob> jobs,Guid? previous,long utc)
    {
        // 用户前台优先，等待超过五分钟的低优先级来源提升一级到手动层；同层优先换来源。
        return jobs.Where(j=>j.State=="ready")
            .OrderBy(j=>j.Priority==0?0:utc-j.Created>=TimeSpan.TicksPerMinute*5?1:j.Priority)
            .ThenBy(j=>j.Source==previous?1:0).ThenBy(j=>j.Created).ThenBy(j=>j.Id).FirstOrDefault();
    }

    void Dispatch()
    {
        if(executing!=null || callers.Count==0 || closing.IsCancellationRequested)return;
        using var db=new Store(profile.Database);
        using var tx=db.ReadSnapshot();
        var ids=callers.Keys.ToArray();
        var jobs=db.Set<LifeJob>().Where(j=>ids.Contains(j.Id)).ToArray();
        foreach(var id in ids.Where(id=>!jobs.Any(j=>j.Id==id && j.State=="ready")))
        {
            callers[id].TrySetException(new CatalogError("任务已失效，请重新核对。"));
            callers.Remove(id);
        }
        if(Pick(jobs,lastSource,profile.ClockTime.GetUtcNow().UtcTicks) is not {} next)return;
        executing=next.Id;
        lastSource=next.Source;
        callers[next.Id].TrySetResult();
        callers.Remove(next.Id);
    }

    // 只有尚存活的显式确认者会等待执行权，持久化行本身不能恢复旧批准。
    internal Task Enter(Guid id)
    {
        lock(gate)
        {
            Closing.ThrowIfCancellationRequested();
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(executing==id || !callers.TryAdd(id,ready))throw new CatalogError("操作已受理。");
            try{Dispatch();}
            catch{callers.Remove(id);throw;}
            return ready.Task;
        }
    }

    internal void Cancel(Guid id)
    {
        lock(gate)if(callers.Remove(id,out var waiter))waiter.TrySetException(new CatalogError("本次等待已取消。"));
    }

    internal void Leave(Guid id)
    {
        lock(gate)
        {
            if(executing!=id)return;
            executing=null;
            try { Dispatch(); }
            catch(Exception error)
            {
                foreach(var item in callers.Values)item.TrySetException(error);
                callers.Clear();
            }
        }
    }

    internal void Shutdown()
    {
        lock(gate)
        {
            if(closing.IsCancellationRequested)return;
            closing.Cancel();
            foreach(var item in callers.Values)item.TrySetCanceled();
            callers.Clear();
        }
    }
    public void Dispose()
    {
        Shutdown();
        runner.GetAwaiter().GetResult();
        signal.Dispose();
        closing.Dispose();
    }
}
