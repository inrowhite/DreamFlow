using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;

static class AutomationChecks
{
    // 与普通桌面共用公开构造器、控制命令和内置模拟器。只有时钟和测试目录可控。
    sealed class Home:IDisposable
    {
        internal readonly LifeRoundChecks.Manual Time=new();
        internal readonly Profile P;
        internal readonly BranchClocks Clock;
        internal readonly Guid Branch,Group,Actor,Direct;
        internal readonly ExamplePreview Batch;
        internal readonly ModelCallExecutor Engine;
        internal readonly GroupChat Chat;
        internal readonly LifeService Life;
        internal Action<string,Guid>? Intercept;
        internal Home(Profile root,string name,int limit=5,bool preferPrivate=false)
        {
            P=new Profile(Path.Combine(root.Root,name)){ClockTime=Time};
            Clock=new(P);
            Batch=LifeRoundChecks.Seed(P,Clock,true);
            Branch=Batch.BranchId!.Value;
            Group=Batch.GroupId!.Value;
            Engine=new(P,new MockCompletions(),Time.GetUtcNow);
            Chat=new(P,Engine);
            Life=new(P,Engine,notify:()=>throw new IOException("no window")){OnStage=(s,id)=>Intercept?.Invoke(s,id)};
            Actor=View.Actors.First(a=>a.Control=="agent").Id;
            Direct=Chat.OpenPrivate(new(Guid.NewGuid(),Group,Actor,Chat.Page(Group).Room.Detail!.Stamp,"同行"));
            Life.Edit(new(Branch,View.Stamp,"profile",Actor,new(Focus:"仅本人可见的想法",Sharing:2,
                Initiative:2,Preference:preferPrivate?"private":"group")));
            foreach(var room in new[]{Direct,Group})
                Life.Edit(new(Branch,View.Stamp,"policy",Policy:new(room,Limit:5,CooldownMinutes:0,Pace:"instant")));
            SetLimit(limit);
        }
        internal void SetLimit(int limit,decimal daily=2,decimal monthly=10)=>Engine.Ledger.Configure(
            Engine.Ledger.Capture().Budget with {BackgroundLimit=limit,Daily=daily,Monthly=monthly});
        internal LifeView View=>Life.Read(Branch,"author");
        internal LifeControl State=>Life.Status().Control;
        internal LifeAutomationCommand Permit(params Guid[] rooms)=>new(Branch,State.Version,"start",rooms,30,"local",true);
        internal LifeStatus Act(string action)=>Life.Automation(new(Branch,State.Version,action,Confirmed:action=="resume"));
        internal T Fact<T>(Func<Store,T> read)
        {
            using var db=new Store(P.Database);
            using var tx=db.ReadSnapshot();
            return read(db);
        }
        internal void Advance(int seconds=30)
        {
            Time.Advance(seconds);
            for(int i=0;i<6;i++)Life.Wake();
        }
        internal async Task Until(Func<Store,bool> fact)
        {
            var start=Stopwatch.StartNew();
            while(!Fact(fact))
            {
                if(start.Elapsed>TimeSpan.FromSeconds(40))
                    throw new TimeoutException(State.State+" "+State.Last+" "+Life.Status().Reason+" "+
                        Fact(db=>string.Join(",",db.Set<LifeBatch>().Select(b=>b.Outcome))));
                await Task.Delay(100);
            }
        }
        internal void Input()
        {
            var view=Chat.Page(Group);
            Chat.Send(new(Guid.NewGuid(),Group,Guid.NewGuid(),view.Input.Revision,"有空吗",view.Room.Detail!.Stamp));
        }
        public void Dispose(){Life.Dispose();Chat.Dispose();Clock.Stop();Engine.Dispose();}
    }

