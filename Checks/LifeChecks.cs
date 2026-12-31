using DreamFlow.Core;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

internal static class LifeChecks
{
    sealed class Manual : TimeProvider
    {
        long elapsed;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>elapsed;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,12,30,0,0,0,TimeSpan.Zero).AddTicks(elapsed);
        public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.Utc;
        public void Advance(int minutes)=>elapsed+=TimeSpan.FromMinutes(minutes).Ticks;
    }
    static Guid Key()=>Guid.NewGuid();
    static void Reject(Action act,Action<bool,string> check,string name)
    {
        try{act();throw new Exception("expected refusal "+name);}
        catch(CatalogError){check(true,"life refused "+name);}
    }
    static async Task Deny(Task task,Action<bool,string> check,string name)
    {
        try{await task;throw new Exception("expected refusal "+name);}
        catch(CatalogError){check(true,"life refused "+name);}
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var time=new Manual();
        var p=new Profile(Path.Combine(parent.Root,"routines")){ClockTime=time};
        Store.Initialize(p);
        var examples=new Examples(p);
        var batch=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var id=batch.BranchId!.Value;
        var room=batch.GroupId!.Value;
        var clock=new BranchClocks(p);
        clock.Start();
        var settings=new ClockSettings("工作日","real","advance","2030-04-12T06:00:00");
        using var demo=new ModelCallExecutor(p,new MockCompletions(),time.GetUtcNow);
        var wire=new GroupOnlineChecks.Transport{Response=_=>"""{"lines":["我是独立的传输替身。"]}"""};
        using var online=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),time.GetUtcNow);
        var target=ChatContextChecks.Provider(p,"life");
        using var life=new LifeService(p,demo,online);
        LifeView View()=>life.Read(id,"author");
        Reject(()=>View(),check,"inactive branch");
        clock.Apply(clock.Read().Command(id,"select",settings));
        var actor=View().Actors.First().Id;
        LifeActor Actor()=>View().Actors.Single(a=>a.Id==actor);
        void Save(LifeSlot[] slots)=>life.Edit(new(id,View().Stamp,"slots",actor,Slots:slots));
        LifeSlot Slot(string kind,string text,string? date,string end="07:00",int busy=1)=>
            new(Key(),kind,date,"06:00",end,text,"渡口",busy);
        var work=Slot("work","上课",null);
        var rest=Slot("rest","休息",null);
        var overrideDay=Slot("date","渡船","2030-04-12","06:45");
        var emergency=Slot("temporary","紧急抢修","2030-04-12","06:15",2);
        Save([work,rest,overrideDay,emergency]);
        check(Actor().Now is {Activity:"紧急抢修",Busy:2},"life temporary beats date and weekday");
        Reject(()=>Save([work,work with {Id=Key()}]),check,"overlap leaves prior plan");
        Reject(()=>Save([work with {Start="24:00"}]),check,"invalid date range");
        Reject(()=>Save([overrideDay with {Date="2030-02-30"}]),check,"invalid date");
        var stale=View();
        life.Edit(new(id,stale.Stamp,"profile",actor,new("焦急","2030-04-12T06:15:00","保密的检验标识","修桥","查看潮汐")));
        Reject(()=>life.Edit(new(id,stale.Stamp,"slots",actor,Slots:[])),check,"late edit after profile change");
        check(Actor().Now!.Mood=="焦急" && life.Read(id).Actors.All(a=>a.Profile==null && a.Slots==null) &&
            !JsonSerializer.Serialize(life.Read(id)).Contains("保密的检验标识"),"life author and viewer separated");
        time.Advance(15);
        check(Actor().Now is {Activity:"渡船",Mood:""},"A20 local expiry and day override at boundary");
        time.Advance(30);
        check(Actor().Now!.Activity=="上课","life weekday resumes after exception");
        time.Advance(24*60);
        check(Actor().Now!.Activity=="休息","life Saturday follows rest template");
        var ledger=demo.Ledger.Configure(Budget.Demo with {Reminder=1,BackgroundLimit=1});
        var cost=demo.Ledger.Preview(new(Key(),Guid.Empty,"demo",30,50,true));
        demo.Ledger.Reserve(cost,false);
        check(View().Usage!.Simulation!.Requests==0,"life reserved background slot is not counted as dispatch");
        demo.Ledger.Dispatch(cost.Request.Id);
        check(View().Usage!.Simulation!.Requests==1 && Actor().Now!.Activity=="休息","life counts dispatch once at real date, not story date");
        Reject(()=>demo.Ledger.Reserve(demo.Ledger.Preview(cost.Request with {Id=Key()}),false),check,"daily background request cap");
        LifePreview Preview()=>life.Preview(new(id,View().Stamp,"schedule",actor));
        var ticket=Preview();
        check(!ticket.Online && ticket.Id!=null && wire.Count==0 &&
            ticket.Messages.All(m=>!m.Content.Contains("保密的检验标识")),"life foreground quote remains usable at background cap, no secret");
        var result=await life.Confirm(new(ticket.Id!.Value,true,false));
        check(result.Slots is {Length:4} && Actor().Slots!.Any(s=>s.Id==work.Id),"life schedule candidate not auto adopted");
        await Deny(life.Confirm(new(ticket.Id.Value,true,false)),check,"replay of spent ticket");
        life.Edit(new(id,result.Stamp,"slots",actor,Slots:[..result.Slots!,overrideDay,emergency]));
        check(Actor().Slots!.Length==6 && View().Usage!.Simulation!.Requests==1,"life explicit adoption preserves exceptions without another request");

        life.Edit(new(id,View().Stamp,"policy",Policy:new(room,Quiet:true)));
        LifePreview Speak(bool live=false)=>life.Preview(new(id,View().Stamp,"speak",actor,room,live));
        check(Speak().Id==null,"life muted room silent");
        life.Edit(new(id,View().Stamp,"policy",Policy:new(room,false)));
        check(Speak().Id==null,"life disabled room silent");
        life.Edit(new(id,View().Stamp,"policy",Policy:new(room,Limit:0)));
        check(Speak().Id==null,"life zero delivery limit silent");
        life.Edit(new(id,View().Stamp,"policy",Policy:new(room,Limit:3,CooldownMinutes:0)));
        var pending=Speak();
        clock.Apply(clock.Read().Command(id,"pause"));
        await Deny(life.Confirm(new(pending.Id!.Value,true,true)),check,"paused after preview");
        clock.Apply(clock.Read().Command(id,"resume"));
        var liveBudget=online.Ledger.Configure(new(Guid.Empty,"CNY",null,1,2,0,0));
        life.Edit(new(id,View().Stamp,"profile",actor,new(Focus:"不应外发的私密动机",Model:target)));
        Reject(()=>Speak(),check,"explicit speaker cannot fall back to shared actor");
        var live=Speak(true);
        check(live is {Online:true,NeedsConfirmation:true} && wire.Count==0,"life explicit dedicated actor quote, separate cost");
        await Deny(life.Confirm(new(live.Id!.Value,true,false)),check,"missing fee confirmation");
        live=Speak(true);
        await life.Confirm(new(live.Id!.Value,true,true));
        check(wire.Count==1 && wire.Requests.Single().Address.Contains("life.invalid") &&
            wire.Requests.Single().Body.GetProperty("messages").EnumerateArray().All(m=>!m.GetProperty("content").GetString()!.Contains("私密动机")) &&
            View().Usage!.Online is {Delivered:1,Requests:0,Settled:>0},"life dedicated synthetic transport, actual audience restricted, separate ledger");
        wire.Missing=true;
        using var group=new GroupChat(p,demo);
        void NewInput(string text)
        {
            var page=group.Page(room);
            group.Send(new(Key(),room,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp));
        }
        NewInput("桥修好了，来看看吗？");
        live=Speak(true);
        await life.Confirm(new(live.Id!.Value,true,true));
        check(wire.Count==2 && View().Usage!.Online is {Pending:1,Delivered:2} && online.Ledger.Current().Today.Held>0,
            "life missing usage kept pending, two requests no retry");
        NewInput("水位变了，想听听意见。");
        liveBudget=online.Ledger.Configure(liveBudget with {Daily=0});
        Reject(()=>Speak(true),check,"hard daily limit before submission");
        online.Ledger.Configure(liveBudget with {Daily=1,Monthly=0});
        Reject(()=>Speak(true),check,"hard monthly limit before submission");
        check(wire.Count==2 && View().Usage!.Simulation!.Delivered==0,"life no fallback or dispatch after limit");

        var stamp=clock.Read().Revision;
        LifeJob Job(string kind,Guid source,int priority,long age=0)=>new(Key(),id,null,null,kind,source,Key(),
            0,0,time.GetUtcNow().UtcTicks-age,priority,"ready",Key(),stamp);
        var frequent=Job("note",Key(),3);
        var quiet=Job("note",Key(),3);
        var old=Job("note",Key(),4,TimeSpan.TicksPerMinute*6);
        var foreground=Job("note",Key(),0);
        check(LifeQueue.Pick([frequent,quiet],frequent.Source,time.GetUtcNow().UtcTicks)==quiet &&
            LifeQueue.Pick([frequent,old],null,time.GetUtcNow().UtcTicks)==old &&
            LifeQueue.Pick([old,foreground],null,time.GetUtcNow().UtcTicks)==foreground,
            "life queue round robin, aging and foreground first");
        var missed=Job("opportunity",Key(),3) with {State="waiting"};
        var interrupted=Job("note",Key(),4) with {State="running"};
        life.Dispose();
        Writes.Run(p,db=>{db.AddRange(missed,interrupted);return true;});
        clock.Stop();
        time.Advance(20);
        clock.Start();
        using(var recovered=new LifeService(p,demo,online))
        {
            recovered.Edit(new(id,recovered.Read(id,"author").Stamp,"check"));
            using var db=new Store(p.Database);
            check(db.Set<LifeJob>().Find(missed.Id)?.State=="skipped" && db.Set<LifeJob>().Find(interrupted.Id)?.State=="stale" &&
                wire.Count==2,"life cold restart skips missed opportunities and never restores approval");
        }
        clock.Stop();
        Backup.Verify(Backup.Create(p));
        check(true,"life queue and ledger backup verified");
    }
}
