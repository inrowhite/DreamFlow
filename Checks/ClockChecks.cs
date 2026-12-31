using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Runtime.CompilerServices;

internal static class ClockChecks
{
    // 跨过美西春季跳时，故意让墙钟和单调计时器可独立移动。
    sealed class ManualTime : TimeProvider
    {
        DateTimeOffset utc=new(2026,3,8,9,55,0,TimeSpan.Zero);
        long counter;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>counter;
        public override DateTimeOffset GetUtcNow()=>utc;
        public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        public void Wall(int minutes)=>utc=utc.AddMinutes(minutes);
        public void Forward(int minutes)
        {
            Wall(minutes);
            counter+=TimeSpan.FromMinutes(minutes).Ticks;
        }
    }

    static Guid Key()=>Guid.NewGuid();
    static readonly ClockSettings Dawn=new("清晨","real","advance","2040-02-29T06:00:00");
    static Profile Create(Profile parent,string name,ManualTime time)
    {
        var p=new Profile(Path.Combine(parent.Root,"clock-"+name)){ClockTime=time};
        Store.Initialize(p);
        return p;
    }
    static Guid Add(Worlds worlds,string name,bool main=false)=>
        worlds.Apply(new(Key(),"create",Name:name,IsMain:main)).WorldId;
    static WorldInfo World(Worlds worlds,Guid id)=>worlds.List().Single(w=>w.Id==id);
    static Guid Branch(Worlds worlds,Guid id,string name,string purpose="life")=>
        worlds.Apply(new(Key(),"branch",id,World(worlds,id).Revision,name,Purpose:purpose)).BranchId!.Value;
    static ClockChoice Choice(BranchClocks clock,Guid id)=>clock.Read().Choices.Single(c=>c.Id==id);
    static ClockView Change(BranchClocks clock,Guid id,string action,ClockSettings? settings=null)=>
        clock.Apply(clock.Read().Command(id,action,settings));
    static void Reject(Action change,Action<bool,string> check,string reason)
    {
        try{change();throw new Exception("unexpected clock change "+reason);}
        catch(CatalogError){check(true,"clock rejects "+reason);}
    }
    static void Manage(Profile p,Guid id,string action)
    {
        var archives=new Archives(p);
        var view=archives.Preview(new("world",id,action));
        if(!view.Allowed || !archives.Apply(new("world",id,action,Key(),view.Token)).Applied)
            throw new Exception("clock "+action+" "+string.Join(", ",view.Blockers));
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        await Selection(parent,check);
        Lifecycle(parent,check);
        Ownership(parent,check);
        await Foreground(parent,check);
    }

