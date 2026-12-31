using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;

internal static class LifeEventChecks
{
    sealed class ManualTime : TimeProvider
    {
        long ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Interlocked.Read(ref ticks);
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,12,30,0,0,0,TimeSpan.Zero).AddTicks(GetTimestamp());
        public void Forward(int minutes)=>Interlocked.Add(ref ticks,TimeSpan.FromMinutes(minutes).Ticks);
    }
    static Guid Key()=>Guid.NewGuid();
    static void Reject(Action action,Action<bool,string> check,string message)
    {
        try{action();throw new Exception("unexpected life event "+message);}
        catch(CatalogError){check(true,"life event rejected "+message);}
    }
    static LifeEventCommand On(LifeEventItem item,string action)=>new(action,Id:item.Id,Revision:item.Revision);
    static readonly ClockSettings Start=new("活动日","real","advance","2030-04-12T12:00:00");

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var time=new ManualTime();
        var p=new Profile(Path.Combine(parent.Root,"life-events-"+Key().ToString("N"))){ClockTime=time};
        Store.Initialize(p);
        var examples=new Examples(p);
        var installed=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var branch=installed.BranchId!.Value;
        var clock=new BranchClocks(p);
        clock.Start();
        clock.Apply(clock.Read().Command(branch,"select",Start));
        using var calls=new ModelCallExecutor(p,new MockCompletions());
        using var life=new LifeService(p,calls);
        LifeView Read(string viewer="author")=>life.Read(branch,viewer);
        LifeEventItem ById(Guid id)=>Read().Events.Items.Single(i=>i.Id==id);
        LifeEventEdit Edit(LifeEventCommand command,string viewer="author")=>new(branch,Read(viewer).Stamp,viewer,command);
        void Send(LifeEventCommand command,string viewer="author")=>life.Event(Edit(command,viewer));
        void Deny(LifeEventCommand command,string why,string viewer="author")=>Reject(()=>Send(command,viewer),check,why);
        void Slots(Guid actor,params LifeSlot[] slots)=>life.Edit(new(branch,Read().Stamp,"slots",actor,Slots:slots));
        void Control(Guid actor,string control)=>
            Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control={control} WHERE Id={actor}"));
        var view=Read();
        var a=view.Actors[0].Id;
        var b=view.Actors[1].Id;
        var c=view.Actors[2].Id;
        var me=view.UserId;
        check(view.Events.Items.Length==0 && Read("me").Events.Pending==0,"events empty on imported branch");
        Deny(new("simulate","daily",[me]),"simulate in user's name");
        Deny(new("simulate","daily",[a]),"actor view cannot write",a.ToString());
        Deny(new("simulate","daily",[a]),"participant view cannot manage","me");
        Deny(new("simulate","daily",[Key()]),"unrelated participant");
        Deny(new("simulate","meeting",[a,a]),"duplicate participant");
        Deny(new("simulate","meeting",[a,b],Place:"餐馆"),"author text cannot invent colocation");
        Send(new("simulate","daily",[c]));
        check(Read(c.ToString()).Events.Items.Single().State=="occurred" && Read("me").Events.Items.Length==0,
            "ordinary solo activity without sharing");
        LifeSlot Lunch()=>new(Key(),"date","2030-04-12","11:00","13:00","用餐","小馆",0);
        Slots(a,Lunch());
        Slots(b,Lunch());
        const string lunch="中午碰见乙，结伴回了书店。";
        Send(new("simulate","meeting",[a,b],Text:lunch,Public:true));
        Send(new("simulate","private",[a,b],Text:"私下提到未公开的电影票"));
        Send(new("plan",People:[a,b],Story:"2030-04-13T18:00",Place:"影城",Text:"周末看电影"));
        var meal=Read().Events.Items.Single(i=>i.Kind=="meeting");
        Send(On(meal,"feel") with {Actor=a,Text="担心余票不够"});
        meal=ById(meal.Id);
        Deny(On(meal,"share") with {Actor=a,Viewer=c,Text="看电影"},"non-source excerpt");
        Deny(On(meal,"share") with {Actor=c,Viewer=a,Text="碰见乙"},"nonparticipant as source");
        var shared=On(meal,"share") with {Actor=a,Viewer=c,Text="中午碰见乙"};
        Send(shared);
        Deny(shared,"stale duplicate disclosure");
        Deny(On(ById(meal.Id),"share") with {Actor=a,Viewer=c,Text=lunch},"duplicate acquisition");
        var hearsay=Read(c.ToString()).Events;
        var recipient=hearsay.Items.Single(i=>i.Kind=="heard");
        var payload=JsonSerializer.Serialize(hearsay,new JsonSerializerOptions {
            Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        check(recipient.Text=="中午碰见乙" && recipient is {Place:"",People.Length:0,Personal.Length:0,Scene.Length:0} &&
            !new[]{"电影","余票","书店","小馆","影城"}.Any(t=>payload.Contains(t)) &&
            hearsay.Items.Length==2 && hearsay.Pending==0,"A6b only exact lunch excerpt, no movie, location, list or feeling");
        check(Read(a.ToString()).Events.Items.Single(i=>i.Kind=="meeting").Personal.Single().Feeling=="担心余票不够" &&
            Read(b.ToString()).Events.Items.Single(i=>i.Kind=="meeting").Personal.Single().Feeling=="",
            "A18 separate firsthand feelings");
        var secret=Read().Events.Items.Single(i=>i.Kind=="private");
        Deny(On(secret,"share") with {Actor=a,Viewer=c,Text="电影票"},"private summary cannot be shared");
        try
        {
            Writes.Run(p,db=>{
                db.Add(new LifeExperience(branch,secret.Id,c,a,new DateTime(2030,4,12,12,0,0).Ticks,"电影票",""));
                return true;
            });
            throw new Exception("retelling trigger failed");
        }
        catch(DbUpdateException e) when(e.InnerException is Microsoft.Data.Sqlite.SqliteException {SqliteErrorCode:19})
        {
            check(true,"A6b SQLite rejects private retelling even through direct insert");
        }
        using(var db=new Store(p.Database){ClockTime=time})
        {
            using var tx=db.ReadSnapshot();
            var scope=LifeService.Scope(db,branch);
            check(LifeService.Shareable(db,scope,a,[b])==meal.Id && LifeService.Shareable(db,scope,a,[b,c])==null &&
                LifeService.Shareable(db,scope,a,[me])==null,"A14 only full common knowledge can motivate speech");
            check(db.Set<LifeOccurrence>().Count(e=>e.Id==meal.Id)==1 &&
                db.Set<LifeExperience>().Count(e=>e.EventId==meal.Id)==3 && !db.ChatMessages.Any() && !db.GroupPosts.Any(),
                "one event, two participants, one retelling, no invented transcripts");
        }
        var film=Read().Events.Items.Single(i=>i.Kind=="activity");
        check(Read("me").Events.Items.Length==0,"nonparticipant has no appointment, alert or activity");
        Deny(new("plan",People:[a,me],Story:"2030-04-13T18:30",Place:"码头",Text:"渡河"),"shared actor schedule conflict");
        Deny(On(film,"summary"),"future plan cannot become history");
        Slots(a,Lunch(),new(Key(),"temporary","2030-04-13","18:30","19:30","临时加班","办公室",2));
        check(ById(film.Id).Conflict,"A18 partial hour overlap detects unexpected overtime");
        Send(On(film,"notify"));
        check(ById(film.Id).Notified && Read(c.ToString()).Events.Items.All(i=>!i.Notified),
            "local conflict notification limited to appointment participants");
        Send(On(ById(film.Id),"reschedule") with {Story="2030-04-14T18:00"});
        check(!ById(film.Id).Conflict && !ById(film.Id).Notified,"reschedule releases old appointment and notice");
        Deny(On(film,"cancel"),"obsolete plan revision");
        Send(new("simulate","move",[b],Text:"搬去北岸"));
        var move=Read().Events.Items.Single(i=>i.Kind=="move");
        check(move.State=="review" && !Read(b.ToString()).Events.Items.Any(i=>i.Id==move.Id),
            "unapproved change absent from participant API");
        Deny(On(move,"approve") with {Text="改成别的决定"},"changed parameters at approval");
        Send(On(move,"approve"));
        Deny(On(move,"approve"),"single-use approval");
        check(ById(move.Id) is {State:"occurred",Source:"approved"} && Read(b.ToString()).Events.Items.Count(i=>i.Id==move.Id)==1,
            "approved exactly once");
        Send(new("simulate","death",[a],Text:"候选死亡"));
        var death=Read().Events.Items.Single(i=>i.Kind=="death");
        Send(On(death,"reject"));
        Deny(On(death,"approve"),"rejected proposal");
        check(!Read(a.ToString()).Events.Items.Any(i=>i.Id==death.Id),"declined change never enters memory");
        Send(new("simulate","other",[c],Text:"未分类重大变化"));
        var old=Read().Events.Items.Single(i=>i.Kind=="other");
        Control(c,"user");
        Deny(new("simulate","daily",[c]),"automatic choice during takeover");
        Send(new("choice","leave",[c],Text:"我决定离开"));
        Control(c,"agent");
        check(ById(old.Id).State=="expired","A29 control ABA invalidates candidate");
        Deny(On(old,"approve"),"approval after takeover and return");
        Deny(new("choice","death",[a],Text:"替别人作主"),"author cannot impersonate autonomous actor");
        Send(new("choice","resign",[me],Text:"我辞职"));
        check(Read("me").Events.Items.Single().Source=="explicit","explicit user-only choice requires no further approval");

        LifeEventCommand Camp(string at,string title)=>new("plan",People:[a,me],Story:at,Place:"溪谷",Text:title);
        Send(Camp("2030-04-12T14:00","第一次露营"));
        var camp=Read("me").Events.Items.Single(i=>i.Kind=="activity");
        var competing=Read().Stamp;
        var contenders=new[]{Camp("2030-04-12T16:00","留宿"),Camp("2030-04-12T16:10","返程")};
        var won=await Task.WhenAll(contenders.Select(action=>Task.Run(()=>{
            try{life.Event(new(branch,competing,"author",action));return true;}
            catch(CatalogError){return false;}
        })));
        check(won.Count(x=>x)==1 && Read().Events.Items.Count(i=>i.Text is "留宿" or "返程")==1,
            "A29 one winner for same actor and overlapping offers from the same revision");
        var extra=Read().Events.Items.Single(i=>i.Text is "留宿" or "返程");
        Send(On(extra,"cancel"));
        time.Forward(130);
        life.Edit(new(branch,Read().Stamp,"check"));
        check(Read("me").Events.Pending==1 && ById(camp.Id).State=="due","A19 overdue remains pending without auto-participation");
        Send(On(camp,"enter"),"me");
        Deny(On(camp,"summary"),"second path after entering","me");
        var active=ById(camp.Id);
        Deny(On(active,"summary"),"summary cannot close immersion","me");
        Send(On(active,"act") with {Text="悄悄收起一张明信片"},"me");
        check(ById(camp.Id).Scene is [_,_,var reply] && reply.Contains("本地模拟") &&
            !Read(a.ToString()).Events.Items.Single(i=>i.Id==camp.Id).Scene.Any(),
            "private user action is not a public transcript");
        var finish=On(ById(camp.Id),"finish");
        Send(finish,"me");
        Deny(finish,"duplicate finish","me");
        check(ById(camp.Id) is {State:"occurred",Source:"immersive"} &&
            !Read(a.ToString()).Events.Items.Single(i=>i.Id==camp.Id).Text.Contains("明信片"),
            "A19 immersive result settled once without leaking user action");
        Send(Camp("2030-04-12T19:00","第二次露营"));
        time.Forward(300);
        var due=Read("me").Events.Items.Single(i=>i.State=="due");
        var competingEdit=Edit(On(due,"summary"),"me");
        Send(On(due,"summary"),"me");
        Reject(()=>life.Event(competingEdit),check,"late duplicate activity settlement");
        Deny(On(due,"enter"),"other activity path after summary","me");
        check(ById(due.Id) is {Source:"summary",State:"occurred",Scene.Length:0} &&
            ById(due.Id).Text.Contains("第二次露营"),"A19 summary path creates one local activity summary");
        Send(Camp("2030-04-12T21:00","第三次露营"));
        Send(new("simulate","resign",[c],Text:"限时审批"));
        var expires=Read().Events.Items.Single(i=>i.Text=="限时审批");
        time.Forward(120);
        var last=Read("me").Events.Items.Single(i=>i.Text=="第三次露营");
        var duplicate=Edit(On(last,"enter"),"me");
        var submissions=await Task.WhenAll(new[]{duplicate,duplicate with {Command=On(last,"summary")}}
            .Select(item=>Task.Run(()=>{
                try{life.Event(item);return true;}
                catch(CatalogError){return false;}
            })));
        if(ById(last.Id).State=="active")Send(On(ById(last.Id),"finish"),"me");
        check(submissions.Count(x=>x)==1 && ById(last.Id).State=="occurred",
            "A19 simultaneous enter and summary settle only one path");
        time.Forward(46*60);
        check(ById(expires.Id).State=="expired","approval expires after one story day");
        Deny(On(expires,"approve"),"expired major decision");
        life.Edit(new(branch,Read().Stamp,"check"));
        var movie=ById(film.Id);
        check(movie.State=="due" && !Read("me").Events.Items.Any(i=>i.Id==movie.Id),"A26 overdue private plan not automatically settled");
        Deny(On(movie,"summary"),"forged activity id by nonparticipant","me");
        using(var db=new Store(p.Database))
        {
            check(db.Set<LifeJob>().Count(j=>j.Source==film.Id && j.State=="pending")==1 &&
                db.Set<LifeJob>().Any(j=>j.Source==film.Id && j.State=="cancelled"),
                "one live due batch after reminders and rescheduling");
            check(db.Set<LifeExperience>().Count(k=>k.EventId==camp.Id && k.Learned!=null)==2 &&
                db.Set<LifeExperience>().Count(k=>k.EventId==movie.Id && k.Learned!=null)==0,
                "actual attendance and future promise stored separately");
            check(!db.ModelCalls.Any() && !db.Charges(false).Any() && !db.Charges(true).Any(),
                "local activities and regular checks require no gateway or ledger calls");
        }
        Backup.Verify(Backup.Create(p));
        clock.Stop();
        Cross(parent,check);
        var endings=new[]{"observe","assist","rest"}.Select(outcome=>Activity(parent,check,outcome)).ToArray();
        check(endings.Distinct().Count()==3 && endings.All(t=>t.Contains("本地模拟") && !t.Contains("私人标记")),
            "A19 same camp, three authorized shared outcomes, no private actions");
    }

    static string Activity(Profile parent,Action<bool,string> check,string outcome)
    {
        var time=new LifeRoundChecks.Manual();
        var p=new Profile(Path.Combine(parent.Root,"camp-"+outcome)){ClockTime=time};
        var clock=new BranchClocks(p);
        var batch=LifeRoundChecks.Seed(p,clock,true);
        var branch=batch.BranchId!.Value;
        using var engine=new ModelCallExecutor(p,new MockCompletions(),time.GetUtcNow);
        using var svc=new LifeService(p,engine);
        LifeView Read(string viewer="author")=>svc.Read(branch,viewer);
        var me=Read().UserId;
        var actor=Read().Actors.First().Id;
        var outsider=Read().Actors.Last().Id;
        svc.Event(new(branch,Read().Stamp,"author",new("plan",People:[actor,me],Story:"2030-04-12T08:20",Place:"松林",Text:"露营")));
        time.Advance(1500);
        void Apply(string action,string? text=null,string? choice=null)
        {
            var current=Read("me");
            var item=current.Events.Items.Single();
            svc.Event(new(branch,current.Stamp,"me",new(action,Id:item.Id,Revision:item.Revision,Text:text,Outcome:choice)));
        }
        Apply("enter");
        Reject(()=>Apply("act",choice:"death"),check,"no major choice through ordinary activity");
        Apply("act","私人标记 · 共同记录 · 一起整理了随身物品",outcome);
        Apply("finish");
        var text=Read(actor.ToString()).Events.Items.Single().Text;
        time.Advance(7200);
        clock.Stop();
        clock.Start();
        check(Read(actor.ToString()).Events.Items.Single().Text==text && Read("me").Events.Items.Single().Text==text &&
            Read(outsider.ToString()).Events.Items.Length==0 && Read("observer").Events.Items.Length==0 &&
            !Read(actor.ToString()).Events.Items.Single().Scene.Any() && Read("me").Events.Items.Single().Scene.Any(s=>s.Contains("私人标记")),
            "A19 cold re-read separates local action and shared outcome "+outcome);
        clock.Stop();
        return text;
    }

    static void Cross(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"life-space-"+Key().ToString("N"))){ClockTime=new ManualTime()};
        Store.Initialize(p);
        var worlds=new Worlds(p);
        var sources=new[]{"江城","山城"}.Select(n=>worlds.Apply(new(Key(),"create",Name:n)).WorldId).ToArray();
        var space=worlds.Apply(new(Key(),"create",Name:"远方",IsSpace:true,
            Sources:worlds.List().Where(w=>sources.Contains(w.Id)).Select(w=>w.Settings.Id).ToArray()));
        var branch=worlds.List().Single(w=>w.IsSpace).Branches.Single();
        var people=new People(p);
        Guid Visitor(int index,string name)
        {
            var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name));
            var card=people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,WorldId:space.WorldId,Name:name));
            return people.Apply(new(Key(),people.Read().Revision,"place",Id:card,BranchId:branch.Id,EnvironmentId:branch.Environments[index].Id));
        }
        var a=Visitor(0,"甲");
        var b=Visitor(1,"乙");
        var clock=new BranchClocks(p);
        clock.Start();
        clock.Apply(clock.Read().Command(branch.Id,"select",Start));
        using var calls=new ModelCallExecutor(p,new MockCompletions());
        using var life=new LifeService(p,calls);
        LifeView Read()=>life.Read(branch.Id,"author");
        var me=Read().UserId;
        foreach(var actor in new[]{a,b})
            life.Edit(new(branch.Id,Read().Stamp,"slots",actor,Slots:[new(Key(),"date","2030-04-12","11:00","13:00","用餐","餐馆",0)]));
        void Send(LifeEventCommand command)=>life.Event(new(branch.Id,Read().Stamp,"author",command));
        Reject(()=>Send(new("simulate","meeting",[a,b])),check,"A21 same place name, separate physical environments");
        void Identity(string mode,Guid? env)=>Writes.Run(p,db=>{
            var user=db.Instances.Find(me)!;
            db.Entry(user).CurrentValues.SetValues(user with {Participation=mode,EnvironmentId=env,Revision=Key()});
            return true;
        });
        LifeEventCommand Invite(Guid who)=>new("plan",People:[who,a],Story:"2030-04-15T12:00",Place:"餐馆",Text:"同桌");
        Reject(()=>Send(Invite(me)),check,"A21 remote cannot attend");
        Identity("independent",null);
        Reject(()=>Send(Invite(me)),check,"A21 independent cannot attend");
        Reject(()=>Send(Invite(Guid.Empty)),check,"A21 no instance for observer");
        Identity("local",branch.Environments[1].Id);
        Reject(()=>Send(Invite(me)),check,"A21 local in different environment");
        Identity("local",branch.Environments[0].Id);
        Send(Invite(me));
        var planned=Read().Events.Items.Single();
        check(!planned.Conflict,"A21 local in same environment may be invited");
        var observer=life.Read(branch.Id,"observer");
        check(observer is {Author:false,Observer:true,ViewerId:null,Pending:0,Actors.Length:0,Rooms.Length:0,Events.Items.Length:0} &&
            observer.UserId==Guid.Empty && observer.Usage==null && observer.Rounds.Length==0,
            "A21 observer has no identity or private participation data");
        Reject(()=>life.Event(new(branch.Id,Read().Stamp,"observer",On(planned,"enter"))),check,"observer cannot act");
        var old=new LifeEventEdit(branch.Id,Read().Stamp,"me",On(planned,"summary"));
        Identity("remote",null);
        Reject(()=>life.Event(old),check,"A21 later remote identity invalidates prior confirmation");
        check(!life.Read(branch.Id).Events.Items.Any() && life.Status().Pending==0 &&
            life.Status().Queue.Waiting==0,"A21 remote identity no participation details or due-time leak");
        Identity("independent",null);
        Reject(()=>life.Event(old),check,"A21 independent identity cannot reuse local command");
        Identity("local",branch.Environments[0].Id);
        Reject(()=>life.Event(old),check,"A21 ABA cannot recover prior confirmation");
        Identity("remote",null);
        check(Read().Events.Items.Single().Conflict,"A21 changed identity blocks pending invitation");
        clock.Stop();
    }
}
