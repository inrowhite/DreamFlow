using DreamFlow.Core;
using static ChatContextChecks;

static partial class GroupOnlineChecks
{
    static async Task Costs(Profile parent,Action<bool,string> check,List<object> trace)
    {
        using var s=new Scene(parent,"costs",check);
        var g=s.Groups;
        var a=s.A;
        var ledger=s.Live.Ledger;
        void Budget(decimal reminder,decimal day=10,decimal month=20,decimal? rate=null)=>
            s.Budget=ledger.Configure(s.Budget with {Reminder=reminder,Daily=day,Monthly=month,CnyPerUsd=rate});
        var original=s.Say(a,"今天谁在？");
        var no=s.Ask(a);
        var cmd=Command(no);
        check(no.Estimate==0.08m && no.Reminder>no.Estimate && !no.ConfirmCost && no.InputId==original &&
            g.ResponseStatus(cmd).State=="unknown" && s.Wire.Count==0 &&
            s.Read(db=>!db.GroupRounds.Any() && !db.ModelCalls.Any() && !db.Charges(true).Any() && !db.Charges(false).Any()),
            "A16 below threshold, local input, preview and cancellation use no budget");
        s.Refuse(()=>g.Respond(cmd with {Approve=false}),"no explicit outgoing approval");
        s.Refuse(()=>g.Respond(cmd with {ConversationId=s.B}),"approval cannot cross groups");
        s.Refuse(()=>g.Respond(cmd with {InputId=Key()}),"input substitution");
        g.Dismiss(new(a,no.Id));
        s.Refuse(()=>g.Respond(cmd),"explicit cancellation invalidates proof");
        var old=Command(s.Ask(a));
        s.Now=s.Now.AddMinutes(6);
        s.Refuse(()=>g.Respond(old),"five-minute approval expires");
        var edited=Command(s.Ask(a));
        g.Edit(new(Key(),a,g.Page(a).Input.Revision,"DRAFT-HIDDEN",5,"group"));
        s.Refuse(()=>g.Respond(edited),"draft changed after preview");
        g.Edit(new(Key(),a,g.Page(a).Input.Revision,"",0,"group"));
        s.Refuse(()=>g.Respond(edited),"restored draft text does not revive permission");
        using(var reopened=new GroupChat(s.Profile,s.Demo,online:s.Live))
        {
            var prior=Command(s.Ask(a));
            reopened.Recover();
            s.Refuse(()=>reopened.Respond(prior),"restart cannot restore outgoing approval");
        }
        Budget(0.08m);
        var obsolete=s.Ask(a);
        var equal=s.Ask(a,stream:true);
        g.Dismiss(new(a,obsolete.Id));
        s.Refuse(()=>g.Respond(Command(obsolete)),"late dismissal cannot revive superseded approval");
        check(equal is {Estimate:0.08m,Reminder:0.08m,ConfirmCost:false} && !equal.Quote.NeedsConfirmation,
            "A16 equality requires only outgoing approval");
        var accepted=Command(equal);
        await s.Execute(equal,"A16 equal, one streamed batch of two",accepted);
        s.Refuse(()=>g.Respond(accepted with {OperationId=Key()}),"consumed proof cannot fund a second operation");
        s.Refuse(()=>g.Respond(accepted with {Approve=false}),"committed operation cannot be changed");
        check(s.Last(a) is {State:"done",Delivered:2,Total:2,Amount:0.001875m} &&
            g.Page(a).Items.Length==3 && ledger.Current().Today is {Pending:0,Held:0,Settled:0.001875m},
            "two speakers one online settlement");

        s.Say(a,"我只批准这一句");
        Budget(0.079m);
        var over=s.Ask(a);
        check(over.ConfirmCost && over.Quote.NeedsConfirmation && over.Estimate>over.Reminder && s.Wire.Count==1,
            "A16 above threshold, cost cancellation leaves message");
        s.Refuse(()=>g.ApproveCost(new(over.Id,0,s.Budget.Revision)),"wrong amount");
        s.Refuse(()=>g.ApproveCost(new(over.Id,over.Estimate,Key())),"wrong budget revision");
        s.Refuse(()=>g.Respond(Command(over)),"no separate cost approval");
        var cancelled=s.Ask(a);
        var approved=Command(cancelled) with {Cost=s.Confirm(cancelled)};
        g.Dismiss(new(a,cancelled.Id));
        s.Refuse(()=>g.Respond(approved),"cancel after cost confirmation revokes both permissions");
        var forged=Command(s.Ask(a)) with {Cost=Key()};
        s.Refuse(()=>g.Respond(forged),"forged cost token");
        var other=s.Ask(a);
        var cost=s.Confirm(other);
        s.Refuse(()=>g.Respond(Command(other) with {Cost=cost,Approve=false}),"cost token alone");
        var transfer=Command(s.Ask(a)) with {Cost=cost};
        s.Refuse(()=>g.Respond(transfer),"cost token cannot move to new approval");
        var reprice=s.Ask(a);
        var stale=Command(reprice) with {Cost=s.Confirm(reprice)};
        s.Update(x=>x with {OutputPrice=100});
        s.Refuse(()=>g.Respond(stale),"changed price invalidates approval");
        s.Update(x=>x with {OutputPrice=156.25m});
        s.Refuse(()=>g.Respond(stale),"restoring price does not restore approval");
        var rebudget=s.Ask(a);
        var paid=Command(rebudget) with {Cost=s.Confirm(rebudget)};
        Budget(0.079m);
        s.Refuse(()=>g.Respond(paid),"new budget revision invalidates approval");
        foreach(var month in new[]{false,true})
        {
            Budget(0,month?10:0.08m,month?0.08m:20);
            s.Refuse(()=>{
                var preview=s.Ask(a);
                g.Respond(Command(preview) with {Cost=s.Confirm(preview)});
            },month?"hard monthly limit includes prior usage":"hard daily limit includes prior usage");
        }
        check(s.Wire.Count==1 && g.Page(a).Items.Length==4 && s.Read(db=>db.Charges(true).Count()==1),
            "no denied operation reached transport or duplicated input");
        Budget(0.079m);
        var ok=s.Ask(a);
        s.Wire.Response=_=>"[]";
        await s.Execute(ok,"A16 separate cost approval for empty result",Command(ok) with {Cost=s.Confirm(ok)});
        check(s.Last(a) is {State:"empty",Total:0,Delivered:0} && g.Page(a).Items.Length==4,"paid zero lines");

        s.Say(a,"价格变化");
        Budget(1);
        s.Update(x=>x with {Pricing="unknown",InputPrice=null,OutputPrice=null});
        s.Refuse(()=>s.Ask(a),"A27 unknown price");
        s.Update(x=>x with {Pricing="free"});
        var free=s.Ask(a);
        check(free is {Estimate:0,ConfirmCost:false} && free.Quote.Price.Kind=="free","explicitly free estimate");
        s.Wire.Response=p=>Batch(p,1);
        await s.Execute(free,"A27 zero cost still metered");
        check(s.Last(a) is {State:"done",Amount:0,Delivered:1},"free output settled");
        s.Say(a,"换汇");
        s.Update(x=>x with {Pricing="priced",Currency="USD",InputPrice=2,OutputPrice=10,CachePrice=1});
        s.Refuse(()=>s.Ask(a),"A27 no exchange rate");
        Budget(1,rate:7.2m);
        var fx=s.Ask(a);
        check(fx.Quote.Price is {Rate:7.2m,Accounting:"CNY",Currency:"USD"} &&
            fx.Estimate==(fx.Quote.Request.Input*2+5120)*7.2m/1000000m,"A27 exchange rate snapshot");
        s.Wire.Response=_=>"not a batch";
        await s.Execute(fx,"A27 metered illegal output");
        check(s.Last(a) is {State:"invalid",Amount:0.0018m,Delivered:0},"invalid business outcome retained CNY cost");

        var retryInput=s.Say(a,"超时后仅重试当前请求");
        var before=g.Page(a).Items.Length;
        s.Wire.Timeout=true;
        var unknown=s.Ask(a);
        await s.Execute(unknown,"A27 timeout",pending:true);
        var lost=s.Last(a);
        check(lost is {Charge:"pending",Amount:null,Delivered:0,Retryable:true} &&
            ledger.Current().Today.Held==unknown.Estimate,"unknown usage held without retry");
        s.Wire.Timeout=false;
        s.Wire.Response=p=>Batch(p,1);
        s.Refuse(()=>s.Ask(a),"no implicit retry");
        s.Refuse(()=>g.PreviewRequest(new(a,s.Primary,Retry:Key())),"wrong retry round");
        var retry=g.PreviewRequest(new(a,s.Primary,Retry:lost.Id));
        s.Wire.Missing=true;
        await s.Execute(retry,"manual retry with complete reply but absent usage",pending:true);
        check(retry.InputId==retryInput && g.Page(a).Items.Length==before+1 &&
            g.Page(a).Items.Count(t=>t.Id==retryInput)==1 && s.Last(a) is {State:"done",Delivered:1,Charge:"pending"} &&
            ledger.Current().Today.Held==unknown.Estimate+retry.Estimate,"retry once, one input, two pending reservations");
        ledger.Recover();
        g.Recover();
        check(ledger.Current().Today.Pending==2 && g.Page(a).Items.Length==before+1 &&
            s.Read(db=>!db.Charges(false).Any()),"no recovery replay or conversion to zero");
        s.Save(trace,"costs");
        await Competition(parent,check,trace);
        await DispatchChanges(parent,check,trace);
    }

