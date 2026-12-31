using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;

internal static class LifeRaceChecks
{
    static Guid Key()=>Guid.NewGuid();
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(30);
    sealed class ManualTime : TimeProvider
    {
        long ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Interlocked.Read(ref ticks);
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,12,30,1,0,0,TimeSpan.Zero).AddTicks(GetTimestamp());
        public void Advance(int minutes)=>Interlocked.Add(ref ticks,TimeSpan.FromMinutes(minutes).Ticks);
    }
    sealed class Gate(Guid operation) : IDisposable
    {
        public readonly TaskCompletionSource Arrived=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly ManualResetEventSlim resume=new();
        public void Hold(string stage,Guid id)
        {
            if(stage!="received" || id!=operation)return;
            Arrived.TrySetResult();
            if(!resume.Wait(Limit))throw new TimeoutException("life race callback");
        }
        public void Release()=>resume.Set();
        public void Dispose()=>resume.Dispose();
    }

    // 约定由作者明确录入。三份邀请来自正式会话，聊天文本本身不创建约定，也不授予发言权限。
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var time=new ManualTime();
        var p=new Profile(Path.Combine(parent.Root,"life-race")){ClockTime=time};
        Store.Initialize(p);
        var examples=new Examples(p);
        var batch=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var branch=batch.BranchId!.Value;
        var first=batch.GroupId!.Value;
        var world=batch.WorldId!.Value;
        using var calls=new ModelCallExecutor(p,new MockCompletions(),()=>time.GetLocalNow());
        calls.Ledger.Configure(Budget.Demo with {Daily=20,Monthly=60,Reminder=10,BackgroundLimit=100});
        using var groups=new GroupChat(p,calls){Interval=TimeSpan.Zero};
        var chat=new PrivateChat(calls);
        var firstView=groups.Page(first).Room.Detail!;
        var actor=firstView.Members.Single(m=>m.Label=="沈清霜").Id;
        var user=firstView.Members.Single(m=>m.Mine).Id;
        var privateId=groups.OpenPrivate(new(Key(),first,actor,firstView.Stamp,"清霜"));
        var plan=groups.Plan(world,branch);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"玉佩","同路人",false);
        var second=groups.Open(new(Key(),Key(),world,branch,plan.Stamp,"桥头","搭船","文字",null,
            Pick(plan.Me),plan.Candidates.Where(c=>c.Kind=="existing").Select(Pick).ToArray()));
        Guid[] rooms=[privateId,first,second];
        var worlds=new Worlds(p);
        var fork=worlds.Apply(new(Key(),"branch",world,worlds.List().Single().Revision,"另一条路",Purpose:"life")).BranchId!.Value;
        var clock=new BranchClocks(p);
        clock.Start();
        var start=new ClockSettings("渡口","real","freeze","2030-05-01T06:00:00");
        clock.Apply(clock.Read().Command(branch,"select",start));
        Gate? pending=null;
        using var life=new LifeService(p,calls){OnStage=(stage,id)=>pending?.Hold(stage,id)};
        LifeView View()=>life.Read(branch,"author");
        life.Edit(new(branch,View().Stamp,"profile",actor,new(Focus:"水位上升")));
        T Read<T>(Func<Store,T> query)
        {
            using var db=new Store(p.Database){ClockTime=time};
            using var tx=db.ReadSnapshot();
            return query(db);
        }
        void Control(string value)=>Writes.Run(p,db=>
            db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control={value} WHERE Id={actor}"));
        bool Accept(LifeEventEdit input)
        {
            try {life.Event(input);return true;}
            catch(CatalogError){return false;}
        }
        async Task<bool> Confirm(Guid id)
        {
            try {await life.Confirm(new(id,true,true));return true;}
            catch(CatalogError){return false;}
        }
        void Input(Guid room,string text)
        {
            var current=groups.Page(room);
            groups.Send(new(Key(),room,Key(),current.Input.Revision,text,current.Room.Detail!.Stamp));
        }

        int completed=0;
        string[] places=["南门","城西","北渡"];
        foreach(var order in new[]{"012","021","102","120","201","210","takeover","revoke","switch","disable"})
        {
            var race=order.Length==3;
            int[] route=race?order.Select(c=>c-'0').ToArray():[0,1,2];
            var at=DateTime.ParseExact(View().Story,"yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture).AddMinutes(10);
            var date=at.ToString("yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture);
            string Offer(int index)=>$"清霜，{date} 一起去{places[index]}吗？";
            var turn=chat.Send(ChatChecks.Say(chat,privateId,Offer(0))).TurnId!.Value;
            await ChatChecks.Wait(calls,turn);
            Input(first,Offer(1));
            Input(second,Offer(2));
            var original=new[]{chat.Page(privateId).Items.Last(i=>i.Mine).Text,
                groups.Page(first).Items.Last(i=>i.Mine).Text,groups.Page(second).Items.Last(i=>i.Mine).Text};
            var snapshot=View();
            check(original.SequenceEqual(Enumerable.Range(0,3).Select(Offer)) &&
                rooms.All(id=>snapshot.Rooms.Single(r=>r.Id==id).Actors.Contains(actor)),
                "TP01 shared actor reached through private and two real groups "+order);
            var proposals=original.Select((text,n)=>new LifeEventEdit(branch,snapshot.Stamp,"author",
                new("plan",People:[actor,user],Story:date,Place:places[n],Text:text))).ToArray();
            var requests=rooms.Select(room=>life.Preview(new(branch,snapshot.Stamp,"speak",actor,room)).Id
                ??throw new Exception("expected life preview "+order)).ToArray();
            var before=Read(db=>db.ConversationScopes.Where(c=>c.BranchId==branch).OrderBy(c=>c.Id).ToArray());
            using var gate=new Gate(requests[route[0]]);
            pending=gate;
            var active=Task.Run(()=>Confirm(requests[route[0]]));
            await Task.WhenAny(active,gate.Arrived.Task).WaitAsync(Limit);
            if(active.IsCompleted)throw new Exception("missing model barrier "+order+" "+await active);
            Task<bool>[] remaining=[];
            try
            {
                remaining=route.Skip(1).Select(i=>Confirm(requests[i])).ToArray();
                var queued=Read(db=>db.Set<LifeJob>().Where(j=>requests.Contains(j.Id)).ToArray());
                check(queued.Length==3 && queued.Count(j=>j.State=="ready" && j.TaskId==null)==2 &&
                    queued.Single(j=>j.State=="running").Id==requests[route[0]],
                    "TP01 one received, two queued before interleaving "+order);
                switch(order)
                {
                    case "takeover":
                        Control("user");
                        Control("agent");
                        break;
                    case "revoke":
                        groups.Revoke(first);
                        break;
                    case "switch":
                        clock.Apply(clock.Read().Command(fork,"select",start));
                        clock.Apply(clock.Read().Command(branch,"select"));
                        break;
                    case "disable":
                        var page=groups.Page(second);
                        var target=page.Items.Last(i=>i.Mine);
                        var edit=new ChatRevision(Key(),second,new(target.Id,target.Version,page.Room.History,page.Room.Last));
                        groups.Revise(edit with {Confirmation=groups.Impact(edit).Confirmation});
                        break;
                }
                var wins=route.Select(i=>Accept(proposals[i])).ToArray();
                check(wins.SequenceEqual(new[]{race,false,false}) &&
                    (!race || !Accept(proposals[route[1]] with {Stamp=View().Stamp})),
                    "TP01 stale offers rejected, occupied slot also blocks fresh conflict "+order);
            }
            finally {gate.Release();}
            var answers=await Task.WhenAll(remaining.Prepend(active)).WaitAsync(Limit);
            pending=null;
            check(answers.All(accepted=>!accepted) && Read(db=>{
                var jobs=db.Set<LifeJob>().Where(j=>requests.Contains(j.Id)).ToArray();
                var submitted=db.ModelCalls.Single(c=>requests.Contains(c.OperationId));
                return jobs.All(j=>j.State is "stale" or "failed") && jobs.Count(j=>j.TaskId!=null)==1 &&
                    submitted.OperationId==requests[route[0]] && submitted.Stage=="finished" && submitted.ResultState=="stale" &&
                    db.Charges(false).Find(submitted.ChargeId) is {State:"settled",Tokens:not null} &&
                    !db.Charges(true).Any() && !db.Set<LifeDelivery>().Any() &&
                    db.ConversationScopes.Where(c=>c.BranchId==branch).OrderBy(c=>c.Id).ToArray().SequenceEqual(before);
            }),"TP01 late delivery refused, one simulated charge retained, queued work never dispatched "+order);
            check(Read(db=>db.Set<LifeOccurrence>().Count()==completed+(race?1:0) &&
                db.Set<LifeExperience>().Count(k=>k.Learned!=null)==completed*2),
                "TP01 offers never become experiences by themselves "+order);
            if(!race)continue;
            var chosen=View().Events.Items.Single(i=>i.State=="planned");
            check(chosen.Place==places[route[0]] && chosen.Text==original[route[0]],
                "TP01 only first authorized source retained "+order);
            time.Advance(11);
            life.Edit(new(branch,View().Stamp,"check"));
            var due=View();
            var card=due.Events.Items.Single(i=>i.Id==chosen.Id);
            var decisions=new[]{"summary","enter"}.Select(action=>new LifeEventEdit(branch,due.Stamp,"me",
                new(action,Id:card.Id,Revision:card.Revision))).ToArray();
            var settled=await Task.WhenAll(decisions.Select(command=>Task.Run(()=>Accept(command))));
            check(card.State=="due" && settled.Count(won=>won)==1 && !decisions.Any(Accept),
                "TP01 summary and immersive contend for one appointment "+order);
            if(settled[1])
            {
                var current=View();
                var row=current.Events.Items.Single(i=>i.Id==card.Id);
                life.Event(new(branch,current.Stamp,"me",new("finish",Id:row.Id,Revision:row.Revision)));
            }
            completed++;
            check(Read(db=>db.Set<LifeOccurrence>().Count(e=>e.State=="occurred")==completed &&
                db.Set<LifeExperience>().Count(k=>k.EventId==card.Id && k.ActorId==actor && k.Learned!=null)==1 &&
                db.Set<LifeExperience>().Count(k=>k.EventId==card.Id && k.Learned!=null)==2 &&
                db.Set<LifeJob>().Count(j=>j.Source==card.Id && j.Kind=="appointment")==1),
                "TP01 one settlement, one knowledge row per participant "+order);
            time.Advance(70);
        }
        check(completed==6 && Read(db=>db.ModelCalls.Count()==20 && db.Charges(false).Count(c=>c.State=="settled")==20 &&
            db.Set<LifeDelivery>().Count()==0 && db.ChatMessages.Count()==20 && db.GroupPosts.Count()==20 &&
            db.Set<LifeExperience>().Count()==12 && !db.Database.SqlQueryRaw<string>(
                "SELECT [table] AS Value FROM pragma_foreign_key_check").Any()),
            "TP01 six schedules, ten foreground replies, ten stale candidates, no double bill or knowledge");
        clock.Stop();
    }
}
