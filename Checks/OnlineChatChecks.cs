using DreamFlow.Core;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using static ChatContextChecks;

static class OnlineChatChecks
{
    internal static (ChatSend Send,ChatPreview View) Draft(PrivateChat chat,ChatChoice choice,string text,
        bool stream=true,ChatProgress? retry=null)
    {
        var revision=chat.Page(choice.ConversationId).OnlineInput.Revision;
        var view=chat.Preview(new(choice,text,revision,retry?.Id,stream));
        return (new(Key(),choice.ConversationId,retry?.MessageId??Key(),revision,text,retry?.Id,
            Mode:"online",Preview:view.Id),view);
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"online-chat"));
        Store.Initialize(p);
        var wire=new Wire();
        var now=new DateTimeOffset(2026,12,30,12,0,0,TimeSpan.FromHours(8));
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),()=>now);
        var chat=new PrivateChat(demo,online:live);
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room,Provider(p));
        var budget=live.Ledger.Configure(new(Guid.Empty,"CNY",null,2,10,0.08m,0));
        Allow(chat,choice);
        var simulated=ChatChecks.Say(chat,room,"DEMO-HIDDEN");
        await ChatChecks.Wait(demo,chat.Send(simulated).TurnId!.Value);
        chat.Edit(new(Key(),room,1,"DEMO-DRAFT",3));
        var abandoned=Draft(chat,choice,"回执未知").Send;
        check(chat.Status(abandoned).State=="unknown" && chat.Withdraw(abandoned).State=="withdrawn",
            "read then invalidate uncommitted operation");
        Reject(()=>chat.Send(abandoned),check,"late request refused after explicit withdrawal");
        var first=Draft(chat,choice,"一包多少钱？");
        check(!first.View.Quote.NeedsConfirmation && first.View.Quote.Estimate==budget.Reminder,"equal threshold needs send only");
        Reject(()=>chat.Send(first.Send with {Text="替换"}),check,"reject stale input");
        Reject(()=>chat.Send(first.Send with {Preview=null}),check,"missing per-turn permission");
        var sent=chat.Send(first.Send);
        await ChatChecks.Wait(live,sent.TurnId!.Value);
        check(chat.Withdraw(first.Send).TurnId==sent.TurnId,"withdraw cannot undo a committed operation");
        var page=chat.Page(room);
        check(wire.Count==1 && JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(wire.Body!),first.View.Payload) &&
            wire.Address==first.View.Address && !wire.Body!.Contains("DEMO") &&
            page is {Items.Length:4,Progress:null,Input.Text:"DEMO-DRAFT",Usage:{State:"settled",Tokens.Input:36,Tokens.Cached:10,Tokens.Output:6}}
            && page.Items.Last() is {Text:"三钱。",Mode:"online"},"online final POST, stream, meter, separate draft and demo ledger");
        check(chat.Status(first.Send).State=="committed" && chat.Send(first.Send)==sent && wire.Count==1,
            "lost reply read-only reconciliation and same operation replay");
        Reject(()=>chat.Send(first.Send with {OperationId=Key()}),check,"no replay under fresh operation");
        var old=Draft(chat,choice,"会过期");
        now=now.AddMinutes(6);
        Reject(()=>chat.Send(old.Send),check,"expired approval");
        budget=live.Ledger.Configure(budget with {Reminder=0.079m});
        var next=Draft(chat,choice,"再来一包",false);
        var q=next.View.Quote;
        check(next.View.Sequences.SequenceEqual([3L,4L]) && q.NeedsConfirmation &&
            chat.Send(next.Send) is {TurnId:null,Estimate:0.08m} && wire.Count==1,"higher threshold, online history only, cancel has no effect");
        Reject(()=>chat.Send(next.Send with {Cost=Key()}),check,"forged cost token");
        Reject(()=>chat.ApproveCost(new(next.View.Id,0,q.BudgetRevision)),check,"wrong price approval");
        var token=chat.ApproveCost(new(next.View.Id,q.Estimate,q.BudgetRevision));
        Reject(()=>chat.Send(next.Send with {Preview=null,Cost=token}),check,"cost alone cannot authorize send");
        var third=Draft(chat,choice,"改了",false);
        Reject(()=>chat.Send(third.Send with {Cost=token}),check,"cost not transferable");
        var paid=third.Send with {Cost=chat.ApproveCost(new(third.View.Id,q.Estimate,q.BudgetRevision))};
        await ChatChecks.Wait(live,chat.Send(paid).TurnId!.Value);
        check(chat.Page(room).Items.Length==6 && wire.Count==2 &&
            JsonElement.DeepEquals(third.View.Payload,JsonSerializer.Deserialize<JsonElement>(wire.Body!)),
            "non-stream transport and separate cost authorization");
        foreach(var monthly in new[]{false,true})
        {
            budget=live.Ledger.Configure(budget with {Daily=monthly?2:0,Monthly=monthly?0:10});
            var blocked=Draft(chat,choice,"不能越过预算");
            var cost=chat.ApproveCost(new(blocked.View.Id,q.Estimate,budget.Revision));
            Reject(()=>chat.Send(blocked.Send with {Cost=cost}),check,"hard limit "+(monthly?"month":"day"));
        }
        budget=live.Ledger.Configure(budget with {Daily=2,Monthly=10,Reminder=1});
        var expired=Draft(chat,choice,"失效");
        chat.Revoke(room);Allow(chat,choice);
        Reject(()=>chat.Send(expired.Send),check,"revocation and regrant");
        var empty=Draft(chat,choice,"另一范围");
        check(empty.View.Sequences.Length==0 && empty.View.Omitted==4,"no derived content after grant changes");
        wire.Response=_=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){
            Content=new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"前缀\"}}]}\n")});
        await ChatChecks.Wait(live,chat.Send(empty.Send).TurnId!.Value);
        var failed=chat.Page(room).Progress!;
        check(failed is {State:"failed",Text:"前缀",Charge:"pending",Mode:"online"} && chat.Page(room).Items.Length==7,
            "early EOF prefix retained, never committed, unknown charge held");
        Reject(()=>chat.Send(new(Key(),room,failed.MessageId,0,"",failed.Id)),check,"demo cannot retry online");
        wire.Response=null;
        var retry=Draft(chat,choice,"",retry:failed);
        await ChatChecks.Wait(live,chat.Send(retry.Send).TurnId!.Value);
        check(chat.Page(room).Items.Length==8 && chat.Page(room).Progress==null && wire.Count==4,
            "new retry creates one reply and no duplicate input");
        foreach(var error in new[]{"500","507","timeout","invalid","missing"})
        {
            wire.Response=_=>error switch {
                "timeout"=>throw new OperationCanceledException(),
                "invalid"=>Task.FromResult(new HttpResponseMessage(){Content=new StringContent("data: broken")}),
                "missing"=>Task.FromResult(new HttpResponseMessage(){Content=new StringContent(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"没用量\"},\"finish_reason\":\"stop\"}]}\ndata: [DONE]\n")}),
                _=>Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)int.Parse(error)))
            };
            var cmd=Draft(chat,choice,error);
            var count=wire.Count;
            await ChatChecks.Wait(live,chat.Send(cmd.Send).TurnId!.Value);
            var result=chat.Page(room);
            check(result.Usage is {State:"pending",Amount:null,Tokens:null} && wire.Count==count+1 &&
                (error=="missing"?result.Progress==null && result.Items.Last().Text=="没用量":result.Progress?.State=="failed"),
                "sent once, pending "+error);
        }
        using(var db=new Store(p.Database))
        {
            check(db.Charges(false).Count()==1 && db.Charges(true).Count()==wire.Count && db.ChatPermits.Count()==wire.Count &&
                db.ChatThreads.Count()==1 && db.Charges(true).Count(c=>c.State=="pending")==6,
                "one room, separate ledgers and exact pending count");
            var actor=db.ChatThreads.Find(room)!.ActorId;
            void Invalid(FormattableString sql,string name)
            {
                try{db.Database.ExecuteSqlInterpolated(sql);throw new Exception(name);}
                catch(SqliteException ex) when(ex.SqliteErrorCode==19){check(true,name);}
            }
            Invalid($"INSERT INTO ChatMessages VALUES ({Key()},{room},99,{actor},{now},{Key()},NULL,0,'online')","online arbitrary result refused");
            Invalid($"UPDATE ChatPermits SET Selection='fake'","immutable permit");
            Invalid($"INSERT OR REPLACE INTO ChatPermits SELECT * FROM ChatPermits LIMIT 1","no replace permit");
            var demoResult=db.ModelCalls.Single(c=>c.SimulationChargeId!=null).ResultId;
            Invalid($"INSERT INTO ChatMessages VALUES ({Key()},{room},100,{actor},{now},{demoResult},NULL,0,'online')","simulation result refused");
        }
        var backup=Backup.Create(p);
        Backup.Verify(backup);
        var snapshot=chat.Page(room);
        using var restored=new ModelCallExecutor(new Profile(backup),new MockCompletions());
        check(new PrivateChat(restored).Page(room).Items.SequenceEqual(snapshot.Items),"verified backup retains independent sources");
    }
}
