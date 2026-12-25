using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using System.Text.Json;

static class ChatChecks
{
    static Guid Key()=>Guid.NewGuid();
    internal static Guid Create(Profile p,PrivateChat chat)
    {
        var people=new People(p);
        var id=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"魔教圣女",Text:"隐秘身份"));
        return chat.Open(new(Key(),people.Read().Revision,id,"药商"));
    }
    internal static ChatSend Say(PrivateChat chat,Guid id,string text)=>
        new(Key(),id,Key(),chat.Page(id).Input.Revision,text);
    internal static async Task Wait(ModelCallExecutor engine,Guid id)
    {
        using var lookup=new Store(engine.Profile.Database);
        var taskId=lookup.ChatTurns.Find(id)!.TaskId??throw new Exception("task missing");
        await engine.Completion(taskId).WaitAsync(TimeSpan.FromSeconds(12));
        using var db=new Store(engine.Profile.Database);
        if(db.ChatTurns.Find(id)!.State=="waiting" || db.ModelCalls.Find(taskId)!.Stage!="finished")
            throw new Exception("business callback did not finish");
    }
    static void Reject(Action action,Action<bool,string> check,string name)
    {
        try {action();throw new Exception(name);}
        catch(CatalogError){check(true,name);}
        catch(SqliteException ex) when(ex.SqliteErrorCode==19){check(true,name);}
    }
    internal static void Upgrade(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"chat-upgrade"));
        foreach(var dir in new[]{"Temp","Resources","Database","Backups"}) Directory.CreateDirectory(Path.Combine(p.Root,dir));
        using(var db=new Store(p.Database)) db.GetService<IMigrator>().Migrate("20261223000012_Creation");
        using var image=new SKBitmap(8,8);
        image.Erase(SKColors.DarkBlue);
        using var bytes=image.Encode(SKEncodedImageFormat.Png,100);
        var asset=new Images(p).Import(new MemoryStream(bytes.ToArray())).GetAwaiter().GetResult();
        var people=new People(p);
        var proto=people.Apply(new(Key(),Guid.Empty,"prototype",Name:"保留人物",Outfit:new("测试","",asset.Id,null,[])));
        var world=Writes.Run(p,db=>Worlds.EnsureDefault(db,"life"));
        var provider=ExecutorChecks.Provider(p,"test");
        var draft=new CreationDraft(Key(),Key(),"person",null,null,JsonSerializer.Serialize(new Manuscript("旧手稿","文字")),asset.Id,null);
        var ledger=new Charge(Key(),new DateOnly(2026,12,24),"{}","pending","结果不明");
        var scope=Key();
        Writes.Run(p,db=>{
            db.CreationDrafts.Add(draft);
            db.Charges(true).Add(ledger);
            db.Messages.Add(new(scope.ToString(),1,"legacy","旧记录"));
            db.ConversationScopes.Add(new(scope,world.BranchId!.Value,1));
            db.ConversationMembers.Add(new(Key(),scope,world.BranchId.Value,db.Instances.Single().Id,null));
            return true;
        });
        foreach(string point in new[]{"migration","switch","ok"})
        {
            try {Store.Initialize(p,s=>{if(s==point) throw new OperationCanceledException();});}
            catch(OperationCanceledException) when(point!="ok") {}
            using var db=new Store(p.Database);
            check(db.Database.GetAppliedMigrations().Count()==(point=="ok"?15:12) &&
                db.CharacterCards.Single().Id==proto && db.Worlds.Single().Id==world.WorldId &&
                db.Providers.Single().Id==provider.Provider && db.CreationDrafts.Single()==draft &&
                db.Charges(true).Single()==ledger && db.Messages.Single().Text=="旧记录" &&
                db.ConversationMembers.Single().ConversationId==scope && db.ConversationScopes.Single().LastSequence==1 &&
                new Images(p).Read(asset.Id,false).GetAwaiter().GetResult().Bytes.SequenceEqual(bytes.ToArray()) &&
                (point!="ok" || !db.ChatThreads.Any()),"v12 populated upgrade keeps ledger, media, legacy sample isolated "+point);
        }
    }
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"chat"));
        Store.Initialize(p);
        var people=new People(p);
        async Task<Guid> Asset(SKColor color)
        {
            using var image=new SKBitmap(16,16);
            image.Erase(color);
            using var bytes=image.Encode(SKEncodedImageFormat.Png,100);
            return (await new Images(p).Import(new MemoryStream(bytes.ToArray()))).Id;
        }
        var spring=await Asset(SKColors.Green);
        var autumn=await Asset(SKColors.Red);
        var proto=people.Apply(new(Key(),Guid.Empty,"prototype",Name:"魔教圣女",Text:"不可见",
            Outfit:new("春衣","",spring,spring,[])));
        var command=new OpenChat(Key(),people.Read().Revision,proto,"药商",true);
        using var engine=new ModelCallExecutor(p,new MockCompletions());
        var chat=new PrivateChat(engine);
        Reject(()=>chat.Open(command with {Label=""}),check,"invalid participant name rolls back default creation");
        check(new Worlds(p).List().Length==0 && people.Read().Cards.Length==1,"no partial creation");
        var races=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>chat.Open(command with {OperationId=Key()}))));
        var id=chat.Open(command);
        var roster=people.Read();
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var instance=roster.Instances.Single(i=>i.CardRevisionId!=null);
        check(races.All(x=>x==id) && roster.Instances.Length==2 && chat.List().Length==1,"parallel operation keys create one private pair");
        Reject(()=>chat.Open(command with {Label="changed"}),check,"same operation different data rejected");
        var open=new OpenChat(Key(),roster.Revision,card.Id,"同名",WorldId:card.WorldId,BranchId:instance.BranchId);
        check(chat.Open(open)==id,"opening existing actor continues");
        var other=chat.Open(open with {OperationId=Key(),Independent=true,Label="药商"});
        check(other!=id && chat.List().Length==2,"explicit independent same-name life");
        using(var db=new Store(p.Database))
        {
            var foreign=db.ChatThreads.Find(other)!.ActorId;
            Reject(()=>db.Database.ExecuteSqlInterpolated($"INSERT INTO ChatMessages VALUES ({Key()},{id},1,{foreign},'a',NULL,NULL,0,'demo')"),check,"nonmember sender refused");
            Reject(()=>db.Database.ExecuteSqlInterpolated($"INSERT INTO ConversationMembers VALUES ({Key()},{id},{instance.BranchId},{foreign},NULL)"),check,"third private member refused");
            Reject(()=>db.Database.ExecuteSqlInterpolated($"UPDATE ChatInputs SET UserId={foreign} WHERE ConversationId={id}"),check,"draft identity cannot move");
        }
        chat.Edit(new(Key(),id,0,"甲",1));
        chat.Edit(new(Key(),other,0,"乙",1));
        Reject(()=>chat.Edit(new(Key(),id,0,"过期",1)),check,"stale input rejected");
        chat.Position(new(other,0,true));
        var say=Say(chat,id,"你好");
        var first=chat.Send(say);
        check(chat.Send(say)==first && chat.Send(say with {OperationId=Key()})==first,"first answer replay deduplicated even with new operation");
        await Wait(engine,first.TurnId!.Value);
        var page=chat.Page(id);
        check(page.Items.Length==2 && page.Items[0].Mine && !page.Items[1].Mine &&
            page.Items.All(x=>x.Mode=="demo") && page.Input.Text=="" && chat.Page(other).Input.Text=="乙" &&
            !JsonSerializer.Serialize(chat.List()).Contains("隐秘") && !chat.List().Any(x=>x.Label.Contains("圣女")),
            "simulated round, participant labels, drafts isolated");
        people.Apply(new(Key(),people.Read().Revision,"look",Id:instance.Id,BranchId:instance.BranchId,
            Outfit:new("秋衣","",autumn,autumn,[])));
        people.Apply(new(Key(),people.Read().Revision,"profile",Name:"新名字",Picture:new(autumn)));
        var next=chat.Send(Say(chat,id,"晚安"));
        await Wait(engine,next.TurnId!.Value);
        var half=chat.Page(id,size:2);
        var changed=chat.Page(id);
        check(changed.Items[1].Avatar==spring && changed.Items[0].Avatar==null &&
            changed.Items.Skip(2).All(m=>m.Avatar==autumn) && changed.Room.Portrait==autumn &&
            chat.Page(other).Room.Portrait==null && !new Images(p).Review().Contains(spring),
            "historical global avatar, outfit, denied portrait and resource references");
        check(chat.Page(id,after:1,size:1) is {More:true,Items:[{Sequence:2}]},"forward page starts immediately after cursor");
        check(half.More && half.Items[0].Label=="新名字" && chat.Page(id,half.Items[0].Sequence).Items[0].Label=="我" &&
            chat.Page(id,after:2).Items.Select(m=>m.Sequence).SequenceEqual([3L,4L]),"history snapshots and before/after cursor");
        chat.Position(new(id,1,false));
        var restored=new PrivateChat(engine);
        restored.Recover();
        check(restored.Last()==id && restored.Page(id).Input is {Anchor:1,AlignEnd:false} &&
            restored.Page(other).Input.Text=="乙","read anchor and input survive reopening");
        var ledger=engine.Ledger;
        var budget=ledger.Configure(Budget.Demo with {Reminder=0});
        var confirm=Say(chat,id,"需要核对");
        var price=chat.Send(confirm);
        check(price.Estimate>0 && price.TurnId==null && chat.Page(id).Items.Length==4,"no input or call before separate threshold approval");
        var accepted=chat.Send(confirm with {Approved=price.Estimate,Budget=price.Budget});
        await Wait(engine,accepted.TurnId!.Value);
        ledger.Configure(budget with {Daily=0,Reminder=1});
        var blocked=chat.Send(Say(chat,id,"保留我"));
        check(chat.Page(id).Progress is { State:"failed" } && blocked.TurnId!=null,"reservation denied preserves user message");
        using var verify=new Store(p.Database);
        check(verify.ChatMessages.Count()==7 && verify.Charges(false).Count()==3 && !verify.Charges(true).Any() &&
            !verify.Messages.Any() && verify.ChatVersions.Count()==7,"only simulated tasks, no legacy messages");
        Reject(()=>verify.Database.ExecuteSqlRaw("UPDATE ChatVersions SET Text='bad'"),check,"immutable message history");
        Reject(()=>verify.Database.ExecuteSqlRaw("UPDATE ChatTurns SET Attempt=Attempt+1"),check,"immutable turn ownership");
        Backup.Verify(Backup.Create(p));
        var secondWorld=new Worlds(p).Apply(new(Key(),"create",Name:"另一世界"));
        var stillHere=people.Read().Revision;
        Reject(()=>chat.Open(new(Key(),stillHere,proto,"药商",WorldId:secondWorld.WorldId,InstanceId:instance.Id)),
            check,"cannot use another world's instance while creating chat");
        var away=chat.Open(new(Key(),stillHere,proto,"药商",WorldId:secondWorld.WorldId));
        chat.Edit(new(Key(),away,0,"异世界",3));
        var across=chat.Page(away);
        check(across.Room.World=="另一世界" && across.Room.ActorId!=instance.Id && across.Room.Label==page.Room.Label &&
            across.Input.Text=="异世界" && across.Items.Length==0 && chat.Page(id).Items.Length==7 &&
            chat.Page(other).Input.Text=="乙","same prototype and label in two worlds, isolated histories and drafts");
        var plain=new Profile(Path.Combine(parent.Root,"chat-plain"));
        Store.Initialize(plain);
        using var e=new ModelCallExecutor(plain,new MockCompletions());
        var ordinary=new PrivateChat(e){Stream=false};
        var room=Create(plain,ordinary);
        var answer=ordinary.Send(Say(ordinary,room,"你好"));
        await Wait(e,answer.TurnId!.Value);
        check(ordinary.Page(room).Items.Length==2,"nonstreamed local reply committed once");
        using var invalid=new ModelCallExecutor(plain,new Empty());
        var bad=new PrivateChat(invalid);
        var incomplete=bad.Send(Say(bad,room,"这轮无有效回复"));
        await Wait(invalid,incomplete.TurnId!.Value);
        check(bad.Page(room) is {Progress.State:"failed",Items.Length:3},"invalid output kept out of history");
    }

    sealed class Empty:ICompletions
    {
        public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            yield return new(" ",new(30,1,0),true);
        }
    }
}
