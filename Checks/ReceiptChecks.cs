using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

static class ReceiptChecks
{
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        await AppendFailure(parent,check);
        await MixedRecovery(parent,check);
        InFlight(parent,check);
    }

    static Guid TaskOf(Profile p,Guid turn)
    {
        using var db=new Store(p.Database);
        return db.ChatTurns.Find(turn)!.TaskId!.Value;
    }

    static async Task AppendFailure(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"receipt-prefix"));
        Store.Initialize(p);
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var chat=new PrivateChat(engine);
        var room=ChatChecks.Create(p,chat);
        foreach (var key in new[]{"落盘🌱","missing","sample"})
        {
            var events=new List<CallEvent>();
            var task=key=="sample"
                ? engine.Submit(ExecutorChecks.Preview(engine,key),true,_=>true,events.Add).TaskId
                : TaskOf(p,chat.Send(ChatChecks.Say(chat,room,key)).TurnId!.Value);
            await wire[key].Ready;
            var path=CallJournal.FileName(p,task);
            var prefix=key+"-";
            using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                wire[key].Resume.SetResult();
                await engine.Completion(task).WaitAsync(TimeSpan.FromSeconds(8));
            }
            var result=engine.Store.Read(task);
            var receipt=result.Receipt!;
            check(result is {Task.ResultState:"draft",Body.State:BodyState.Available,Receipt.Outcome:"失败"} &&
                receipt.BodyHash==CallJournal.Hash(prefix) && receipt.SavedChars==prefix.Length && result.Reply==prefix &&
                receipt.Usage==result.Charge.Tokens && (key=="missing"
                    ? result.Charge is {State:"pending",Amount:null,Tokens:null}
                    : result.Charge is {State:"settled",Amount:>0,Tokens:{Input:80,Output:4}}),
                "009 locked final append preserves durable prefix and original meter "+key);
            if (key=="sample")
                check(events.Last().Stage=="finished" && events.Where(e=>e.Receipt!=null).All(e=>e.Reply==prefix),
                    "009 independent draft receives only recorded text");
            // 模拟最后一帧写完但刷新失败，以及部分写入。两种尾部都不能进入草稿。
            CallJournal.Append(p,task,prefix+"end",prefix.Length);
            check(engine.Store.Read(task)==result,"009 unconfirmed complete frame excluded "+key);
            using (var file=File.OpenWrite(path)) file.SetLength(file.Length-1);
            for (int i=0;i<2;i++)
            {
                engine.Ledger.Recover();
                var restored=new PrivateChat(engine);
                restored.Recover();
                var page=restored.Page(room);
                check(engine.Store.Read(task)==result && wire[key].Count==1 && page.Items.All(m=>m.Mine) &&
                    (key=="sample" || page.Progress is {State:"failed"} progress && progress.Text==prefix),
                    $"009 partial frame recovery {key} #{i+1}");
            }
            check(CallJournal.Read(path,task,receipt with {Outcome="成功"}).State==BodyState.Corrupt &&
                CallJournal.Read(path,task,receipt with {Outcome="成功",SavedChars=null}).State==BodyState.Corrupt &&
                CallJournal.Read(path,task,receipt with {SavedChars=prefix.Length-1}).State==BodyState.Corrupt,
                "009 strict whole result and prefix length "+key);
            using (var file=File.OpenWrite(path)) { file.Position=20; file.WriteByte(42); }
            check(engine.Store.Read(task).Body.State==BodyState.Corrupt,"009 damaged prefix refused "+key);
        }
    }

    static async Task MixedRecovery(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"receipt-mixed"));
        Store.Initialize(p);
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var chat=new PrivateChat(engine) {Checkpoint=(stage,_)=>{
            if (stage=="before-chat") throw new InvalidOperationException("simulate interruption");
        }};
        var first=ChatChecks.Create(p,chat);
        var people=new People(p);
        var roster=people.Read();
        var actor=roster.Instances.Single(i=>i.CardRevisionId!=null);
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var rows=new List<(string Key,Guid Room,ModelCall Task)>();
        foreach (var key in new[]{"room","turn","purpose","result","json","good"})
        {
            var room=rows.Count==0?first:chat.Open(new(Guid.NewGuid(),people.Read().Revision,card.Id,"药商",
                WorldId:card.WorldId,BranchId:actor.BranchId,Independent:true));
            wire[key].Resume.SetResult();
            var task=TaskOf(p,chat.Send(ChatChecks.Say(chat,room,key)).TurnId!.Value);
            await engine.Completion(task).WaitAsync(TimeSpan.FromSeconds(8));
            var result=engine.Store.Read(task);
            check(result.Task.ResultState=="candidate" && result.Charge.State=="settled" &&
                chat.Page(room).Progress?.State=="waiting","010 interruption before commit "+key);
            rows.Add((key,room,result.Task));
        }
        Writes.Run(p,db=>{
            foreach (var (key,_,task) in rows.Where(r=>r.Key!="good"))
            {
                var charge=db.Charges(false).Find(task.ChargeId)!;
                var details=charge.Details;
                var origin=details.Origin!;
                var altered=key switch {
                    "room"=>origin with {Owner=origin.Owner with {ObjectId=Guid.NewGuid()}},
                    "turn"=>origin with {Owner=origin.Owner with {ObjectRevision=Guid.NewGuid()}},
                    "purpose"=>origin with {Owner=origin.Owner with {Purpose=CallPurpose.Trial}},
                    "result"=>origin with {ResultId=Guid.NewGuid()},
                    _=>origin
                };
                db.Entry(charge).Property(c=>c.Snapshot).CurrentValue=key=="json"?"{":
                    JsonSerializer.Serialize(details with {Origin=altered});
            }
            return true;
        });
        var original=engine.Ledger.Capture();
        for (int i=0;i<2;i++)
        {
            engine.Ledger.Recover();
            new Billing(p,online:true).Recover();
            var recovered=new PrivateChat(engine);
            recovered.Recover();
            using var db=new Store(p.Database);
            foreach (var (key,room,task) in rows)
            {
                var page=recovered.Page(room);
                var turn=db.ChatTurns.Find(task.OperationId)!;
                check(wire[key].Count==1 && (key=="good"
                    ? turn.State=="applied" && page is {Items:[{Mine:true},{Mine:false,Text:"good-end"}],Progress:null} &&
                        db.ChatMessages.Count(m=>m.ResultId==task.ResultId)==1 && !CallStore.NeedsReview(db,task.Id)
                    : turn.State=="stale" && page is {Items:[{Mine:true}],Progress:{State:"stale",Text:""}} &&
                        page.Progress.Notice.Contains("核对") && db.ModelCalls.Find(task.Id)==task && CallStore.NeedsReview(db,task.Id)),
                    $"010 mixed task isolation {key} #{i+1}");
            }
            check(original.Entries.OrderBy(x=>x.Id).SequenceEqual(engine.Ledger.Capture().Entries.OrderBy(x=>x.Id)),
                $"010 original charges and evidence retained #{i+1}");
        }
        try
        {
            engine.Ledger.Reserve(ExecutorChecks.Preview(engine,"no-estimate").Quote,true);
            throw new Exception("unreadable price allowed a new reservation");
        }
        catch (CatalogError e)
        {
            check(e.Message.Contains("核对") && engine.Ledger.Capture().Entries.Length==rows.Count,
                "010 unreadable estimate fails closed without new charges");
        }
    }

    static void InFlight(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"receipt-inflight"));
        Store.Initialize(p);
        using var engine=new ModelCallExecutor(p,new ExecutorChecks.Controlled());
        var store=engine.Store;
        var rows=new List<ModelCall>();
        foreach (var key in new[]{"reserved","sent","received","receipt","amount","tokens","partial-usage","pending","good"})
        {
            var plan=ExecutorChecks.Preview(engine,key);
            var id=store.Reserve(plan,true).Row.Id;
            if (key!="reserved") store.Dispatch(id,plan,default);
            if (key is not ("reserved" or "sent"))
            {
                CallJournal.Append(p,id,key,0);
                store.Record(id,new("成功","",key=="pending"?null:new(8,2,0),null,CallJournal.Hash(key)));
                if (key is "amount" or "tokens" or "pending") store.Account(id);
            }
            rows.Add(store.Read(id).Task);
        }
        Writes.Run(p,db=>{
            foreach (var row in rows.Take(3))
            {
                var charge=db.Charges(false).Find(row.ChargeId)!;
                var details=charge.Details;
                db.Entry(charge).Property(c=>c.Snapshot).CurrentValue=row.Stage=="reserved"
                    ? charge.Snapshot.Replace(row.AttemptId.ToString(),"broken")
                    : JsonSerializer.Serialize(details with {Origin=details.Origin! with {AttemptId=Guid.NewGuid()}});
            }
            db.Entry(db.ModelCalls.Find(rows[3].Id)!).Property(c=>c.Receipt).CurrentValue="{";
            var partial=rows[6].Receipt!.Replace(JsonSerializer.Serialize(new Meter(8,2,0)),"{}");
            db.Entry(db.ModelCalls.Find(rows[6].Id)!).Property(c=>c.Receipt).CurrentValue=partial;
            rows[6]=rows[6] with {Receipt=partial};
            return true;
        });
        var totals=engine.Ledger.Current();
        check(totals.Today.Pending==7 && totals.Today.Held>0 && engine.Ledger.Report()!=null,
            "010 valid estimates retained when only the origin is unreadable");
        Writes.Run(p,db=>{
            var wrongAmount=db.Charges(false).Find(rows[4].ChargeId)!;
            db.Entry(wrongAmount).Property(c=>c.Amount).CurrentValue=wrongAmount.Amount+1;
            var wrongTokens=db.Charges(false).Find(rows[5].ChargeId)!;
            db.Entry(wrongTokens).Property(c=>c.Usage).CurrentValue=JsonSerializer.Serialize(new Meter(9,2,0));
            db.Entry(wrongTokens).Property(c=>c.Amount).CurrentValue=wrongTokens.Details.Quote.Price.Cost(9,2,0);
            var pending=db.Charges(false).Find(rows[7].ChargeId)!;
            db.Entry(pending).Property(c=>c.Snapshot).CurrentValue=JsonSerializer.Serialize(pending.Details with {
                Origin=pending.Details.Origin! with {TaskId=Guid.NewGuid()}});
            return true;
        });
        rows[3]=rows[3] with {Receipt="{"};
        var evidence=engine.Ledger.Capture().Entries.ToDictionary(c=>c.Id);
        for (int i=0;i<2;i++)
        {
            engine.Ledger.Recover();
            try { engine.Ledger.Reconcile(rows[7].ChargeId,new(1,1,0)); throw new Exception("isolated charge changed"); }
            catch (CatalogError e) { check(e.Message.Contains("来源"),"010 review marker follows actual charge foreign key"); }
            using var db=new Store(p.Database);
            check(rows.SkipLast(1).All(r=>db.ModelCalls.Find(r.Id)==r && CallStore.NeedsReview(db,r.Id) &&
                db.Charges(false).Find(r.ChargeId)==evidence[r.ChargeId]) &&
                store.Read(rows.Last().Id) is {Task.ResultState:"candidate",Charge.State:"settled",Reply:"good"},
                $"010 invalid in-flight sources and receipt untouched, valid meter settled #{i+1}");
        }
        using (var db=new Store(p.Database))
            db.Database.ExecuteSqlRaw("ALTER TABLE ChatTurns RENAME TO FixtureMissingTurns");
        try { engine.Ledger.Recover(); throw new Exception("database failure hidden"); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode==1 && e.Message.Contains("ChatTurns"))
        { check(true,"010 migrated database missing its table still reports a database error"); }
    }
}
