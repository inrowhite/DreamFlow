using DreamFlow.Core;
using System.Text.Json;

static class CallRecoveryChecks
{
    static Profile Copy(Profile parent,string name,string backup)
    {
        Backup.Verify(backup);
        var copy=new Profile(Path.Combine(parent.Root,name));
        Directory.CreateDirectory(Path.GetDirectoryName(copy.Database)!);
        File.Copy(new Profile(backup).Database,copy.Database);
        Store.Initialize(copy);
        return copy;
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"call-recovery"));
        Store.Initialize(p);
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var store=engine.Store;
        var ledger=engine.Ledger;
        async Task<Execution> Finish(string key)
        {
            wire[key].Resume.SetResult();
            var job=engine.Submit(ExecutorChecks.Preview(engine,key),true,_=>true);
            await job.Finished;
            return job;
        }
        string FileFor(Execution job) => CallJournal.FileName(p,job.TaskId);
        string State(Execution job)
        {
            using var db=new Store(p.Database);
            return db.ModelCalls.Find(job.TaskId)!.ResultState;
        }
        int writes=0;
        bool Apply(Execution job) => store.Apply(job.ResultId,(_,_)=>true,(_,_,_)=>writes++);
        var held=await Finish("locked");
        var good=await Finish("intact");
        var applied=await Finish("applied");
        var missing=await Finish("deleted");
        var expired=await Finish("expired");
        var corrupt=await Finish("mismatch");
        var partial=await Finish("tail");
        var badReceipt=await Finish("receipt");
        var original=ledger.Capture();
        var backup=Backup.Create(p);
        check(Apply(applied) && writes==1,"initial candidate applied once");
        File.Delete(FileFor(missing));
        File.SetLastWriteTimeUtc(FileFor(expired),DateTime.UtcNow.AddHours(-25));
        CallJournal.Append(p,corrupt.TaskId,"mismatch-end-changed","mismatch-end".Length);
        using (var file=File.Open(FileFor(partial),FileMode.Append)) file.WriteByte(1);
        Writes.Run(p,db=>{
            db.Entry(db.ModelCalls.Find(badReceipt.TaskId)!).Property(t=>t.Receipt).CurrentValue="{";
            return true;
        });
        var invalid=new[]{missing,expired,corrupt};
        check(invalid.All(j=>store.Read(j.TaskId) is {Task.ResultState:"stale",Reply:""}),
            "missing, expired and mismatched candidates rejected before restart");
        check(invalid.Select(j=>store.Read(j.TaskId).Body.State).SequenceEqual(
            [BodyState.Missing,BodyState.Expired,BodyState.Corrupt]) &&
            invalid.All(j=>store.Read(j.TaskId).Body.Notice.Contains("费用记录")),
            "read distinguishes body loss, expiry and damage");
        check(!Apply(partial) && State(partial)=="stale" && writes==1,
            "incomplete frame after successful body rejected at apply even with intact prefix");
        using (File.Open(FileFor(held),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            ledger.Recover();
            ledger.Recover();
            check(store.Read(held.TaskId) is {Task.ResultState:"draft",Body.State:BodyState.Unavailable} &&
                !Apply(held) && State(held)=="candidate" && writes==1,
                "temporary sharing violation neither writes nor consumes candidate");
        }
        check(State(badReceipt)=="stale" && store.Read(badReceipt.TaskId).Body.State==BodyState.Corrupt,
            "bad finished receipt isolated during startup");
        check(invalid.All(j=>State(j)=="stale" && !Apply(j)) && writes==1 && !File.Exists(FileFor(expired)),
            "finished invalid candidates retired on startup without business writes");
        check(store.Read(held.TaskId).Reply=="locked-end" && Apply(held) && !Apply(held) && wire["locked"].Count==1,
            "retry reads intact body after unlock without sending again");
        check(Apply(good) && !Apply(applied) && State(applied)=="applied" && writes==3,
            "unaffected candidate remains usable and applied result needs no temporary body");
        check(original.Entries.OrderBy(x=>x.Id).SequenceEqual(ledger.Capture().Entries.OrderBy(x=>x.Id)),
            "body loss and retry preserve all charges");
        var copy=Copy(parent,"without-temp",backup);
        using var restored=new ModelCallExecutor(copy,new ExecutorChecks.Controlled());
        restored.Ledger.Merge(original);
        restored.Ledger.Recover();
        using (var db=new Store(copy.Database))
            check(db.ModelCalls.Count(x=>x.ResultState=="stale")==original.Entries.Length &&
                !restored.Ledger.Capture().Incomplete && restored.Ledger.Current()==ledger.Current(),
                "matching tasks survive merge, backup excludes bodies, settled amounts unchanged");
        await Merge(parent,check);
        await Trial(parent,check);
    }

    static async Task Trial(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"trial-read"));
        Store.Initialize(p);
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        using var trial=new ModelGateway(engine);
        var plan=trial.Preview(new(Guid.Empty,"actor",null,"retry","","ok",true,Guid.Empty));
        wire["retry"].Resume.SetResult();
        trial.Start(plan.Quote.Request.Id,true);
        await trial.WaitAsync();
        var turn=trial.Read().Turn!;
        var journal=Path.Combine(p.Root,"Temp","trial.json");
        var checkpoint=JsonSerializer.Serialize(turn with {State="running",Reply=""});
        File.WriteAllText(journal,checkpoint);
        using (File.Open(CallJournal.FileName(p,turn.TaskId!.Value),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            engine.Ledger.Recover();
            using var locked=new ModelGateway(engine);
            check(locked.Read().Turn is {State:"draft",Reply:""} && File.ReadAllText(journal)==checkpoint,
                "trial sharing violation preserves original recovery entry");
        }
        engine.Ledger.Recover();
        using var recovered=new ModelGateway(engine);
        check(recovered.Read().Turn is {State:"completed",Reply:"retry-end"} && wire["retry"].Count==1,
            "trial restored from unlocked body without new send");
    }

    static async Task Merge(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"merge-source"));
        Store.Initialize(p);
        var before=Backup.Create(p);
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var plan=ExecutorChecks.Preview(engine,"paid");
        wire["paid"].Resume.SetResult();
        var job=engine.Submit(plan,true,_=>true);
        await job.Finished;
        var history=engine.Ledger.Capture();
        var paid=history.Entries.Single();
        var copy=Copy(parent,"pre-task",before);
        var transport=new ExecutorChecks.Controlled();
        using var restored=new ModelCallExecutor(copy,transport);
        var ledger=restored.Ledger;
        ledger.Merge(history);
        ledger.Merge(history);
        check(ledger.Capture().Incomplete && ledger.Capture().Entries.Single()==paid,
            "unpaired origin marked for review during repeated merge, paid row preserved once");
        ledger.Recover();
        ledger.Recover();
        var replay=ExecutorChecks.Preview(restored,"paid",operation:plan.OperationId,owner:plan.Owner.ObjectId);
        check(plan.Digest==replay.Digest && plan.Quote.Request.Id!=replay.Quote.Request.Id,
            "repeat preview changes charge id but not digest");
        void Reject(CallPlan request)
        {
            try { restored.Submit(request,true,_=>true); throw new Exception("unpaired operation replayed"); }
            catch(CatalogError e) when(e.Message.Contains("核对")) { }
        }
        Reject(replay);
        Reject(ExecutorChecks.Preview(restored,"different",operation:plan.OperationId));
        using(var db=new Store(copy.Database))
            check(!db.ModelCalls.Any() && ledger.Capture().Entries.Single()==paid && ledger.Capture().Incomplete &&
                transport["paid"].Count==0 && transport["different"].Count==0,
                "no synthetic task, resend or second reservation for either replay after restart");
        transport["fresh"].Resume.SetResult();
        await restored.Submit(ExecutorChecks.Preview(restored,"fresh"),true,_=>true).Finished;
        check(transport["fresh"].Count==1 && ledger.Capture().Entries.Length==2,
            "unrelated foreground operation still allowed with budget");
        var attempt=paid.Details;
        var conflict=attempt with {Origin=attempt.Origin! with {OperationId=Guid.NewGuid()}};
        ledger.Merge(history with {Entries=[paid with {Snapshot=JsonSerializer.Serialize(conflict)}]});
        Reject(ExecutorChecks.Preview(restored,"conflict",operation:conflict.Origin!.OperationId));
        check(ledger.Capture().Entries.Single(x=>x.Id==paid.Id)==paid && transport["conflict"].Count==0,
            "conflicting origin cannot replace charge or reuse conflicting operation");

        // 模拟未整改版本已合并的副本。缺少任务证据的预留不得自动释放。
        var previous=Copy(parent,"already-merged",before);
        var reserved=paid with {State="reserved",Amount=null,Usage=null,Outcome="准备中",DurationMs=null};
        Writes.Run(previous,db=>db.Charges(false).Add(reserved).Entity.Id);
        var legacy=new Billing(previous);
        legacy.Recover();
        legacy.Recover();
        using var read=new Store(previous.Database);
        check(legacy.Capture() is {Incomplete:true,Entries:[{State:"pending",Amount:null}]} &&
            legacy.Current().Today.Held==plan.Quote.Estimate && read.Settings.Find(Billing.Unpaired(plan.OperationId))!=null,
            "pre-fix unpaired reservation held for review across restarts");
    }
}
