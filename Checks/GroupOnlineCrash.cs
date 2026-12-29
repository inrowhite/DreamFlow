using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

// 同一组响应在各持久化边界被独立进程中止。HTTP 唯一出口是这个内存处理器。
static partial class GroupReplyChecks
{
    sealed class FaultWire(Profile profile,Action<string> pause):HttpMessageHandler
    {
        public bool Break;
        public Action? Lock;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri?.Host.EndsWith(".invalid",StringComparison.Ordinal)!=true ||
                request.Headers.Authorization?.Parameter!="fixture-key")throw new InvalidOperationException();
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if(!body.RootElement.GetProperty("stream").GetBoolean())throw new InvalidOperationException();
            using var roster=JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var ids=roster.RootElement.GetProperty("speakers").EnumerateArray().Select(e=>e.GetGuid()).ToArray();
            var batch=Json(ids.Length==1?new GroupLine[]{new(1,ids[0],"候选中断")}:
                [new(1,ids[0],"一"),new(2,ids[1],"二"),new(3,ids[0],"三")]);
            File.AppendAllText(Path.Combine(profile.Root,"group-wire"),"1");
            pause("wire");
            Lock?.Invoke();
            var data="data: "+Json(new {choices=Array.Empty<object>(),usage=new {prompt_tokens=1,completion_tokens=1}})+"\n"+
                "data: "+Json(new {choices=new[]{new {delta=new{content=batch},finish_reason="stop"}}})+"\n";
            if(!Break)data+="data: "+Json(new {choices=Array.Empty<object>(),usage=new {prompt_tokens=80,completion_tokens=22}})+"\ndata: [DONE]\n";
            return new(){Content=new StringContent(data)};
        }
    }

    static GroupRespond FaultCommand(GroupChat g,Guid id,Target actor,ChatTarget? rewrite=null)
    {
        var v=g.PreviewRequest(new(id,actor,rewrite,Stream:true));
        return new(Key(),id,v.InputId,v.Proof,v.ConfirmCost,
            v.ConfirmCost?g.ApproveCost(new(v.Id,v.Estimate,v.Quote.BudgetRevision)):null,true);
    }

    internal static async Task OnlineChild(Profile p,string point)
    {
        bool armed=!point.StartsWith("candidate",StringComparison.Ordinal);
        void Pause(string stage)
        {
            if(armed && point==stage)
            {
                Console.WriteLine("checkpoint");
                Thread.Sleep(Timeout.Infinite);
            }
        }
        using var wire=new FaultWire(p,Pause);
        var target=ChatContextChecks.Provider(p);
        using var local=new ModelCallExecutor(p,new MockCompletions());
        using var remote=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        remote.Ledger.Configure(Budget.Demo with {Reminder=0});
        using var groups=new GroupChat(p,local,online:remote){Interval=TimeSpan.Zero,Checkpoint=(name,_)=>Pause(name)};
        var s=Seed(p,groups,local);
        Say(groups,s.A,"中断试验");
        var first=FaultCommand(groups,s.A,target);
        groups.Respond(first);
        await groups.Completion(first.OperationId);
        if(!armed)
        {
            var page=groups.Page(s.A);
            var rewrite=FaultCommand(groups,s.A,target,new(page.Items[2].Id,1,page.Room.History,page.Room.Last));
            armed=true;
            groups.Respond(rewrite);
            await groups.Completion(rewrite.OperationId);
        }
        throw new Exception("missing group checkpoint "+point);
    }

    internal static async Task OnlineCrash(Profile parent,Action<bool,string> check)
    {
        foreach(var point in new[]{"reserved","sent","wire","streaming","received","accounted","finished",
            "committed-1","notified-1","committed-2","notified-2","committed-3","candidate","candidate-notified"})
        {
            var p=new Profile(Path.Combine(parent.Root,"online-group-"+point));
            await CrashChecks.LaunchChild(p.Root,"online-group-"+point);
            bool candidate=point.StartsWith("candidate",StringComparison.Ordinal);
            int sent=point is "reserved" or "sent"?0:candidate?2:1;
            int count=point switch {
                "committed-1" or "notified-1"=>1,"committed-2" or "notified-2"=>2,"committed-3"=>3,_=>candidate?3:0};
            var paid=point=="reserved"?"released":point is "sent" or "wire" or "streaming"?"pending":"settled";
            for(int n=1;n<=2;n++)
            {
                await CrashChecks.LaunchChild(p.Root,"recover");
                using var db=new Store(p.Database);
                var req=db.Set<GroupRequest>().OrderByDescending(q=>q.Number).First();
                var round=db.GroupRounds.Find(req.Id)!;
                var job=db.ModelCalls.Find(round.TaskId)!;
                var charge=db.Charges(true).Find(job.ChargeId)!;
                var path=Path.Combine(p.Root,"group-wire");
                var state=candidate?"candidate":count==3?"done":"interrupted";
                using var wire=new FaultWire(p,_=>throw new InvalidOperationException());
                using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
                using var g=new GroupChat(p,online:live);
                var page=g.Page(round.ConversationId);
                check(job.Stage=="finished" && job.Sent.HasValue==(point!="reserved") &&
                    charge.State==paid && charge.Id==req.ChargeId && db.ModelCalls.Count()==(candidate?2:1) &&
                    db.Charges(true).Count()==db.ModelCalls.Count() && !db.Charges(false).Any() &&
                    CallStore.Matches(job,charge,true) && !CallStore.NeedsReview(db,job.Id) &&
                    charge.Amount.HasValue==(paid=="settled") &&
                    (paid=="settled"?charge.Tokens is {Input:80,Output:22}:charge.Tokens==null) &&
                    live.Ledger.Current().Today.Held==(paid=="pending"?charge.Details.Quote.Estimate:0) &&
                    db.GroupPosts.Count()==count+1 && db.GroupVersions.Count()==count+1 &&
                    !db.Set<GroupMessageChange>().Any() && db.GroupDeliveries.Count()==count &&
                    page.Items.Length==count+1 && page.Room.Last==count+1 && page.Room.Detail!.Round!.State==state &&
                    page.Items.All(m=>m.Version==1) && round.State==state &&
                    (candidate?g.Candidate(round.ConversationId) is {Text:"候选中断"} item && item.RoundId==round.Id &&
                        item.Target.MessageId==page.Items[2].Id:g.Candidate(round.ConversationId)==null) &&
                    (File.Exists(path)?File.ReadAllText(path):"")==new string('1',sent),
                    $"online group {point} restart={n} POST={sent} {state} prefix={count} {paid}");
            }
        }
        await GroupMeter(parent,check);
    }

    internal static async Task GroupMeter(Profile parent,Action<bool,string> check)
    {
        await InterruptedStream(parent,check);
        await RetryAfterRewrite(parent,check);
    }

    static async Task RetryAfterRewrite(Profile root,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(root.Root,"retry-after-rewrite"));
        Store.Initialize(p);
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var group=new GroupChat(p,demo){Interval=TimeSpan.Zero};
        var id=Seed(p,group,demo).A;
        async Task Execute(GroupPreview view)
        {
            var cmd=new GroupRespond(Key(),id,view.InputId,view.Proof,view.ConfirmCost);
            group.Respond(cmd);
            await group.Completion(cmd.OperationId).WaitAsync(Limit);
        }
        Say(group,id,"山门");
        await Execute(group.Preview(id));
        var input=Say(group,id,"不用回复");
        await Execute(group.Preview(id));
        var page=group.Page(id);
        var retry=page.Room.Detail!.Round!.Id;
        await Execute(group.PreviewRequest(new(id,Agents.Demo,new(page.Items[2].Id,1,page.Room.History,page.Room.Last))));
        group.Discard(new(id,group.Candidate(id)!.RoundId));
        var current=group.Page(id).Room.Detail!;
        try {group.Preview(id);throw new Exception("retry without explicit parent");}
        catch(CatalogError){check(true,"retry requires explicit parent after intervening revision");}
        var next=group.PreviewRequest(new(id,Agents.Demo,Retry:current.Retry));
        check(current is {CanReply:true,Round.State:"stopped"} && retry==current.Retry && next.InputId==input,
            "discarding another reply's candidate preserves the latest input's retry chain");
        await Execute(next);
        using var db=new Store(p.Database);
        check(db.GroupPosts.Count(m=>m.Id==input)==1 && db.Set<GroupRequest>().Single(q=>q.Retry==retry).InputId==input &&
            db.Charges(false).Count()==4 && !db.Charges(true).Any(),"explicit retry remains one additional request without repeated input");
    }

    static async Task InterruptedStream(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"group-lock"));
        Store.Initialize(p);
        using var wire=new FaultWire(p,_=>{}){Break=true};
        var target=ChatContextChecks.Provider(p);
        using var local=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        live.Ledger.Configure(Budget.Demo);
        using var g=new GroupChat(p,local,online:live){Interval=TimeSpan.Zero};
        var s=Seed(p,g,local);
        Say(g,s.A,"暂定值");
        var first=FaultCommand(g,s.A,target);
        g.Respond(first);
        await g.Completion(first.OperationId).WaitAsync(Limit);
        check(g.Page(s.A).Room.Detail!.Round is {Charge:"pending",Delivered:0,Amount:null},
            "broken SSE retains reservation without sealing provisional usage");
        wire.Break=false;
        Say(g,s.A,"独立写锁");
        var second=FaultCommand(g,s.A,target);
        using var locked=new Store(p.Database);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Lock=()=>{locked.Database.OpenConnection();locked.Database.ExecuteSqlRaw("BEGIN IMMEDIATE");entered.SetResult();};
        g.Respond(second);
        await entered.Task.WaitAsync(Limit);
        try {await Task.Delay(2250);}
        finally {locked.Database.ExecuteSqlRaw("ROLLBACK");}
        await g.Completion(second.OperationId).WaitAsync(Limit);
        using var db=new Store(p.Database);
        check(db.Charges(true).Count(q=>q.State=="pending")==1 && db.Charges(true).Count(q=>q.State=="settled")==1 &&
            db.GroupDeliveries.Count()==3 && File.ReadAllText(Path.Combine(p.Root,"group-wire"))=="11",
            "writer contention preserves one settlement per request and no extra transport");
        // 记录 sent 和实际传输是两个边界。在前者刚提交后撤销，也不能再把内容交给传输器。
        using var late=new GroupChat(p,local,online:live){Checkpoint=(stage,_)=>{if(stage=="sent")g.Revoke(s.A);}};
        var after=Say(late,s.A,"撤销边界");
        wire.Lock=null;
        var third=FaultCommand(late,s.A,target);
        late.Respond(third);
        await late.Completion(third.OperationId).WaitAsync(Limit);
        check(late.Page(s.A).Room.Detail!.Round is {Charge:"pending",Delivered:0,State:"stale"} &&
            File.ReadAllText(Path.Combine(p.Root,"group-wire"))=="11" && db.GroupPosts.Count(m=>m.Id==after)==1,
            "sent then revoked before transfer: no additional POST or delivery, retained pending hold");
    }
}
