using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

static class LifeRoundChecks
{
    static Guid Key()=>Guid.NewGuid();
    internal sealed class Manual : TimeProvider
    {
        long delta;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Interlocked.Read(ref delta);
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2030,4,12,8,0,0,TimeSpan.Zero).AddTicks(GetTimestamp());
        public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.Utc;
        internal void Advance(int seconds)=>Interlocked.Add(ref delta,TimeSpan.TicksPerSecond*seconds);
    }
    internal sealed class Wire : ICompletions
    {
        public int Lines=1,Attempts;
        public bool Omit;
        public readonly List<CompletionRequest> Requests=[];
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            if(request.Target!=Agents.Demo)throw new InvalidOperationException("unexpected nonlocal target");
            int count=Interlocked.Increment(ref Attempts);
            Requests.Add(request);
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            var lines=Enumerable.Range(1,Lines).Select(n=>$"信件{count}第{n}条").ToArray();
            yield return new(JsonSerializer.Serialize(new{lines}),Omit?null:new(21,17,0),true);
        }
    }
    internal static ExamplePreview Seed(Profile p,BranchClocks clock,bool real=false)
    {
        Store.Initialize(p);
        var kit=new Examples(p);
        var batch=kit.Execute(new(Key(),"import",null,kit.Preview().Revision));
        clock.Start();
        clock.Apply(clock.Read().Command(batch.BranchId!.Value,"select",new("清晨",real?"real":"frozen","advance","2030-04-12T08:00:00")));
        return batch;
    }
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var time=new Manual();
        var p=new Profile(Path.Combine(parent.Root,"numeric")){ClockTime=time};
        var clock=new BranchClocks(p);
        var batch=Seed(p,clock);
        var branch=batch.BranchId!.Value;
        var room=batch.GroupId!.Value;
        var wire=new Wire();
        using var engine=new ModelCallExecutor(p,wire,time.GetUtcNow);
        using var group=new GroupChat(p,engine);
        using var life=new LifeService(p,engine);
        LifeView View()=>life.Read(branch,"author");
        var actor=View().Actors.First().Id;
        void Set(int limit)=>life.Edit(new(branch,View().Stamp,"policy",Policy:new(room,Limit:limit,CooldownMinutes:0,Pace:"instant")));
        void Motive(int sharing)=>life.Edit(new(branch,View().Stamp,"profile",actor,new(Focus:"独立标记",Sharing:sharing)));
        void Say()
        {
            var page=group.Page(room);
            group.Send(new(Key(),room,Key(),page.Input.Revision,"今天想聊件新事",page.Room.Detail!.Stamp));
        }
        LifePreview Preview()=>life.Preview(new(branch,View().Stamp,"speak",actor,room));
        Motive(2);
        int sent=0;
        foreach(int left in new[]{0,1,2,3})
        foreach(int lines in new[]{0,1,2,3})
        {
            Say();
            Set(sent+left);
            wire.Lines=lines;
            var before=wire.Attempts;
            var preview=Preview();
            if(left==0)
            {
                check(preview.Id==null && preview.MaxLines==0 && wire.Attempts==before,$"A20 remaining=0 output={lines} no ticket");
                continue;
            }
            var id=preview.Id!.Value;
            var result=await life.ConfirmForPanel(new(id,true,true));
            int delivered=lines<=left?lines:0;
            sent+=delivered;
            using var db=new Store(p.Database);
            var call=db.ModelCalls.Single(m=>m.OperationId==id);
            var row=result.Round!;
            var count=db.Set<LifeDelivery>().Count(d=>d.OperationId==id);
            check(preview.MaxLines==left && wire.Requests.Last().MaxLines==left &&
                preview.Messages[0].Content.Contains($"至多 {left} 条") && wire.Attempts==before+1 &&
                count==delivered && row.Delivered==delivered && !row.CanStop && db.Set<LifeDelivery>().Count()==sent &&
                db.Charges(false).Find(call.ChargeId) is {State:"settled",Tokens.Input:21} && !db.Charges(true).Any() &&
                (lines<=left?row.State=="done" && call.ResultState=="applied" && (lines!=0 || row.Notice.Contains("保持沉默")):
                    row.State=="failed" && row.Notice.Contains("响应不符合") && !db.Set<LifeTopic>().Any(t=>t.Id==id)),
                $"A20 remaining={left} output={lines} delivered={count} state={row.State} one receipt");
        }
        Set(sent+3);
        Say();
        Motive(1);
        check(Preview().MaxLines==1,"A20 low sharing stays at one");
        var page=group.Page(room);
        actor=View().Actors.First(a=>a.Id!=actor).Id;
        var direct=group.OpenPrivate(new(Key(),room,actor,page.Room.Detail!.Stamp,"走廊"));
        Motive(2);
        check(life.Preview(new(branch,View().Stamp,"speak",actor,direct)).MaxLines==1,"A20 direct cap one");
        clock.Stop();
        foreach(var cut in new[]{"before","first","second","revoke","quota","day","switch","repeat","pending"})
            await Interruption(parent,cut,check);
        await Overlap(parent,check);
    }

    static async Task Overlap(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"overlap-stop"));
        var clock=new BranchClocks(p);
        var batch=Seed(p,clock);
        var b=batch.BranchId!.Value;
        var room=batch.GroupId!.Value;
        var wire=new Wire();
        using var engine=new ModelCallExecutor(p,wire);
        using var release=new ManualResetEventSlim();
        var hit=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var svc=new LifeService(p,engine){OnStage=(stage,id)=>{
            if(stage=="received"){hit.TrySetResult();if(!release.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException();}
        }};
        LifeView View()=>svc.Read(b,"author");
        var actor=View().Actors.First().Id;
        svc.Edit(new(b,View().Stamp,"profile",actor,new(Focus:"晚饭")));
        Guid Quote()=>svc.Preview(new(b,View().Stamp,"speak",actor,room)).Id!.Value;
        var first=Quote();
        var second=Quote();
        var pending=Task.Run(()=>svc.ConfirmForPanel(new(first,true,true)));
        await hit.Task.WaitAsync(TimeSpan.FromSeconds(40));
        try
        {
            var queued=svc.ConfirmForPanel(new(second,true,true));
            var rounds=View().Rounds;
            check(rounds.Count(r=>r.CanStop)==2 && rounds.Any(r=>r.Id==first && r.State=="running") &&
                rounds.Any(r=>r.Id==second && r.State=="ready"),"A31 two distinct cancellable operations");
            svc.Stop(new(second,b));
            var ended=await queued.WaitAsync(TimeSpan.FromSeconds(10));
            check(ended.Round is {State:"cancelled",Delivered:0} && View().Rounds.Single(r=>r.CanStop).Id==first &&
                wire.Attempts==1,"A31 stop queued operation only");
        }
        finally{release.Set();}
        var done=await pending;
        check(done.Round is {State:"done",Delivered:1} && !View().Rounds.Any(r=>r.CanStop) &&
            svc.Stop(new(second,b)).Notice.Contains("停止") && wire.Attempts==1,"A31 late stop never touches completed sibling");
        clock.Stop();
    }

    static async Task Interruption(Profile parent,string cut,Action<bool,string> check)
    {
        var time=new Manual();
        var p=new Profile(Path.Combine(parent.Root,"round-"+cut)){ClockTime=time};
        var clock=new BranchClocks(p);
        var batch=Seed(p,clock);
        var branch=batch.BranchId!.Value;
        var room=batch.GroupId!.Value;
        var wire=new Wire{Lines=3,Omit=cut=="pending"};
        using var engine=new ModelCallExecutor(p,wire,time.GetUtcNow);
        using var group=new GroupChat(p,engine);
        LifeService? active=null;
        int prefix=0;
        void Hook(string stage,Guid id)
        {
            if(stage=="delivered")prefix++;
            if(stage!=(cut=="before"?"received":"delivered") || prefix!=(cut=="before"?0:cut=="second"?2:1))return;
            var v=active!.Read(branch,"author");
            check(v.Rounds.Any(r=>r.Id==id && r.CanStop && r.Delivered==prefix) &&
                !active.Read(branch).Rounds.Any() && !JsonSerializer.Serialize(v).Contains("信件"),
                $"A31 recover exact active metadata, hidden candidate {cut}");
            if(cut=="quota")active.Edit(new(branch,v.Stamp,"policy",Policy:new(room,Limit:1)));
            else if(cut=="day")time.Advance(86400);
            else if(cut=="revoke")group.Revoke(room);
            else if(cut=="switch")
            {
                clock.Apply(clock.Read().Command(branch,"clear"));
                clock.Apply(clock.Read().Command(branch,"select"));
                check(!active.Read(branch,"author").Rounds.Any(r=>r.Id==id),"A31 old generation not offered");
                try{active.Stop(new(id,branch));throw new Exception("stale stop");}catch(CatalogError){}
            }
            else
            {
                try{active.Stop(new(id,Key()));throw new Exception("foreign stop");}catch(CatalogError){}
                active.Stop(new(id,branch));
                check(active.Stop(new(id,branch)).Notice.Contains("停止"),"A31 stop is idempotent "+cut);
            }
        }
        using var life=new LifeService(p,engine){OnStage=Hook};
        active=life;
        LifeView View()=>life.Read(branch,"author");
        var actor=View().Actors.First().Id;
        life.Edit(new(branch,View().Stamp,"profile",actor,new(Focus:"日常",Sharing:2)));
        life.Edit(new(branch,View().Stamp,"policy",Policy:new(room,Limit:5,Pace:"instant",CooldownMinutes:0)));
        var key=life.Preview(new(branch,View().Stamp,"speak",actor,room)).Id!.Value;
        try
        {
            var result=await life.ConfirmForPanel(new(key,true,true));
            check(result.Round is {CanStop:false} final && final.Id==key && final.Delivered==prefix &&
                final.Pending==(cut=="pending") && (prefix==0 || final.Notice.Contains("部分送达")),
                "A31 partial delivery and usage "+cut);
        }
        catch(CatalogError) when(cut is "revoke" or "switch"){}
        using var db=new Store(p.Database);
        check(wire.Attempts==1 && prefix==(cut=="before"?0:cut=="second"?2:1) &&
            db.GroupPosts.Count()==prefix && db.Set<LifeDelivery>().Count()==prefix && db.GroupVersions.Count()==prefix &&
            db.Charges(false).Single().State==(cut=="pending"?"pending":"settled") &&
            !View().Rounds.Any(r=>r.CanStop) && !db.Set<LifeOccurrence>().Any(),"A31 interrupted prefix only "+cut);
        clock.Stop();
    }
}
