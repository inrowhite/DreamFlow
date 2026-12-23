using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;

// 独立业务调用方。只在 Checks 中组装演练输入，不引用试聊或桌面对象。
static class ExecutorChecks
{
    internal static CallPlan Preview(ModelCallExecutor engine,string prompt,Target? target=null,string agent="actor",
        CallPurpose purpose=CallPurpose.SampleDraft,Guid? operation=null,Guid? owner=null,ProfileScope? scope=null,Guid? draft=null)
    {
        using var db=new Store(engine.Profile.Database);
        using var snapshot=db.Database.BeginTransaction();
        var book=Agents.Load(db);
        var item=book.Items.Single(a=>a.Id==agent);
        var selected=target??Agents.Demo;
        var address=selected==Agents.Demo?"本机内存":ModelCatalog.Decode(db.Providers.Find(selected.Provider)!).Address;
        var context=scope==null?default:ProfileContext.Resolve(db,scope,selected.Provider);
        var messages=new ChatLine[]{new("system",item.Role),new("user",JsonSerializer.Serialize(context.Text)),new("user",prompt)};
        int input=messages.Sum(m=>Agents.Tokens(m.Content)+16);
        var quote=Billing.Calculate(db,new(Guid.NewGuid(),selected.Provider,selected.Model,input,item.Output,false),engine.Ledger.Settings(db));
        var request=new CompletionRequest(selected,quote.ProviderRevision,address,messages,item.Temperature,item.Json,true,
            false,item.Output,false,item.Id,"ok",input);
        return new(operation??Guid.NewGuid(),new(purpose,agent,book.Revision,"演练",owner??scope?.InstanceId??Guid.NewGuid(),
            context.Source,draft),request,quote);
    }

    internal sealed class Step
    {
        public readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ready => Started.Task.WaitAsync(TimeSpan.FromSeconds(8));
        public int Count;
    }

