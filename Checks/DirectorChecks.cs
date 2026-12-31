using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Text.Json;
using Manual=LifeRoundChecks.Manual;
using Wire=LifeRoundChecks.Wire;

static class DirectorChecks
{
    static Guid Key()=>Guid.NewGuid();
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(55);

    sealed class Scenario : IDisposable
    {
        internal readonly Manual Time=new();
        internal readonly Profile P;
        internal readonly BranchClocks Clock;
        internal readonly Guid Branch,Room,Actor,User;
        internal readonly ModelCallExecutor Engine;
        internal readonly Wire Source=new();
        internal readonly GroupChat Group;
        internal readonly ExamplePreview Batch;
        internal Scenario(Profile parent,string label,int budget=30)
        {
            P=new Profile(Path.Combine(parent.Root,label)){ClockTime=Time};
            Clock=new(P);
            Batch=LifeRoundChecks.Seed(P,Clock,true);
            Branch=Batch.BranchId!.Value;
            Room=Batch.GroupId!.Value;
            Engine=new(P,Source,Time.GetUtcNow);
            Engine.Ledger.Configure(Budget.Demo with {Daily=25,Monthly=45,Reminder=0,BackgroundLimit=budget});
            Group=new(P,Engine);
            using var setup=new LifeService(P,Engine);
            var view=setup.Read(Branch,"author");
            Actor=view.Actors.First().Id;
            User=view.UserId;
            setup.Edit(new(Branch,view.Stamp,"profile",Actor,new(Focus:"不外发的动机",Sharing:2,Initiative:2)));
            setup.Edit(new(Branch,setup.Read(Branch,"author").Stamp,"policy",
                Policy:new(Room,Limit:30,CooldownMinutes:0,Pace:"instant")));
        }
        internal LifeAuthority Grant(Guid[]? rooms=null,int interval=60)=>new(Engine,Branch,Clock.Read().Revision,
            Agents.Demo,rooms??[Room],TimeSpan.FromSeconds(interval));
        internal void Input(string text)
        {
            var page=Group.Page(Room);
            Group.Send(new(Key(),Room,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp));
        }
        internal T Read<T>(Func<Store,T> read)
        {
            using var db=new Store(P.Database);
            using var tx=db.ReadSnapshot();
            return read(db);
        }
        internal async Task Until(Func<Store,bool> test)
        {
            var sw=Stopwatch.StartNew();
            while(!Read(test))
            {
                if(sw.Elapsed>Limit)throw new TimeoutException("director "+Path.GetFileName(P.Root)+" "+
                    Read(db=>string.Join(",",db.Set<LifeJob>().Select(j=>j.Kind+"-"+j.State).ToArray()))+" "+
                    Read(db=>string.Join(",",db.Set<LifeBatch>().Select(b=>b.Outcome).ToArray())));
                await Task.Delay(100);
            }
        }
        internal Task Ready()=>Until(db=>db.Set<LifeJob>().Any(j=>j.State=="ready" && j.Kind=="opportunity"));
        internal async Task Tick(LifeService svc,int seconds=60)
        {
            var before=Read(db=>db.Set<LifeBatch>().Count());
            Time.Advance(seconds);
            svc.Wake();svc.Wake();
            await Until(db=>db.Set<LifeBatch>().Count()>before);
        }
        public void Dispose(){Clock.Stop();Group.Dispose();Engine.Dispose();}
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        using(var s=new Scenario(parent,"ambient",1))
        {
            s.Source.Lines=3;
            int notifications=0;
            var auth=s.Grant();
            using(var life=new LifeService(s.P,s.Engine,null,auth,()=>{
                Interlocked.Increment(ref notifications);
                throw new IOException("lost notification");
            }))
            {
                var b=s.Branch;
                await s.Ready();
                check(life.Status().Automatic && s.Source.Attempts==0,"A5a no model at setup, no browser or approval");
                await s.Tick(life);
                var read=life.Read(b,"author");
                check(read.Rounds.Single() is {State:"done",Background:true,Delivered:3} &&
                    s.Group.Page(s.Room).Items.Length==3 && s.Source.Attempts==1 &&
                    s.Source.Requests.All(q=>q.Messages.All(m=>!m.Content.Contains("不外发"))) &&
                    read.Usage!.Simulation is {Requests:1,Delivered:3,Settled:>0} &&
                    s.Read(db=>db.Charges(false).Single().Details.Origin!.Approval=="life-budget" &&
                        !db.Charges(true).Any() && db.Set<LifeTopic>().Count()==1) && notifications>=3,
                    "A5a unattended persisted three lines one budgeted request, lost push refetched without replay");
                s.Input("再看看今天的安排。");
                await s.Tick(life);
                check(s.Source.Attempts==1 && s.Read(db=>db.Set<LifeBatch>().Any(r=>r.Outcome.Contains("上限"))),
                    "A20 background count cap blocks new calls without stalling time");
                var ticket=life.Preview(new(b,life.Read(b,"author").Stamp,"speak",s.Actor,s.Room));
                await life.Confirm(new(ticket.Id!.Value,true,true));
                check(life.Read(b,"author").Usage!.Simulation is {Requests:1,Delivered:6} && s.Source.Attempts==2,
                    "A20 approved foreground still usable, charges independent from deliveries");
                await s.Tick(life);
                await s.Tick(life);
                await s.Until(db=>db.Set<LifeBatch>().Any(r=>r.Outcome=="本地批量记账"));
                check(s.Read(db=>db.Set<LifeBatch>().Any(r=>r.Outcome=="本地批量记账" && r.Deliveries==6)),
                    "A32 accounting runs at cap without another model call");
                s.Clock.Apply(s.Clock.Read().Command(b,"pause"));life.Wake();
                await s.Until(db=>!db.Set<LifeJob>().Any(j=>j.State=="ready"));
                check(!life.Status().Automatic && !auth.Enabled,"A26 pause revokes the whole generation including notes");
                s.Clock.Apply(s.Clock.Read().Command(b,"resume"));life.Wake();
                check(!life.Status().Automatic,"A26 resume cannot renew a prior authorization");
            }
            for(int i=1;i<=2;i++)
            {
                s.Clock.Stop();s.Clock.Start();
                using var normal=new LifeService(s.P,s.Engine);
                check(!normal.Status().Automatic && s.Group.Page(s.Room).Items.Length==7 && s.Source.Attempts==2 &&
                    !normal.Read(s.Branch,"author").Rounds.Any(r=>r.CanStop),"A31 normal restart without prior authority "+i);
            }
            Backup.Verify(Backup.Create(s.P));
        }
        foreach(var mode in new[]{"priced","free","unknown","day","month","missing","timeout","zero","review","rollover"})
            await Protocol(parent,mode,check);
        foreach(var action in new[]{"input","takeover","revoke","switch","pause","stop","sleep","disable"})
            await Contest(parent,action,check);
        await Fair(parent,check);
        await Natural(parent,check);
        await Channels(parent,check);
    }