    static async Task Selection(Profile parent,Action<bool,string> check)
    {
        var time=new ManualTime();
        var p=Create(parent,"selection",time);
        var clock=new BranchClocks(p);
        clock.Start();
        check(clock.Read() is {ActiveId:null,Choices.Length:0},"clock empty library has no target");
        var worlds=new Worlds(p);
        var first=Add(worlds,"九州",true);
        var story=Branch(worlds,first,"小说","creation");
        check(clock.Read() is {ActiveId:null,Choices.Length:0},"clock main world and default creation branch stay inactive");
        var a=Branch(worlds,first,"A");
        var second=Add(worlds,"海城");
        var b=Branch(worlds,second,"B");
        var ready=clock.Read();
        check(ready.ActiveId==null && ready.Choices.Length==2 &&
            ready.Choices.All(c=>c.Story==null && c.Offline=="advance"),"clock life choices default offline advance without target");
        var select=ready.Command(a,"select",Dawn);
        using(var db=new Store(p.Database))
        {
            var revision=db.Branches.Find(story)!.Revision;
            Reject(()=>clock.Apply(select with {BranchId=story,BranchRevision=revision}),check,"creation branch with matching revision");
            try
            {
                db.Database.ExecuteSqlRaw("INSERT INTO ClockTargets SELECT 2,NULL,Revision,0 FROM ClockTargets");
                throw new Exception("second clock target accepted");
            }
            catch(SqliteException e) when(e.SqliteErrorCode==19){check(true,"clock storage enforces single target");}
        }
        Reject(()=>clock.Apply(select with {WorldId=second}),check,"forged owner");
        Reject(()=>Change(clock,a,"select"),check,"missing initial story time");
        foreach(var bad in new[]{Dawn with {Mode="fast"},Dawn with {Offline="fast"},
            Dawn with {Label=new string('长',41)},Dawn with {Story="2041-02-29T06:00:00"},Dawn with {Story="2040-02-29T06:00:00Z"}})
            Reject(()=>Change(clock,a,"save",bad),check,"invalid settings "+bad);
        var old=clock.Read().Command(b,"select",Dawn);
        Change(clock,b,"save",Dawn with {Label="傍晚",Story="2010-01-01T17:00:00"});
        check(clock.Read().ActiveId==null,"clock saving settings alone never starts background");
        Reject(()=>clock.Apply(old),check,"late settings overwrite");
        Change(clock,a,"select",Dawn);
        var stale=clock.Read().Command(a,"pause");
        check(time.GetLocalNow().Hour==1,"clock DST fixture starts before jump");
        time.Forward(10);
        check(time.GetLocalNow().Hour==3 && Choice(clock,a).Story=="2040-02-29T06:10:00","clock A 06:10 across DST");
        _=World(worlds,second);
        _=clock.Read().Command(b,"select");
        time.Forward(5);
        check(clock.Read().ActiveId==a && Choice(clock,a).Story=="2040-02-29T06:15:00" &&
            Choice(clock,b).Story=="2010-01-01T17:00:00","clock browsing B and cancelling leave A 06:15, B still");
        Change(clock,b,"select");
        time.Forward(30);
        Change(clock,a,"select");
        check(Choice(clock,a).Story=="2040-02-29T06:15:00" && Choice(clock,b).Story=="2010-01-01T17:30:00",
            "A26 switch A to B for half hour and back resumes 06:15");
        Reject(()=>clock.Apply(stale),check,"A-B-A late pause");

        var before=clock.Read();
        var settings=before.Command(b,"select");
        var info=World(worlds,first);
        var clone=worlds.Apply(new(Key(),"clone",first,info.Revision,"副本",BranchId:a,PeopleRevision:info.PeopleRevision)).BranchId!.Value;
        worlds.Apply(new(Key(),"default",first,World(worlds,first).Revision,BranchId:clone));
        check(clock.Read().ActiveId==a && Choice(clock,clone).Story==null,"clock clone and new default do not inherit running state");
        Reject(()=>clock.Apply(settings),check,"stale active world during switch");
        time.Forward(2);
        var snap=clock.Read();
        var toB=snap.Command(b,"select");
        var toClone=snap.Command(clone,"select",Dawn);
        var winners=await Task.WhenAll(new[]{toB,toClone}.Select(command=>Task.Run(()=>{
            try{return (Guid?)clock.Apply(command).ActiveId;}
            catch(CatalogError){return null;}
        })));
        var winner=winners.Single(id=>id!=null)!.Value;
        check((winner==b || winner==clone) && clock.Read().ActiveId==winner &&
            Choice(clock,a).Story=="2040-02-29T06:17:00","clock competing window switches commit exactly once");
        var pause=clock.Read().Command(winner,"pause");
        using(var writer=new Store(p.Database))
        using(var tx=writer.Database.BeginTransaction())
        {
            writer.Database.ExecuteSqlRaw("UPDATE ClockTargets SET Revision=Revision WHERE Id=1");
            check(clock.Read().ActiveId==winner,"clock read snapshot available while another connection holds writer lock");
            try{clock.Apply(pause);throw new Exception("expected busy failure");}
            catch(SqliteException e) when(e.SqliteErrorCode is 5 or 6){ }
            catch(CatalogError){ }
            tx.Rollback();
        }
        check(!Choice(clock,winner).Paused && clock.Apply(pause).ActiveId==winner && Choice(clock,winner).Paused,
            "clock locked command rolls back and explicit retry applies once");
        Change(clock,winner,"clear");
        check(clock.Read().ActiveId==null,"clock explicit clear");
        clock.Stop();
    }

