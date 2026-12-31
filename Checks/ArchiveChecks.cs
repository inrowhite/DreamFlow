using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static ChatContextChecks;
using Scene = GroupOnlineChecks.Scene;

static partial class ArchiveChecks
{
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(35);
    static ArchiveCommand Preview(Archives service,string kind,Guid id,string action)
    {
        var plan=service.Preview(new(kind,id,action));
        if(!plan.Allowed || plan.Id!=id || plan.Kind!=kind || plan.Action!=action ||
            string.IsNullOrEmpty(plan.Token) || string.IsNullOrEmpty(plan.Name) ||
            plan.Effects.Concat(plan.Blockers).Append(plan.Name).Any(x=>x.Contains("HIDDEN")))
            throw new Exception("incorrect archive preview "+kind+" "+action);
        return new(kind,id,action,Key(),plan.Token);
    }
    static void Apply(Archives service,string kind,Guid id,string action="archive")
    {
        var command=Preview(service,kind,id,action);
        if(service.Status(command).Applied || !service.Apply(command).Applied || !service.Status(command).Applied)
            throw new Exception("incorrect archive receipt "+kind+" "+action);
    }
    static void Cycle(Archives service,string kind,Guid id)
    {
        Apply(service,kind,id);
        Apply(service,kind,id,"restore");
    }

