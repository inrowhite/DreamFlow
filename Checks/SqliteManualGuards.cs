using System.Text.Json;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

static partial class SqliteReceiptChecks
{
    // 每次从同一笔合法手动结算复制独立样本。只有下列负例注入不一致。
    static Profile CopyManual(Profile parent,Profile source,string name)
    {
        var p=new Profile(Path.Combine(parent.Root,"guard-"+name));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        using var src=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=source.Database,Pooling=false}.ToString());
        using var dest=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=p.Database,Pooling=false}.ToString());
        src.Open();
        dest.Open();
        src.BackupDatabase(dest);
        foreach(var file in Directory.EnumerateFiles(source.Root,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(source.Root,file);
            if(relative.StartsWith("Database"+Path.DirectorySeparatorChar))continue;
            var target=Path.Combine(p.Root,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target);
        }
        return p;
    }

    static async Task ManualGuards(Profile parent,Profile source,Action<bool,string> check)
    {
        foreach(var mode in new[]{"proof","foreign","broken","library","ledger","source","meter","late","locked","history","budget"})
        {
            var p=CopyManual(parent,source,mode);
            var live=new Billing(p,online:true);
            var demo=new Billing(p);
            using var original=new Store(p.Database);
            var row=original.ModelCalls.Single();
            var price=original.Charges(true).Single();
            var path=ReceiptJournal.FileName(p,row.Id);
            var receipt=JsonSerializer.Deserialize<CallReceipt>(row.Receipt!)!;
            var journal=new ReceiptJournal(original,p,row,price);
            var first=journal.Read()!;
            bool conflict=mode is not ("locked" or "history" or "budget");
            switch(mode)
            {
                case "proof":
                case "meter":
                    var altered=mode=="proof"?receipt with {FirstProof=new string('0',64)}:receipt with {Usage=first.Usage};
                    Writes.Run(p,db=>db.Entry(db.ModelCalls.Single()).Property(r=>r.Receipt).CurrentValue=JsonSerializer.Serialize(altered));
                    break;
                case "foreign": File.WriteAllBytes(path,ForeignReceipt(p));break;
                case "broken": File.WriteAllText(path,"{");break;
                case "library":
                    Writes.Run(p,db=>db.Entry(db.Settings.Find("model.receipts.library")!).Property(s=>s.Value).CurrentValue=Key().ToString("N"));
                    break;
                case "ledger":
                    var other=new Profile(Path.Combine(p.Root,"other"));
                    new ReceiptJournal(original,other,row with {OnlineChargeId=null,SimulationChargeId=price.Id},price)
                        .Save(first.Usage,true,"成功",first.BodyHash,null);
                    File.Copy(ReceiptJournal.FileName(other,row.Id),path,true);
                    break;
                case "source":
                    var attempt=price.Details;
                    var changed=attempt with {Origin=attempt.Origin! with {AttemptId=Key()}};
                    Writes.Run(p,db=>db.Entry(db.Charges(true).Single()).Property(r=>r.Snapshot).CurrentValue=JsonSerializer.Serialize(changed));
                    break;
                case "late":
                    journal.Observe(first.Usage,first.BodyHash,first.SavedChars!.Value,true);
                    journal.Save(new(36,9,null),true,"成功",CallJournal.Hash("迟到"),null);
                    check(journal.Read() is {Format:3,Usage.Output:9},"R2 genuine conflicting seal");
                    break;
                case "locked":
                    using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
                    {
                        await Cold(p);
                        using var db=new Store(p.Database);
                        check(!CallStore.NeedsReview(db,row.Id) && !Incomplete(live) && db.Charges(true).Single()==price,
                            "R2 temporarily unreadable, bill intact");
                    }
                    break;
                case "history":live.Merge(null);break;
                case "budget":
                    live.Configure(live.Capture().Budget with {CnyPerUsd=7.6m});
                    break;
            }
            var files=Directory.GetFiles(ReceiptJournal.Folder(p)).ToDictionary(f=>f,File.ReadAllBytes);
            using var snapshot=new Store(p.Database);
            var saved=snapshot.Charges(true).Single();
            var task=snapshot.ModelCalls.Single();
            for(int i=1;i<=2;i++)
            {
                live.Recover();
                demo.Recover();
                using var db=new Store(p.Database);
                if(mode=="budget")
                {
                    using var engine=new ModelCallExecutor(p,new MockCompletions());
                    using var wire=new ChatContextChecks.Wire();
                    using var online=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
                    var page=new PrivateChat(engine,online:online).Page(db.ChatTurns.Single().ConversationId);
                    check(page.Progress?.State=="stale" && page.Usage?.Amount==price.Amount && wire.Count==0,
                        $"R2 budget revision invalidates original request, not bill #{i}");
                }
                check(CallStore.NeedsReview(db,row.Id)==conflict && Incomplete(live)==(conflict || mode=="history") &&
                    !Incomplete(demo) && !db.Charges(false).Any() && db.ModelCalls.Single()==task &&
                    db.Charges(true).Single()==saved && saved.Amount==price.Amount && saved.Tokens==price.Tokens &&
                    files.All(pair=>File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                    Count(p)==1 && db.ChatMessages.Count()==1,$"R2 {mode} preserves bill, bytes and isolation #{i}");
                if(i==2)Integrity(db,check);
            }
        }
        await MixedManual(CopyManual(parent,source,"mixed"),check);
    }

    static async Task MixedManual(Profile p,Action<bool,string> check)
    {
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var wire=new ChatContextChecks.Wire();
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(demo,online:live);
        using var start=new Store(p.Database);
        var good=start.ModelCalls.Single();
        var original=start.Charges(true).Single();
        var room=start.ChatTurns.Single().ConversationId;
        var roster=new People(p).Read();
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var branch=roster.Instances.Single(i=>i.CardRevisionId!=null).BranchId;
        var other=chat.Open(new(Key(),roster.Revision,card.Id,"第二位药商",
            WorldId:card.WorldId,BranchId:branch,Independent:true));
        var choice=new ChatChoice(other,ChatContextChecks.Provider(p,"second"));
        ChatContextChecks.Allow(chat,choice);
        wire.Response=_=>{
            File.AppendAllText(Path.Combine(p.Root,"calls"),"1");
            return Task.FromResult(new HttpResponseMessage{Content=new StringContent(ChatContextChecks.Wire.Json)});
        };
        var turn=chat.Send(OnlineChatChecks.Draft(chat,choice,"另一条合成流水",false).Send).TurnId!.Value;
        await ChatChecks.Wait(live,turn);
        using var before=new Store(p.Database);
        var bad=before.ModelCalls.Single(c=>c.OperationId==turn);
        var bill=before.Charges(true).Find(bad.ChargeId)!;
        var file=ReceiptJournal.FileName(p,bad.Id);
        var alien=File.ReadAllBytes(ReceiptJournal.FileName(p,good.Id));
        File.WriteAllBytes(file,alien);
        for(int n=1;n<=2;n++)
        {
            await Cold(p);
            using var db=new Store(p.Database);
            var page=chat.Page(room);
            check(!CallStore.NeedsReview(db,good.Id) && CallStore.NeedsReview(db,bad.Id) && Incomplete(live.Ledger) &&
                !Incomplete(demo.Ledger) && page.Usage?.Tokens==original.Tokens && page.Progress is {State:"failed",CanRetry:true} &&
                chat.Page(other).Usage==null && File.ReadAllBytes(file).SequenceEqual(alien) &&
                db.Charges(true).Find(good.ChargeId)==original && db.Charges(true).Find(bad.ChargeId)==bill &&
                live.Ledger.Current().Today.Settled==original.Amount+bill.Amount && db.ChatMessages.Count()==3 &&
                Count(p)==2 && wire.Count==1,$"R2 mixed ledger, independent tasks #{n}");
            if(n==2)Integrity(db,check);
        }
    }
}
