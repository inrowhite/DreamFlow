using System.Runtime.CompilerServices;
using DreamFlow.Core;

static class CreationCrash
{
    internal static readonly string[] Stages=["studio-received","studio-before-adopt","studio-adopting","studio-adopted",
        "studio-partial","studio-before-save","studio-saving","studio-saved"];
    sealed class Response(Profile p):ICompletions
    {
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            await File.AppendAllTextAsync(Path.Combine(p.Root,"requests"),"1",token);
            yield return new("""{"name":"陆照微","history":"已采纳的经历"}""",new(120,42,null),true);
        }
    }

    internal static async Task Child(Profile p,string stage)
    {
        using var engine=new ModelCallExecutor(p,new Response(p));
        int count=0;
        var service=new CreationStudio(engine,engine){Checkpoint=s=>{
            if(s=="adopted" && ++count==1 && stage=="partial") s="partial";
            else if(s=="adopted" && count==1) return;
            if(stage!=s)return;
            Console.WriteLine("checkpoint");
            Thread.Sleep(Timeout.Infinite);
        }};
        var d=service.Write(CreationChecks.New());
        var job=service.Start(new(service.Preview(CreationChecks.Input(d,"name","history")).Id,true,true));
        await job.Finished;
        foreach(var key in new[]{"name","history"})
            d=service.Decide(new(d.Id,d.Revision,job.ResultId,[key]));
        service.Close(new(d.Id,d.Revision),true);
        throw new Exception("missing creative checkpoint "+stage);
    }

    internal static async Task Verify(Profile p,string stage,Func<Task> restart,Action<bool,string> check)
    {
        await restart();
        using var engine=new ModelCallExecutor(p,new MockCompletions());
        var studio=new CreationStudio(engine,engine);
        (CreationDraft Draft,CreationJob Job,ModelCall Call,Charge Charge,int Revisions) State()
        {
            using var db=new Store(p.Database);
            return (db.CreationDrafts.Single(),db.CreationJobs.Single(),db.ModelCalls.Single(),
                db.Charges(false).Single(),db.CardRevisions.Count());
        }
        var first=State();
        int n=stage switch {"received" or "before-adopt" or "adopting"=>0,"partial"=>1,_=>2};
        check(first.Job.Accepted.Split(',',StringSplitOptions.RemoveEmptyEntries).Length==n &&
            first.Charge is {State:"settled",Amount:>0} && first.Revisions==(stage=="saved"?1:0) &&
            first.Call.Stage=="finished","creative durable transaction boundary "+stage);
        if(first.Draft.SavedId==null)
        {
            var d=studio.Read(first.Draft.Id);
            check((d.Content.Name=="陆照微")== (n>=1) && (d.Content.Text("history")=="已采纳的经历")== (n==2),
                "creative manuscript at restart "+stage);
            foreach(var k in new[]{"name","history"})
            {
                var cmd=new CreationDecision(d.Id,d.Revision,first.Call.ResultId,[k]);
                var next=studio.Decide(cmd);
                if(studio.Decide(cmd).Revision!=next.Revision) throw new Exception("duplicate adoption");
                d=next;
            }
        }
        var row=State().Draft;
        var key=new DraftKey(row.Id,row.Revision);
        var id=studio.Close(key,true);
        var saved=State();
        await restart();
        check(studio.Close(key,true)==id && State()==saved && saved.Revisions==1 && saved.Charge==first.Charge &&
            new People(p).Read().Fragments.Any(f=>f.Text=="已采纳的经历") && File.ReadAllText(Path.Combine(p.Root,"requests"))=="1",
            "creative two restarts one send one charge one revision "+stage);
    }
}