    static async Task Channels(Profile parent,Action<bool,string> check)
    {
        using var s=new Scenario(parent,"channels");
        var direct=s.Group.OpenPrivate(new(Key(),s.Room,s.Actor,s.Group.Page(s.Room).Room.Detail!.Stamp,"沿河"));
        using(var setup=new LifeService(s.P,s.Engine))
            setup.Edit(new(s.Branch,setup.Read(s.Branch,"author").Stamp,"profile",s.Actor,
                new(Focus:"个人想法不外传",Preference:"private",Sharing:2)));
        using var life=new LifeService(s.P,s.Engine,null,s.Grant([s.Room,direct]));
        await s.Ready();
        await s.Tick(life);
        await s.Until(db=>db.Set<LifeBatch>().Count()==2);
        check(s.Source.Attempts==1 && s.Source.Requests.Single().MaxLines==1 && s.Read(db=>
            db.Set<LifeDelivery>().Single().RoomId==direct && db.ChatMessages.Count()==1 && !db.GroupPosts.Any()),
            "A5a automatic channel respects private preference without group echo");
        s.Time.Advance(1200);life.Wake();
        await s.Until(db=>db.Set<LifeJob>().Count(j=>j.State=="skipped")>=2);
        check(s.Source.Attempts==1,"A32 missed slots are not caught up after elapsed time");
    }

