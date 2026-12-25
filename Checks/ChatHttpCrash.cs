using System.Text.Json;
using DreamFlow.Core;
using static ChatContextChecks;
using static OnlineChatChecks;

static class ChatHttpCrash
{
    internal const string Stage="online-chat-http-arrived";

    // 同库另一个私聊已完整收件、结算并形成有效候选，等待业务提交。
    internal static async Task Child(Profile p)
    {
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        var wire=new Wire();
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold=new ManualResetEventSlim();
        var normal=new PrivateChat(demo,online:live){Checkpoint=(stage,_)=>{
            if(stage!="before-chat")return;
            ready.TrySetResult();
            hold.Wait();
        }};
        var interrupted=new PrivateChat(demo,online:live);
        var target=OnlineEstimateChecks.Priced(p);
        var other=new ChatChoice(ChatChecks.Create(p,normal),target);
        var roster=new People(p).Read();
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var choice=new ChatChoice(interrupted.Open(new(Key(),roster.Revision,card.Id,"药商",
            WorldId:card.WorldId,Independent:true)),target);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,1,2,1,0));
        Allow(normal,other);
        Allow(interrupted,choice);
        normal.Send(Draft(normal,other,"正常收件").Send);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
        var request=Draft(interrupted,choice,"首片段前中断");
        File.WriteAllText(Path.Combine(p.Root,"command"),JsonSerializer.Serialize(request.Send));
        wire.Response=async _=>{
            if(wire.Count!=2 || wire.Address!=request.View.Address ||
                !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(wire.Body!),request.View.Payload))
                throw new InvalidDataException();
            using(var count=new FileStream(Path.Combine(p.Root,"attempts"),FileMode.Append,FileAccess.Write))
            {
                count.WriteByte(1);
                count.Flush(true);
            }
            Console.WriteLine("checkpoint");
            // 永远不交付响应头、正文或用量。驱动收到上述信号才强杀这个子进程。
            return await new TaskCompletionSource<HttpResponseMessage>().Task;
        };
        interrupted.Send(request.Send);
        await new TaskCompletionSource().Task;
    }

    internal static async Task Verify(Profile p,Func<Task> restart,Action<bool,string> check)
    {
        var command=JsonSerializer.Deserialize<ChatSend>(File.ReadAllText(Path.Combine(p.Root,"command")))!;
        bool Once()=>File.ReadAllBytes(Path.Combine(p.Root,"attempts")).SequenceEqual(new byte[]{1}) &&
            !File.Exists(Path.Combine(p.Root,"calls"));
        var room=command.ConversationId;
        Guid turnId,task,charge;
        string quote;
        using(var db=new Store(p.Database))
        {
            var t=db.ChatTurns.Single(t=>t.ConversationId==room);
            var c=db.ModelCalls.Find(t.TaskId)!;
            var row=db.Charges(true).Find(c.ChargeId)!;
            (turnId,task,charge,quote)=(t.Id,c.Id,row.Id,row.Snapshot);
            check(Once() && t.State=="waiting" && c is {Stage:"sent",Sent:not null,Receipt:null} &&
                row is {State:"sent",Amount:null,Tokens:null} && row.Details.Quote.Estimate>0 &&
                db.ChatMessages.Single(m=>m.ConversationId==room).Id==command.MessageId &&
                !File.Exists(CallJournal.FileName(p,task)) && db.ModelCalls.Any(m=>m.Id!=task && m.ResultState=="candidate"),
                "A31 HTTP received once before response, sent reservation and independent candidate durable");
        }
        string? previous=null;
        for(int pass=1;pass<=2;pass++)
        {
            await restart();
            int notices=0;
            var wire=new Wire();
            using var demo=new ModelCallExecutor(p,new MockCompletions());
            using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
            var chat=new PrivateChat(demo,()=>{Interlocked.Increment(ref notices);return Task.CompletedTask;},live);
            var replay=chat.Send(command);
            var page=chat.Page(room);
            using var db=new Store(p.Database);
            var t=db.ChatTurns.Find(turnId)!;
            var c=db.ModelCalls.Find(task)!;
            var row=db.Charges(true).Find(charge)!;
            var result=live.Store.Read(task);
            var label="A31 HTTP before first response restart "+pass;
            check(Once() && wire.Count==0 && notices==0 && replay.TurnId==turnId && chat.Status(command).State=="committed"
                && page.Items.Length==1 && page.Items[0].Text==command.Text && db.ConversationScopes.Find(room)!.LastSequence==1
                && page.Progress is {State:"failed",Text:"",Charge:"pending"} && db.ChatVersions.Count()==3,
                label+" replay no dispatch, no duplicate message, sequence or notice");
            check(t.TaskId==task && t.State=="failed" && t.MessageId==command.MessageId &&
                c is {Stage:"finished",ResultState:"draft"} && c.OnlineChargeId==charge &&
                PrivateChat.OnlineOrigin(db,c,t,row.Details) && row.Snapshot==quote &&
                row is {State:"pending",Tokens:null,Amount:null} && result.Receipt is {Usage:null}
                && result.Reply=="" && !File.Exists(CallJournal.FileName(p,task)),
                label+" task finished, no candidate or body, exact pending reservation");
            var normal=db.ChatTurns.Single(x=>x.Id!=turnId);
            var applied=db.ModelCalls.Find(normal.TaskId)!;
            check(normal.State=="applied" && applied.ResultState=="applied" && db.ModelCalls.Count()==2 &&
                db.Charges(true).Count()==2 && db.Charges(true).Find(applied.ChargeId) is {State:"settled",Amount:0.000108m}
                && db.ChatMessages.Count(m=>m.ResultId==applied.ResultId)==1 &&
                chat.Page(normal.ConversationId).Items.Last().Text=="三钱。",
                label+" independent candidate adopted once and settled");
            var snapshot=JsonSerializer.Serialize(new {t,c,row,normal,applied,lines=db.ChatMessages.OrderBy(m=>m.Id).ToArray(),
                charges=db.Charges(true).OrderBy(x=>x.Id).ToArray(),versions=db.ChatVersions.OrderBy(v=>v.MessageId).ToArray()});
            if(previous!=null)check(previous==snapshot,label+" unchanged durable snapshot");
            previous=snapshot;
        }
    }
}