    static void Lifecycle(Profile parent,Action<bool,string> check)
    {
        var time=new ManualTime();
        var p=Create(parent,"lifecycle",time);
        var worlds=new Worlds(p);
        var branch=Branch(worlds,Add(worlds,"渡口"),"生活");
        var clock=new BranchClocks(p);
        clock.Start();
        void Reopen(int minutes)
        {
            clock.Stop();
            time.Forward(minutes);
            Store.Initialize(p);
            clock=new BranchClocks(p);
            clock.Start();
        }
        void At(string expected,string reason)
        {
            var view=clock.Read();
            check(view.ActiveId==branch && view.Choices.Single().Story=="2040-02-29T"+expected+":00","A26 "+reason);
        }
        Change(clock,branch,"select",Dawn);
        time.Forward(5);
        Change(clock,branch,"pause");
        time.Forward(10);
        Reopen(35);
        time.Forward(15);
        var resume=clock.Read().Command(branch,"resume");
        clock.Apply(resume);
        Reject(()=>clock.Apply(resume),check,"repeated resume");
        At("06:05","one paused hour including restart not counted");
        time.Forward(3);
        Reopen(20);
        At("06:28","active runtime and offline advance");
        clock.Suspend();
        time.Forward(10);
        clock.Suspend();
        time.Forward(10);
        clock.Resume();
        clock.Resume();
        At("06:48","duplicate suspend and resume count 20 minutes once");
        Change(clock,branch,"save",Dawn with {Offline="freeze",Story=null});
        time.Forward(1);
        clock.Checkpoint();
        time.Forward(1);
        Reopen(20);
        At("06:50","offline freeze saves time through exit");
        clock.Suspend();
        time.Forward(20);
        clock.Resume();
        At("06:50","suspend freeze");
        Change(clock,branch,"save",Dawn with {Mode="frozen",Story=null});
        time.Forward(20);
        Reopen(20);
        At("06:50","frozen mode overrides offline advance");
        Change(clock,branch,"save",Dawn with {Story=null});
        time.Forward(5);
        time.Wall(-120);
        At("06:55","wall clock rollback cannot rewind active clock");
        clock.Checkpoint();
        time.Forward(2);
        At("06:57","monotonic interval after rollback only once");
        clock.Stop();
        time.Wall(-20);
        clock=new BranchClocks(p);
        clock.Start();
        At("06:57","negative offline interval contributes nothing");
        Reopen(20);
        At("06:57","restoring the wall clock does not replay the rollback interval");
        Reopen(370*24*60);
        At("06:57","anomalous offline jump held");
        time.Forward(1);
        At("06:58","clock can advance after anomaly");
        Change(clock,branch,"save",Dawn with {Offline="freeze",Story=null});
        using(var writer=new Store(p.Database))
        using(var tx=writer.Database.BeginTransaction())
        {
            try{clock.Suspend();throw new Exception("expected busy suspension");}
            catch(SqliteException e) when(e.SqliteErrorCode is 5 or 6){ }
            tx.Rollback();
        }
        time.Forward(20);
        check(clock.Read().Sleeping && Choice(clock,branch).Story=="2040-02-29T06:58:00",
            "clock retains missed suspend point until successful wake");
        Reject(()=>Manage(p,Choice(clock,branch).WorldId,"archive"),check,"archive during pending clock recovery");
        clock.Resume();
        At("06:58","suspend write lock still preserves offline freeze on wake");
        clock.Stop();
    }

