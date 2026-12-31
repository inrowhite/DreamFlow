using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

internal static class LifeChatChecks
{
    static Guid Key()=>Guid.NewGuid();
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(18);

    // 仅在内存应答处等候。正在交错的命令仍走真实业务入口与各自的 SQLite 事务。
    sealed class Wire : ICompletions
    {
        public readonly ConcurrentQueue<CompletionRequest> Calls=new();
        ExecutorChecks.Step? gate;
        public ExecutorChecks.Step Hold()=>gate=new();
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            if(request.Target!=Agents.Demo)throw new InvalidOperationException("unexpected transport");
            Calls.Enqueue(request);
            if(Interlocked.Exchange(ref gate,null) is {} wait)
            {
                wait.Started.TrySetResult();
                await wait.Resume.Task.WaitAsync(Limit,token);
            }
            await foreach(var part in new MockCompletions().Read(request,token))yield return part;
        }
    }

    static T Read<T>(Profile p,Func<Store,T> query)
    {
        using var db=new Store(p.Database);
        using var snapshot=db.ReadSnapshot();
        return query(db);
    }

    static void Deny(Profile p,Action<Store> change,Action<bool,string> check,string reason)
    {
        try
        {
            Writes.Run(p,db=>{change(db);return true;});
            throw new Exception("accepted "+reason);
        }
        catch(CatalogError){ }
        catch(SqliteException e) when(e.SqliteErrorCode==19 ||
            e.SqliteErrorCode==1 && e.Message.Contains("verify_life_delivery",StringComparison.Ordinal)){ }
        catch(DbUpdateException e) when(e.InnerException is SqliteException {SqliteErrorCode:19}){ }
        check(true,"life delivery rejected "+reason);
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"life-chat"));
        Store.Initialize(p);
        var examples=new Examples(p);
        var batch=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var branch=batch.BranchId!.Value;
        var first=batch.GroupId!.Value;
        var wire=new Wire();
        using var engine=new ModelCallExecutor(p,wire);
        engine.Ledger.Configure(Budget.Demo with {BackgroundLimit=100,Daily=20,Monthly=60,Reminder=10});
        using var groups=new GroupChat(p,engine){Interval=TimeSpan.Zero};
        var chat=new PrivateChat(engine);
        var detail=groups.Page(first).Room.Detail!;
        var actor=detail.Members.Single(m=>m.Label=="沈清霜").Id;
        var person=groups.OpenPrivate(new(Key(),first,actor,detail.Stamp,"小霜"));
        var plan=groups.Plan(batch.WorldId!.Value,branch);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"玉佩","作者私密动机",false);
        var second=groups.Open(new(Key(),Key(),plan.WorldId,branch,plan.Stamp,"共渡","探水","文字",null,
            Pick(plan.Me),plan.Candidates.Where(c=>c.Kind=="existing").Select(Pick).ToArray()));
        var clock=new BranchClocks(p);
        clock.Start();
        LifeRoom[] Rooms()=>Read(p,db=>LifeChat.Rooms(db,branch));
        LifeRoom Room(Guid room)=>Rooms().Single(r=>r.Id==room);
        LifeDelivery[] Sent()=>Read(p,db=>db.Set<LifeDelivery>().OrderBy(d=>d.RoomId).ThenBy(d=>d.Ordinal).ToArray());
        check(Rooms().Length==0,"life no channel before explicit selection");
        clock.Apply(clock.Read().Command(branch,"select",new("渡口","frozen","advance","2040-01-01T06:00:00")));
        using var life=new LifeService(p,engine);
        LifeView View()=>life.Read(branch,"author");
        void ProfileFor(Guid id,int sharing=1,Target? target=null)=>
            life.Edit(new(branch,View().Stamp,"profile",id,new(Focus:"等雨",Sharing:sharing,Model:target)));
        async Task Speak(Guid room,Guid id)
        {
            var preview=life.Preview(new(branch,View().Stamp,"speak",id,room));
            if(preview.Id==null)throw new Exception("expected life speaking preview");
            await life.Confirm(new(preview.Id.Value,true,true)).WaitAsync(Limit);
        }
        check(View().Rooms.Length==3 && View().Rooms.All(r=>r.Actors.Contains(actor)) &&
            life.Read(branch).Rooms.Length==0,"life author sees eligible private and two groups, user sees no routing data");
        var prior=Room(person).Stamp;
        chat.Display(new(person,new(Muted:true)));
        check(!Rooms().Any(r=>r.Id==person) && Room(first).Actors.Contains(actor),"life muted private does not silence groups");
        chat.Display(new(person,new()));
        check(prior!=Room(person).Stamp,"life mute round trip invalidates old private candidate");
        prior=Room(first).Stamp;
        groups.Display(new(first,new(Muted:true)));
        check(!Rooms().Any(r=>r.Id==first) && Room(second).Actors.Contains(actor),"life muted group only limits its own proactive speech");
        groups.Display(new(first,new()));
        check(prior!=Room(first).Stamp,"life mute round trip invalidates old group candidate");
        var options=groups.Options(second).Form;
        groups.Change(options with {OperationId=Key(),Members=options.Members.Select(m=>m.Source==actor?m with {Solo=true}:m).ToArray()});
        check(Read(p,db=>LifeChat.RequiresSolo(db,second,actor) && !LifeChat.RequiresSolo(db,first,actor)),
            "life solo restriction follows current group membership revision");
        ProfileFor(actor,target:Agents.Demo);
        check(Read(p,db=>LifeChat.RequiresSolo(db,first,actor) && LifeChat.RequiresSolo(db,person,actor)),
            "life dedicated actor never shares even when assigned same model");
        ProfileFor(actor);
        var before=Room(person).Stamp;
        chat.Revoke(person);
        check(before!=Room(person).Stamp,"life private revoke changes stamp");
        before=Room(second).Stamp;
        groups.Revoke(second);
        check(before!=Room(second).Stamp,"life group revoke changes stamp");
        void Control(string value)=>Writes.Run(p,db=>
            db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control={value} WHERE Id={actor}"));
        before=Room(first).Stamp;
        Control("user");
        check(Rooms().All(r=>!r.Actors.Contains(actor)) &&
            Read(p,db=>LifeChat.Listeners(db,first).Contains(actor) && LifeChat.Listeners(db,second).Contains(actor)),
            "life controlled actor stops speaking but remains in both audiences");
        Control("agent");
        check(before!=Room(first).Stamp,"life takeover and release cannot revive prior stamp");
        var fake=Key();
        void Forge(Store db,Guid sender,Guid? result)
        {
            db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO ChatMessages VALUES({fake},{person},1,{sender},{DateTimeOffset.UtcNow},{result},1,0,'demo');
                INSERT INTO ChatVersions VALUES({fake},1,'伪造','名称',NULL,NULL,NULL)
                """);
        }
        Deny(p,db=>Forge(db,actor,Key()),check,"private actor without model or life receipt");
        Deny(p,db=>Forge(db,plan.Me.Source!.Value,null),check,"user message cannot masquerade as proactive history");
        Deny(p,db=>{
            var op=Key();
            db.GroupOperations.Add(new(op,"send","forged",first,fake));
            db.SaveChanges();
            db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO GroupPosts VALUES({fake},{first},1,{actor},{op},{DateTimeOffset.UtcNow})
                """);
        },check,"group actor without delivery");
        check(wire.Calls.IsEmpty && Sent().Length==0,"life channel previews and forged writes do not invoke models");

        await Speak(person,actor);
        var message=chat.Page(person).Items.Single();
        var receipt=Sent().Single();
        check(receipt.PrivateId==message.Id && receipt.Id==message.Id && receipt.ActorId==actor &&
            receipt.StoryTicks==new DateTime(2040,1,1,6,0,0).Ticks &&
            message is {Life:true,Mine:false,Mode:"demo",Sequence:1} && chat.Page(person).Room.Unread==1 &&
            Read(p,db=>!db.ChatTurns.Any() && db.ModelCalls.Single().ResultState=="applied"),
            "life first private actor message has immutable source, unread and no invented user question");
        check(chat.Record(person,message.Id) is {Trigger:null,Problem:not null},"life private has no regeneration trigger");
        Deny(p,db=>db.Database.ExecuteSqlRaw("UPDATE LifeDeliveries SET StoryTicks=0"),check,"receipt editing");
        Deny(p,db=>db.Database.ExecuteSqlRaw("DELETE FROM LifeDeliveries"),check,"receipt deletion");
        Deny(p,db=>db.Database.ExecuteSqlRaw("INSERT OR REPLACE INTO LifeDeliveries SELECT * FROM LifeDeliveries"),check,"receipt replacement");
        Deny(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE ChatMessages SET StoryTime=0 WHERE Id={receipt.Id}"),check,"private story time rewrite");
        var forged=Room(second).Stamp;
        Deny(p,db=>LifeChat.Deliver(db,branch,second,actor,forged,receipt.OperationId,receipt.TaskId,
            1,"伪造",receipt.Day,receipt.StoryTicks,"{}"),check,"private receipt reused across channels");

        var gate=wire.Hold();
        var turn=chat.Send(ChatChecks.Say(chat,person,"你好")).TurnId!.Value;
        await gate.Ready;
        check(Rooms().All(r=>!r.Actors.Contains(actor)) &&
            !wire.Calls.Last().Messages.Any(m=>m.Content.Contains(message.Text,StringComparison.Ordinal)),
            "life foreground private excludes both groups, demo request omits proactive text");
        gate.Resume.TrySetResult();
        await ChatChecks.Wait(engine,turn);
        check(chat.Page(person).Items is [{Life:true},{Mine:true},{Mine:false,Life:false}],
            "life original private flow still appends contiguous question and answer");
        var other=detail.Members.First(m=>!m.Mine && m.Id!=actor).Id;
        ProfileFor(other,2);
        await Speak(first,other);
        var delivered=Sent().Where(d=>d.RoomId==first).ToArray();
        var rows=groups.Page(first);
        check(delivered is [{Ordinal:1,Group:true},{Ordinal:2,Group:true}] &&
            delivered[0].TaskId==delivered[1].TaskId && delivered[0].OperationId==delivered[1].OperationId &&
            rows.Items is [{Life:true,Mine:false,Channel:"demo",Sequence:1},{Life:true,Mine:false,Channel:"demo",Sequence:2}] &&
            rows.Room.Unread==2 && groups.Record(first,rows.Items[0].Id) is {Trigger:null,Problem:not null} &&
            Read(p,db=>!db.GroupRounds.Any() && db.Charges(false).Count()==3),
            "life two group deliveries use one model request, one receipt per line, no invitation or fake input");
        groups.Send(new(Key(),first,Key(),rows.Input.Revision,"谢谢",rows.Room.Detail!.Stamp));
        var ask=groups.PreviewRequest(new(first,Agents.Demo,History:true));
        check(ask.Sequences.Length==0,"life proactive group lines excluded from model history");
        var request=new GroupRespond(Key(),first,ask.InputId,ask.Proof,ask.ConfirmCost);
        gate=wire.Hold();
        groups.Respond(request);
        await gate.Ready;
        check(Rooms().All(r=>!r.Actors.Contains(actor)),"life foreground group excludes shared private and second group");
        gate.Resume.TrySetResult();
        await groups.Completion(request.OperationId).WaitAsync(Limit);
        check(groups.Page(first).Items is [{Life:true},{Life:true},{Mine:true},{Mine:false,Life:false}],
            "life ordinary group post and invitation retain sequential delivery");
        var page=chat.Page(person);
        var remove=new ChatRevision(Key(),person,new(message.Id,1,page.Room.History,page.Room.Last));
        chat.Revise(remove with {Confirmation=chat.Impact(remove).Confirmation});
        rows=groups.Page(first);
        remove=new(Key(),first,new(rows.Items[0].Id,1,rows.Room.History,rows.Room.Last));
        groups.Revise(remove with {Confirmation=groups.Impact(remove).Confirmation});
        check(chat.Page(person).Items.Length==2 && groups.Page(first).Items.Length==3 && Sent().Length==3,
            "life disable preserves immutable delivery count and later foreground history");

        var pending=detail.Members.Single(m=>!m.Mine && m.Id!=actor && m.Id!=other).Id;
        ProfileFor(pending);
        gate=wire.Hold();
        var late=Speak(second,pending);
        await gate.Ready;
        groups.Revoke(second);
        gate.Resume.TrySetResult();
        try {await late;} catch(CatalogError){ }
        check(Sent().Length==3 && groups.Page(second).Items.Length==0 && wire.Calls.Count==5 &&
            Read(p,db=>db.Charges(false).Count(c=>c.State=="settled")==5 && !db.Charges(true).Any() &&
                !db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").Any()),
            "life late group after revoke is discarded, model usage settles once, online ledger untouched");
        clock.Stop();
        Backup.Verify(Backup.Create(p));
        check(true,"life backup includes messages, tasks and original receipts");
    }
}
