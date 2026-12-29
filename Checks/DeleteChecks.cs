using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using System.Text.Json;

static class DeleteChecks
{
    static Guid Key()=>Guid.NewGuid();
    static ArchiveCommand Command(ArchiveImpact plan)=>new(plan.Kind,plan.Id,plan.Action,Key(),plan.Token);
    static ArchiveCommand Prepare(Archives api,string kind,Guid id,string action="delete")
    {
        var plan=api.Preview(new(kind,id,action));
        if(!plan.Allowed || plan.Effects.Length==0)throw new Exception("unexpected blocker "+string.Join(", ",plan.Blockers));
        return Command(plan);
    }

    static void Denied(Action action)
    {
        try { action(); throw new Exception("unexpected acceptance of protected deletion"); }
        catch(CatalogError error) when(!error.Message.Contains("HIDDEN")){ }
    }
    static void Protect(Archives api,string kind,Guid id,Action<bool,string> check,string reason,string scenario)
    {
        var impact=api.Preview(new(kind,id,"delete"));
        var cmd=Command(impact);
        Denied(()=>api.Apply(cmd));
        check(!api.Status(cmd).Applied && !impact.Allowed && impact.Blockers.Any(b=>b.Contains(reason)) &&
            !JsonSerializer.Serialize(impact).Contains("HIDDEN"),"delete blocked "+scenario);
    }

    static void SqlDenied(Action action)
    {
        try {action();throw new Exception("expected database denial");}
        catch(SqliteException e) when(e.SqliteErrorCode==19 ||
            e.SqliteErrorCode==1 && e.Message.Contains("verify_permanent_delete")){ }
    }

    static void Fault(Profile p,string table,ArchiveCommand cmd)
    {
        using var db=new Store(p.Database);
        db.Database.ExecuteSqlRaw(table switch {
            "CharacterCards"=>"CREATE TRIGGER FailRemoval BEFORE DELETE ON CharacterCards BEGIN SELECT RAISE(ABORT,'rollback'); END",
            "Worlds"=>"CREATE TRIGGER FailRemoval BEFORE DELETE ON Worlds BEGIN SELECT RAISE(ABORT,'rollback'); END",
            "GroupRooms"=>"CREATE TRIGGER FailRemoval BEFORE DELETE ON GroupRooms BEGIN SELECT RAISE(ABORT,'rollback'); END",
            "ConversationScopes"=>"CREATE TRIGGER FailRemoval BEFORE DELETE ON ConversationScopes BEGIN SELECT RAISE(ABORT,'rollback'); END",
            _=>throw new ArgumentException(nameof(table))
        });
        try
        {
            new Archives(p).Apply(cmd);
            throw new Exception("expected forced rollback");
        }
        catch(SqliteException e) when(e.SqliteErrorCode==19 && e.Message.Contains("rollback")){ }
        finally {db.Database.ExecuteSqlRaw("DROP TRIGGER FailRemoval");}
        if(new Archives(p).Status(cmd).Applied)throw new Exception("confirmed before commit");
    }

    static void Integrity(Profile p,Action<bool,string> check)
    {
        Store.Initialize(p);
        using var db=new Store(p.Database);
        check(db.Database.SqlQueryRaw<string>("PRAGMA integrity_check").ToArray().Single()=="ok" &&
            !db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").Any(),
            "delete integrity and foreign keys after clean reopen");
    }