    internal sealed class Controlled : ICompletions
    {
        readonly ConcurrentDictionary<string,Step> steps=new();
        public Step this[string key] => steps.GetOrAdd(key,_=>new());
        public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,[EnumeratorCancellation] CancellationToken token)
        {
            var key=plan.Messages.Last().Content;
            var step=this[key];
            Interlocked.Increment(ref step.Count);
            if (key!="no-response") yield return new(key+"-",null,false);
            step.Started.TrySetResult();
            await step.Resume.Task.WaitAsync(token);
            if (key=="failed") throw new IOException();
            if (key=="timeout") throw new OperationCanceledException();
            yield return new("end",key=="missing"?null:new(80,key=="second"?8:4,0),true,ProviderRequestId:"vendor-"+key);
        }
    }

    static void Reject(Action act,Action<bool,string> check,string label)
    {
        try { act(); throw new Exception(label); }
        catch(CatalogError) { check(true,label); }
    }

    internal static Target Provider(Profile p,string name)
    {
        var model=new ModelSpec("model",8192,512,1,true,true,true,"priced","CNY",0,156.25m,null,"");
        var row=new ProviderRow(Guid.NewGuid(),Guid.NewGuid(),JsonSerializer.Serialize(
            new ProviderSpec(name,"https://"+name+".invalid/v1",[model])),null);
        Writes.Run(p,db=>db.Providers.Add(row).Entity.Id);
        return new(row.Id,model.ModelId);
    }

    static void ChangeProvider(Profile p,Target target) => Writes.Run(p,db=>
    {
        var row=db.Providers.Find(target.Provider)!;
        db.Entry(row).CurrentValues.SetValues(row with {Revision=Guid.NewGuid(),
            Configuration=JsonSerializer.Serialize(ModelCatalog.Decode(row) with {Address="https://changed.invalid/v1"})});
        return true;
    });

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"executor"));
        Store.Initialize(p);
        var wire=new Controlled();
        var now=new DateTimeOffset(2026,12,31,23,59,50,TimeSpan.FromHours(8));
        using var engine=new ModelCallExecutor(p,wire,()=>now);
        var ledger=engine.Ledger;
        var store=engine.Store;
        Execution Start(CallPlan plan) => engine.Submit(plan,true,text=>text.EndsWith("-end"));
        CallResult Result(Execution job) => store.Read(job.TaskId);
        var east=Provider(p,"east");
        var west=Provider(p,"west");
        var a=Preview(engine,"first",east);
        var b=Preview(engine,"second",west,"character",CallPurpose.SampleReview,draft:Guid.NewGuid());
        string draftKey="draft-"+b.Owner.ObjectId;
        Writes.Run(p,db=>{Workspace.Write(db,draftKey,b.Owner.ObjectRevision.ToString()!);return true;});
        var first=Start(a);
        await wire["first"].Ready;
        var second=Start(b);
        await wire["second"].Ready;
        var replay=Start(Preview(engine,"first",east,operation:a.OperationId,owner:a.Owner.ObjectId));
        check(replay==first && wire["first"].Count==1,"same operation returns existing independent task");
        Reject(()=>Start(Preview(engine,"changed",east,operation:a.OperationId,owner:a.Owner.ObjectId)),check,"changed replay rejected");
        var queued=Start(Preview(engine,"queued",west));
        check(Result(queued).Task.Stage=="reserved" && wire["queued"].Count==0,"two slots and third queued");
        engine.Stop(queued.TaskId);
        await queued.Finished.WaitAsync(TimeSpan.FromSeconds(5));
        check(Result(queued).Charge.State=="released" && wire["queued"].Count==0,"cancel before dispatch releases only queued charge");
        check(Result(first).Reply=="first-" && Result(second).Reply=="second-" &&
            ledger.Current().Today.Held==0.16m,"interleaved partial bodies and separate holds");
        Reject(()=>ledger.Reconcile(first.ChargeId,new(1,2,0)),check,"manual usage cannot preempt live charge");
        Reject(()=>ledger.Finish(first.ChargeId,"成功",new(1,2,0)),check,"standalone settlement cannot bypass executor");
        var changed=Preview(engine,"tamper",east);
        changed.Request.Messages[0]=new("user","changed");
        Reject(()=>Start(changed),check,"changed message array cannot reuse confirmation");
        var switched=Preview(engine,"switched",east);
        Reject(()=>Start(new(switched.OperationId,switched.Owner,switched.Request with {Target=west},switched.Quote)),
            check,"target different from quote rejected");
        Writes.Run(p,db=>{Workspace.Write(db,draftKey,"edited");return true;});
        now=now.AddSeconds(20);
        wire["second"].Resume.SetResult();
        await second.Finished;
        check(!first.Finished.IsCompleted && Result(second) is {Reply:"second-end",Task.ResultState:"candidate",
            Charge.Amount:0.00125m,Receipt.ProviderRequestId:"vendor-second"},"second provider finishes first");
        wire["first"].Resume.SetResult();
        await first.Finished;
        var result=Result(first);
        var origin=result.Charge.Details.Origin!;
        check(result.Reply=="first-end" && origin.Owner==a.Owner && origin.TaskId==first.TaskId &&
            new[]{origin.OperationId,origin.TaskId,origin.AttemptId,origin.ResultId,first.ChargeId}.Distinct().Count()==5 &&
            Result(second).Charge.Details.Origin!.Owner==b.Owner,"five distinct local identities and correct agents and purposes");
        check(result.Charge.Amount==0.000625m && result.Charge.Day==new DateOnly(2026,12,31) &&
            Result(second).Charge.Day==result.Charge.Day && ledger.Current().Month.Settled==0,"two late completions use original month");
        store.Record(first.TaskId,result.Receipt!);
        store.Account(first.TaskId);
        Reject(()=>store.Record(first.TaskId,result.Receipt! with {Usage=new(1,1,0)}),check,"conflicting duplicate receipt rejected");
        check(Result(first).Charge==result.Charge && Start(a).TaskId==first.TaskId && wire["first"].Count==1,
            "duplicate completion and operation replay keep original charge");
        int writes=0;
        bool Apply() => store.Apply(first.ResultId,(_,_)=>true,(db,owner,text)=>
        {
            writes++;
            Workspace.Write(db,"draft-"+owner.ObjectId,text);
        });
        var applies=await Task.WhenAll(Task.Run(Apply),Task.Run(Apply));
        using (var db=new Store(p.Database))
            check(applies.Count(ok=>ok)==1 && writes==1 && db.Settings.Find("draft-"+a.Owner.ObjectId)?.Value=="first-end" &&
                db.Settings.Find(draftKey)?.Value=="edited","apply once to captured object");
        check(!store.Apply(second.ResultId,(db,owner)=>db.Settings.Find("draft-"+owner.ObjectId)?.Value==owner.ObjectRevision.ToString(),
                (_,_,_)=>throw new Exception()) &&
            Result(second) is {Task.ResultState:"stale",Charge.State:"settled",Reply:"second-end"},"stale draft keeps charge and candidate");

        var good=Start(Preview(engine,"good",east));
        await wire["good"].Ready;
        foreach (string mode in new[]{"cancelled","failed","timeout","missing"})
        {
            var other=Start(Preview(engine,mode,east));
            await wire[mode].Ready;
            if (mode=="cancelled") engine.Stop(other.TaskId); else wire[mode].Resume.SetResult();
            await other.Finished;
            var item=Result(other);
            check(item.Charge.State=="pending" && !good.Finished.IsCompleted && item.Reply.StartsWith(mode+"-") &&
                item.Task.ResultState==(mode=="missing"?"candidate":"draft"),"same agent independent "+mode);
            if (mode=="missing")
            {
                var winners=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>
                {
                    try { ledger.Reconcile(other.ChargeId,new(10,2,0)); return true; }
                    catch(CatalogError) { return false; }
                })));
                store.Account(other.TaskId);
                check(winners.Count(w=>w)==1 && Result(other).Charge.Tokens?.Manual==true,"manual reconciliation once after missing usage");
            }
        }
        ledger.Configure(ledger.Capture().Budget with {Daily=0});
        wire["good"].Resume.SetResult();
        await good.Finished;
        check(Result(good) is {Task.ResultState:"candidate",Charge.State:"settled"},"budget reduced after send does not undo charge");
        var expired=Preview(engine,"changed",west);
        ChangeProvider(p,west);
        Reject(()=>Start(expired),check,"service revision changed after preview");
        ledger.Recover();
        ledger.Recover();
        check(ledger.Capture().Entries.Single(c=>c.Outcome=="超时").State=="pending" && wire["timeout"].Count==1,
            "timeout stays unknown after repeated recovery");
        await Competition(parent,check);
        await Permissions(parent,check);
        await Shared(parent,check);
        await CallRecoveryChecks.Run(parent,check);
    }

    static async Task Shared(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"shared"));
        Store.Initialize(p);
        var source=new Controlled();
        using var engine=new ModelCallExecutor(p,source);
        using var trial=new ModelGateway(engine);
        var plan=trial.Preview(new(Guid.Empty,"actor",null,"trial","","ok",true,Guid.Empty));
        trial.Start(plan.Quote.Request.Id,false);
        var independent=engine.Submit(Preview(engine,"independent"),true,_=>true,
            evt=>{if(evt.Stage=="received")throw new IOException();});
        await Task.WhenAll(source["independent"].Ready,source["trial"].Ready);
        trial.Stop(plan.Quote.Request.Id);
        await trial.WaitAsync();
        trial.Clear(plan.Quote.Request.Id);
        source["independent"].Resume.SetResult();
        await independent.Finished;
        check(trial.Read().Turn==null && engine.Store.Read(independent.TaskId) is
            {Reply:"independent-end",Task.ResultState:"candidate",Charge.State:"settled"} &&
            engine.Ledger.Capture().Entries.Single(c=>c.Id==plan.Quote.Request.Id).State=="pending",
            "shared executor survives trial stop and observer error");

        using var race=new Barrier(2);
        var settlement=engine.Submit(Preview(engine,"settlement"),true,_=>true,evt=>
        {
            if (evt.Stage=="received") race.SignalAndWait(TimeSpan.FromSeconds(8));
        });
        await source["settlement"].Ready;
        var manual=Task.Run(()=>
        {
            if (!race.SignalAndWait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
            try { engine.Ledger.Reconcile(settlement.ChargeId,new(200,20,0));return true; }
            catch (CatalogError) { return false; }
        });
        source["settlement"].Resume.SetResult();
        await settlement.Finished;
        check(!await manual && engine.Store.Read(settlement.TaskId).Charge is
            {State:"settled",Tokens:{Manual:false,Input:80,Output:4}},"manual and automatic settlement race retains service usage");

        var changed=Preview(engine,"after-budget");
        var first=engine.Submit(Preview(engine,"held1"),true,_=>true);
        var second=engine.Submit(Preview(engine,"held2"),true,_=>true);
        await Task.WhenAll(source["held1"].Ready,source["held2"].Ready);
        var queued=engine.Submit(changed,true,_=>true);
        engine.Ledger.Configure(Budget.Demo with { Daily=0 });
        source["held1"].Resume.SetResult();
        source["held2"].Resume.SetResult();
        await Task.WhenAll(first.Finished,second.Finished,queued.Finished);
        check(engine.Store.Read(queued.TaskId).Charge.State=="released" && source["after-budget"].Count==0,
            "budget change while queued prevents transmission");
    }

    static async Task Competition(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"competition"));
        Store.Initialize(p);
        var wire=new Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var target=Provider(p,"race");
        engine.Ledger.Configure(Budget.Demo with {Daily=0.10m});
        var plans=new[]{"a","b"}.Select(k=>Preview(engine,k,target)).ToArray();
        var go=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Execution?> Race(CallPlan plan)
        {
            await go.Task;
            try { return engine.Submit(plan,true,_=>true); }
            catch(CatalogError e) when(e.Message.Contains("每日硬预算")) { return null; }
        }
        var tasks=plans.Select(Race).ToArray();
        go.SetResult();
        var winner=(await Task.WhenAll(tasks)).Single(job=>job!=null)!;
        var name=plans.Single(plan=>plan.Quote.Request.Id==winner.ChargeId).Request.Messages.Last().Content;
        await wire[name].Ready;
        using(var db=new Store(p.Database))
            check(plans.All(plan=>plan.Quote.Estimate==0.08m) && db.ModelCalls.Count()==1 && db.Charges(false).Count()==1 &&
                engine.Ledger.Current().Today.Held==0.08m && wire["a"].Count+wire["b"].Count==1,"0.10 remaining, only one 0.08 task reserved and sent");
        wire[name].Resume.SetResult();
        await winner.Finished;
    }

    static async Task Permissions(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"permissions"));
        Store.Initialize(p);
        var wire=new Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var target=Provider(p,"permitted");
        var other=Provider(p,"denied");
        var people=new People(p);
        var worlds=new Worlds(p);
        var world=Writes.Run(p,db=>Worlds.EnsureDefault(db,"life"));
        var branch=world.BranchId!.Value;
        var env=worlds.List().Single().Branches.Single().Environments.Single().Id;
        PersonCommand Command(string action,Guid? id=null) => new(Guid.NewGuid(),people.Read().Revision,action,id);
        var root=people.Apply(Command("prototype") with {Name="同名"});
        var receiver=people.Read().Receivers.Single(r=>r.Id==target.Provider);
        FragmentInput Allowed(string text,string visibility) => new(null,"basic",text,visibility,receiver.Id,receiver.Revision);
        var archive=new ProfileInput("normal",[Allowed("public","public"),Allowed("secret-only","private"),
            Allowed("author-only","author"),new(null,"basic","local-only","public"),new(null,"basic","mixed-only","mixed"),
            new(null,"basic","unknown-only")],true,true);
        var card=people.Apply(Command("version",root) with {WorldId=world.WorldId,Name="同名",Archive=archive});
        Guid Place() => people.Apply(Command("place",card) with {BranchId=branch,EnvironmentId=env});
        var actor=Place();
        var twin=Place();
        var w=worlds.List().Single();
        var clone=worlds.Apply(new(Guid.NewGuid(),"clone",w.Id,w.Revision,Name:"副本",BranchId:branch,PeopleRevision:w.PeopleRevision));
        var copied=people.Read().Instances.Single(i=>i.SourceInstanceId==actor);
        var scope=new ProfileScope(w.Id,branch,actor,[actor]);
        CallPlan Plan(string key,ProfileScope? selected=null) => Preview(engine,key,target,scope:selected??scope);
        string Text(CallPlan plan) => plan.Request.Messages[1].Content;
        var personal=Text(Plan("personal"));
        check(personal.Contains("secret-only") && !new[]{"author-only","mixed-only","unknown-only","local-only"}.Any(personal.Contains),
            "backend excludes author unknown mixed local and all resources");
        check(!Text(Plan("twin",scope with {Viewers=[twin]})).Contains("secret-only"),"same name different knowledge");
        Reject(()=>Plan("wrong",scope with {BranchId=clone.BranchId!.Value}),check,"cross branch instance rejected");
        Reject(()=>Preview(engine,"wrong-service",other,scope:scope),check,"different service not authorized");
        var duplicate=scope with {BranchId=copied.BranchId,InstanceId=copied.Id,Viewers=[copied.Id]};
        check(Plan("copied",duplicate).Owner.Source!.Scope.InstanceId==copied.Id,"copied branch and shared prototype independent");
        var fragment=people.Read().Fragments.Single(f=>f.Text=="secret-only").Id;
        void Disclose(string text) => people.Apply(Command("disclose",actor) with {BranchId=branch,OtherId=twin,
            FragmentId=fragment,Mode="confirm",Text=text});
        Disclose("secret");
        var shared=scope with {Viewers=[actor,twin]};
        var authorized=Plan("revoked",shared);
        check(Text(authorized).Contains("secret") && !Text(authorized).Contains("secret-only"),"only shared excerpt included");
        using (var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>throw new Exception("credential accessed"))))
        {
            try { live.Submit(authorized,true,_=>true);throw new Exception("sample sent online"); }
            catch (CatalogError e) when(e.Message.Contains("演练"))
            {
                check(live.Ledger.Capture().Entries.Length==0,"online executor refuses profile simulation before credentials and billing");
            }
        }
        Execution Start(CallPlan plan) => engine.Submit(plan,true,_=>true);
        var a=Start(Plan("late",shared));
        var b=Start(Plan("independent",duplicate));
        await Task.WhenAll(wire["late"].Ready,wire["independent"].Ready);
        var queued=Start(Plan("changed-in-queue",shared));
        Disclose("");
        Reject(()=>Start(authorized),check,"revoked after preview");
        Writes.Run(p,db=>{Workspace.Write(db,"workspace",JsonSerializer.Serialize(new {active=copied.Id}));return true;});
        wire["independent"].Resume.SetResult();
        await Task.WhenAll(b.Finished,queued.Finished);
        check(wire["changed-in-queue"].Count==0 && engine.Store.Read(queued.TaskId).Charge.State=="released",
            "revocation while queued prevents send");
        wire["late"].Resume.SetResult();
        await a.Finished;
        check(engine.Store.Read(a.TaskId) is {Task.ResultState:"stale",Charge.State:"settled",Reply:"late-end"} &&
            engine.Store.Read(b.TaskId).Task.ResultState=="candidate","late revocation and independent branch while browsing");
        var before=Plan("before");
        var revision=people.Read().Revision;
        people.Apply(Command("prototype") with {Name="无关原型"});
        using (var db=new Store(p.Database))
            check(people.Read().Revision!=revision && CallPlan.Current(db,before.Owner,before.Quote),
                "unrelated prototype changes directory revision but not profile source");
        people.Apply(Command("edit",card) with {Name="新档案",Archive=archive});
        Reject(()=>Start(before),check,"profile revision changed without replacing pinned instance");
        check(!engine.Store.Apply(b.ResultId,(_,_)=>true,(_,_,_)=>throw new Exception()) &&
            engine.Store.Read(b.TaskId).Task.ResultState=="stale","revision rechecked at adoption");
        var control=Plan("control");
        Writes.Run(p,db=>{db.Entry(db.Instances.Find(actor)!).Property(i=>i.AuthorizationRevision).CurrentValue=Guid.NewGuid();return true;});
        Reject(()=>Start(control),check,"authorization revision invalidates approval");
        var agent=Plan("agent");
        var book=new Agents(p).Read();
        new Agents(p).Edit(new(book.Revision,"reset",book.Items.Single(i=>i.Id=="actor")));
        Reject(()=>Start(agent),check,"agent revision invalidates approval");
        var binding=Plan("binding");
        ChangeProvider(p,target);
        Reject(()=>Start(binding),check,"service revision invalidates grant");
        check(!JsonSerializer.Serialize(engine.Ledger.Report()).Contains("secret"),"ledger stores source ids without secret text");
    }
}
