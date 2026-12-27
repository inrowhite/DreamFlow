using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.Json;
using SkiaSharp;

static class ChatIntegrityChecks
{
    static Guid Key()=>Guid.NewGuid();

    static Profile Old(Profile parent,string name,int version)
    {
        var p=new Profile(Path.Combine(parent.Root,name));
        foreach(var dir in new[]{"Temp","Resources","Database","Backups"})Directory.CreateDirectory(Path.Combine(p.Root,dir));
        using var db=new Store(p.Database);
        db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().ElementAt(version-1));
        return p;
    }
    static string Snapshot(Profile p,int version)
    {
        using var db=new Store(p.Database);
        if(db.Database.GetAppliedMigrations().Count()!=version)throw new Exception("unexpected schema");
        var meta=db.Settings.Find("probe")?.Value;
        if(version==12)return meta!;
        return JsonSerializer.Serialize(new {
            meta, rooms=db.ChatThreads.ToArray(), inputs=db.ChatInputs.ToArray(), states=db.ChatStates.ToArray(),
            lines=db.ChatMessages.OrderBy(m=>m.Sequence).ToArray(), versions=db.ChatVersions.OrderBy(v=>v.MessageId).ToArray(),
            turns=db.ChatTurns.ToArray(), ops=db.ChatOperations.OrderBy(o=>o.Id).ToArray(), calls=db.ModelCalls.ToArray(),
            simulated=db.Charges(false).ToArray(),real=db.Charges(true).ToArray(),assets=db.Assets.ToArray()
        });
    }
    static void FailUpgrade(Profile p,int version,string conflict,Action<bool,string> check)
    {
        var before=Snapshot(p,version);
        var stages=new List<string>();
        try {Store.Initialize(p,stages.Add);throw new Exception("migration unexpectedly succeeded");}
        catch(SqliteException ex) when(ex.Message.Contains(conflict,StringComparison.OrdinalIgnoreCase))
        {
            check(stages.Contains("verify") && !stages.Contains("migration") && !stages.Contains("switch"),
                $"v{version+1} rejected by SQLite within candidate migration SQL: "+conflict);
        }
        var backup=Directory.GetDirectories(Path.Combine(p.Root,"Backups")).Single();
        Backup.Verify(backup);
        check(Snapshot(p,version)==before && Snapshot(new Profile(backup),version)==before,
            $"failed v{version+1} upgrade leaves both original and verified backup unchanged");
    }

    internal static async Task Upgrade(Profile parent,Action<bool,string> check)
    {
        var old=Old(parent,"v12-sql",12);
        Writes.Run(old,db=>{
            Workspace.Write(db,"probe","preserved");
            return db.Database.ExecuteSqlRaw("CREATE INDEX IX_PrivatePair ON Settings(Value)");
        });
        FailUpgrade(old,12,"IX_PrivatePair",check);
        using(var verify=new Store(old.Database))
            check(verify.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM sqlite_schema WHERE name='ChatThreads'").Single()==0,
                "failed v13 never exposed partial chat tables");
        var p=Old(parent,"v13-chat",13);
        using var image=new SKBitmap(10,10);
        image.Erase(SKColors.Purple);
        using var encoded=image.Encode(SKEncodedImageFormat.Png,100);
        var art=await new Images(p).Import(new MemoryStream(encoded.ToArray()));
        var people=new People(p);
        var person=people.Apply(new(Key(),Guid.Empty,"prototype",Name:"合成人物",Outfit:new("冬","",art.Id,art.Id,[])));
        Guid room;
        using(var engine=new ModelCallExecutor(p,new MockCompletions()))
        {
            var chat=new PrivateChat(engine);
            room=chat.Open(new(Key(),people.Read().Revision,person,"旅人",true));
            var turn=chat.Send(ChatChecks.Say(chat,room,"你好"));
            await ChatChecks.Wait(engine,turn.TurnId!.Value);
            chat.Edit(new(Key(),room,1,"未发文字",3));
            chat.Position(new(room,1,false));
        }
        Writes.Run(p,db=>{
            var origin=db.Charges(false).Single().Details;
            var key=Key();
            var fixture=origin with {Origin=null,Quote=origin.Quote with {Request=origin.Quote.Request with {Id=key}}};
            db.Charges(true).Add(new Charge(key,new DateOnly(2026,12,24),JsonSerializer.Serialize(fixture),"pending","结果不明"));
            return db.Database.ExecuteSqlRaw("CREATE TRIGGER Chat14_Source BEFORE INSERT ON Settings BEGIN SELECT 1; END");
        });
        FailUpgrade(p,13,"Chat14_Source",check);
        Writes.Run(p,db=>db.Database.ExecuteSqlRaw("DROP TRIGGER Chat14_Source"));
        var before=Snapshot(p,13);
        Store.Initialize(p);
        using var local=new ModelCallExecutor(p,new MockCompletions());
        var page=new PrivateChat(local).Page(room);
        check(Snapshot(p,16)==before && page is {Items.Length:2,Input.Text:"未发文字",Input.Caret:3,Input.Anchor:1} &&
            page.Items[1].Avatar==art.Id && (await new Images(p).Read(art.Id,false)).Bytes.SequenceEqual(encoded.ToArray()),
            "populated v13 upgrade keeps transcript, draft, cursor, read mark, resources, operations and both ledgers");
        Backup.Verify(Backup.Create(p));

        var prior=Old(parent,"v14-populated",14);
        using(var sim=new ModelCallExecutor(prior,new MockCompletions()))
        {
            var chat=new PrivateChat(sim);
            var previous=ChatChecks.Create(prior,chat);
            await ChatChecks.Wait(sim,chat.Send(ChatChecks.Say(chat,previous,"原有记录")).TurnId!.Value);
            chat.Edit(new(Key(),previous,1,"第十四版草稿",3));
            Writes.Run(prior,db=>db.Database.ExecuteSqlRaw("CREATE TRIGGER Chat15_Source BEFORE INSERT ON Settings BEGIN SELECT 1; END"));
            FailUpgrade(prior,14,"Chat15_Source",check);
            Writes.Run(prior,db=>db.Database.ExecuteSqlRaw("DROP TRIGGER Chat15_Source"));
            var snapshot=Snapshot(prior,14);
            Store.Initialize(prior);
            check(Snapshot(prior,16)==snapshot && chat.Page(previous) is {Items.Length:2,Input.Text:"第十四版草稿"},
                "v14 to v16 preserves both sides, draft, operations, calls and charges");
            Backup.Verify(Backup.Create(prior));
        }

        var fifteen=Old(parent,"v15-history",15);
        using(var demo=new ModelCallExecutor(fifteen,new MockCompletions()))
        {
            var chat=new PrivateChat(demo);
            var id15=ChatChecks.Create(fifteen,chat);
            await ChatChecks.Wait(demo,chat.Send(ChatChecks.Say(chat,id15,"第十五版")).TurnId!.Value);
            chat.Position(new(id15,1,false));
            chat.Edit(new(Key(),id15,0,"在线草稿",3,"online"));
            Writes.Run(fifteen,db=>db.Database.ExecuteSqlRaw("CREATE TABLE ChatChanges(Id TEXT)"));
            FailUpgrade(fifteen,15,"ChatChanges",check);
            Writes.Run(fifteen,db=>db.Database.ExecuteSqlRaw("DROP TABLE ChatChanges"));
            var saved=Snapshot(fifteen,15);
            Store.Initialize(fifteen);
            check(Snapshot(fifteen,16)==saved && chat.Page(id15) is {Input.Anchor:1,OnlineInput.Text:"在线草稿",Items.Length:2},
                "v15 history, read position, separate online draft and ledger survive retry");
        }
        var orphan=Old(parent,"v15-orphan",15);
        using(var demo=new ModelCallExecutor(orphan,new MockCompletions()))
        {
            var chat=new PrivateChat(demo);
            var room15=ChatChecks.Create(orphan,chat);
            await ChatChecks.Wait(demo,chat.Send(ChatChecks.Say(chat,room15,"来源异常")).TurnId!.Value);
            Writes.Run(orphan,db=>db.Database.ExecuteSqlRaw("UPDATE ModelCalls SET ResultState='stale'"));
            FailUpgrade(orphan,15,"invalid_chat_source",check);
        }
        var bad=Old(parent,"v13-anomaly",13);
        using var simulated=new ModelCallExecutor(bad,new MockCompletions());
        var broken=new PrivateChat(simulated);
        var id=ChatChecks.Create(bad,broken);
        var command=ChatChecks.Say(broken,id,"原文");
        await ChatChecks.Wait(simulated,broken.Send(command).TurnId!.Value);
        Writes.Run(bad,db=>db.Database.ExecuteSqlInterpolated(
            $"INSERT INTO ChatVersions VALUES ({command.MessageId},2,'异常追加','原称呼',NULL,NULL,NULL)"));
        FailUpgrade(bad,13,"invalid_chat_history",check);
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"chat-boundaries"));
        Store.Initialize(p);
        using var engine=new ModelCallExecutor(p,new MockCompletions());
        var chat=new PrivateChat(engine);
        var room=ChatChecks.Create(p,chat);
        var roster=new People(p).Read();
        var card=roster.Cards.Single(c=>c.WorldId.HasValue);
        var other=chat.Open(new(Key(),roster.Revision,card.Id,"旅人",WorldId:card.WorldId,Independent:true));
        var command=ChatChecks.Say(chat,room,"测试");
        var receipt=chat.Send(command);
        var turn=receipt.TurnId!.Value;
        await ChatChecks.Wait(engine,turn);
        using var db=new Store(p.Database);
        var t=db.ChatThreads.Find(room)!;
        var actor=t.ActorId;
        var result=db.ModelCalls.Single(x=>x.OperationId==turn);
        var created=engine.Submit(ExecutorChecks.Preview(engine,"test",purpose:CallPurpose.SampleDraft,draft:Key()),true,_=>true);
        await created.Finished;
        var studio=new CreationStudio(engine,engine);
        var draft=studio.Write(CreationChecks.New());
        var creation=studio.Start(new(studio.Preview(CreationChecks.Input(draft)).Id,true,true));
        await creation.Finished;
        void Reject(FormattableString sql,string label)
        {
            using var connection=new Store(p.Database);
            using var tx=connection.Database.BeginTransaction();
            try {connection.Database.ExecuteSqlInterpolated(sql);throw new Exception("accepted "+label);}
            catch(SqliteException error) when(error.SqliteErrorCode==19){check(true,"v14 rejected "+label);}
        }
        void Message(Guid target,Guid sender,Guid? source,string label)=>
            Reject($"INSERT INTO ChatMessages VALUES ({Key()},{target},3,{sender},{DateTimeOffset.UtcNow},{source},NULL,0,'demo')",label);
        Message(room,actor,null,"actor without result");
        Message(room,actor,Key(),"nonexistent result");
        Message(room,t.UserId,created.ResultId,"user with result");
        Message(room,actor,created.ResultId,"sample draft result in chat");
        Message(room,actor,creation.ResultId,"character creation candidate in chat");
        Message(other,db.ChatThreads.Find(other)!.ActorId,result.ResultId,"another conversation result");
        Reject($"UPDATE ModelCalls SET ResultId={Key()} WHERE Id={result.Id}","retarget linked result");
        Reject($"INSERT OR REPLACE INTO ModelCalls SELECT * FROM ModelCalls WHERE Id={result.Id}","replace bound call");
        Reject($"UPDATE ChatTurns SET TaskId={created.TaskId} WHERE Id={turn}","rebind linked task");
        foreach(int number in new[]{0,-1,2})
            Reject($"INSERT INTO ChatVersions VALUES ({command.MessageId},{number},'伪造','伪造',NULL,NULL,NULL)","version "+number);
        Reject($"INSERT OR REPLACE INTO ChatVersions VALUES ({command.MessageId},1,'伪造','伪造',NULL,NULL,NULL)","replace initial version");
        Reject($"INSERT INTO ChatStates VALUES ({t.UserId},-1)","negative epoch");
        Reject($"UPDATE ChatStates SET Epoch=-1 WHERE InstanceId={actor}","decreasing epoch");
        void NewTurn(long sequence,long history,Guid? task,string label)=>
            Reject($"INSERT INTO ChatTurns VALUES ({Key()},{room},2,{command.MessageId},1,{sequence},{history},'dep','waiting',{task},'demo')",label);
        Reject($"INSERT OR REPLACE INTO ChatTurns SELECT Id,ConversationId,Number,MessageId,Attempt,Sequence,History,Dependencies,'waiting',NULL,Mode FROM ChatTurns WHERE Id={turn}","replace committed turn");
        NewTurn(1,0,created.TaskId,"task supplied on insert");
        NewTurn(-1,0,null,"negative turn sequence");
        NewTurn(1,-1,null,"negative turn history");
        NewTurn(2,0,null,"wrong trigger sequence");
        check(chat.Page(room).Items.First().Text=="测试" && chat.Page(room).Room.History==0,
            "illegal revisions never visible");

        // 使用尚未采用的真实候选。另一会话同样在等第 2 条，唯一键和序号都不会误挡反例。
        var suspended=new PrivateChat(engine){Checkpoint=(point,_)=>{
            if(point=="before-chat")throw new IOException();
        }};
        var third=chat.Open(new(Key(),new People(p).Read().Revision,card.Id,"行人",WorldId:card.WorldId,Independent:true));
        async Task<ModelCall> Pending(Guid id)
        {
            var input=suspended.Send(ChatChecks.Say(suspended,id,"测试"));
            using var lookup=new Store(p.Database);
            var task=lookup.ChatTurns.Find(input.TurnId!.Value)!.TaskId!.Value;
            await engine.Completion(task).WaitAsync(TimeSpan.FromSeconds(12));
            return lookup.ModelCalls.Single(c=>c.Id==task && c.ResultState=="candidate");
        }
        var candidate=await Pending(other);
        await Pending(third);
        var wrong=db.ChatThreads.Find(third)!.ActorId;
        Reject($"INSERT INTO ChatMessages VALUES ({Key()},{third},2,{wrong},{DateTimeOffset.UtcNow},{candidate.ResultId},NULL,0,'demo')",
            "unused valid private candidate from other waiting conversation");
        chat.Recover();
        check(chat.Page(other).Items.Length==2 && chat.Page(third).Items.Length==2,"only actual owner can commit each candidate");

        using var writing=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        var journal=new DraftJournal(p,chat:room){BeforeWrite=()=>{
            writing.Set();
            if(!release.Wait(TimeSpan.FromSeconds(10)))throw new IOException();
        }};
        journal.Queue(JsonSerializer.Serialize(new {text="旧"}));
        if(!writing.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();
        journal.Queue(JsonSerializer.Serialize(new {text="最后一版"}));
        check(!journal.Flush(TimeSpan.Zero),"journal timeout does not permit browser replacement");
        release.Set();
        check(journal.Flush(TimeSpan.FromSeconds(10)) && DraftJournal.ChatCopies(p,room).Single().Texts["text"]=="最后一版",
            "journal retry after timeout saves latest queued text");

        var failure=ChatChecks.Say(chat,room,"预留中断");
        var before=db.Charges(false).Count();
        check(chat.Status(failure).State=="unknown" && chat.Status(failure).State=="unknown" &&
            !db.ChatOperations.Any(o=>o.Id==failure.OperationId),"status lookup never executes an absent operation");
        db.Database.ExecuteSqlRaw("CREATE TRIGGER InjectReserve BEFORE INSERT ON ModelCalls BEGIN SELECT RAISE(ABORT,'reserve fault'); END");
        try{chat.Send(failure);throw new Exception("expected reserve fault");}
        catch(DbUpdateException e) when(e.InnerException is SqliteException {SqliteErrorCode:19}){}
        db.Database.ExecuteSqlRaw("DROP TRIGGER InjectReserve");
        var status=chat.Status(failure);
        check(status is {State:"committed",TurnId:not null} && chat.Status(failure)==status &&
            chat.Status(failure with {Text="changed"}).State=="rejected" &&
            chat.Page(room).Progress is {State:"failed"} && chat.Send(failure).TurnId==status.TurnId &&
            db.ChatMessages.Count(m=>m.Id==failure.MessageId)==1 && !db.ModelCalls.Any(c=>c.OperationId==status.TurnId)
            && db.Charges(false).Count()==before,"input committed before SQLite reserve failure, no waiting, duplicate input, task or charge");

        var stop=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume=new ManualResetEventSlim();
        var paused=new PrivateChat(engine){Checkpoint=(stage,id)=>{
            if(stage!="input")return;
            stop.SetResult(id);
            if(!resume.Wait(TimeSpan.FromSeconds(12)))throw new TimeoutException();
        }};
        var input=ChatChecks.Say(paused,room,"任务前停止");
        var send=Task.Run(()=>paused.Send(input));
        var trigger=await stop.Task.WaitAsync(TimeSpan.FromSeconds(10));
        bool won=paused.Stop(new(room,trigger));
        resume.Set();
        await send;
        check(won && !paused.Stop(new(room,trigger)) && db.ChatTurns.Find(trigger) is {State:"stopped",TaskId:null} &&
            !db.ModelCalls.Any(c=>c.OperationId==trigger) && db.Charges(false).Count()==before,
            "stop before reserve returns success once, no task, dispatch or fee");
        try { paused.Stop(new(other,trigger));throw new Exception("cross stop"); }
        catch(CatalogError){check(true,"other thread cannot stop this turn");}
    }
}
