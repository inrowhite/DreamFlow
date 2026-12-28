using System.Security.Cryptography;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

static partial class SqliteReceiptChecks
{
    internal static async Task Revision(Profile parent,Action<bool,string> check,string? only=null)
    {
        var core=typeof(Store).Assembly.Location;
        Console.WriteLine($"R1 Core={core} SHA256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core)))}");
        var cases=new[]{"up-both","down-both","same-both","up-db","up-read","down-exclusive","up-normal",
            "cut-both","unknown","remove","readonly","broken-file","foreign","no-folder","neither-r1",
            "no-seal","lost-ack-r1","kill-both","kill-early","agent","agent-clear","agent-old","agent-invalid",
            "agent-expired","agent-corrupt","agent-stop"};
        if(only!=null && !cases.Contains(only))throw new ArgumentException("Unknown R1 case");
        foreach(var name in cases.Where(c=>only==null || only==c))
        {
            var p=Setup(parent,"r1-"+name);
            if(name.StartsWith("agent"))await AgentCase(p,name,check);
            else await StreamCase(p,name,check);
        }
    }

    static string StreamResponse(string name)
    {
        var output=name.StartsWith("down")?9:name.StartsWith("same")?6:1;
        var start=name=="unknown"?"":",\"usage\":{\"prompt_tokens\":36,\"completion_tokens\":"+output+"}";
        var first="data: {\"choices\":[{\"delta\":{\"content\":\"三钱。\"},\"finish_reason\":null}]"+start+"}\n";
        if(name is "cut-both" or "unknown")return first;
        return first+"""
            data: {"choices":[{"delta":{"content":"且慢。"},"finish_reason":"stop"}]}
            data: {"choices":[],"usage":{"prompt_tokens":36,"completion_tokens":6}}
            data: [DONE]
            """;
    }

