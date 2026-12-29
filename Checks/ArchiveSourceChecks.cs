using DreamFlow.Core;
using static ChatContextChecks;

// 资料归档还涉及聊天以外的两个入口。使用同一内存接收方，避免用模拟成功推断真实服务表现。
static class ArchiveSourceChecks
{
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"archive-sources"));
        Store.Initialize(p);
        var people=new People(p);
        var worlds=new Worlds(p);
        var archives=new Archives(p);
        var source=worlds.Apply(new(Guid.NewGuid(),"create",Name:"九州仙途")).WorldId;
        var card=people.Apply(new(Guid.NewGuid(),people.Read().Revision,"prototype",Name:"行商"));
        var version=people.Apply(new(Guid.NewGuid(),people.Read().Revision,"version",Id:card,WorldId:source,Name:"行商"));
        var key=new TrialKey(version,people.Read().Revisions.Single(r=>r.CardId==version).Id,true);
        void Change(string kind,Guid id,string action)
        {
            var view=archives.Preview(new(kind,id,action));
            if(!view.Allowed || !archives.Apply(new(kind,id,action,Guid.NewGuid(),view.Token)).Applied)
                throw new InvalidOperationException("archive source");
        }
        using var wire=new Wire();
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var target=Provider(p);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,4,20,0,0));
        var studio=new CreationStudio(demo,live);
        var draft=studio.Write(CreationChecks.New());
        var input=CreationChecks.Input(draft,"history") with {WorldId=source};
        var before=studio.Preview(input);
        var trials=new CharacterTrials(demo,live);
        var edit=trials.Edit(new(key,trials.Page(key,target).Version,"山门在哪？"));
        var query=new TrialQuery(new(key,edit,"山门在哪？"),target,[],false,true);
        var old=trials.Preview(query);
        var cost=new ChatCost(old.Id,old.Quote.Estimate,old.Quote.BudgetRevision);
        var approved=trials.Approve(key,cost);
        Change("world",source,"archive");
        trials.Expire();
        CharacterTrials.Cleanup(p,false);
        Reject(()=>trials.Page(key,target),check,"A25 trial unavailable under archived world");
        Reject(()=>studio.Preview(input),check,"A25 archived world excluded from author references");
        Change("world",source,"restore");
        Change("card",version,"archive");
        trials.Expire();
        Change("card",version,"restore");
        check(trials.Page(key,target).Draft=="山门在哪？","A25 temporary trial draft survives world and card archive, sweep and cold recovery");
        Reject(()=>studio.Generate(new(before.Id,true,true)),check,"A25 old author approval rejected after world restored");
        Reject(()=>trials.Approve(key,cost),check,"A25 expired trial cost proof rejected");
        Reject(()=>trials.Send(new(key,old.Id,approved)),check,"A25 old trial approval rejected after world restored");
        using(var db=new Store(p.Database))
            check(!db.ModelCalls.Any() && !db.Charges(true).Any() && !db.Charges(false).Any() &&
                wire.Count==0 && trials.Page(key,target).Draft=="山门在哪？","A25 rejected approvals keep draft, zero reservations and POST");
        var job=studio.Start(new(studio.Preview(input).Id,true,true));
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(20));
        Change("world",source,"archive");
        Change("world",source,"restore");
        Reject(()=>studio.Decide(new(draft.Id,draft.Revision,job.ResultId,["history"])),check,
            "A25 old author candidate cannot be adopted after source restore");
        var fresh=trials.Preview(query);
        var permit=trials.Approve(key,new(fresh.Id,fresh.Quote.Estimate,fresh.Quote.BudgetRevision));
        var sent=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Response=async token=>{
            sent.TrySetResult();
            await next.Task.WaitAsync(TimeSpan.FromSeconds(20),token);
            return new(System.Net.HttpStatusCode.OK){Content=new StringContent(Wire.Sse)};
        };
        trials.Send(new(key,fresh.Id,permit));
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            Change("card",version,"archive");
            Change("card",version,"restore");
        }
        finally {next.TrySetResult();}
        Guid task;
        using(var db=new Store(p.Database))task=db.ModelCalls.Single(c=>c.OperationId==fresh.Id).Id;
        await live.Completion(task).WaitAsync(TimeSpan.FromSeconds(20));
        using var read=new Store(p.Database);
        check(wire.Count==1 && read.ModelCalls.Find(task) is {Stage:"finished",ResultState:"stale"} &&
            read.Charges(true).Single().State=="settled" && read.Charges(false).Single().State=="settled" &&
            !read.ChatMessages.Any() && trials.Page(key,target).Parts is [{State:"failed"}],
            "A25 late trial terminal meter settled once, no revived reply or formal message");
    }
}