    internal static async Task Run(Profile root,Action<bool,string> check)
    {
        void Reject(Action action,string why)
        {
            try{action();}
            catch(CatalogError){check(true,"DF038 rejected "+why);return;}
            throw new Exception("unexpected acceptance "+why);
        }
        using(var s=new Home(root,"ordinary",0))
        {
            var life=s.Life;
            var branch=s.Branch;
            check(s.State is {State:"off",CanStart:false,Generation:null},"DF038 new profile no implied grant");
            var stale=s.Permit(s.Group);
            Reject(()=>life.Automation(stale),"zero request allowance");
            s.SetLimit(3,0);
            Reject(()=>life.Automation(s.Permit(s.Group)),"zero daily");
            s.SetLimit(3,2,0);
            Reject(()=>life.Automation(s.Permit(s.Group)),"zero month");
            s.SetLimit(1);
            Reject(()=>life.Automation(stale),"old budget approval");
            var cmd=s.Permit(s.Group);
            foreach(var bad in new[]{cmd with {Confirmed=false},cmd with {Model="online"},cmd with {Model=null},
                cmd with {IntervalSeconds=1},cmd with {Rooms=[]},cmd with {Rooms=[s.Group,s.Group]},
                cmd with {Rooms=[Guid.NewGuid()]},cmd with {BranchId=Guid.NewGuid()}})
                Reject(()=>life.Automation(bad),"malformed or missing scope");
            s.Advance(120);
            check(s.Fact(db=>!db.ModelCalls.Any() && !db.Set<LifeJob>().Any(j=>j.Background)),
                "DF038 ordinary running clock alone never sends");
            var race=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Task.Run(()=>{
                try{life.Automation(cmd);return true;}catch(CatalogError){return false;}
            })));
            var first=s.State;
            check(race.Count(ok=>ok)==1 && first is {State:"running",Generation:not null,Next:not null} &&
                first.Rooms.SequenceEqual([s.Group]) && s.Fact(db=>db.Set<LifeJob>().Count(j=>j.State=="ready")==2),
                "DF038 concurrent start one grant, one timer per room and note");
            Reject(()=>{using var other=new LifeService(s.P,s.Engine);},"second owner");
            s.Advance(29);
            check(!s.Fact(db=>db.ModelCalls.Any()),"DF038 full interval required");
            s.Advance(1);
            await s.Until(db=>db.Set<LifeBatch>().Any());
            check(s.State.State=="limited" && life.Status().Usage.Simulation is {Requests:1,Delivered:2,Settled:>0} &&
                s.Fact(db=>db.Set<LifeDelivery>().All(d=>d.RoomId==s.Group) && !db.Charges(true).Any() &&
                    db.Charges(false).Single().Details.Origin!.Approval=="life-budget" && db.ChatMessages.Count()==0),
                "DF038 automatic persisted group prefix and separate request limit, local only");
            var ids=s.Fact(db=>db.Set<LifeDelivery>().OrderBy(d=>d.Ordinal).Select(d=>d.Id).ToArray());
            check(ids.Length==2 && ids.Distinct().Count()==2 && s.Chat.Page(s.Group).Items.Length==2 &&
                s.Chat.Page(s.Group).Items.Length==2,"DF038 lost notifications refetch same two lines");
            s.Input();
            s.Advance();
            await s.Until(db=>db.Set<LifeBatch>().Count()==2);
            check(s.Fact(db=>db.ModelCalls.Count()==1) && s.State.State=="limited","DF038 no redispatch at cap");
            var pause=new LifeAutomationCommand(branch,first.Version,"pause");
            life.Automation(pause);
            check(s.State is {State:"paused",CanStart:false} && !life.Status().Automatic,
                "DF038 pause even after delivery and at cap");
            Reject(()=>life.Automation(pause),"replay pause");
            Reject(()=>s.Act("resume"),"resume at cap");
            s.Act("revoke");
            check(s.State.State=="off" && !s.Fact(db=>db.Set<LifeJob>().Any(j=>j.State=="ready")),
                "DF038 revocation cancels schedule");
            s.SetLimit(3);
            life.Automation(s.Permit(s.Group));
            var active=s.State;
            s.Act("pause");
            s.Advance(3600);
            Reject(()=>life.Automation(new(branch,s.State.Version,"resume")),"resume without consent");
            var resumed=s.Act("resume").Control;
            check(resumed.Generation!=active.Generation && resumed.Next!=active.Next &&
                s.Fact(db=>db.ModelCalls.Count()==1),"DF038 fresh resume generation, no catch up");
            Reject(()=>life.Automation(new(branch,active.Version,"revoke")),"stale revoke");
            s.SetLimit(4);
            life.Wake();
            check(s.State.State=="invalid" && !life.Status().Automatic,"DF038 budget change invalidates grant");
            life.Automation(s.Permit(s.Group));
            life.SuspendAutomation();
            s.Clock.Suspend();s.Clock.Suspend();s.Advance(1200);s.Clock.Resume();s.Clock.Resume();life.Wake();
            check(s.State.State=="invalid" && s.Fact(db=>db.ModelCalls.Count()==1),"DF038 synthetic power never renews prior authority");
            life.Automation(s.Permit(s.Group));
            life.Dispose();
            s.Clock.Stop();s.Clock.Start();
            using var cold=new LifeService(s.P,s.Engine);
            s.Time.Advance(600);
            cold.Wake();
            check(cold.Status().Control.State=="off" && !cold.Status().Automatic &&
                s.Fact(db=>db.Set<LifeDelivery>().OrderBy(d=>d.Ordinal).Select(d=>d.Id).ToArray().SequenceEqual(ids) &&
                    db.ModelCalls.Count()==1 && !db.Set<LifeJob>().Any(j=>j.State=="ready")),
                "DF038 cold restart does not restore grant or send late messages");
        }
        using(var s=new Home(root,"private",preferPrivate:true))
        {
            var life=s.Life;
            life.Automation(s.Permit(s.Direct,s.Group));
            s.Advance();
            await s.Until(db=>db.Set<LifeBatch>().Count()==2);
            check(s.Fact(db=>db.Set<LifeDelivery>().Single().RoomId==s.Direct && db.ChatMessages.Count()==1 &&
                db.ModelCalls.Count()==1 && !db.GroupPosts.Any()),"DF038 one private delivery and group silence");
            s.Advance();
            await s.Until(db=>db.Set<LifeBatch>().Count()==4);
            check(s.Fact(db=>db.ModelCalls.Count()==1 && db.Set<LifeBatch>().Count(x=>x.Deliveries==0)==3),
                "DF038 no nudges for no response or duplicated topic");
            life.Edit(new(s.Branch,s.View.Stamp,"policy",Policy:new(s.Group,Quiet:true)));
            check(s.State.State=="invalid","DF038 room policy invalidates continuing approval");
            Reject(()=>life.Automation(s.Permit(s.Group)),"quiet channel even with forged selection");
            using var alternative=new ModelCallExecutor(s.P,new LifeRoundChecks.Wire());
            life.Dispose();
            using var wrong=new LifeService(s.P,alternative);
            Reject(()=>wrong.Automation(new(s.Branch,wrong.Status().Control.Version,"start",[s.Direct],30,"local",true)),
                "custom transport cannot masquerade as local");
        }
        using(var s=new Home(root,"limits"))
        {
            var life=s.Life;
            var id=s.Branch;
            s.SetLimit(5,0.000001m);
            life.Automation(s.Permit(s.Group));
            s.Advance();
            await s.Until(db=>db.Set<LifeBatch>().Any());
            check(s.State.State=="limited" && s.Fact(db=>!db.ModelCalls.Any() && !db.Charges(false).Any()),
                "DF038 priced above remainder never reserves or sends");
            s.Act("revoke");
            s.SetLimit(5);
            var ledger=s.Engine.Ledger;
            var hold=Guid.NewGuid();
            ledger.Reserve(ledger.Preview(new(hold,Guid.Empty,"demo",10,10,true)),false);
            check(ledger.Current().Today.Background==0 && life.Status().Usage.Simulation is {Requests:0,Pending:0} &&
                s.State.DayHeld>0,"DF038 reserved slot is neither a dispatch nor unknown usage");
            ledger.Release(hold);
            var key=Guid.NewGuid();
            ledger.Reserve(ledger.Preview(new(key,Guid.Empty,"demo",50,30,false)),true);
            check(s.State is {DayHeld:>0,MonthHeld:>0} && life.Status().Usage.Simulation!.Requests==0,
                "DF038 foreground hold is not a background request");
            life.Automation(s.Permit(s.Group));
            ledger.Dispatch(key);
            ledger.Finish(key,"结果不明",null);
            s.Advance();
            await s.Until(db=>db.Set<LifeBatch>().Count()==2);
            check(s.State.State=="pending" && ledger.Capture().Entries.Single(e=>e.Id==key).Tokens==null &&
                s.Fact(db=>!db.ModelCalls.Any() && !db.Charges(true).Any()),"DF038 unknown usage suspends transmission without zero or retry");
            s.Act("revoke");
            Reject(()=>life.Automation(s.Permit(s.Group)),"pending balance");
            ledger.Reconcile(key,new(50,2,null));
            s.Clock.Apply(s.Clock.Read().Command(id,"save",new("静止","frozen","freeze",null)));
            Reject(()=>life.Automation(s.Permit(s.Group)),"frozen story");
            s.Clock.Apply(s.Clock.Read().Command(id,"save",new("现实","real","advance",null)));
            life.Automation(s.Permit(s.Group));
            s.Clock.Apply(s.Clock.Read().Command(id,"pause"));
            s.Advance(300);
            s.Clock.Apply(s.Clock.Read().Command(id,"resume"));
            check(s.State.State=="invalid" && s.Fact(db=>!db.ModelCalls.Any()),"DF038 clock pause and resume require fresh authority");
            life.Automation(s.Permit(s.Group));
            var waiting=s.Fact(db=>db.Set<LifeJob>().Single(j=>j.Kind=="opportunity" && j.State=="ready").Id);
            s.Advance(900);
            await s.Until(db=>db.Set<LifeJob>().Find(waiting)?.State=="skipped");
            check(s.Fact(db=>!db.ModelCalls.Any()),"DF038 stale time slots not backfilled");
            s.Chat.Revoke(s.Group);
            s.Input();
            s.Advance();
            check(s.State.State=="invalid" && !life.Status().Automatic && !s.Fact(db=>db.ModelCalls.Any()),
                "DF038 explicit group revocation also blocks future automatic topics");
            life.Automation(s.Permit(s.Direct));
            new PrivateChat(s.Engine).Revoke(s.Direct);
            s.Advance();
            check(s.State.State=="invalid" && !life.Status().Automatic,"DF038 explicit private revocation invalidates grant");
        }
        await Interrupt(root,check,"call-reserved");
        await Interrupt(root,check,"received");
        await Interrupt(root,check,"delivered");
    }

    static async Task Interrupt(Profile parent,Action<bool,string> check,string stage)
    {
        using var s=new Home(parent,"interrupt-"+stage);
        var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var proceed=new ManualResetEventSlim();
        s.Intercept=(point,_)=>{
            if(point!=stage)return;
            reached.TrySetResult();
            proceed.Wait(TimeSpan.FromSeconds(35));
        };
        s.Life.Automation(s.Permit(s.Group));
        s.Advance();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        try
        {
            s.Act(stage=="received"?"revoke":"pause");
        }
        finally{proceed.Set();}
        s.Life.Dispose();
        int sent=stage=="delivered"?1:0;
        check(s.Fact(db=>db.Set<LifeDelivery>().Count()==sent && db.GroupPosts.Count()==sent &&
            !db.Charges(true).Any() && db.Charges(false).Single().State==(stage=="call-reserved"?"released":"settled") &&
            !db.Set<LifeJob>().Any(j=>j.State=="ready" || j.State=="running" || j.State=="delivering")),
            "DF038 revoke or pause "+stage+" keeps authorized prefix and correct receipt");
    }
}
