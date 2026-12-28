using System.Diagnostics;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

static partial class SqliteReceiptChecks
{
    // 仅 Checks 订阅 EF 事务事件。提交前停在实际 SQLite 事务中，提交后模拟确认丢失。
    sealed class CommitProbe : IObserver<DiagnosticListener>,IObserver<KeyValuePair<string,object?>>,IDisposable
    {
        readonly string stage;
        readonly Action? interleave;
        readonly IDisposable listeners;
        readonly List<IDisposable> observers=[];
        internal bool Fired;
        internal CommitProbe(string stage,Action? interleave=null)
        {
            this.stage=stage;
            this.interleave=interleave;
            listeners=DiagnosticListener.AllListeners.Subscribe(this);
        }
        public void OnNext(DiagnosticListener listener)
        {
            if(listener.Name=="Microsoft.EntityFrameworkCore")observers.Add(listener.Subscribe(this,
                name=>name==RelationalEventId.TransactionCommitting.Name || name==RelationalEventId.TransactionCommitted.Name ||
                    stage=="revoke" && name==RelationalEventId.CommandExecuted.Name));
        }
        public void OnNext(KeyValuePair<string,object?> item)
        {
            if(!Fired && interleave!=null && item.Value is CommandExecutedEventData data &&
                data.Command.CommandText.Contains("FROM \"OnlineCharges\""))
            {
                Fired=true;
                interleave();
            }
            if(Fired || stage is not ("committing" or "lost-ack") ||
                (item.Key==RelationalEventId.TransactionCommitting.Name)!=(stage=="committing") ||
                item.Value is not TransactionEventData {Context:Store db} ||
                !db.ModelCalls.Local.Any(c=>c.Stage=="received"))return;
            Fired=true;
            if(stage=="committing")Freeze();
            throw new IOException("lost local commit confirmation");
        }
        public void OnCompleted(){}
        public void OnError(Exception error)=>throw error;
        public void Dispose()
        {
            listeners.Dispose();
            foreach(var observer in observers)observer.Dispose();
        }
    }

    static void Freeze()
    {
        Console.WriteLine("checkpoint");
        Thread.Sleep(Timeout.Infinite);
    }