    public static void Upgrade(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"archive-upgrade"));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        using(var old=new Store(p.Database))
        {
            old.GetService<IMigrator>().Migrate("20261229000020_GroupRequests");
            old.Database.ExecuteSqlRaw("CREATE TABLE ArchiveStates(Original TEXT); INSERT INTO ArchiveStates VALUES ('preserve');");
        }
        var world=new Worlds(p).Apply(new(Key(),"create",Name:"旧版世界")).WorldId;
        using(var db=new Store(p.Database))
            db.Database.ExecuteSqlInterpolated($"UPDATE Worlds SET Archived=1 WHERE Id={world}");
        try{Store.Initialize(p);throw new Exception("duplicate migration table accepted");}
        catch(SqliteException ex) when(ex.SqliteErrorCode==1 && ex.Message.Contains("ArchiveStates"))
        {
            using var db=new Store(p.Database);
            check(db.Database.GetAppliedMigrations().Count()==20 && db.Worlds.Single().Archived &&
                db.Database.SqlQueryRaw<string>("SELECT Original AS Value FROM ArchiveStates").Single()=="preserve",
                "A28 failed SQL preserves pre-existing schema 20 table and archived world");
            db.Database.ExecuteSqlRaw("DROP TABLE ArchiveStates");
        }
        foreach(var point in new[]{"migration","switch"})
        {
            try{Store.Initialize(p,stage=>{if(stage==point)throw new OperationCanceledException();});throw new Exception(point);}
            catch(OperationCanceledException)
            {
                using var db=new Store(p.Database);
                check(db.Database.GetAppliedMigrations().Count()==20 && db.Worlds.Single(w=>w.Id==world).Archived,
                    "A28 pre-switch failure preserves schema 20 archived world "+point);
            }
        }
        Store.Initialize(p);
        Store.Initialize(p);
        using var migrated=new Store(p.Database);
        var backups=Directory.GetDirectories(Path.Combine(p.Root,"Backups"));
        foreach(var dir in backups)
        {
            Backup.Verify(dir);
            using var old=new Store(new Profile(dir).Database);
            if(old.Database.GetAppliedMigrations().Count()!=20 || !old.Worlds.Single(w=>w.Id==world).Archived)
                throw new Exception("invalid old backup");
        }
        check(backups.Length==4 && migrated.Database.GetAppliedMigrations().Count()==28 &&
            migrated.Worlds.Single(w=>w.Id==world).Archived && !migrated.Set<ArchiveOperation>().Any() &&
            !migrated.ModelCalls.Any(),"A28 retry and reopen preserve old archived world, four verified backups, no fabricated approvals");
        Apply(new Archives(p),"world",world,"restore");
        check(!new Worlds(p).List().Single(x=>x.Id==world).Archived,"A28 upgraded archived world restores explicitly");
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        await Scopes(parent,check);
        await Delivery(parent,check);
        await Alternatives(parent,check);
    }

    static async Task Scopes(Profile parent,Action<bool,string> check)
    {
        using var s=new Scene(parent,"archive-scope",check);
        var service=new Archives(s.Profile);
        var g=s.Groups;
        var chat=s.Chat;
        var roster=s.People;
        var a=s.A;
        var b=s.B;
        var card=s.Read(db=>db.CardRevisions.Find(db.Instances.Find(s.First)!.CardRevisionId)!.CardId);
        var proto=s.Read(db=>db.CharacterCards.Find(card)!.PrototypeId!.Value);
        var adult=roster.Apply(new(Key(),roster.Read().Revision,"version",Id:proto,WorldId:s.World,Name:"沈清霜"));
        Guid Open(Guid source)=>chat.Open(new(Key(),roster.Read().Revision,source,"沈清霜",WorldId:s.World,BranchId:s.Branch));
        var other=Open(adult);
        s.Say(a,"本人先发");
        var input=g.Edit(new(Key(),a,g.Page(a).Input.Revision,"未发草稿",2,"group"));
        g.Position(new(a,1,false));
        g.Display(new(a,new(true,true,false,true)));
        var before=g.Page(a);
        var send=new GroupSend(Key(),a,Key(),input.Revision,"迟到",before.Room.Detail!.Stamp);
        var form=g.Options(a).Form with {OperationId=Key(),Label="旧窗"};
        var saved=Preview(service,"group",a,"archive");
        s.Refuse(()=>service.Apply(saved with {Id=b}),"A25 preview cannot archive another room");
        s.Refuse(()=>service.Apply(saved with {Token="invalid"}),"A25 forged proof");
        var both=await Task.WhenAll(Task.Run(()=>service.Apply(saved)),Task.Run(()=>service.Apply(saved)));
        var snapshot=g.Page(a);
        check(both.All(x=>x.Applied) && service.Status(saved).Applied && snapshot.Room is
            {Archived:true,OwnArchived:true,ArchiveReason:not null,Detail.CanReply:false} &&
            !g.Page(b).Room.Archived && !chat.Page(s.Private).Room.Archived &&
            snapshot.Items.SequenceEqual(before.Items) && snapshot.Input is {Text:"未发草稿",Caret:2,Anchor:1,AlignEnd:false} &&
            snapshot.Room.Display==before.Room.Display && snapshot.Room.Unread==before.Room.Unread &&
            s.Read(db=>db.Set<ArchiveOperation>().Count()==1 && !db.ModelCalls.Any() && !db.Charges(false).Any() && !db.Charges(true).Any()),
            "A25 duplicate archive one receipt, drafts, caret, position, preferences, unread and other rooms preserved");
        s.Refuse(()=>s.Say(a,"归档后发言"),"A25 archived group new post");
        s.Refuse(()=>g.Edit(new(Key(),a,snapshot.Input.Revision,"旧窗",1,"group")),"A25 archived group draft");
        s.Refuse(()=>g.Preview(a),"A25 archived local invitation");
        s.Refuse(()=>s.Ask(a),"A25 archived online invitation");
        s.Refuse(()=>g.Change(form),"A25 archived membership");
        s.Say(b,"另一群仍能发言");
        await s.Execute(s.Ask(b),"A25 another group still speaks");
        await ChatChecks.Wait(s.Demo,chat.Send(ChatChecks.Say(chat,s.Private,"你好")).TurnId!.Value);
        Apply(service,"group",a,"restore");
        check(service.Apply(saved).Applied && !g.Page(a).Room.Archived && g.Page(a).Items.SequenceEqual(before.Items) &&
            chat.Page(s.Private).Items.Length==2 && g.Page(b).Items.Length==3 && s.Wire.Count==1,
            "A25 old receipt after restore does not rearchive, same actor can speak elsewhere");
        s.Refuse(()=>service.Apply(saved with {OperationId=Key()}),"A25 previous confirmation invalid after restore");
        s.Refuse(()=>g.Send(send),"A25 delayed send invalid after immediate restore");
        s.Refuse(()=>g.Change(form),"A25 delayed group options invalid after immediate restore");
        var priv=s.Private;
        chat.Edit(new(Key(),priv,chat.Page(priv).Input.Revision,"私聊草稿",2));
        chat.Edit(new(Key(),priv,chat.Page(priv).OnlineInput.Revision,"在线草稿",3,"online"));
        chat.Position(new(priv,1,false));
        var page=chat.Page(priv);
        var late=ChatChecks.Say(chat,priv,"未发送");
        Apply(service,"private",priv);
        var archived=chat.Page(priv);
        check(archived.Room is {Archived:true,OwnArchived:true,ArchiveReason:not null} && !chat.Page(other).Room.Archived &&
            !g.Page(a).Room.Archived && archived.Items.SequenceEqual(page.Items),"A25 archived private only, same-name other period independent");
        s.Refuse(()=>chat.Send(ChatChecks.Say(chat,priv,"错误发言")),"A25 archived private new message");
        s.Refuse(()=>chat.Edit(new(Key(),priv,archived.Input.Revision,"新草稿",1)),"A25 archived private draft");
        s.Refuse(()=>chat.Edit(new(Key(),priv,archived.OnlineInput.Revision,"新草稿",1,"online")),"A25 archived private online draft");
        s.Refuse(()=>chat.Options(new(priv,s.Primary)),"A25 archived private outbound options");
        check(Open(card)==priv && g.OpenPrivate(new(Key(),a,s.First,g.Page(a).Room.Detail!.Stamp,"沈清霜"))==priv &&
            chat.Page(priv).Room.OwnArchived && s.Read(db=>db.ChatThreads.Count()==3),
            "A25 person and member links find one archived thread without restoring");
        Apply(service,"world",s.World);
        check(g.Page(a).Room is {Archived:true,OwnArchived:false} && chat.Page(priv).Room is {Archived:true,OwnArchived:true} &&
            chat.Page(other).Room is {Archived:true,OwnArchived:false},"A25 parent pause distinct from own archive");
        s.Refuse(()=>g.Plan(s.World,s.Branch),"A25 archived source cannot start a group");
        Apply(service,"world",s.World,"restore");
        check(!g.Page(a).Room.Archived && chat.Page(priv).Room.OwnArchived && !chat.Page(other).Room.Archived,
            "A25 parent restore preserves own archive");
        Apply(service,"world",s.World);
        Apply(service,"private",priv,"restore");
        check(chat.Page(priv).Room is {Archived:true,OwnArchived:false},"A25 restoring child under archived parent does not bypass pause");
        Apply(service,"world",s.World,"restore");
        s.Refuse(()=>chat.Send(late),"A25 stale private input cannot be replayed after two restores");
        check(chat.Page(priv) is {Room.Archived:false,Input:{Text:"私聊草稿",Caret:2,Anchor:1,AlignEnd:false},OnlineInput:{Text:"在线草稿",Caret:3}} &&
            chat.Page(priv).Room.Unread==page.Room.Unread && chat.Page(priv).Items.SequenceEqual(page.Items),
            "A25 private restore keeps both drafts, read position and history");
        Apply(service,"card",proto);
        s.Refuse(()=>roster.Apply(new(Key(),roster.Read().Revision,"version",Id:proto,WorldId:s.World,Name:"迟到")),
            "A25 no new version from archived prototype");
        check(!g.Page(a).Room.Archived && !chat.Page(priv).Room.Archived && !chat.Page(other).Room.Archived,
            "A25 archived prototype does not freeze existing world versions");
        Apply(service,"card",card);
        check(g.Page(a).Room is {Archived:true,OwnArchived:false} && g.Page(b).Room.Archived && chat.Page(priv).Room.Archived &&
            !chat.Page(other).Room.Archived && g.Plan(s.World,s.Branch).Candidates.All(c=>c.Source!=s.First && c.Source!=card) &&
            g.Cross("new").People.All(c=>c.Id!=card && c.Id!=proto),
            "A25 exact world version pauses linked rooms only, excluded from new ordinary and cross-world choices");
        s.Refuse(()=>roster.Apply(new(Key(),roster.Read().Revision,"edit",Id:card,Name:"旧窗")),"A25 archived card cannot be edited");
        s.Refuse(()=>roster.Apply(new(Key(),roster.Read().Revision,"instance",Id:s.First,BranchId:s.Branch,Text:"旧窗")),
            "A25 archived instance cannot be edited");
        Apply(service,"card",card,"restore");
        var newEditor=new Archives(s.Profile);
        Apply(newEditor,"card",proto,"restore");
        g.Recover();chat.Recover();
        check(!g.Page(a).Room.Archived && !chat.Page(priv).Room.Archived && s.Wire.Count==1 &&
            s.Read(db=>db.ModelCalls.Count()==2 && db.Charges(false).Count()==1 && db.Charges(true).Count()==1),
            "A25 reopen restores no invitations or costs");
        Backup.Verify(Backup.Create(s.Profile));
    }
}