    internal static async Task Race(Profile parent,Action<bool,string> check)
    {
        using var s=new Scenario(parent,"director-race");
        s.Engine.Ledger.Configure(s.Engine.Ledger.Capture().Budget with {Reminder=10});
        var plan=s.Group.Plan(s.Batch.WorldId!.Value,s.Branch);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"玉佩","同路人",false);
        var second=s.Group.Open(new(Key(),Key(),plan.WorldId,s.Branch,plan.Stamp,"北门","约定","文字",null,
            Pick(plan.Me),plan.Candidates.Where(c=>c.Kind=="existing").Select(Pick).ToArray()));
        var direct=s.Group.OpenPrivate(new(Key(),s.Room,s.Actor,s.Group.Page(s.Room).Room.Detail!.Stamp,"同路人"));
        var chat=new PrivateChat(s.Engine);
        Guid[] rooms=[direct,s.Room,second];
        var serial=0;
        foreach(string order in new[]{"012","021","102","120","201","210"})
        {
            int[] route=order.Select(x=>x-'0').ToArray();
            var next=DateTime.ParseExact(s.Clock.Read().Choices.Single(c=>c.Id==s.Branch).Story!,
                "yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture)
                .AddMinutes(3).ToString("yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture);
            string Invite(int i)=>$"今天一起去渡口{i}吗？";
            var turn=chat.Send(ChatChecks.Say(chat,direct,Invite(0))).TurnId!.Value;
            await ChatChecks.Wait(s.Engine,turn);
            foreach(var channel in new[]{s.Room,second})
            {
                var page=s.Group.Page(channel);
                s.Group.Send(new(Key(),channel,Key(),page.Input.Revision,Invite(channel==second?2:1),page.Room.Detail!.Stamp));
            }
            var hit=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var gate=new ManualResetEventSlim();
            using var life=new LifeService(s.P,s.Engine,null,s.Grant([rooms[route[0]]])){OnStage=(stage,id)=>{
                if(stage=="received" && hit.TrySetResult(id) && !gate.Wait(Limit))throw new TimeoutException();
            }};
            await s.Ready();
            var view=life.Read(s.Branch,"author");
            var offers=route.Select(i=>new LifeEventEdit(s.Branch,view.Stamp,"author",
                new("plan",People:[s.Actor,s.User],Story:next,Place:"渡口"+i,Text:Invite(i)))).ToArray();
            var others=route.Skip(1).Select(i=>life.Preview(new(s.Branch,view.Stamp,"speak",s.Actor,rooms[i])).Id!.Value).ToArray();
            s.Time.Advance(60);life.Wake();
            var active=await hit.Task.WaitAsync(Limit);
            async Task<bool> Submit(Guid id)
            {
                try{await life.Confirm(new(id,true,true));return true;}
                catch(CatalogError){return false;}
            }
            Task<bool>[] confirmations=[];
            try
            {
                confirmations=others.Select(Submit).ToArray();
                check(s.Read(db=>db.Set<LifeJob>().Single(j=>j.Id==active) is {Background:true,ActorId:var id} && id==s.Actor &&
                    db.Set<LifeJob>().Count(j=>others.Contains(j.Id) && j.State=="ready" && j.TaskId==null)==2),
                    "TP01 auto response held before two foreground offers "+order);
                bool Accept(LifeEventEdit command)
                {
                    try{life.Event(command);return true;}
                    catch(CatalogError){return false;}
                }
                check(offers.Select(Accept).SequenceEqual(new[]{true,false,false}) &&
                    !Accept(offers[1] with {Stamp=life.Read(s.Branch,"author").Stamp}),"TP01 one conflict winner "+order);
            }
            finally{gate.Set();}
            check((await Task.WhenAll(confirmations).WaitAsync(Limit)).All(x=>!x),"TP01 no queued old confirmation "+order);
            await s.Until(db=>db.Set<LifeJob>().Any(j=>j.Id==active && j.State=="stale"));
            s.Time.Advance(120);
            var pending=life.Read(s.Branch);
            var due=pending.Events.Items.Single(i=>i.State=="due");
            life.Event(new(s.Branch,pending.Stamp,"me",new("summary",Id:due.Id,Revision:due.Revision)));
            serial++;
            check(s.Read(db=>db.Set<LifeExperience>().Count(k=>k.Learned!=null)==2*serial && !db.Set<LifeDelivery>().Any() &&
                db.Charges(false).Count(c=>c.State=="settled")==2*serial &&
                db.ModelCalls.Single(c=>c.OperationId==active).ResultState=="stale"),
                "TP01 no stale auto reply, original charge and two knowledge rows "+order);
            s.Time.Advance(4200);
        }
    }

    static async Task Protocol(Profile parent,string mode,Action<bool,string> check)
    {
        using var s=new Scenario(parent,"protocol-"+mode);
        var wire=new GroupOnlineChecks.Transport{Response=_=>"""{"lines":["收到一封来信。"]}""",
            Missing=mode=="missing",Timeout=mode=="timeout"};
        using var remote=new ModelCallExecutor(s.P,new OnlineCompletions(s.P,(_,_)=>"fixture-key",wire),s.Time.GetUtcNow);
        var target=ChatContextChecks.Provider(s.P,"director");
        if(mode is "free" or "unknown")Writes.Run(s.P,db=>{
            var row=db.Providers.Find(target.Provider)!;
            var details=ModelCatalog.Decode(row);
            db.Entry(row).CurrentValues.SetValues(row with {Revision=Key(),Configuration=JsonSerializer.Serialize(
                details with {Models=[details.Models.Single() with {Pricing=mode,InputPrice=null,OutputPrice=null}]})});
            return true;
        });
        remote.Ledger.Configure(new(Guid.Empty,"CNY",null,mode=="day"?0:2,mode=="month"?0:4,0,mode=="zero"?0:5));
        if(mode=="review")Writes.Run(s.P,db=>{remote.Ledger.RequireReview(db);return true;});
        using(var setup=new LifeService(s.P,s.Engine,remote))
            setup.Edit(new(s.Branch,setup.Read(s.Branch,"author").Stamp,"profile",s.Actor,new(Focus:"不可外发",Model:target)));
        using(var real=new ModelCallExecutor(s.P,new OnlineCompletions(s.P,(_,_)=>throw new Exception("unexpected key access"))))
        {
            try{_=new LifeAuthority(real,s.Branch,s.Clock.Read().Revision,target,[s.Room],TimeSpan.FromMinutes(1));throw new Exception("real transport accepted");}
            catch(CatalogError){check(true,"A16 actual provider rejected before any key access "+mode);}
        }
        var grant=new LifeAuthority(remote,s.Branch,s.Clock.Read().Revision,target,[s.Room],TimeSpan.FromMinutes(1));
        using var life=new LifeService(s.P,s.Engine,remote,grant){OnStage=(stage,_)=>{
            if(mode=="rollover" && stage=="call-reserved")s.Time.Advance(86400);
        }};
        await s.Ready();
        await s.Tick(life);
        bool sent=mode is "free" or "priced" or "missing" or "timeout";
        var ledger=s.Read(db=>db.Charges(true).ToArray());
        check(s.Source.Attempts==0 && wire.Count==(sent?1:0) &&
            wire.Requests.All(r=>r.Address.StartsWith("https://director.invalid/") &&
                r.Body.GetProperty("messages").EnumerateArray().All(m=>!m.GetProperty("content").GetString()!.Contains("不可外发"))) &&
            (sent?ledger.Single().Details.Quote.Request.Background && ledger.Single().Details.Origin!.Approval=="life-budget":
                ledger.All(r=>r.State=="released")),
            $"A9a A14 A16 isolated HTTP {mode} sent={wire.Count} no approval fallback");
        if(mode is "missing" or "timeout")
        {
            s.Input("新输入");
            await s.Tick(life);
            check(wire.Count==1 && ledger.Single() is {State:"pending",Amount:null,Usage:null},
                "A31 unknown usage held and no redispatch "+mode);
        }
        if(mode is "free" or "priced")check(ledger.Single().State=="settled" &&
            (mode=="free"?ledger.Single().Amount==0:ledger.Single().Amount>0) &&
            life.Status().Usage.Online is {Delivered:1,Requests:1},"A20 explicit price and metered dispatch "+mode);
    }

    static async Task Contest(Profile parent,string action,Action<bool,string> check)
    {
        using var s=new Scenario(parent,"contest-"+action);
        s.Source.Lines=2;
        var b=s.Branch;
        var permit=s.Grant();
        var hit=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var go=new ManualResetEventSlim();
        using var life=new LifeService(s.P,s.Engine,null,permit){OnStage=(stage,id)=>{
            if(stage!="received")return;
            hit.TrySetResult(id);
            if(!go.Wait(Limit))throw new TimeoutException("automatic response gate");
        }};
        await s.Ready();
        s.Time.Advance(60);life.Wake();
        var op=await hit.Task.WaitAsync(Limit);
        try
        {
            check(life.Read(b,"author").Rounds.Any(r=>r.CanStop && r.Id==op && r.Background),
                "A29 eligible in-flight automatic ID "+action);
            switch(action)
            {
                case "takeover":
                    foreach(var control in new[]{"user","agent"})Writes.Run(s.P,db=>
                        db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control={control} WHERE Id={s.Actor}"));
                    break;
                case "input":s.Input("稍等片刻");break;
                case "revoke":s.Group.Revoke(s.Room);break;
                case "switch":
                    s.Clock.Apply(s.Clock.Read().Command(b,"clear"));
                    s.Clock.Apply(s.Clock.Read().Command(b,"select"));break;
                case "pause":s.Clock.Apply(s.Clock.Read().Command(b,"pause"));break;
                case "sleep":s.Clock.Suspend();s.Time.Advance(3600);s.Clock.Resume();break;
                case "stop":life.Stop(new(op,b));break;
                case "disable":life.Edit(new(b,life.Read(b,"author").Stamp,"policy",Policy:new(s.Room,false)));break;
            }
        }
        finally{go.Set();life.Wake();}
        await s.Until(db=>db.Set<LifeBatch>().Any());
        check(s.Source.Attempts==1 && s.Read(db=>!db.Set<LifeDelivery>().Any() && !db.Set<LifeTopic>().Any() &&
            db.Set<LifeJob>().Single(j=>j.Id==op).State is "stale" or "cancelled" &&
            db.ModelCalls.Single().ResultState=="stale" && db.Charges(false).Single().State=="settled" &&
            db.GroupPosts.Count()==(action=="input"?1:0)), "A29 no stale auto commit, receipt retained "+action);
    }

    static async Task Natural(Profile parent,Action<bool,string> check)
    {
        using var s=new Scenario(parent,"routine");
        using(var setup=new LifeService(s.P,s.Engine))
        {
            setup.Edit(new(s.Branch,setup.Read(s.Branch,"author").Stamp,"profile",s.Actor,
                new(Goal:"长期目标",Ongoing:"保密事项",Sharing:0)));
            setup.Event(new(s.Branch,setup.Read(s.Branch,"author").Stamp,"author",
                new("plan",People:[s.User,s.Actor],Story:"2030-04-12T10:30",Place:"渡口",Text:"待处理")));
        }
        using var life=new LifeService(s.P,s.Engine,null,s.Grant());
        await s.Ready();
        await s.Tick(life);
        var view=life.Read(s.Branch,"author");
        check(view.Events.Items.Count(e=>e.Kind=="daily")==1 && !life.Read(s.Branch).Events.Items.Any(e=>e.Kind=="daily") &&
            s.Source.Attempts==0,"A18 local routine records one private fact, quiet actor stays silent");
        s.Clock.Suspend();s.Time.Advance(10800);s.Clock.Resume();
        life.Wake();
        await s.Until(db=>db.Set<LifeJob>().Any(j=>j.State=="pending" && j.Kind=="appointment"));
        check(life.Read(s.Branch).Pending==1 && s.Source.Attempts==0 && !life.Status().Automatic &&
            s.Read(db=>!db.Set<LifeDelivery>().Any()),"A26 missed opportunities skipped, overdue user choice remains");
    }

    static async Task Fair(Profile parent,Action<bool,string> check)
    {
        using var s=new Scenario(parent,"continuous");
        var plan=s.Group.Plan(s.Batch.WorldId!.Value,s.Branch);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"信笺","保密动机",false);
        var second=s.Group.Open(new(Key(),Key(),plan.WorldId,s.Branch,plan.Stamp,"北门","约定","文字",null,
            Pick(plan.Me),plan.Candidates.Where(c=>c.Kind=="existing").Select(Pick).ToArray()));
        using var life=new LifeService(s.P,s.Engine,null,s.Grant([s.Room,second]));
        await s.Ready();
        for(int i=1;i<=12;i++)
        {
            if(i%2==0)s.Input("渡口的事 "+i);
            s.Time.Advance(60);
            for(int n=0;n<12;n++)life.Wake();
            await s.Until(db=>db.Set<LifeBatch>().Count()>=2*i+i/4);
        }
        var grouped=s.Read(db=>db.Set<LifeJob>().Where(j=>j.State=="done" && j.Kind!="speak").ToArray());
        check(grouped.Count(j=>j.Source==s.Room)==12 && grouped.Count(j=>j.Source==second)==12 &&
            grouped.Count(j=>j.Kind=="note")==3 && grouped.Select(j=>(j.Source,j.Batch)).Distinct().Count()==27 &&
            s.Source.Attempts<=12,"A32 sustained 144 wakes 12 rounds two channels and 3 accounting batches no duplicate");
    }
}