    public static void Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"delete"));
        Store.Initialize(p);
        WorldsAndCards(p,check);
        Integrity(p,check);
        Rooms(parent,check);
        Cross(parent,check);
        History(parent,check);
    }

    static void WorldsAndCards(Profile p,Action<bool,string> check)
    {
        var api=new Archives(p);
        var worlds=new Worlds(p);
        var people=new People(p);
        var images=new Images(p);
        Guid Add(string name)=>worlds.Apply(new(Key(),"create",Name:name)).WorldId;
        WorldInfo World(Guid id)=>worlds.List().Single(w=>w.Id==id);
        void Archive(string kind,Guid id)=>api.Apply(Prepare(api,kind,id,"archive"));
        var world=Add("九州仙途");
        var rev=World(world).Settings.Id;
        var copy=worlds.Apply(new(Key(),"copy",world,World(world).Revision,"副本")).WorldId;
        var space=worlds.Apply(new(Key(),"create",Name:"玉佩与手机",IsSpace:true,Sources:[rev])).WorldId;
        Protect(api,"world",copy,check,"单独归档","active object before confirmation");
        Archive("world",world);
        Protect(api,"world",world,check,"副本","immutable source revision");
        Archive("world",copy);
        api.Apply(Prepare(api,"world",copy));
        Protect(api,"world",world,check,"玉佩与手机","independent cross environment");
        Archive("world",space);
        var deletion=Prepare(api,"world",space);
        Fault(p,"Worlds",deletion);
        check(World(space).Branches.Single().Environments.Single().Source.RevisionId==rev &&
            people.Read().Instances.Single().WorldId==space,"delete rollback restores world, environment and user");
        api.Apply(deletion);
        check(worlds.List().Single().Id==world && people.Read().Instances.Length==0,
            "delete empty space preserves source world and releases branch");
        var pending=Prepare(api,"world",world);
        void Write(object state)
        {
            if(!new Workspace(Workspace.Read(p).Revision,JsonSerializer.SerializeToElement(state),Key()).Save(p))
                throw new Exception("workspace save failed");
        }
        Write(new{drafts=new Dictionary<string,object>{{"0/"+world+"/",new{text="HIDDEN"}}}});
        Denied(()=>api.Apply(pending));
        Protect(api,"world",world,check,"随手记","new workspace content after preview");
        Write(new{worldDraft=new{sources=new[]{rev}}});
        Protect(api,"world",world,check,"复制","world draft source revisions");
        Write(new{recent=new[]{world}});
        var journal=new DraftJournal(p);
        journal.Queue(JsonSerializer.Serialize(new Dictionary<string,string>{{"0/"+world+"/","HIDDEN"}}));
        if(!journal.Flush(TimeSpan.FromSeconds(5)))throw new Exception("journal flush");
        Protect(api,"world",world,check,"恢复副本","unconfirmed note in recovery");
        journal.Queue("null");
        if(!journal.Flush(TimeSpan.FromSeconds(5)))throw new Exception("journal cleanup");
        Writes.Run(p,db=>db.Sources.Add(new(rev.ToString(),"legacy")));
        Protect(api,"world",world,check,"目标","legacy revision link");
        Writes.Run(p,db=>db.Sources.Where(s=>s.Target=="legacy").ExecuteDelete());
        var cmd=Prepare(api,"world",world);
        check(!api.Status(cmd).Applied && World(world).Archived,"delete cancelled preview has no effects");
        var calls=Task.WhenAll(Task.Run(()=>api.Apply(cmd)),Task.Run(()=>api.Apply(cmd))).GetAwaiter().GetResult();
        var same=Add("九州仙途");
        Denied(()=>api.Apply(cmd with {Id=same}));
        Denied(()=>api.Apply(cmd with {OperationId=Key()}));
        check(calls.All(x=>x.Applied) && api.Apply(cmd).Applied && api.Status(cmd).Applied &&
            worlds.List().Single().Id==same,"delete duplicate, lost response and reused name never remove replacement");

        Asset Import(SKColor color)
        {
            using var bmp=new SKBitmap(24,24);
            bmp.Erase(color);
            using var data=bmp.Encode(SKEncodedImageFormat.Png,100);
            var file=Path.Combine(p.Root,"source.png");
            File.WriteAllBytes(file,data.ToArray());
            Asset asset;
            using(var source=File.OpenRead(file))asset=images.Import(source).GetAwaiter().GetResult();
            File.Delete(file);
            if(!images.Read(asset.Id,false).GetAwaiter().GetResult().Bytes.SequenceEqual(data.ToArray()))throw new Exception("image mismatch");
            return asset;
        }
        var avatar=Import(SKColors.Gold);
        var art=Import(SKColors.Purple);
        var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"沈清霜",Text:"HIDDEN",
            Outfit:new("旧衣","",avatar.Id,art.Id,[art.Id])));
        people.Apply(new(Key(),people.Read().Revision,"look",Id:proto,Outfit:new("新衣","",art.Id,null,[avatar.Id])));
        people.Apply(new(Key(),people.Read().Revision,"edit",Id:proto,Name:"沈清霜",Text:"HIDDEN"));
        var version=people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,WorldId:same,Name:"少女"));
        Archive("card",proto);
        Protect(api,"card",proto,check,"少女","prototype has an independent version");
        Protect(api,"card",proto,check,"旧衣","old visual used by a copy");
        Archive("card",version);
        var remove=Prepare(api,"card",version);
        using(var db=new Store(p.Database))
        {
            SqlDenied(()=>db.Database.ExecuteSqlInterpolated($"DELETE FROM CardRevisions WHERE CardId={version}"));
            SqlDenied(()=>db.Database.ExecuteSqlInterpolated($"DELETE FROM Visuals WHERE CardId={version}"));
        }
        Fault(p,"CharacterCards",remove);
        check(people.Read().Looks.Count(l=>l.Version.CardId==version)==2 && images.Review().Length==0,
            "delete raw SQL denied, rollback retains copied fragments, both looks and albums");
        api.Apply(remove);
        check(images.Review().Length==0 && people.Read().Cards.Single().Id==proto,
            "delete world version retains prototype, shared avatar, portrait and album");
        var unlock=Prepare(api,"card",proto);
        api.Apply(unlock);
        check(people.Read().Cards.Length==0 && images.Review().ToHashSet().SetEquals([avatar.Id,art.Id]) &&
            images.Read(avatar.Id,false).GetAwaiter().GetResult().Bytes.Length==avatar.Bytes,
            "delete removes owned snapshots only, originals remain available for manual review");
        var cover=worlds.Apply(new(Key(),"create",Name:"共享",Cover:new(avatar.Id))).WorldId;
        Denied(()=>images.RemoveUnused(avatar.Id));
        images.RemoveUnused(art.Id);
        Archive("world",cover);
        api.Apply(Prepare(api,"world",cover));
        check(images.Review().Single()==avatar.Id,"delete last cover still requires explicit manual cleanup");
    }

    static void Rooms(Profile parent,Action<bool,string> check)
    {
        using var s=new GroupOnlineChecks.Scene(parent,"delete-empty",check);
        var p=s.Profile;
        var api=new Archives(p);
        var g=s.Groups;
        var chat=s.Chat;
        var room=s.Private;
        void Toggle(string kind,Guid id,string action="archive")=>api.Apply(Prepare(api,kind,id,action));
        chat.Edit(new(Key(),room,chat.Page(room).OnlineInput.Revision,"HIDDEN",2,"online"));
        Toggle("private",room);
        Protect(api,"private",room,check,"在线草稿","private online input does not leak in preview");
        Toggle("private",room,"restore");
        chat.Edit(new(Key(),room,chat.Page(room).OnlineInput.Revision,"",0,"online"));
        chat.Display(new(room,new(true,true,true,true)));
        chat.Position(new(room,0,false));
        Toggle("private",room);
        var stale=Prepare(api,"private",room);
        var recovery=new DraftJournal(p,chat:room);
        recovery.Queue("""{"draft":"HIDDEN"}""");
        if(!recovery.Flush(TimeSpan.FromSeconds(5)))throw new Exception("recovery");
        Denied(()=>api.Apply(stale));
        Protect(api,"private",room,check,"恢复副本","new private recovery after preview");
        recovery.Queue("null");
        if(!recovery.Flush(TimeSpan.FromSeconds(5)))throw new Exception("recovery cleanup");
        Toggle("private",room,"restore");
        Toggle("private",room);
        Denied(()=>api.Apply(stale));
        var delete=Prepare(api,"private",room);
        Fault(p,"ConversationScopes",delete);
        check(chat.Page(room).Room.Display!.Pinned && chat.Last()==null &&
            s.Read(db=>db.Settings.Find("chat.last")?.Value==room.ToString()),
            "delete private ABA rejected, forced failure retains thread, preferences and last target");
        api.Apply(delete);
        Denied(()=>chat.Page(room));
        check(chat.Last()==null && s.Read(db=>db.Settings.Find("chat.last")==null &&
            !db.Settings.Any(x=>x.Id.EndsWith(room.ToString("N"))) &&
            db.Instances.Find(s.First)!=null && db.ChatOperations.Any(o=>o.Target==room)) &&
            g.Page(s.A).Room.Detail!.Members.Single(m=>m.Id==s.First).PrivateId==null,"delete empty private keeps shared actor and receipts");
        var next=g.OpenPrivate(new(Key(),s.A,s.First,g.Page(s.A).Room.Detail!.Stamp,"沈清霜"));
        check(next!=room && api.Apply(delete).Applied && chat.Page(next).Room.ActorId==s.First,"delete lost response cannot affect new private");

        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"传音玉佩","HIDDEN",false);
        OpenGroup NewGroup()
        {
            var plan=g.Plan(s.World,s.Branch);
            return new(Key(),Key(),s.World,s.Branch,plan.Stamp,"同名群","相遇","文字",null,Pick(plan.Me),
                plan.Candidates.Select(Pick).ToArray());
        }
        var open=NewGroup();
        var old=g.Open(open);
        g.Open(open with {OperationId=Key()});
        g.Edit(new(Key(),old,0,"HIDDEN",1,"group"));
        Toggle("group",old);
        Protect(api,"group",old,check,"未发草稿","group input");
        Toggle("group",old,"restore");
        g.Edit(new(Key(),old,g.Page(old).Input.Revision,"",0,"group"));
        g.Display(old,true);
        g.Position(new(old,0,false));
        Toggle("group",old);
        var remove=Prepare(api,"group",old);
        using(var db=new Store(p.Database))
        {
            SqlDenied(()=>db.Database.ExecuteSqlInterpolated($"DELETE FROM GroupEntries WHERE RevisionId={old}"));
            SqlDenied(()=>db.Database.ExecuteSqlInterpolated($"DELETE FROM GroupOperations WHERE ConversationId={old}"));
        }
        Fault(p,"ConversationScopes",remove);
        check(g.Page(old).Room.Immersive && s.Read(db=>db.GroupOperations.Count(o=>o.ConversationId==old)==4 &&
            db.GroupEntries.Count(e=>e.RevisionId==old)==3 &&
            !db.Database.SqlQueryRaw<int>("SELECT 1 AS Value FROM DeletedGroupOperations").Any()),
            "delete group SQL guard and full rollback including intent and input receipts");
        api.Apply(remove);
        Denied(()=>g.Page(old));
        Denied(()=>g.Open(open));
        Denied(()=>g.OpenStatus(open));
        Denied(()=>g.Open(NewGroup() with {Intent=open.Intent}));
        Denied(()=>g.Open(NewGroup() with {OperationId=open.OperationId}));
        var fresh=g.Open(NewGroup());
        Integrity(p,check);
        check(api.Apply(remove).Applied && fresh!=old && g.Page(fresh).Room.Label==open.Label &&
            s.Read(db=>db.GroupRooms.Count()==3 && !db.ConversationScopes.Any(c=>c.Id==old) &&
                db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM DeletedGroupOperations WHERE ConversationId={old}").Count()==4 &&
                !db.Settings.Any(x=>x.Id.EndsWith(old.ToString("N"))) && !db.ModelCalls.Any()) && s.Wire.Count==0,
            "delete empty group retains four independent receipts and refuses replay across restart");
        g.Change(g.Options(fresh).Form with {OperationId=Key(),Label="改过的群"});
        Toggle("group",fresh);
        Protect(api,"group",fresh,check,"成员变更","no messages but immutable group membership revisions");
    }

    static void History(Profile parent,Action<bool,string> check)
    {
        using var s=new GroupOnlineChecks.Scene(parent,"delete-history",check);
        var api=new Archives(s.Profile);
        var g=s.Groups;
        var chat=s.Chat;
        var a=s.A;
        var actor=s.Read(db=>db.CardRevisions.Find(db.Instances.Find(s.First)!.CardRevisionId)!.CardId);
        void Archive(string kind,Guid id)=>api.Apply(Prepare(api,kind,id,"archive"));
        s.Tell(s.User,"DISCLOSED-PART");
        ChatChecks.Wait(s.Demo,chat.Send(ChatChecks.Say(chat,s.Private,"HIDDEN")).TurnId!.Value).GetAwaiter().GetResult();
        var before=chat.Page(s.Private);
        var message=before.Items.Last();
        var edit=new ChatRevision(Key(),s.Private,new(message.Id,message.Version,before.Room.History,before.Room.Last));
        chat.Revise(edit with {Confirmation=chat.Impact(edit).Confirmation});
        Archive("private",s.Private);
        Protect(api,"private",s.Private,check,"停用","private history and retired versions");
        s.Say(a,"已结");
        s.Execute(s.Ask(a),"delete settled").GetAwaiter().GetResult();
        var last=s.Say(a,"待核");
        s.Wire.Missing=true;
        s.Execute(s.Ask(a),"delete pending",pending:true).GetAwaiter().GetResult();
        var page=g.Page(a);
        var change=new ChatRevision(Key(),a,new(last,1,page.Room.History,page.Room.Last));
        g.Revise(change with {Confirmation=g.Impact(change).Confirmation});
        var snapshot=s.Read(db=>CallPlan.Hash(new {calls=db.ModelCalls.OrderBy(m=>m.Id).ToArray(),
            charges=db.Charges(true).OrderBy(c=>c.Id).ToArray(),demo=db.Charges(false).OrderBy(c=>c.Id).ToArray()}));
        Archive("group",a);
        Protect(api,"group",a,check,"待核","pending hold, original quotes and settled usage");
        Archive("card",actor);
        Protect(api,"card",actor,check,"披露","disclosure, instance and private history");
        Protect(api,"card",actor,check,"听雨阁","exact visible group history title");
        Archive("world",s.World);
        Protect(api,"world",s.World,check,"会话","world with instances and archived rooms");
        Integrity(s.Profile,check);
        check(s.Wire.Count==2 && s.Read(db=>db.GroupDeliveries.Count()==4 && db.Set<GroupRequest>().Count()==2 &&
            db.Set<GroupMessageChange>().Count()==1 && db.ChatChanges.Count()==1 &&
            db.Charges(true).Count(c=>c.State=="pending")==1 && db.Charges(true).Count(c=>c.State=="settled")==1 &&
            snapshot==CallPlan.Hash(new {calls=db.ModelCalls.OrderBy(m=>m.Id).ToArray(),
                charges=db.Charges(true).OrderBy(c=>c.Id).ToArray(),demo=db.Charges(false).OrderBy(c=>c.Id).ToArray()})),
            "delete refusal keeps requests, deliveries, receipts, retired history and both ledgers bit-for-bit");
    }

    static void Cross(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"delete-cross"));
        Store.Initialize(p);
        var images=new Images(p);
        var api=new Archives(p);
        var worlds=new Worlds(p);
        var people=new People(p);
        using var bmp=new SKBitmap(24,32);
        bmp.Erase(SKColors.SkyBlue);
        using var data=bmp.Encode(SKEncodedImageFormat.Png,100);
        var image=images.Import(new MemoryStream(data.ToArray())).GetAwaiter().GetResult().Id;
        var west=worlds.Apply(new(Key(),"create",Name:"白塔城",Cover:new(image))).WorldId;
        var east=worlds.Apply(new(Key(),"create",Name:"海州市")).WorldId;
        Guid Version(string name,Guid world)
        {
            var prototype=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name,
                Outfit:new("旧照","",image,null,[])));
            return people.Apply(new(Key(),people.Read().Revision,"version",Id:prototype,WorldId:world,Name:name));
        }
        var doctor=Version("医生",east);
        var knight=Version("女骑士",west);
        using var group=new GroupChat(p);
        var plan=group.Cross("new");
        CrossPick Pick(Guid? card,string label,string media)=>new(new(card,label,media,"HIDDEN",card.HasValue),
            card.HasValue?plan.People.Single(a=>a.Id==card).Environment:null,new(label,"文字","HIDDEN","HIDDEN"));
        var open=new CrossOpen(Key(),Key(),"new",null,null,plan.Stamp,"古今","群聊","相遇","文字",image,plan.Mode,
            Pick(null,"我","文字"),[Pick(knight,"女骑士","玉佩"),Pick(doctor,"医生","手机")]);
        open=open with {Proof=group.PreviewCross(open)};
        var room=group.OpenCross(open);
        var members=group.Page(room).Room.Detail!.Members.Select(m=>m.Id).ToArray();
        api.Apply(Prepare(api,"group",room,"archive"));
        var remove=Prepare(api,"group",room);
        Fault(p,"GroupRooms",remove);
        using(var db=new Store(p.Database))
            check(db.GroupIntroductions.Count()==3 && db.GroupEntries.Count(e=>e.Avatar==image)==2 &&
                db.GroupRevisions.Single().Cover==image,"delete cross rollback preserves introductions and shared snapshots");
        api.Apply(remove);
        Denied(()=>group.OpenCross(open));
        Denied(()=>group.CrossStatus(open));
        api.Apply(Prepare(api,"card",knight,"archive"));
        Protect(api,"card",knight,check,"独立副本","independent cross copy remains after group removal");
        api.Apply(Prepare(api,"world",west,"archive"));
        Protect(api,"world",west,check,"古今","fixed cross environment after group removal");
        Integrity(p,check);
        using var current=new Store(p.Database);
        check(!current.GroupRooms.Any() && !current.GroupIntroductions.Any() &&
            current.Instances.Count(i=>members.Contains(i.Id))==3 && current.LifeEnvironments.Count()==2 &&
            !images.Review().Contains(image) && images.Read(image,false).GetAwaiter().GetResult().Bytes.SequenceEqual(data.ToArray()),
            "delete cross empty group preserves independent residents, original worlds and shared avatar and cover");
    }
}
