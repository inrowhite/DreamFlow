using DreamFlow.Core;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

static class DirectorRecovery
{
    static readonly string[] Points=["call-reserved","transport","call-received","call-accounted","delivered","before-notify","after-notify"];
    static void Cut(string phase)
    {
        Console.WriteLine("committed "+phase);
        Console.Out.Flush();
        Environment.Exit(28);
    }

    sealed class Transport(string root,string phase) : ICompletions
    {
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            if(request.Target!=Agents.Demo || request.MaxLines!=3)throw new InvalidOperationException();
            using(var receipt=new FileStream(Path.Combine(root,"dispatch"),FileMode.CreateNew,FileAccess.Write))
            {
                receipt.WriteByte(1);
                receipt.Flush(true);
            }
            if(phase=="transport")Cut(phase);
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            yield return new("""{"lines":["桥边见。","尚未送达。"]}""",new(100,20,0),true);
        }
    }

    internal static async Task Child(string phase)
    {
        var root=Environment.GetEnvironmentVariable("DREAMFLOW_DATA")??throw new Exception();
        if(!Points.Contains(phase) || Directory.Exists(root) || !Path.GetFileName(root).StartsWith("director-cut-") ||
            !Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var p=new Profile(root);
        var clock=new BranchClocks(p);
        var batch=LifeRoundChecks.Seed(p,clock,true);
        var branch=batch.BranchId!.Value;
        var room=batch.GroupId!.Value;
        using var engine=new ModelCallExecutor(p,new Transport(root,phase));
        engine.Ledger.Configure(Budget.Demo with {BackgroundLimit=2});
        using(var seed=new LifeService(p,engine))
        {
            var view=seed.Read(branch,"author");
            seed.Edit(new(branch,view.Stamp,"profile",view.Actors.First().Id,new(Focus:"过桥",Sharing:2)));
            seed.Edit(new(branch,seed.Read(branch,"author").Stamp,"policy",Policy:new(room,Pace:"instant")));
        }
        var grant=new LifeAuthority(engine,branch,clock.Read().Revision,Agents.Demo,[room],TimeSpan.FromSeconds(4));
        using var unattended=new LifeService(p,engine,null,grant){OnStage=(stage,_)=>{if(stage==phase)Cut(phase);}};
        // 真正等待后端最近到期，不推进时钟，不调用前端唤醒或确认。
        await Task.Delay(TimeSpan.FromSeconds(45));
        throw new TimeoutException("no automatic transition "+phase);
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        foreach(var phase in Points)
        {
            var p=new Profile(Path.Combine(parent.Root,"director-cut-"+phase));
            var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
            info.Environment["DREAMFLOW_DATA"]=p.Root;
            foreach(var arg in new[]{typeof(DirectorRecovery).Assembly.Location,"--director-cut",phase})info.ArgumentList.Add(arg);
            using var child=Process.Start(info)!;
            var log=child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120));
            check(child.ExitCode==28 && (await log).Contains("committed "+phase),"A31 cut isolated background host "+phase);
            var prefix=phase is "delivered" or "before-notify" or "after-notify"?1:0;
            string? first=null;
            for(int n=1;n<=2;n++)
            {
                Store.Initialize(p);
                new Billing(p).Recover();
                new Billing(p,online:true).Recover();
                var clock=new BranchClocks(p);
                clock.Start();
                using var engine=new ModelCallExecutor(p,new MockCompletions());
                using var life=new LifeService(p,engine);
                using var db=new Store(p.Database);
                var job=db.Set<LifeJob>().Single(j=>j.Kind=="speak");
                var charge=db.Charges(false).Single();
                var attempt=db.ModelCalls.Single();
                var expected=phase switch{"call-reserved"=>"released","transport"=>"pending",_=>"settled"};
                var hash=CallPlan.Hash(new{charge,attempt,job,lines=db.GroupPosts.ToArray(),topics=db.Set<LifeTopic>().ToArray()});
                first??=hash;
                var sent=File.Exists(Path.Combine(p.Root,"dispatch"));
                check(hash==first && sent==(phase!="call-reserved") && charge.State==expected &&
                    (expected=="settled"?charge.Tokens==new Meter(100,20,0) && charge.Amount>0:charge.Amount==null) &&
                    charge.Details.Origin!.Approval=="life-budget" && !db.Charges(true).Any() &&
                    job.State=="stale" && attempt.ResultState!="candidate" && !life.Status().Automatic &&
                    db.GroupPosts.Count()==prefix && db.GroupVersions.Count()==prefix && db.Set<LifeTopic>().Count()==prefix &&
                    db.Set<LifeDelivery>().Count()==prefix && !db.GroupVersions.Any(v=>v.Text.Contains("尚未送达")) &&
                    !db.Set<LifeJob>().Any(j=>j.State=="running" || j.State=="ready" || j.State=="delivering"),
                    $"A31 {phase} cold={n} sent={sent} prefix={prefix} {charge.State} no replay");
                clock.Stop();
            }
            Backup.Verify(Backup.Create(p));
        }
    }
}
