using System.Text.Json;
using DreamFlow.Core;
using static ChatContextChecks;
using static OnlineChatChecks;

static class ChatPreviewRaces
{
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"preview-order"));
        Store.Initialize(p);
        var wire=new Wire();
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        Action? pause=null;
        // ValidateConnection 的凭据读取位于 Prepare 事务结束后、写入 previews 之前。
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>{
            Interlocked.Exchange(ref pause,null)?.Invoke();
            return "fixture-key";
        },wire));
        var chat=new PrivateChat(demo,online:live);
        var provider=OnlineEstimateChecks.Priced(p);
        var alternate=OnlineEstimateChecks.Priced(p,"alternate");
        var first=ChatChecks.Create(p,chat);
        var roster=new People(p).Read();
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var other=new ChatChoice(chat.Open(new(Key(),roster.Revision,card.Id,"药商",WorldId:card.WorldId,Independent:true)),provider);
        Allow(chat,other);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,2,4,0,0));
        ChatSend Approve((ChatSend Send,ChatPreview View) item)=>item.Send with {
            Cost=chat.ApproveCost(new(item.View.Id,item.View.Quote.Estimate,item.View.Quote.BudgetRevision))};
        var timeout=TimeSpan.FromSeconds(15);
        foreach(var scenario in new[]{"same","text","model","service","return","independent","approved"})
        {
            var a=new ChatChoice(first,provider);
            Allow(chat,a);
            var b=scenario switch {
                "service"=>new ChatChoice(first,alternate),
                "model"=>new ChatChoice(first,provider with {Model="second"}),
                "independent"=>other,
                _=>a
            };
            int before=wire.Count;
            var previous=Draft(chat,a,"已核对");
            var old=Approve(previous);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release=new ManualResetEventSlim();
            pause=()=>{
                entered.TrySetResult();
                if(!release.Wait(timeout))throw new TimeoutException("preview barrier");
            };
            var late=Task.Run(()=>Draft(chat,a,"旧文"));
            (ChatSend Send,ChatPreview View) latest;
            ChatSend? switched=null;
            try
            {
                await entered.Task.WaitAsync(timeout);
                if(scenario=="return")switched=Approve(Draft(chat,other,"独立输入"));
                if(scenario=="service")Allow(chat,b);
                latest=Draft(chat,b,scenario=="same"?"旧文":"新文"+scenario);
            }
            finally { release.Set(); }
            var label="reverse preview "+scenario;
            if(scenario=="independent")
            {
                var parallel=await late.WaitAsync(timeout);
                check(chat.Withdraw(Approve(parallel)).State=="withdrawn",label+" different room still valid");
            }
            else
            {
                try {await late.WaitAsync(timeout);throw new Exception(label+" old preview unexpectedly succeeded");}
                catch(CatalogError e) when(e.Message.Contains("状态已更新")) {check(true,label+" A rejected after B returned");}
            }
            if(switched!=null)check(chat.Withdraw(switched).State=="withdrawn",label+" other room approval preserved");
            Reject(()=>Approve(previous),check,label+" old preview cannot obtain new cost grant");
            Reject(()=>chat.Send(old),check,label+" obsolete approved send rejected");
            Reject(()=>chat.Send(latest.Send with {Cost=old.Cost}),check,label+" old cost not transferable");
            var valid=Approve(latest);
            await ChatChecks.Wait(live,chat.Send(valid).TurnId!.Value);
            using var db=new Store(p.Database);
            var payload=JsonSerializer.Deserialize<JsonElement>(wire.Body!);
            var lines=payload.GetProperty("messages");
            check(wire.Count==before+1 && db.ChatTurns.Count()==wire.Count && db.ModelCalls.Count()==wire.Count &&
                db.Charges(true).Count()==wire.Count && db.Charges(true).All(c=>c.State=="settled") &&
                wire.Address==(scenario=="service"?"https://alternate.invalid/v1":"https://priced.invalid/v1")+"/chat/completions" &&
                payload.GetProperty("model").GetString()==b.Once!.Model && lines[lines.GetArrayLength()-1].GetProperty("content").GetString()==valid.Text &&
                JsonElement.DeepEquals(payload,latest.View.Payload),label+" only B posted to selected service with exact parameters");
        }
    }
}