    // 在预留事务已提交、执行器尚未放行网络任务时改变依赖。每次均保留原始输入与释放记录。
    static async Task DispatchChanges(Profile parent,Action<bool,string> check,List<object> trace)
    {
        using var s=new Scene(parent,"dispatch",check);
        var g=s.Groups;
        var a=s.A;
        var ledger=s.Live.Ledger;
        var releases=new List<object>();
        foreach(var change in new[]{"revoke","price","budget","draft","expiry","midnight"})
        {
            s.Say(a,"等待外发 "+change);
            if(change=="midnight")s.Now=new(2026,12,29,23,59,30,TimeSpan.FromHours(8));
            var v=s.Ask(a);
            var cmd=Command(v);
            bool reached=false;
            s.Gate=(stage,id)=>{
                if(stage!="reserved" || id!=cmd.OperationId)return;
                reached=ledger.Current().Today.Held==v.Estimate && s.Wire.Count==0;
                switch(change)
                {
                    case "revoke":g.Revoke(a);break;
                    case "price":s.Update(m=>m with {OutputPrice=100});break;
                    case "budget":s.Budget=ledger.Configure(s.Budget with {Daily=9});break;
                    case "draft":g.Edit(new(Key(),a,g.Page(a).Input.Revision,"DRAFT-HIDDEN",5,"group"));break;
                    case "expiry":s.Now=s.Now.AddMinutes(6);break;
                    case "midnight":s.Now=s.Now.AddMinutes(1);break;
                }
            };
            g.Respond(cmd);
            await g.Completion(cmd.OperationId).WaitAsync(Limit);
            s.Gate=null;
            var charge=s.Read(db=>db.Charges(true).Find(v.Quote.Request.Id)!);
            check(reached && charge is {State:"released",Amount:null,Tokens:null} && s.Wire.Count==0 &&
                ledger.Current().Month is {Pending:0,Settled:0,Held:0} &&
                s.Read(db=>db.ModelCalls.Single(c=>c.OperationId==cmd.OperationId) is {Sent:null,Stage:"finished"}) &&
                g.ResponseStatus(cmd).State=="committed" && s.Last(a).Delivered==0,
                "pre-dispatch "+change+" releases original reservation once with no HTTP");
            releases.Add(new {change,v.Estimate,charge.Id,charge.State});
        }
        var count=releases.Count;
        check(g.Page(a).Items.Length==count && s.Read(db=>db.Charges(true).Count()==count &&
            !db.Charges(false).Any() && db.ModelCalls.Count()==count && !db.GroupDeliveries.Any()),
            "dispatch refusal archives all released requests with no duplicate input");
        trace.Add(new {name="dispatch refusals",transmissions=0,simulation=0,online=count,
            totals=ledger.Current().Month,comparisons=Array.Empty<object>(),releases});
    }