    static async Task StreamCase(Profile p,string name,Action<bool,string> check)
    {
        bool stream=name is not ("remove" or "readonly" or "broken-file" or "foreign" or "no-folder" or "neither-r1");
        bool busy=name.EndsWith("-both") || name is "kill-child" or "up-db" or "neither-r1" or "no-seal";
        bool pending=name is "unknown" or "neither-r1" or "no-seal" or "kill-early";
        bool invalid=name is "broken-file" or "foreign";
        bool partial=pending || name=="cut-both";
        string body=stream && !partial?"三钱。且慢。":"三钱。";
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var wire=new ChatContextChecks.Wire();
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release=new ManualResetEventSlim();
        var chat=new PrivateChat(demo,online:live){Checkpoint=(point,_)=>{
            if(point=="streaming" && ready.TrySetResult())release.Wait(Limit);
        }};
        byte[]? initial=null,foreign=null;
        string path;
        if(name is "kill-both" or "kill-early")
        {
            using var child=RevisionProcess(p,name);
            try
            {
                var line=await child.StandardOutput.ReadLineAsync().WaitAsync(Limit);
                if(line!=(name=="kill-early"?"provisional":"busy"))throw new Exception("missing checkpoint "+line);
                child.Kill();
                await child.WaitForExitAsync().WaitAsync(Limit);
            }
            finally {if(!child.HasExited)child.Kill();}
            using var db=new Store(p.Database);
            path=ReceiptJournal.FileName(p,db.ModelCalls.Single().Id);
            check(db.ModelCalls.Single().Stage=="sent" && File.Exists(path) &&
                File.Exists(path+".seal")==(name=="kill-both"),"R1 "+name+" durable boundary while locked");
        }
        else
        {
            live.Ledger.Configure(new(Guid.Empty,"CNY",null,5,10,1,0));
            var room=ChatChecks.Create(p,chat);
            var choice=new ChatChoice(room,ChatContextChecks.Provider(p));
            ChatContextChecks.Allow(chat,choice);
            if(name is "no-folder" or "neither-r1")File.WriteAllText(ReceiptJournal.Folder(p),"blocked");
            wire.Response=_=>{
                File.AppendAllText(Path.Combine(p.Root,"calls"),"1");
                return Task.FromResult(new HttpResponseMessage{Content=new StringContent(stream?StreamResponse(name):ChatContextChecks.Wire.Json)});
            };
            var turn=chat.Send(OnlineChatChecks.Draft(chat,choice,"合成核对",stream).Send).TurnId!.Value;
            await ready.Task.WaitAsync(Limit);
            using var db=new Store(p.Database);
            var id=db.ChatTurns.Find(turn)!.TaskId!.Value;
            path=ReceiptJournal.FileName(p,id);
            var work=live.Completion(id);
            try
            {
                if(name is not ("unknown" or "no-folder" or "neither-r1"))
                {
                    initial=File.ReadAllBytes(path);
                    var first=JsonSerializer.Deserialize<ReceiptJournal.Evidence>(initial)!;
                    check(!first.Final && first.Usage.Output==(name.StartsWith("down")?9:!stream || name.StartsWith("same")?6:1),
                        "R1 "+name+" first durable sample");
                }
                if(name=="remove")File.Delete(path);
                if(name=="readonly")File.SetAttributes(path,FileAttributes.ReadOnly);
                if(name=="no-seal")Directory.CreateDirectory(path+".seal");
                if(invalid)
                {
                    foreign=name=="broken-file"?"{"u8.ToArray():ForeignReceipt(p);
                    File.WriteAllBytes(path,foreign);
                }
                using var held=name.EndsWith("-both") || name is "kill-child" or "early-child" or "up-read" or "down-exclusive" or "no-seal"?
                    File.Open(path,FileMode.Open,FileAccess.Read,name=="down-exclusive"?FileShare.None:FileShare.Read):null;
                using var tx=busy || name=="early-child"?db.Database.BeginTransaction():null;
                if(name=="early-child"){Console.WriteLine("provisional");Thread.Sleep(Timeout.Infinite);}
                using var probe=name=="lost-ack-r1"?new CommitProbe("lost-ack"):null;
                release.Set();
                try {await work.WaitAsync(Limit);if(busy)throw new Exception("missing BUSY");}
                catch(SqliteException e) when(busy && e.SqliteErrorCode==5)
                {
                    if(name=="kill-child") {Console.WriteLine("busy");Thread.Sleep(Timeout.Infinite);}
                    check(db.ModelCalls.Single().Stage=="sent" && db.Charges(true).Single().State=="sent",
                        "R1 "+name+" exhausted, no premature success");
                }
                if(probe!=null)check(probe.Fired,"R1 lost acknowledgment reached");
            }
            finally
            {
                release.Set();
                if(name=="readonly")File.SetAttributes(path,FileAttributes.Normal);
                if(name=="no-seal")Directory.Delete(path+".seal");
            }
            check(wire.Count==1 && Count(p)==1,"R1 "+name+" one transport");
            if(!busy)
            {
                using var inspect=new Store(p.Database);
                check(inspect.ModelCalls.Single().ResultState==(partial?"draft":"applied") &&
                    inspect.Charges(true).Single().State==(pending?"pending":"settled"),"R1 "+name+" business callback completed");
            }
        }
        using var original=new Store(p.Database);
        var before=original.ModelCalls.Single();
        var price=original.Charges(true).Single();
        string? previous=null;
        for(int n=1;n<=2;n++)
        {
            if(n==2 && name=="up-normal")File.WriteAllBytes(path,initial!);
            await Cold(p);
            using var db=new Store(p.Database);
            var row=db.ModelCalls.Single();
            var charge=db.Charges(true).Single();
            var messages=db.ChatMessages.OrderBy(m=>m.Sequence).ToArray();
            var turn=db.ChatTurns.Single();
            bool review=CallStore.NeedsReview(db,row.Id);
            decimal amount=name=="cut-both"?0.00015625m:0.0009375m;
            var receipt=JsonSerializer.Deserialize<CallReceipt>(row.Receipt!)!;
            Console.WriteLine($"R1 {name} cold={n} state={row.Stage}/{row.ResultState} fee={charge.State} meter={charge.Tokens?.Input}/{charge.Tokens?.Output} amount={charge.Amount} messages={messages.Length} review={review} calls={Count(p)}");
            check(row.Id==before.Id && row.ResultId==before.ResultId && row.AttemptId==before.AttemptId &&
                row.OperationId==turn.Id && turn.TaskId==row.Id && row.Stage=="finished" &&
                charge.Id==price.Id && charge.Snapshot==price.Snapshot && charge.Day==price.Day &&
                CallStore.Matches(row,charge,true) && !db.Charges(false).Any() && Count(p)==1 &&
                review==invalid && receipt.Usage==charge.Tokens &&
                (pending?charge is {State:"pending",Amount:null,Tokens:null}:
                    charge.State=="settled" && charge.Amount==amount && charge.Tokens==new Meter(36,name=="cut-both"?1:6,null)),
                $"R1 {name} original identity, latest meter, amount, one request #{n}");
            if(!invalid)
            {
                var totals=live.Ledger.Current().Today;
                check(totals.Held==(pending?price.Details.Quote.Estimate:0) && totals.Settled==(pending?0:amount) &&
                    (!pending || totals.Pending==1),"R1 "+name+" budget #"+n);
            }
            else check(File.ReadAllBytes(path).SequenceEqual(foreign!),"R1 conflict bytes preserved #"+n);
            if(name is "no-seal" or "kill-early")
                check(File.Exists(path) && chat.Page(turn.ConversationId).Progress?.Notice.Contains("核对流水")==true,
                    $"R1 {name} provisional evidence retained, explicit review #{n}");
            if(!invalid && !pending)
                check(!File.Exists(path) && !File.Exists(path+".seal"),$"R1 {name} retired original and seal #{n}");
            check(messages.Length==(partial?1:2) && messages[0].Id==turn.MessageId && messages[0].Sequence==1 &&
                db.ChatVersions.Count()==messages.Length && db.ChatThreads.Single().History==0 && !db.ChatChanges.Any() &&
                (partial?row.ResultState=="draft":
                    row.ResultState=="applied" && messages[1].Sequence==2 && messages[1].ResultId==row.ResultId &&
                    receipt.BodyHash==CallJournal.Hash(body) && db.ChatVersions.Any(v=>v.Text==body)),
                $"R1 {name} exact message and adoption #{n}");
            var snapshot=CallPlan.Hash(new {row,charge,turn,messages});
            if(n==2)check(snapshot==previous,"R1 "+name+" no late changes");
            previous=snapshot;
            if(n==2)Integrity(db,check);
        }
    }

    static byte[] ForeignReceipt(Profile p)
    {
        var other=Setup(p,"other");
        using var engine=new ModelCallExecutor(other,new Wire(other));
        var plan=ExecutorChecks.Preview(engine,"alien");
        var row=engine.Store.Reserve(plan,true).Row;
        var journal=engine.Store.Dispatch(row.Id,plan,default);
        journal.Save(Usage,true,"成功",CallJournal.Hash(Reply),null);
        return File.ReadAllBytes(ReceiptJournal.FileName(other,row.Id));
    }
}