    static void Ownership(Profile parent,Action<bool,string> check)
    {
        var time=new ManualTime();
        var p=Create(parent,"ownership",time);
        var clock=new BranchClocks(p);
        clock.Start();
        var worlds=new Worlds(p);
        var west=Add(worlds,"白塔城");
        var east=Add(worlds,"海州市");
        var space=worlds.Apply(new(Key(),"create",Name:"望南",IsSpace:true,
            Sources:[World(worlds,west).Settings.Id,World(worlds,east).Settings.Id]));
        var branch=World(worlds,space.WorldId).Branches.Single();
        var people=new People(p);
        Guid Visitor(Guid environment,string name)
        {
            var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name));
            var card=people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,WorldId:space.WorldId,Name:name));
            return people.Apply(new(Key(),people.Read().Revision,"place",Id:card,BranchId:branch.Id,EnvironmentId:environment));
        }
        var knight=Visitor(branch.Environments[0].Id,"女骑士");
        var doctor=Visitor(branch.Environments[1].Id,"医生");
        Change(clock,branch.Id,"select",Dawn);
        var stale=clock.Read().Command(branch.Id,"pause");
        time.Forward(5);
        Manage(p,west,"archive");
        time.Forward(5);
        var contact=LifeContact.Check(p,branch.Id,knight,doctor);
        check(contact==new ContactResult(branch.Id,false) && contact.Clock==clock.Read().ActiveId &&
            Choice(clock,branch.Id).Story=="2040-02-29T06:10:00","A21 independent space still advances with shared clock and separate environments after source archive");
        Manage(p,space.WorldId,"archive");
        check(clock.Read().ActiveId==null && !clock.Read().Choices.Any(c=>c.Id==branch.Id),"clock space archive clears target");
        time.Forward(60);
        Manage(p,space.WorldId,"restore");
        check(clock.Read().ActiveId==null && Choice(clock,branch.Id).Story=="2040-02-29T06:10:00","clock restored space retains time without restarting");
        Reject(()=>clock.Apply(stale),check,"command from before archive");
        var empty=Add(worlds,"临时");
        var life=Branch(worlds,empty,"短篇");
        Change(clock,life,"select",Dawn);
        Manage(p,empty,"archive");
        Manage(p,empty,"delete");
        using(var db=new Store(p.Database))
            check(db.BranchClocks.Find(life)==null && db.ClockTargets.Single().BranchId==null &&
                !db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").Any(),
                "clock permanent deletion releases inactive records without dangling target");
        Change(clock,branch.Id,"select");
        var examples=new Examples(p);
        var clean=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        examples.Execute(new(Key(),"remove",clean.BatchId,clean.Revision));
        check(clock.Read().ActiveId==branch.Id,"clock clean example import, group and removal preserve active target");
        var sample=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        Change(clock,sample.BranchId!.Value,"select",Dawn);
        Reject(()=>examples.Execute(new(Key(),"remove",sample.BatchId,sample.Revision)),check,"stale removal after setting example clock");
        check(!examples.Preview().CanRemove && clock.Read().ActiveId==sample.BranchId,
            "clock customized example remains accessible and active");
        clock.Stop();
        var backup=Backup.Create(p);
        Backup.Verify(backup);
        using var copy=new Store(new Profile(backup).Database);
        check(copy.ClockTargets.Single().BranchId==sample.BranchId && copy.BranchClocks.Count()==2,
            "clock backup verifies target and both clocks");
    }

    // 只放行两次显式前台聊天，阻塞在模拟传输处交错时钟命令。
    sealed class HeldWire : ICompletions
    {
        public int Count;
        public readonly ExecutorChecks.Step Chat=new(),Group=new();
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            Interlocked.Increment(ref Count);
            if(request.Target!=Agents.Demo)throw new InvalidOperationException();
            var step=request.Scenario switch {"group"=>Group,"chat"=>Chat,_=>throw new InvalidOperationException()};
            step.Started.TrySetResult();
            await step.Resume.Task.WaitAsync(token);
            await foreach(var part in new MockCompletions().Read(request,token))yield return part;
        }
    }

    static async Task Foreground(Profile parent,Action<bool,string> check)
    {
        var time=new ManualTime();
        var p=Create(parent,"foreground",time);
        var examples=new Examples(p);
        var seed=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var branch=seed.BranchId!.Value;
        var room=seed.GroupId!.Value;
        var wire=new HeldWire();
        var today=new DateTimeOffset(2026,12,30,12,0,0,TimeSpan.FromHours(8));
        using var engine=new ModelCallExecutor(p,wire,()=>today);
        using var groups=new GroupChat(p,engine){Interval=TimeSpan.Zero};
        var chat=new PrivateChat(engine);
        var detail=groups.Page(room).Room.Detail!;
        var actor=detail.Members.Single(m=>m.Label=="沈清霜").Id;
        var thread=groups.OpenPrivate(new(Key(),room,actor,detail.Stamp,"小霜"));
        var clock=new BranchClocks(p);
        clock.Start();
        check(clock.Read().ActiveId==null,"clock example group and opening private never auto-select");
        Change(clock,branch,"select",Dawn);
        var rev=Choice(clock,branch).BranchRevision;
        void Refresh()
        {
            time.Forward(2);
            clock.Checkpoint();
            for(int n=0;n<8;n++)_=clock.Read();
        }
        Refresh();
        check(wire.Count==0,"clock operations alone issue zero model requests");
        var turn=chat.Send(ChatChecks.Say(chat,thread,"你好")).TurnId!.Value;
        await wire.Chat.Ready;
        Refresh();
        Change(clock,branch,"pause");
        wire.Chat.Resume.TrySetResult();
        await ChatChecks.Wait(engine,turn);
        check(chat.Page(thread).Items.Length==2 && wire.Count==1,"clock pause preserves explicit private reply");
        Change(clock,branch,"resume");
        var page=groups.Page(room);
        groups.Send(new(Key(),room,Key(),page.Input.Revision,"明天谁先过河？",page.Room.Detail!.Stamp));
        var ask=groups.PreviewRequest(new(room,Agents.Demo));
        var reply=new GroupRespond(Key(),room,ask.InputId,ask.Proof,ask.ConfirmCost);
        groups.Respond(reply);
        await wire.Group.Ready;
        Refresh();
        wire.Group.Resume.TrySetResult();
        await groups.Completion(reply.OperationId).WaitAsync(TimeSpan.FromSeconds(15));
        check(groups.Page(room).Items.Length==4 && Choice(clock,branch).BranchRevision==rev,
            "clock checkpoint never revises branch or invalidates group reply");
        Charge[] Charges(bool online)
        {
            using var db=new Store(p.Database);
            return db.Charges(online).OrderBy(c=>c.Id).ToArray();
        }
        var local=Charges(false);
        check(local.Length==2 && local.All(c=>c.State=="settled" && c.Day==DateOnly.FromDateTime(today.Date)) &&
            !Charges(true).Any(),"clock story date independent of both ledger dates");
        var pending=new Charge(Key(),new(2026,12,1),"{}","pending","synthetic");
        Writes.Run(p,db=>db.Charges(true).Add(pending).Entity.Id);
        engine.Ledger.Configure(Budget.Demo with {Daily=0,Monthly=0,BackgroundLimit=0});
        Refresh();
        clock.Stop();
        check(wire.Count==2 && Charges(true).Single()==pending && Charges(false).SequenceEqual(local) &&
            Choice(clock,branch).Story=="2040-02-29T06:08:00","clock advances at zero limits and never rewrites pending or settled charges");
    }
}