    static Process Launch(Profile p,string stage)
    {
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true};
        foreach(var arg in new[]{typeof(SqliteReceiptChecks).Assembly.Location,"--sqlite-child",p.Root,stage})info.ArgumentList.Add(arg);
        return Process.Start(info)!;
    }

    static void Integrity(Store db,Action<bool,string> check)
    {
        db.Database.OpenConnection();
        using var cmd=db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText="PRAGMA integrity_check";
        bool valid=cmd.ExecuteScalar() as string=="ok";
        cmd.CommandText="PRAGMA foreign_key_check";
        check(valid && cmd.ExecuteScalar()==null,"SQLite integrity and foreign keys");
    }

    static void Snapshot(Profile p,Action<bool,string> check)
    {
        using var db=new Store(p.Database);
        using(var read=db.ReadSnapshot())
        {
            var native=(SqliteConnection)db.Database.GetDbConnection();
            using var cmd=native.CreateCommand();
            cmd.Transaction=(SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
            cmd.CommandText="PRAGMA journal_mode";
            Console.WriteLine($"provider={native.GetType().Assembly.GetName().Version} sqlite={native.ServerVersion} EF={typeof(DbContext).Assembly.GetName().Version}");
            check(cmd.Transaction.Connection==native && cmd.ExecuteScalar() as string=="wal" &&
                native.DefaultTimeout==2 && db.Database.GetCommandTimeout()==2,"EF enlisted in native WAL transaction, timeout 2s");
            int count=db.Settings.Count();
            var watch=Stopwatch.StartNew();
            for(int i=0;i<12;i++)Writes.Run(p,w=>w.Settings.Add(new("writer-"+i,"1")).Entity);
            check(db.Settings.Count()==count && watch.Elapsed<Limit,"12 independent commits during stable read");
        }
        check(db.Database.CurrentTransaction==null && db.Settings.Count(s=>s.Id.StartsWith("writer-"))==12,
            "snapshot released and fresh view observes all writes");
    }

    static void Verify(Profile p,bool rewrite,string name,Action<bool,string> check,bool draft=false,bool unknown=false)
    {
        using var db=new Store(p.Database);
        int count=rewrite?2:1;
        var turn=db.ChatTurns.OrderByDescending(t=>t.Number).First();
        var call=db.ModelCalls.Find(turn.TaskId)!;
        var receipt=JsonSerializer.Deserialize<CallReceipt>(call.Receipt!)!;
        var entry=db.Charges(false).Find(call.ChargeId)!;
        var quote=entry.Details.Quote;
        var cost=quote.Price.Cost(Usage.Input,Usage.Output,Usage.Cached);
        var totals=new Billing(p).Current().Today;
        check(Count(p)==count && db.ModelCalls.Count()==count && db.ChatTurns.Count()==count &&
            db.Charges(false).Count()==count && !db.Charges(true).Any() && CallStore.Matches(call,entry,false) &&
            call.OperationId==turn.Id && call.Stage=="finished" && !CallStore.NeedsReview(db,call.Id) &&
            !File.Exists(ReceiptJournal.FileName(p,call.Id)) && receipt.BodyHash==CallJournal.Hash(draft?Prefix:Reply) &&
            receipt.Usage==entry.Tokens && (unknown
                ? entry is {State:"pending",Usage:null,Amount:null} && totals.Held==quote.Estimate && totals.Settled==0
                : entry.State=="settled" && entry.Tokens==Usage && entry.Amount==cost && totals.Held==0 && totals.Settled==cost*count),
            name+" exact ledger, origin, digest, transport count");
        using var engine=new ModelCallExecutor(p,new Wire(p));
        var page=new PrivateChat(engine).Page(turn.ConversationId);
        var messages=db.ChatMessages.OrderBy(m=>m.Sequence).ToArray();
        check(messages.Length==(draft?1:2) && messages[0].Id==turn.MessageId && page.Room.Last==messages.Length &&
            page.Room.History==0 && !db.ChatChanges.Any() && db.ChatVersions.Count()==messages.Length &&
            page.Items.Select(m=>m.Sequence).SequenceEqual(draft?[1L]:[1L,2L]) && page.Items.All(m=>m.Version==1) &&
            (draft?call.ResultState=="draft" && page.Progress?.Text==Prefix:
                rewrite?call.ResultState=="candidate" && page.Progress is {State:"candidate",Text:Reply} &&
                    page.Items[1].Text=="原回复" && messages[1].ResultId!=call.ResultId:
                call.ResultState=="applied" && page.Progress==null && page.Items[1].Text==Reply && messages[1].ResultId==call.ResultId),
            name+" sequence, first version, explicit adoption only");
    }

    static async Task Cold(Profile p)
    {
        using var child=Launch(p,"cold");
        try
        {
            await child.WaitForExitAsync().WaitAsync(Limit);
            if(child.ExitCode!=0)throw new Exception("cold recovery failed");
        }
        finally{if(!child.HasExited)child.Kill();}
    }

    static async Task Restart(Profile p,string stage,Action<bool,string> check)
    {
        string? prior=null;
        for(int i=1;i<=2;i++)
        {
            await Cold(p);
            State(p,"cold"+i);
            Verify(p,stage=="kill",stage+" cold"+i,check,stage is "before-meter" or "meter",stage=="before-meter");
            using var db=new Store(p.Database);
            var snapshot=CallPlan.Hash(new {Calls=db.ModelCalls.OrderBy(c=>c.Id).ToArray(),
                Charges=db.Charges(false).OrderBy(c=>c.Id).ToArray(),Turns=db.ChatTurns.OrderBy(t=>t.Number).ToArray(),
                Messages=db.ChatMessages.OrderBy(m=>m.Sequence).ToArray(),Versions=db.ChatVersions.OrderBy(v=>v.MessageId).ToArray()});
            if(i==2)
            {
                check(prior==snapshot,stage+" stable ResultId and all persisted values on second cold start");
                Integrity(db,check);
            }
            prior=snapshot;
        }
    }

    static async Task Crash(Profile p,string stage,Action<bool,string> check)
    {
        using var child=Launch(p,stage);
        try
        {
            var marker=await child.StandardOutput.ReadLineAsync().WaitAsync(Limit);
            if(stage=="lost-ack")
            {
                await child.WaitForExitAsync().WaitAsync(Limit);
                check(marker=="read-back" && child.ExitCode==0,"EF post-commit fault reached");
                Verify(p,false,stage,check);
            }
            else
            {
                check(marker=="checkpoint","process reached "+stage);
                child.Kill();
                await child.WaitForExitAsync().WaitAsync(Limit);
                using var db=new Store(p.Database);
                var row=db.ModelCalls.Single();
                var expected=stage is "before-meter" or "meter" or "committing"?"sent":stage;
                var evidence=new ReceiptJournal(db,p,row,db.Charges(false).Single()).Read();
                check(row.Stage==expected && row.ResultState==(stage=="finished"?"candidate":"waiting") &&
                    (stage switch {
                        "before-meter" or "finished"=>evidence==null,
                        "meter"=>evidence is {Final:false} && evidence.Usage==Usage,
                        _=>evidence is {Final:true} && evidence.Usage==Usage
                    }),stage+" durable boundary");
            }
            State(p,stage);
            await Restart(p,stage,check);
        }
        finally {if(!child.HasExited)child.Kill();}
    }
}
