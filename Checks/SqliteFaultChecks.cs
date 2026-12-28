using System.Text.Json;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

static partial class SqliteReceiptChecks
{
    static async Task FailureCases(Profile parent,Action<bool,string> check)
    {
        foreach(string mode in new[]{"unknown","broken","stop","exclusive","readonly","no-file","neither","delete","insert"})
        {
            var p=Setup(parent,mode);
            bool blocked=mode is "neither" or "no-file";
            if(blocked)File.WriteAllText(ReceiptJournal.Folder(p),"blocked");
            var wire=new Wire(p){Mode=mode};
            using var engine=new ModelCallExecutor(p,wire);
            var chat=new PrivateChat(engine,()=>Task.FromException(new IOException("offline")));
            var (room,id)=await Start(p,engine,chat,wire,false);
            using var db=new Store(p.Database);
            var turn=db.ChatTurns.Single();
            var work=engine.Completion(id);
            var path=CallJournal.FileName(p,id);
            if(mode=="stop")chat.Stop(new(room,turn.Id));
            if(mode=="delete")
            {
                var edit=new ChatRevision(Key(),room,new(turn.MessageId,1,0,1));
                chat.Revise(edit with {Confirmation=chat.Impact(edit).Confirmation});
            }
            if(mode=="insert")
            {
                wire.Seed=true;
                await ChatChecks.Wait(engine,chat.Send(ChatChecks.Say(chat,room,"插话")).TurnId!.Value);
            }
            if(mode=="readonly")File.SetAttributes(path,FileAttributes.ReadOnly);
            try
            {
                using var handle=mode=="exclusive"?File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None):null;
                using var tx=mode=="neither"?db.Database.BeginTransaction():null;
                wire.Resume.SetResult();
                try {await work.WaitAsync(Limit);}
                catch(SqliteException e) when(mode=="neither" && e.SqliteErrorCode==5)
                {check(true,"dual failure reported by execution handle");}
                if(mode=="neither")check(chat.Page(room).Progress is {CanRetry:false,Notice:ModelCallExecutor.Interrupted} &&
                    db.ModelCalls.Single().Stage=="sent" && db.Charges(false).Single().State=="sent",
                    "both stores failed, visible warning and no success");
            }
            finally {if(mode=="readonly")File.SetAttributes(path,FileAttributes.Normal);}
            for(int i=1;i<=2;i++)
            {
                engine.Ledger.Recover();
                chat.Recover();
                var result=engine.Store.Read(id);
                var page=chat.Page(room);
                bool pending=mode is "unknown" or "neither";
                check(Count(p)==(mode=="insert"?2:1) && (pending?result.Charge is {State:"pending",Usage:null,Amount:null} &&
                    engine.Ledger.Current().Today.Held==result.Charge.Details.Quote.Estimate:
                    result.Charge.State=="settled" && result.Charge.Tokens==Usage &&
                    result.Charge.Amount==0.001186m && engine.Ledger.Current().Today.Held==0) &&
                    (mode switch {
                        "no-file"=>page.Items is [_,{Text:Reply}] && result.Task.ResultState=="applied",
                        "insert"=>page.Items is [_,{Text:"插话"},{Text:"原回复"}] && page.Progress==null,
                        "delete"=>page.Items.Length==0 && page.Room.History==1 && page.Progress?.Text=="" &&
                            chat.Retired(room,null).Length==1,
                        "neither"=>result.Task.ResultState=="draft" && page.Items.Length==1,
                        _=>result.Task.ResultState=="draft" && page.Items.Length==1 && result.Reply==Prefix
                    }),mode+" isolated result and charge #"+i);
            }
        }
        EvidenceCases(Setup(parent,"evidence"),check);
        await RevokeDuringPage(Setup(parent,"page-revoke"),check);
        await OnlineCases(parent,check);
    }

    static void EvidenceCases(Profile p,Action<bool,string> check)
    {
        var now=new DateTimeOffset(2026,12,31,23,59,55,TimeSpan.FromHours(8));
        using var engine=new ModelCallExecutor(p,new Wire(p),()=>now);
        var store=engine.Store;
        var target=ExecutorChecks.Provider(p,"price");
        var budget=engine.Ledger.Configure(new(Guid.Empty,"CNY",7.2m,50,100,2,0));
        Writes.Run(p,db=>{
            var provider=db.Providers.Find(target.Provider)!;
            var spec=ModelCatalog.Decode(provider);
            db.Entry(provider).Property(v=>v.Configuration).CurrentValue=JsonSerializer.Serialize(spec with {
                Models=[spec.Models[0] with {Currency="USD",InputPrice=1,OutputPrice=2}]});
            return true;
        });
        var rows=new Dictionary<string,ModelCall>();
        var bytes=new Dictionary<string,byte[]>();
        string PathOf(string mode)=>ReceiptJournal.FileName(p,rows[mode].Id);
        foreach(var mode in new[]{"good","duplicate","corrupt","foreign","conflict","manual","wrong-price","partial","missing","locked","half","expired"})
        {
            var plan=ExecutorChecks.Preview(engine,mode,target);
            var row=store.Reserve(plan,true).Row;
            rows.Add(mode,row);
            var journal=store.Dispatch(row.Id,plan,default);
            CallJournal.Append(p,row.Id,Reply,0);
            var receipt=new CallReceipt("成功","",Usage,null,CallJournal.Hash(Reply));
            journal.Save(Usage,true,receipt.Outcome,receipt.BodyHash,null);
            var file=PathOf(mode);
            bytes[mode]=File.ReadAllBytes(file);
            var body=CallJournal.FileName(p,row.Id);
            switch(mode)
            {
                case "duplicate":store.Record(row.Id,receipt);store.Account(row.Id);store.Complete(row.Id,receipt);break;
                case "conflict":store.Record(row.Id,receipt with {Usage=new(1,2,null)});store.Account(row.Id);break;
                case "manual":
                    store.Record(row.Id,receipt with {Usage=null});store.Account(row.Id);
                    engine.Ledger.Reconcile(row.ChargeId,new(1,2,null));break;
                case "foreign":File.WriteAllBytes(file,bytes["good"]);break;
                case "corrupt":File.WriteAllText(file,"{}");break;
                case "partial":File.Move(file,file+".new");File.WriteAllText(file+".new","{");break;
                case "wrong-price":
                    Writes.Run(p,db=>db.Entry(db.Charges(false).Find(row.ChargeId)!).Property(x=>x.Day).CurrentValue=new(2026,12,30));break;
                case "missing":File.Delete(body);break;
                case "half":using(var stream=File.OpenWrite(body))stream.SetLength(stream.Length-1);break;
                case "expired":File.SetLastWriteTimeUtc(body,DateTime.UtcNow.AddDays(-2));break;
            }
        }
        now=now.AddMinutes(1);
        engine.Ledger.Configure(budget with {CnyPerUsd=6.5m});
        using(File.Open(PathOf("locked"),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            engine.Ledger.Recover();
            check(store.Read(rows["locked"].Id).Task.Stage=="sent" && File.Exists(PathOf("locked")),
                "exclusive receipt retains sent until unlocked");
        }
        for(int i=1;i<=2;i++)
        {
            File.WriteAllBytes(PathOf("duplicate"),bytes["duplicate"]);
            engine.Ledger.Recover();
            new Billing(p,online:true).Recover();
            using var db=new Store(p.Database);
            foreach(var (mode,row) in rows)
            {
                var charge=db.Charges(false).Find(row.ChargeId)!;
                var task=db.ModelCalls.Find(row.Id)!;
                bool review=CallStore.NeedsReview(db,row.Id);
                bool exists=File.Exists(PathOf(mode));
                check((mode switch {
                    "corrupt" or "foreign" or "wrong-price"=>review && exists && charge.State=="sent" && charge.Tokens==null,
                    "conflict" or "manual"=>review && exists && charge.Tokens==new Meter(1,2,null,mode=="manual"),
                    "partial"=>!review && !exists && charge.State=="pending" && charge.Tokens==null && task.ResultState=="draft",
                    _=>!review && !exists && task.ResultState==(mode is "missing" or "half" or "expired"?"draft":"candidate") &&
                        charge.State=="settled" && charge.Tokens==Usage && charge.Day==new DateOnly(2026,12,31) &&
                        charge.Details.Quote.Price.Rate==7.2m && charge.Amount==0.00072m
                }) && !db.Charges(true).Any() && db.ModelCalls.Count()==rows.Count,mode+" proof and original price #"+i);
            }
            Integrity(db,check);
        }
        var backup=Backup.Create(p);
        Backup.Verify(backup);
        check(!Directory.Exists(Path.Combine(backup,"Receipts")) && !Directory.Exists(Path.Combine(backup,"Temp")),
            "verified database backup excludes transient bodies and local recovery queue");
        // 同一任务、流水、报价和正文，只有库标识不同。不能把原库证据嫁接到另一库。
        var copy=new Profile(Path.Combine(p.Root,"isolated-copy"));
        Directory.CreateDirectory(Path.GetDirectoryName(copy.Database)!);
        File.Copy(new Profile(backup).Database,copy.Database);
        Store.Initialize(copy);
        Writes.Run(copy,db=>{Workspace.Write(db,"model.receipts.library",Key().ToString("N"));return true;});
        Directory.CreateDirectory(ReceiptJournal.Folder(copy));
        var other=ReceiptJournal.FileName(copy,rows["good"].Id);
        File.WriteAllBytes(other,bytes["good"]);
        new Billing(copy).Recover();
        using var inspect=new Store(copy.Database);
        check(File.Exists(other) && CallStore.NeedsReview(inspect,rows["good"].Id) &&
            inspect.Charges(false).Find(rows["good"].ChargeId)!.Tokens==Usage,"foreign library proof retained without overwriting settled ledger");
    }

    static async Task RevokeDuringPage(Profile p,Action<bool,string> check)
    {
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var wire=new ChatContextChecks.Wire();
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,5,10,1,0));
        var saved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume=new ManualResetEventSlim();
        var chat=new PrivateChat(demo,online:live){Checkpoint=(stage,_)=>{
            if(stage=="streaming"){saved.TrySetResult();resume.Wait(Limit);}
        }};
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room,ChatContextChecks.Provider(p));
        ChatContextChecks.Allow(chat,choice);
        var turn=chat.Send(OnlineChatChecks.Draft(chat,choice,"流中撤权").Send).TurnId!.Value;
        try
        {
            await saved.Task.WaitAsync(Limit);
            check(chat.Page(room).Progress?.Text=="三钱。","visible authorized prefix");
            using var probe=new CommitProbe("revoke",()=>chat.Revoke(room));
            var page=chat.Page(room);
            check(probe.Fired && page.Progress is {Text:"",State:"stale"} && page.Items.Length==1,
                "revoke committed during real Page, previous fragment withheld");
        }
        finally{resume.Set();}
        await ChatChecks.Wait(live,turn);
        check(wire.Count==1 && chat.Page(room) is {Items.Length:1,Usage.State:"settled",Progress.Text:""},
            "revocation leaves one settled POST and no late message");
    }

    static async Task OnlineCases(Profile parent,Action<bool,string> check)
    {
        foreach(var mode in new[]{"revoke","append","trial"})
        {
            var p=Setup(parent,"online-"+mode);
            using var demo=new ModelCallExecutor(p,new MockCompletions());
            using var wire=new ChatContextChecks.Wire();
            using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
            live.Ledger.Configure(new(Guid.Empty,"CNY",null,5,10,1,0));
            var chat=new PrivateChat(demo,online:live);
            var room=ChatChecks.Create(p,chat);
            await ChatChecks.Wait(demo,chat.Send(ChatChecks.Say(chat,room,"本机")).TurnId!.Value);
            var choice=new ChatChoice(room,ChatContextChecks.Provider(p));
            ChatContextChecks.Allow(chat,choice);
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.Response=async token=>{
                File.AppendAllText(Path.Combine(p.Root,"calls"),"1");
                ready.SetResult();
                await resume.Task.WaitAsync(Limit,token);
                return new(){Content=new StringContent(ChatContextChecks.Wire.Json)};
            };
            using var db=new Store(p.Database);
            if(mode=="trial")
            {
                var card=db.CharacterCards.Single(c=>c.WorldId==null);
                var key=new TrialKey(card.Id,db.CardRevisions.Single(r=>r.CardId==card.Id).Id,true);
                var trial=new CharacterTrials(demo,live);
                var version=trial.Edit(new(key,0,"试聊"));
                var preview=trial.Preview(new(new(key,version,"试聊"),choice.Once!,[],false,false));
                trial.Send(new(key,preview.Id));
            }
            else chat.Send(OnlineChatChecks.Draft(chat,choice,"在线",false).Send);
            await ready.Task.WaitAsync(Limit);
            var id=db.ModelCalls.Single(c=>c.OnlineChargeId!=null).Id;
            string file=ReceiptJournal.FileName(p,id);
            var path=CallJournal.FileName(p,id);
            if(mode=="append")Directory.CreateDirectory(path);
            if(mode=="revoke")chat.Revoke(room);
            var work=live.Completion(id);
            using(var tx=db.Database.BeginTransaction())
            {
                resume.SetResult();
                try {await work.WaitAsync(Limit);throw new Exception("write lock did not block Record");}
                catch(SqliteException e) when(e.SqliteErrorCode==5)
                {check(true,mode+" online lock timeout surfaced");}
                check(File.Exists(file) && db.Charges(true).Single().State=="sent" &&
                    !File.ReadAllText(file).Contains("fixture-key"),mode+" whole response usage before append, no credential");
            }
            if(mode=="trial")
            {
                CharacterTrials.Cleanup(p,true);
                check(File.Exists(file) && !File.Exists(path),"trial exit removes text only");
            }
            if(mode=="append")Directory.Delete(path);
            for(int i=1;i<=2;i++)
            {
                await Cold(p);
                var recovered=live.Store.Read(id);
                var page=chat.Page(room);
                check(wire.Count==1 && Count(p)==1 && recovered.Charge is {State:"settled",Amount:0.0009375m} &&
                    recovered.Charge.Tokens==new Meter(36,6,null) && recovered.Task.ResultState==(mode=="revoke"?"stale":"draft") &&
                    !File.Exists(file) && db.Charges(false).Single().State=="settled" &&
                    page.Items.Length==(mode=="trial"?2:3) && page.Progress?.Text is null or "",
                    mode+" online recovery, original demo intact, no adoption or redispatch #"+i);
            }
        }
    }
}