    static async Task Competition(Profile parent,Action<bool,string> check,List<object> trace)
    {
        using var s=new Scene(parent,"compete",check);
        var g=s.Groups;
        var ledger=s.Live.Ledger;
        s.Budget=ledger.Configure(s.Budget with {Daily=0.08m});
        s.Say(s.A,"甲群");
        s.Say(s.B,"乙群");
        var v=s.Ask(s.A);
        var cmd=Command(v);
        var b=Command(s.Ask(s.B));
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Wire.Barrier=async token=>{
            entered.TrySetResult();
            await release.Task.WaitAsync(Limit,token);
        };
        var both=await Task.WhenAll(Task.Run(()=>g.Respond(cmd)),Task.Run(()=>g.Respond(cmd)));
        try
        {
            await entered.Task.WaitAsync(Limit);
            check(both[0]==both[1] && s.Wire.Count==1 && ledger.Current().Today is {Held:0.08m,Pending:1} &&
                s.Read(db=>db.GroupRounds.Count()==1 && db.Charges(true).Count()==1),"double click one actual reservation");
            s.Refuse(()=>g.Respond(b),"second approved group cannot consume the held amount");
            check(s.Wire.Count==1 && g.Page(s.B).Items.Length==1 && ledger.Current().Today.Held==0.08m,
                "held at transport, DB available, no charge for blocked group");
        }
        finally {release.TrySetResult();}
        await g.Completion(cmd.OperationId).WaitAsync(Limit);
        check(s.Wire.Count==1 && s.Last(s.A).Delivered==2 && ledger.Current().Today is {Held:0,Settled:0.001875m},
            "winner settled once after contention");
        s.Record(cmd.OperationId,"competition winner",s.Wire.Requests.Single(),v.Payload,v.Address,v.Source,v.Quote,v.Sequences,v.Actors);
        s.Save(trace,"competing budget");
    }
}
