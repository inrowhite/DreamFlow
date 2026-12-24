using DreamFlow.Core;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

static class ChatCrash
{
    internal static IEnumerable<string> Stages=>new[]{"input","reserved","sent","streaming","received",
        "accounted","finished","before-chat","writing-chat","saving-chat","saved-chat",
        "committed-chat","notifying-chat","notified-chat"}.Select(s=>"chat-"+s);

    sealed class Source(Profile p):ICompletions
    {
        public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,[EnumeratorCancellation] CancellationToken token)
        {
            await File.AppendAllTextAsync(Path.Combine(p.Root,"attempts"),"1",token);
            yield return new("片段",null,false);
            yield return new("完成",new(40,5,0),true);
        }
    }

    internal static async Task Child(Profile p,string stage)
    {
        using var engine=new ModelCallExecutor(p,new Source(p));
        void Freeze(string point)
        {
            if(point!=stage) return;
            Console.WriteLine("checkpoint");
            Thread.Sleep(Timeout.Infinite);
        }
        Task Notify()
        {
            using var db=new Store(p.Database);
            if(db.ChatTurns.Any(t=>t.State=="applied"))
            {
                Freeze("notifying-chat");
                File.AppendAllText(Path.Combine(p.Root,"notices"),"1");
                Freeze("notified-chat");
            }
            return Task.CompletedTask;
        }
        var chat=new PrivateChat(engine,Notify){
            Checkpoint=(point,_)=>Freeze(point),
            WriteEffects=(db,_)=>{
                if(stage!="saving-chat")return;
                ((SqliteConnection)db.Database.GetDbConnection()).CreateFunction("interrupt_save",()=>{
                    Freeze("saving-chat");
                    return 1;
                });
                db.Database.ExecuteSqlRaw("""
                    CREATE TEMP TRIGGER InsideSave AFTER INSERT ON ChatMessages WHEN NEW.ResultId IS NOT NULL
                    BEGIN SELECT interrupt_save(); END;
                    """);
            }
        };
        var room=ChatChecks.Create(p,chat);
        var command=ChatChecks.Say(chat,room,"测试重启");
        File.WriteAllText(Path.Combine(p.Root,"command"),JsonSerializer.Serialize(command));
        chat.Send(command);
        await Task.Delay(Timeout.Infinite);
    }

    internal static async Task Verify(Profile p,string stage,Func<Task> restart,Action<bool,string> check)
    {
        bool received=stage is not ("input" or "reserved" or "sent" or "streaming");
        string? expected=stage switch {"input"=>null,"reserved"=>"released","sent" or "streaming"=>"pending",_=>"settled"};
        var command=JsonSerializer.Deserialize<ChatSend>(File.ReadAllText(Path.Combine(p.Root,"command")))!;
        int Count(string name)=>File.Exists(Path.Combine(p.Root,name))?File.ReadAllText(Path.Combine(p.Root,name)).Length:0;
        if(stage is "saving-chat" or "saved-chat" or "committed-chat" or "notifying-chat" or "notified-chat")
        {
            using var interrupted=new Store(p.Database);
            bool durable=stage is not ("saving-chat" or "saved-chat");
            check(interrupted.ChatMessages.Count()==(durable?2:1) &&
                interrupted.ChatTurns.Single().State==(durable?"applied":"waiting") &&
                interrupted.ModelCalls.Single().ResultState==(durable?"applied":"candidate"),
                $"A31 chat {stage} visibility before recovery");
        }
        string? snapshot=null;
        for(int i=0;i<2;i++)
        {
            await restart();
            using var replay=new ModelCallExecutor(p,new Source(p));
            var receipt=new PrivateChat(replay,()=>{
                File.AppendAllText(Path.Combine(p.Root,"notices"),"1");
                return Task.CompletedTask;
            }).Send(command);
            using var db=new Store(p.Database);
            var turn=db.ChatTurns.Single();
            var entry=db.Charges(false).SingleOrDefault();
            var messages=db.ChatMessages.OrderBy(m=>m.Sequence).ToArray();
            var call=db.ModelCalls.SingleOrDefault();
            var versions=db.ChatVersions.OrderBy(v=>v.MessageId).ToArray();
            var op=db.ChatOperations.Find(command.OperationId);
            var thread=db.ChatThreads.Single();
            var next=JsonSerializer.Serialize(new {turn,entry,messages,call,op,versions});
            check(entry?.State==expected && !db.Charges(true).Any() && (entry==null ?
                call==null && turn.TaskId==null :
                call is {Stage:"finished"} && call.ResultState==(received?"applied":"draft") &&
                call.Id==turn.TaskId && call.OperationId==turn.Id && CallStore.Matches(call,entry,false) &&
                entry.Details.Origin!.Owner==new CallOwner(CallPurpose.LocalChat,"actor",Guid.Empty,
                    turn.Dependencies,thread.Id,ObjectRevision:turn.Id) &&
                (received ? entry.Tokens==new Meter(40,5,0) && entry.Amount==entry.Details.Quote.Price.Cost(40,5,0)
                          : entry.Tokens==null && entry.Amount==null)),
                $"A31 chat {stage} restart {i+1} exact meter, ledger, task and source");
            check(Count("attempts")== (received || stage=="streaming"?1:0) &&
                Count("notices")== (stage=="notified-chat"?1:0) && op?.Target==turn.Id &&
                op.Digest==CallPlan.Hash(command) && receipt.TurnId==turn.Id && thread.Id==command.ConversationId &&
                messages.Length==(received?2:1) && versions.Length==messages.Length &&
                db.ConversationScopes.Find(thread.Id)!.LastSequence==messages.Length &&
                messages[0].Id==turn.MessageId && turn.MessageId==command.MessageId &&
                messages[0].SenderId==thread.UserId && messages[0].ResultId==null &&
                db.ChatVersions.Find(turn.MessageId,1)?.Text==command.Text &&
                (received?turn.State=="applied" && messages[1].ResultId==call!.ResultId &&
                    messages[1].SenderId==thread.ActorId && db.ChatVersions.Find(messages[1].Id,1)?.Text=="片段完成":
                    turn.State=="failed") && (snapshot==null || next==snapshot),
                $"A31 chat {stage} restart {i+1} durable inputs, results and charges");
            snapshot=next;
        }
    }
}
