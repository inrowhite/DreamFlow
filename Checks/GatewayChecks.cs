using System.Runtime.CompilerServices;
using System.Text.Json;
using DreamFlow.Core;

static class GatewayChecks
{
    sealed class Paused : ICompletions
    {
        public TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,[EnumeratorCancellation] CancellationToken token)
        {
            yield return new("部分回复",null,false);
            Ready.SetResult();
            await Resume.Task.WaitAsync(token);
            yield return new("结束",new(50,5,0),true);
        }
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"gateway"));
        Store.Initialize(p);
        var agents=new Agents(p);
        var ledger=new Billing(p);
        var book=agents.Read();
        var actor=book.Items.Single(x=>x.Id=="actor");
        check(book.Items.Length==9 && book.Items.DistinctBy(a=>a.Id).Count()==9,"nine presets");
        void Reject(Action act,string name)
        {
            try { act(); throw new InvalidOperationException(name); }
            catch(CatalogError) { check(true,name); }
        }
        AgentBook Edit(string action,Agent a)=>agents.Edit(new(book.Revision,action,a));
        Reject(()=>Edit("save",actor with {Template="{{file}}"}),"unknown variable denied");
        Reject(()=>Edit("delete",actor),"cannot delete preset");
        book=Edit("create",actor with {Name="战斗描写",Json=true});
        var custom=book.Items.Last();
        check(custom.Id!=actor.Id && book.Items.Length==10,"custom copy");
        TrialInput Input(string scenario="ok",Guid previous=default)=>new(book.Revision,"actor",null,
            "明日何时出发？","",scenario,false,previous);
        using (var gateway=new ModelGateway(p,new MockCompletions(),()=>throw new IOException()))
        {
            var preview=gateway.Preview(Input());
            check(preview.Messages[0].Content.Contains("卯时") && preview.Reason=="全局默认","filtered sample preview");
            book=Edit("save",actor with {UseSample=false});
            Reject(()=>gateway.Start(preview.Quote.Request.Id,true),"changed agent invalidates approval");
            Reject(()=>gateway.Preview(Input()),"missing sample denied");
            book=Edit("reset",actor);
            Reject(()=>gateway.Preview(Input() with {Target=new(Guid.NewGuid(),"lost")}),"no silent fallback");
            var first=gateway.Preview(Input() with {Target=Agents.Demo});
            check(first.Reason=="本次指定","explicit target");
            gateway.Start(first.Quote.Request.Id,true);
            await gateway.WaitAsync();
            var view=gateway.Read();
            check(view.Turn?.State=="completed" && view.Amount>0 && view.Turn.Reply.Contains("卯时"),"notification failure isolated");
            Reject(()=>gateway.Start(first.Quote.Request.Id,true),"no duplicate dispatch");
            Reject(()=>gateway.Preview(Input()),"stale conversation denied");
            var multi=gateway.Preview(Input("missing",view.Turn!.Id));
            check(multi.Messages.Length==4 && multi.Messages[2].Content==view.Turn.Reply,"second turn context");
            gateway.Start(multi.Quote.Request.Id,true);
            await gateway.WaitAsync();
            check(gateway.Read() is {Turn.State:"completed", Amount:null,BillingState:"pending"},"valid result missing usage");
            var other=gateway.Preview(Input("invalid",multi.Quote.Request.Id) with {AgentId=custom.Id});
            check(other.Messages.Length==2 && other.Json,"agent history isolation");
            check(!other.Messages[0].Content.Contains("卯时"),"copied agent excludes private example");
            gateway.Start(other.Quote.Request.Id,true);
            await gateway.WaitAsync();
            check(gateway.Read() is {Turn.State:"draft",BillingState:"settled"},"invalid JSON candidate rejected");
            gateway.Clear(other.Quote.Request.Id);
            foreach (var mode in new[]{"ok","disconnect","refuse","limit","timeout"})
            {
                var plan=gateway.Preview(Input(mode) with {AgentId=custom.Id});
                gateway.Start(plan.Quote.Request.Id,true);
                await gateway.WaitAsync().WaitAsync(TimeSpan.FromSeconds(6));
                var result=gateway.Read();
                check(mode=="ok" ? result.Turn!.State=="completed" && result.Amount>0 :
                    result is { Turn.State:"draft", BillingState:"pending" } && result.Turn.Text.Length>0,mode);
                gateway.Clear(result.Turn!.Id);
            }
        }
        foreach(var cancel in new[]{true,false})
        {
            var source=new Paused();
            using var gateway=new ModelGateway(p,source);
            var plan=gateway.Preview(Input() with {Stream=true});
            var id=plan.Quote.Request.Id;
            gateway.Start(id,true);
            await source.Ready.Task.WaitAsync(TimeSpan.FromSeconds(4));
            check(gateway.Read().Turn!.Reply=="部分回复","stream checkpoint");
            var backup=Backup.Create(p);
            check(!File.Exists(Path.Combine(backup,"Temp","trial.json")),"trial excluded from backup");
            if (cancel) gateway.Stop(id);
            else { book=Edit("save",actor with {Name="新演员"}); source.Resume.SetResult(); }
            await gateway.WaitAsync();
            var state=gateway.Read();
            check(state.Turn?.State=="draft" && (cancel ? state.BillingState=="pending" :
                state.BillingState=="settled"),cancel?"stop preserves partial":"stale response only draft");
            gateway.Clear(id);
        }

        var journal=Path.Combine(p.Root,"Temp","trial.json");
        File.WriteAllText(journal,"{}");
        using (var repaired=new ModelGateway(p,new MockCompletions()))
            check(repaired.Read().Turn==null && File.Exists(journal+".invalid"),"invalid recovery record isolated");
        using (var wire=new StringReader("data: {\"choices\":[{\"delta\":{\"content\":\"片段\"}}]}\n\ndata: [DONE]\n"))
        {
            bool fragment=false;
            try
            {
                await foreach(var part in CompletionReader.Parse(wire,true)) fragment=part.Text=="片段";
                throw new Exception("truncated stream accepted");
            }
            catch(InvalidDataException) { check(fragment,"incomplete stream not committed"); }
        }
        foreach(var stage in new[]{"reserved","running","received","completed"})
        {
            var id=Guid.NewGuid();
            var quote=ledger.Preview(new(id,Guid.Empty,"demo",40,512,false));
            ledger.Reserve(quote,false);
            if (stage!="reserved") ledger.Dispatch(id);
            var tokens=new Meter(40,20,0);
            if (stage=="completed") ledger.Finish(id,"成功",tokens);
            var turn=new TrialTurn(id,"actor",book.Revision,Agents.Demo,Guid.Empty,"测试","可恢复候选",
                stage,"",DateTimeOffset.UtcNow,false,stage=="received"?tokens:null);
            File.WriteAllText(journal,JsonSerializer.Serialize(turn));
            ledger.Recover();
            using var gateway=new ModelGateway(p,new MockCompletions());
            var restored=gateway.Read();
            check(stage switch
            {
                "reserved"=>restored.BillingState=="released",
                "running"=>restored.BillingState=="pending",
                _=>restored is {Turn.State:"completed",BillingState:"settled"} &&
                   ledger.Capture().Entries.Count(c=>c.Id==id)==1
            },"recover "+stage);
            gateway.Clear(id);
        }
        using var db=new Store(p.Database);
        check(!db.Messages.Any() && !db.Settings.Any(s=>s.Value.Contains("明日何时出发")),"no formal trial messages");
        book=Edit("delete",custom);
        check(book.Items.Length==9,"delete custom");
    }
}
