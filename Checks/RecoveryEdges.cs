using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

// 直接经 Reserve、Dispatch 和收件接口停在不同阶段，覆盖同一份库的恢复顺序。
// 这里只对正常空回复使用内存 HTTP。实际首帧进程中断由私聊专项另验。
internal static class RecoveryEdges
{
    const string Prefix="渡口🌙";
    const string Text=Prefix+"，船到了。";
    static readonly Meter Final=new(36,6,10);

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"receipt-edges"));
        Store.Initialize(p);
        var now=DateTimeOffset.UtcNow;
        var target=ChatContextChecks.Provider(p,"receipt-edges");
        using var wire=new ChatContextChecks.Wire {
            Response=_=>Task.FromResult(new HttpResponseMessage {
                Content=new StringContent(ChatContextChecks.Wire.Sse.Replace("三钱。",""))
            })
        };
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),()=>now);
        using var demo=new ModelCallExecutor(p,new MockCompletions(),()=>now);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,5,10,1,0));
        CallPlan Trial(string name)
        {
            var plan=ExecutorChecks.Preview(live,name,target);
            return new(plan.OperationId,plan.Owner with {Purpose=CallPurpose.Trial,ObjectId=null},plan.Request,plan.Quote);
        }
        var empty=live.Submit(Trial("empty"),true,text=>text.Length!=0);
        await empty.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        var blank=live.Store.Read(empty.TaskId);
        check(blank is {Task.Stage:"finished",Task.ResultState:"draft",Reply:"",Receipt.Outcome:"失败",
            Charge.State:"settled"} && blank.Receipt.BodyHash==CallJournal.Hash("") && blank.Charge.Tokens==Final &&
            wire.Count==1,"A31 empty response with actual usage is terminal and charged once");

        string Body(ModelCall task)=>CallJournal.FileName(p,task.Id);
        string Proof(ModelCall task)=>ReceiptJournal.FileName(p,task.Id);
        ModelCall Seed(string kind,bool online=false)
        {
            var plan=online?Trial(kind):ExecutorChecks.Preview(demo,kind);
            var store=(online?live:demo).Store;
            var row=store.Reserve(plan,true).Row;
            if(kind=="reserved")return row;
            var journal=store.Dispatch(row.Id,plan,default);
            if(kind!="missing")
            {
                CallJournal.Append(p,row.Id,Prefix,0);
                if(kind is "provisional" or "sealed" or "busy-proof")
                    journal.Observe(new(36,1,null),CallJournal.Hash(Prefix),Prefix.Length,true);
                CallJournal.Append(p,row.Id,Text,Prefix.Length);
            }
            switch(kind)
            {
                case "sealed":
                case "busy-proof":journal.Save(Final,true,"成功",CallJournal.Hash(Text),null);break;
                case "received":store.Record(row.Id,new("成功","",Final,null,CallJournal.Hash(Text)));break;
                case "expired":File.SetLastWriteTimeUtc(Body(row),DateTime.UtcNow.AddHours(-25));break;
                case "corrupt":File.WriteAllBytes(Body(row),Guid.NewGuid().ToByteArray());break;
                case "tail":using(var part=File.Open(Body(row),FileMode.Append))part.Write([8,0,0,0,1]);break;
                case "old-empty":
                    // 模拟修复前已落库的空摘要。不能凭后来读到的字节重写历史收件。
                    var receipt=new CallReceipt("结果不明","",null,null,CallJournal.Hash(""));
                    store.Record(row.Id,receipt);
                    store.Account(row.Id);
                    store.Complete(row.Id,receipt,BodyState.Unavailable);
                    break;
            }
            using var db=new Store(p.Database);
            return db.ModelCalls.Find(row.Id)!;
        }

        var waiting=Seed("waiting",true);
        var reserved=Seed("reserved");
        var provisional=Seed("provisional",true);
        var final=Seed("sealed",true);
        var proof=Seed("busy-proof",true);
        var received=Seed("received");
        var missing=Seed("missing");
        var expired=Seed("expired");
        var corrupt=Seed("corrupt");
        var tail=Seed("tail");
        var old=Seed("old-empty");
        var evidence=File.ReadAllBytes(Proof(provisional));
        var bytes=File.ReadAllBytes(Body(waiting));
        var baseline=live.Ledger.Capture().Entries.Concat(demo.Ledger.Capture().Entries).ToDictionary(c=>c.Id);
        decimal Cost(ModelCall row)=>baseline[row.ChargeId].Details.Quote.Price.Cost(Final.Input,Final.Output,Final.Cached);
        decimal Estimate(ModelCall row)=>baseline[row.ChargeId].Details.Quote.Estimate;
        void Recover()
        {
            demo.Ledger.Recover();
            live.Ledger.Recover();
        }
        static FileStream Lock(string path)=>File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);
        using(File.Create(Body(reserved)))
        using(Lock(Body(waiting)))
        using(Lock(Body(received)))
        using(Lock(Body(provisional)))
        using(Lock(Body(final)))
        using(Lock(Proof(proof)+".seal"))
        for(int n=1;n<=2;n++)
        {
            Recover();
            using var db=new Store(p.Database);
            var first=live.Store.Read(provisional.Id);
            check(db.ModelCalls.Find(reserved.Id) is {Stage:"finished",ResultState:"draft",Sent:null} &&
                db.Charges(false).Find(reserved.ChargeId) is {State:"released",Amount:null,Tokens:null},
                "A31 unreadable file cannot hold an unsent reservation "+n);
            check(first is {Task.Stage:"finished",Task.ResultState:"draft",Charge.State:"pending",Charge.Amount:null,
                    Charge.Tokens:null,Body.State:BodyState.Unavailable,Receipt.Usage:null} &&
                first.Receipt.SavedChars==Prefix.Length && first.Receipt.BodyHash==CallJournal.Hash(Prefix) &&
                File.ReadAllBytes(Proof(provisional)).SequenceEqual(evidence),
                "A31 provisional receipt preserves verified prefix and pending hold under body lock "+n);
            foreach(var job in new[]{received,final})
            {
                var engine=job==received?demo:live;
                var view=engine.Store.Read(job.Id);
                check(view.Body.State==BodyState.Unavailable && view.Receipt?.Usage==Final &&
                    view.Charge.Tokens==Final && view.Charge.Amount==Cost(job) && view.Charge.State=="settled" &&
                    db.ModelCalls.Find(job.Id) is {Stage:"finished",ResultState:"candidate"} &&
                    !File.Exists(Proof(job)) && !File.Exists(Proof(job)+".seal"),
                    $"A31 body lock cannot delay {(job==received?"database":"sealed")} settlement or adopt candidate {n}");
            }
            check(db.ModelCalls.Find(proof.Id)==proof && db.Charges(true).Find(proof.ChargeId)==baseline[proof.ChargeId] &&
                File.Exists(Proof(proof)) && File.Exists(Proof(proof)+".seal"),
                "A31 locked final proof cannot fall back to provisional usage "+n);
            check(demo.Store.Read(tail.Id) is {Reply:Text,Charge.State:"pending",Body.State:BodyState.Available} &&
                new[]{missing,expired,corrupt}.All(t=>demo.Store.Read(t.Id) is {Task.Stage:"finished",
                    Task.ResultState:"draft",Charge.State:"pending",Charge.Tokens:null,Charge.Amount:null,Reply:""}) &&
                !File.Exists(Body(expired)) && demo.Store.Read(corrupt.Id).Body.State==BodyState.Corrupt &&
                demo.Store.Read(missing.Id).Body.State==BodyState.Missing,
                "A31 torn tail, missing, expired and corrupt are not temporary sharing violations "+n);
            check(db.ModelCalls.Find(old.Id)==old && demo.Store.Read(old.Id).Body.State==BodyState.Corrupt &&
                CallJournal.Read(Body(old),old.Id).Text==Text,"A31 existing empty digest never silently repaired "+n);
            check(db.ModelCalls.Find(waiting.Id)==waiting && db.Charges(true).Find(waiting.ChargeId)==baseline[waiting.ChargeId] &&
                !CallStore.NeedsReview(db,waiting.Id) && !live.Ledger.Capture().Incomplete && !demo.Ledger.Capture().Incomplete &&
                live.Ledger.Current().Today.Held==Estimate(waiting)+Estimate(proof)+Estimate(provisional),
                "A31 only the unverified active row stays sent while both ledgers make progress "+n);
        }

        Recover();
        var ready=live.Store.Read(waiting.Id);
        check(ready is {Reply:Text,Task.Stage:"finished",Task.ResultState:"draft",Charge.State:"pending",
                Charge.Amount:null,Charge.Tokens:null} && ready.Receipt?.BodyHash==CallJournal.Hash(Text) &&
            File.ReadAllBytes(Body(waiting)).SequenceEqual(bytes) && live.Store.Read(provisional.Id).Reply==Prefix,
            "A31 unlock distinguishes unmetered full frames from provisional saved prefix");
        string State()
        {
            using var db=new Store(p.Database);
            return CallPlan.Hash(new{tasks=db.ModelCalls.OrderBy(t=>t.Id).ToArray(),
                local=db.Charges(false).OrderBy(t=>t.Id).ToArray(),remote=db.Charges(true).OrderBy(t=>t.Id).ToArray()});
        }
        var state=State();
        for(int n=1;n<=2;n++)
        {
            Recover();
            var bills=live.Ledger.Capture().Entries.Concat(demo.Ledger.Capture().Entries).ToArray();
            check(new[]{proof,final,received}.All(job=>(job==received?demo:live).Store.Read(job.Id) is
                    {Task.ResultState:"candidate",Body.State:BodyState.Available,Reply:Text,Charge.State:"settled"} result &&
                    result.Charge.Tokens==Final && result.Charge.Amount==Cost(job)) &&
                live.Ledger.Current().Today.Held==Estimate(waiting)+Estimate(provisional) &&
                live.Ledger.Current().Today.Settled==Cost(proof)+Cost(final)+Cost(blank.Task) &&
                demo.Ledger.Current().Today.Settled==Cost(received) &&
                bills.Length==baseline.Count && bills.All(c=>baseline[c.Id].Snapshot==c.Snapshot) &&
                State()==state && wire.Count==1,"A31 repeat recovery preserves tasks, prices, charges and candidate eligibility "+n);
        }

        // 故意注入矛盾的来源和估价。即便两个正文同时不可读，也应先隔离真正的冲突。
        var foreign=Seed("foreign");
        var invalid=Seed("invalid");
        Writes.Run(p,db=>{
            foreach(var job in new[]{foreign,invalid})
            {
                var charge=db.Charges(false).Find(job.ChargeId)!;
                var attempt=charge.Details;
                var corruptAttempt=job==foreign
                    ? attempt with {Origin=attempt.Origin! with {AttemptId=Guid.NewGuid()}}
                    : attempt with {Quote=attempt.Quote with {Estimate=attempt.Quote.Estimate+1}};
                db.Entry(charge).Property(c=>c.Snapshot).CurrentValue=JsonSerializer.Serialize(corruptAttempt);
            }
            return true;
        });
        var damaged=State();
        using(Lock(Body(foreign)))
        using(Lock(Body(invalid)))
        {
            Recover();
            using var db=new Store(p.Database);
            check(CallStore.NeedsReview(db,foreign.Id) && CallStore.NeedsReview(db,invalid.Id) &&
                !CallStore.NeedsReview(db,waiting.Id) && demo.Ledger.Capture().Incomplete &&
                !live.Ledger.Capture().Incomplete && State()==damaged && wire.Count==1,
                "A31 body locks never mask wrong origins or prices, opposite ledger remains usable");
        }
    }
}
