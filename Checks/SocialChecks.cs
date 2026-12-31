using DreamFlow.Core;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

internal static class SocialChecks
{
    static Guid Key()=>Guid.NewGuid();
    sealed class Manual : TimeProvider
    {
        long elapsed;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>elapsed;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,12,30,0,0,0,TimeSpan.Zero).AddTicks(elapsed);
        public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.Utc;
        internal void Move(int minutes)=>elapsed+=TimeSpan.FromMinutes(minutes).Ticks;
    }
    static ExamplePreview Start(Profile p,BranchClocks clock)
    {
        Store.Initialize(p);
        var sample=new Examples(p);
        var batch=sample.Execute(new(Key(),"import",null,sample.Preview().Revision));
        clock.Start();
        clock.Apply(clock.Read().Command(batch.BranchId!.Value,"select",new("初晨","frozen","freeze","2031-08-18T06:00:00")));
        return batch;
    }

    static async Task Decline(Task task,Action<bool,string> check,string name)
    {
        try{await task;throw new Exception("unexpected social result "+name);}
        catch(CatalogError){check(true,"social rejected "+name);}
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var time=new Manual();
        var p=new Profile(Path.Combine(parent.Root,"social")){ClockTime=time};
        var clock=new BranchClocks(p);
        var batch=Start(p,clock);
        var id=batch.BranchId!.Value;
        var room=batch.GroupId!.Value;
        using var executor=new ModelCallExecutor(p,new MockCompletions(),time.GetUtcNow);
        using var groups=new GroupChat(p,executor);
        var actors=groups.Page(room).Room.Detail!.Members.Where(m=>!m.Mine).Select(m=>m.Id).ToArray();
        var plan=groups.Plan(batch.WorldId!.Value,id);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"信笺","保密动机",false);
        var second=groups.Open(new(Key(),Key(),plan.WorldId,id,plan.Stamp,"渡口来信","约定","文字",null,
            Pick(plan.Me),plan.Candidates.Where(c=>c.Kind=="existing").Select(Pick).ToArray()));
        using var service=new LifeService(p,executor);
        LifeView View()=>service.Read(id,"author");
        LifePreview Quote(Guid actor,Guid channel)=>service.Preview(new(id,View().Stamp,"speak",actor,channel));
        async Task Send(LifePreview preview)
        {
            if(preview.Id==null)throw new Exception(preview.Notice);
            await service.Confirm(new(preview.Id.Value,true,true));
        }
        void Say(Guid channel,string text)
        {
            var page=groups.Page(channel);
            groups.Send(new(Key(),channel,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp));
        }
        void Set(Guid channel,int cooldown=0,int limit=60)=>
            service.Edit(new(id,View().Stamp,"policy",Policy:new(channel,Limit:limit,Pace:"instant",CooldownMinutes:cooldown)));
        void Actor(Guid actor,int tone=1,int initiative=1)=>service.Edit(new(id,View().Stamp,"profile",actor,
            new(Focus:"当事人才知道的私密事项",Preference:"group",Initiative:initiative,Tone:tone)));
        check(!service.Status().Automatic && service.Status().Pending==0,"social automatic entry disabled, no fabricated pending item");
        check(Quote(Guid.Empty,room).Id==null,"social A5b no motivation leaves no ticket");
        Set(room,15);
        Set(second);
        Actor(actors[0]);
        var draft=Quote(Guid.Empty,room);
        check(draft.SpeakerId==actors[0] && draft.RoomId==room && draft.Messages.All(m=>!m.Content.Contains("私密事项")),
            "social auto choice uses only willing actor, no private motive on wire");
        await Send(draft);
        await Decline(Send(draft),check,"double click consumes one approval");
        check(Quote(actors[0],room).Notice.Contains("冷却"),"social cooldown applies to active actor");
        time.Move(25);
        check(Quote(actors[0],room).Id==null && Quote(actors[0],second).Id==null,
            "social no follow-up for silence, no duplicate initiative across groups after cooldown");
        Actor(actors[1],2);
        await Send(Quote(actors[1],room));
        clock.Stop();
        clock.Start();
        Actor(actors[2],2);
        await Send(Quote(actors[2],room));
        using(var db=new Store(p.Database))
        {
            var rows=db.Set<LifeTopic>().OrderBy(t=>t.Round).ToArray();
            check(rows.Length==3 && rows.Select(t=>t.Round).SequenceEqual([1,2,3]) &&
                rows.Select(t=>t.Topic).Distinct().Count()==1,"A32 same topic survives AI replies and restart, max three turns");
        }
        time.Move(45);
        check(Quote(Guid.Empty,room).Id==null,"A32 cold expiry cannot restart exhausted topic");
        Say(room,"城外的水退了。");
        await Send(Quote(actors[0],room));
        check(groups.Page(room).Items.Length==5 && service.Status().Usage.Simulation is {Delivered:4,Requests:0},
            "social only a new user input opens a new topic, foreground counts separate");
        Set(room,0,4);
        Say(room,"再说一件事。");
        check(Quote(Guid.Empty,room).Id==null,"A20 all actors share one room cap; authored posts excluded");
        Say(second,"另一群的新问题。");
        await Decline(Send(Quote(actors[0],second)),check,"same generated text refused across groups");
        check(groups.Page(second).Items.Length==1 && service.Status().Usage.Simulation!.Delivered==4,
            "social duplicate leaves no delivery or fake user message");
        time.Move(1441);
        check(service.Status().Usage.Simulation is {Delivered:0,Requests:0} && Quote(actors[0],room).Id!=null,
            "social real day resets quota despite frozen story time");
        clock.Stop();
        await Interrupt(parent,check);
        await Fairness(parent,check);
        await Cold(parent,check);
    }

    static async Task Interrupt(Profile parent,Action<bool,string> check)
    {
        foreach(var operation in new[]{"pause","input","takeover","revoke","switch","mute","stop"})
        {
            var p=new Profile(Path.Combine(parent.Root,"interrupt-"+operation));
            var clock=new BranchClocks(p);
            var batch=Start(p,clock);
            var branch=batch.BranchId!.Value;
            var room=batch.GroupId!.Value;
            using var engine=new ModelCallExecutor(p,new MockCompletions());
            using var groups=new GroupChat(p,engine);
            var actor=groups.Page(room).Room.Detail!.Members.First(m=>!m.Mine).Id;
            LifeService? active=null;
            void Cut(string stage,Guid key)
            {
                if(stage!="delivered")return;
                switch(operation)
                {
                    case "pause": clock.Apply(clock.Read().Command(branch,"pause")); break;
                    case "input":
                        var page=groups.Page(room);
                        groups.Send(new(Key(),room,Key(),page.Input.Revision,"稍等",page.Room.Detail!.Stamp));
                        break;
                    case "takeover":
                        Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={actor}"));
                        break;
                    case "revoke": groups.Revoke(room); break;
                    case "switch":clock.Apply(clock.Read().Command(branch,"clear"));break;
                    case "mute":groups.Display(new(room,new(Muted:true)));break;
                    case "stop":
                        active!.Stop(new(key,branch));
                        active.Stop(new(key,branch));
                        break;
                }
            }
            using var life=new LifeService(p,engine){OnStage=Cut};
            active=life;
            life.Edit(new(branch,life.Read(branch,"author").Stamp,"profile",actor,new(Focus:"问好",Sharing:2)));
            var preview=life.Preview(new(branch,life.Read(branch,"author").Stamp,"speak",actor,room));
            await Decline(life.Confirm(new(preview.Id!.Value,true,true)),check,"unsent suffix after "+operation);
            using var db=new Store(p.Database);
            check(db.Set<LifeDelivery>().Count()==1 && db.Set<LifeLine>().Count()==1 && db.Set<LifeTopic>().Count()==1 &&
                db.Set<LifeJob>().Single().State==(operation=="stop"?"cancelled":"stale") && db.GroupPosts.Count()==(operation=="input"?2:1) &&
                db.Charges(false).Single().State=="settled" && !db.Charges(true).Any() &&
                !db.GroupVersions.Any(v=>v.Text.Contains("都还顺利")) && !db.Set<LifeOccurrence>().Any(),
                "A5b delivered prefix only, no suffix in history or memory, receipt remains "+operation);
            clock.Stop();
        }
    }

    static async Task Fairness(Profile parent,Action<bool,string> check)
    {
        var time=new Manual();
        var p=new Profile(Path.Combine(parent.Root,"social-queue")){ClockTime=time};
        var clock=new BranchClocks(p);
        var batch=Start(p,clock);
        var branch=batch.BranchId!.Value;
        var rev=clock.Read().Revision;
        using var queue=new LifeQueue(p,()=>Task.CompletedTask);
        var hot=Key();
        var low=Key();
        var note=Key();
        var now=time.GetUtcNow().UtcTicks;
        LifeJob Item(Guid source,int n,int priority=3)=>new(Key(),branch,null,null,source==note?"note":"opportunity",
            source,Key(),0,0,now+n,priority,"ready",Key(),rev,Background:true);
        var items=Enumerable.Range(0,16).Select(i=>Item(hot,i)).Append(Item(low,20)).Append(Item(note,21,4)).ToArray();
        Writes.Run(p,db=>{db.AddRange(items);return true;});
        var turns=items.ToDictionary(job=>job.Id,job=>queue.Enter(job.Id));
        var order=new List<Guid>();
        while(turns.Count!=0)
        {
            var done=await Task.WhenAny(turns.Values).WaitAsync(TimeSpan.FromSeconds(5));
            await done;
            var id=turns.Single(kv=>kv.Value.IsCompleted).Key;
            turns.Remove(id);
            order.Add(items.Single(j=>j.Id==id).Source);
            Writes.Run(p,db=>{LifeQueue.State(db,db.Set<LifeJob>().Find(id)!,"done");return true;});
            if(order.Count==2)time.Move(6);
            queue.Leave(id);
        }
        check(order.Count==18 && order[0]==hot && order[1]==low && order.IndexOf(note)<5,
            $"A32 SQLite queue high=16 lowPosition={order.IndexOf(low)+1} notePosition={order.IndexOf(note)+1}, no dispatch");
        clock.Stop();
    }

    public static async Task Child(string root)
    {
        if(!Path.IsPathFullyQualified(root) || Environment.GetEnvironmentVariable("DREAMFLOW_DATA")!=root ||
            Directory.Exists(root) || Path.GetFileName(root)!="social-crash")throw new ArgumentException();
        var p=new Profile(root);
        var clock=new BranchClocks(p);
        var sample=Start(p,clock);
        using var engine=new ModelCallExecutor(p,new MockCompletions());
        using var life=new LifeService(p,engine){OnStage=(stage,id)=>{
            if(stage=="delivered"){Console.WriteLine("committed prefix");Console.Out.Flush();Environment.Exit(27);}
        }};
        var branch=sample.BranchId!.Value;
        var actor=life.Read(branch,"author").Actors[0].Id;
        life.Edit(new(branch,life.Read(branch,"author").Stamp,"profile",actor,new(Focus:"等雨",Sharing:2)));
        var ticket=life.Preview(new(branch,life.Read(branch,"author").Stamp,"speak",actor,sample.GroupId));
        await life.Confirm(new(ticket.Id!.Value,true,true));
        throw new Exception("missing crash point");
    }

    static async Task Cold(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"social-crash"));
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        info.Environment["DREAMFLOW_DATA"]=p.Root;
        foreach(var arg in new[]{typeof(SocialChecks).Assembly.Location,"--social-child",p.Root})info.ArgumentList.Add(arg);
        using var child=Process.Start(info)!;
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        check(child.ExitCode==27 && (await child.StandardOutput.ReadToEndAsync()).Contains("committed prefix"),
            "A31 dedicated process cut after first delivery before notification");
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
            var sent=db.Set<LifeDelivery>().Single();
            check(db.Set<LifeJob>().Single().State=="stale" && db.GroupPosts.Count()==1 && db.GroupVersions.Count()==1 &&
                db.ModelCalls.Single().ResultState=="stale" && db.Charges(false).Single().State=="settled" && !db.Charges(true).Any() &&
                life.Preview(new(sent.BranchId,life.Read(sent.BranchId,"author").Stamp,"speak",sent.ActorId,sent.RoomId)).Id==null,
                $"A31 restart {n} one posted prefix, one charge, no replay or resumed candidate");
            clock.Stop();
        }
    }
}
