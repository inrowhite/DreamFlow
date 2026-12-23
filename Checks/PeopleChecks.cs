using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

static class PeopleChecks
{
    public static void Run(Profile parent, Action<bool,string> check)
    {
        Upgrade(parent,check);
        var p = new Profile(Path.Combine(parent.Root,"people"));
        Store.Initialize(p);
        var people = new People(p);
        var worlds = new Worlds(p);
        PersonCommand Cmd(string action, Guid? id=null) => new(Guid.NewGuid(),people.Read().Revision,action,id);
        WorldInfo World(Guid id) => worlds.List().Single(w => w.Id == id);
        CharacterInstance Find(Guid id) => people.Read().Instances.Single(i => i.Id == id);
        CardText Latest(Guid id) => people.Read().Revisions.First(r => r.CardId == id);
        void Reject(PersonCommand cmd, string label)
        {
            try { people.Apply(cmd); throw new Exception(label); }
            catch (CatalogError) { check(true,label); }
        }

        var create = Cmd("prototype") with { Name="沈清霜", Text="剑修" };
        var proto = people.Apply(create);
        check(people.Apply(create)==proto && worlds.List().Length==0,"prototype replay without a world");
        Reject(create with { Name="另一人" },"changed replay");
        Reject(Cmd("place",proto),"no direct prototype placement");
        var start = Writes.Run(p, db => Worlds.EnsureDefault(db,"life"));
        var w = start.WorldId;
        var life = World(w).Branches.Single();
        var env = life.Environments.Single().Id;
        var author = people.Read().Instances.Single();
        var story = Writes.Run(p, db => Worlds.EnsureDefault(db,"creation",w)).BranchId!.Value;
        check(author.EnvironmentId==env && author.Participation=="local" && people.Read().Instances.Single()==author,
            "default life user only");
        var card = people.Apply(Cmd("version",proto) with { WorldId=w, Name="清霜" });
        var old = Latest(card);
        people.Apply(Cmd("edit",proto) with { Name="沈师姐", Text="旧山门" });
        check(old.Text=="剑修" && old==Latest(card),"independent world version");
        Reject(Cmd("place",card) with { BranchId=life.Id },"life requires environment");
        Reject(Cmd("place",card) with { BranchId=story, EnvironmentId=env },"creation excludes environment");
        var writer = people.Apply(Cmd("place",card) with { BranchId=story });
        var a = people.Apply(Cmd("place",card) with { BranchId=life.Id, EnvironmentId=env });
        var b = people.Apply(Cmd("place",card) with { BranchId=life.Id, EnvironmentId=env });
        var stale = Cmd("edit",card) with { Name="旧稿" };
        people.Apply(Cmd("instance",a) with { BranchId=life.Id, Name="阿霜",Text="闭关中" });
        Reject(stale,"stale roster rejected");
        people.Apply(Cmd("edit",card) with { Name="沈掌门", Text="掌门" });
        var latest = Latest(card);
        check(latest.Number==2 && latest.SourceRevisionId==old.Id && Find(a).CardRevisionId==old.Id,
            "version edit keeps pinned revision");
        var apply = Cmd("apply",card) with { OtherId=latest.Id, Selected=[a,author.Id] };
        Reject(apply,"foreign selection rejected");
        check(Find(a).CardRevisionId==old.Id,"mixed apply rolls back");
        Reject(apply with { OtherId=old.Id, Selected=[a] },"outdated target rejected");
        people.Apply(apply with { Selected=[a] });
        check(Find(a) is { Alias:"阿霜", Notes:"闭关中" } && Find(a).CardRevisionId==latest.Id &&
            Find(b).CardRevisionId==old.Id && Find(writer).CardRevisionId==old.Id,"apply preserves instance state and siblings");
        Reject(Cmd("relation",a) with { BranchId=life.Id,OtherId=writer,Mode="fact",Text="师徒" },"cross branch relation blocked");
        people.Apply(Cmd("relation",a) with { BranchId=life.Id,OtherId=author.Id,Mode="attitude",Text="好奇" });
        var attitude = people.Read().Relations.Single();
        people.Apply(Cmd("editRelation",a) with { BranchId=life.Id,OtherId=author.Id,Mode="attitude",
            RelationId=attitude.Id,Text="信任" });
        people.Apply(Cmd("relation",a) with { BranchId=life.Id,OtherId=b,Mode="fact",Text="同门" });
        people.Apply(Cmd("profile") with { Name="白",Text="行者" });
        var identity = Cmd("identity",author.Id) with { BranchId=life.Id,Mode="local",EnvironmentId=env };
        people.Apply(identity with { Name="小白", Text="" });
        var clone = worlds.Apply(new(Guid.NewGuid(),"clone",w,World(w).Revision,"分身",BranchId:life.Id,
            PeopleRevision:World(w).PeopleRevision)).BranchId!.Value;
        var copied = people.Read().Instances.Where(i => i.BranchId==clone).ToArray();
        var user = copied.Single(i => i.SourceInstanceId==author.Id);
        var twin = copied.Single(i => i.SourceInstanceId==a);
        check(user is { Alias:"小白", Notes:"" } && user.EnvironmentId!=env && user.EnvironmentId==twin.EnvironmentId &&
            twin.CardRevisionId==latest.Id && twin.AuthorizationRevision!=Find(a).AuthorizationRevision &&
            people.Read().Relations.Any(r => r.FromId==twin.Id && r.ToId==user.Id && r.SourceRelationId==attitude.Id &&
                r.Description=="信任"),"clone remaps user, environment and relations");
        Reject(Cmd("identity",user.Id) with { BranchId=clone,Mode="local",EnvironmentId=env },"foreign user environment");
        people.Apply(identity with { OperationId=Guid.NewGuid(), Revision=people.Read().Revision });
        people.Apply(Cmd("profile") with { Name="白夜",Text="旅人" });
        var personal = people.Read(true);
        check(Find(user.Id)==user && Find(author.Id) is { Alias:null,Notes:null } &&
            personal.Profile.Nickname=="白夜" && personal.Cards.Length+personal.Revisions.Length+personal.Relations.Length==0 &&
            personal.Instances.All(i=>i.CardRevisionId==null),"reset inheritance, explicit blank and isolated profile view");

        using (var db = new Store(p.Database))
        {
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            db.ConversationScopes.AddRange(new ConversationScope(first,life.Id,0),new ConversationScope(second,life.Id,0));
            db.ConversationMembers.AddRange(new ConversationMember(Guid.NewGuid(),first,life.Id,a,"师姐"),
                new ConversationMember(Guid.NewGuid(),second,life.Id,a,null),new ConversationMember(Guid.NewGuid(),first,life.Id,b,null));
            db.SaveChanges();
            check(db.ConversationMembers.Count(m=>m.InstanceId==a)==2,"reuse in two conversations, siblings coexist");
            db.ConversationMembers.Add(new(Guid.NewGuid(),second,life.Id,twin.Id,null));
            try { db.SaveChanges(); throw new Exception("foreign member"); }
            catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode:19 })
            { check(true,"member composite key rejects foreign branch"); }
        }

        var copy = worlds.Apply(new(Guid.NewGuid(),"copy",w,World(w).Revision,"平行",IncludeBranches:true,
            PeopleRevision:World(w).PeopleRevision));
        var target = people.Read().Cards.Single(c => c.WorldId==copy.WorldId);
        var pinned = people.Read().Instances.Single(i=>i.SourceInstanceId==b && i.BranchId!=clone);
        check(target.PrototypeId==proto && Latest(target.Id).SourceRevisionId==latest.Id && pinned.CardRevisionId!=old.Id &&
            people.Read().Revisions.Single(r=>r.Id==pinned.CardRevisionId).SourceRevisionId==old.Id,"world copy maps latest and pinned");
        people.Apply(Cmd("edit",target.Id) with { Name="平行人物" });
        check(Latest(card)==latest,"copy edits independent");
        var space = worlds.Apply(new(Guid.NewGuid(),"create",Name:"听雨阁",IsSpace:true,
            Sources:[World(w).Settings.Id,World(copy.WorldId).Settings.Id]));
        var cross = World(space.WorldId).Branches.Single();
        var crossUser = people.Read().Instances.Single(i=>i.BranchId==cross.Id);
        check(crossUser is { Participation:"remote",EnvironmentId:null },"cross user remote default");
        var area = cross.Environments.First().Id;
        Reject(Cmd("place",card) with { BranchId=cross.Id, EnvironmentId=area },"cross world placement requires copy");
        var crossCard = people.Apply(Cmd("version",card) with { WorldId=space.WorldId,Name="剑客" });
        var visitor = people.Apply(Cmd("place",crossCard) with { BranchId=cross.Id,EnvironmentId=area });
        Reject(Cmd("identity",crossUser.Id) with { BranchId=cross.Id,Mode="independent",EnvironmentId=area },"remote excludes local");
        people.Apply(Cmd("identity",crossUser.Id) with { BranchId=cross.Id,Mode="local",EnvironmentId=area });
        var spaceCopy = worlds.Apply(new(Guid.NewGuid(),"clone",space.WorldId,World(space.WorldId).Revision,
            "另一条生活线",BranchId:cross.Id,PeopleRevision:World(space.WorldId).PeopleRevision));
        var isolated = World(space.WorldId).Branches.Single(b=>b.Id==spaceCopy.BranchId);
        var remapped = isolated.Environments.Single(e=>e.SourceEnvironmentId==area);
        var guests = people.Read().Instances.Where(i=>i.BranchId==isolated.Id).ToArray();
        check(guests.Length==2 && guests.All(i=>i.EnvironmentId==remapped.Id && i.EnvironmentId!=area) &&
            guests.Any(i=>i.SourceInstanceId==visitor) && guests.Any(i=>i.SourceInstanceId==crossUser.Id),
            "space clone maps both user and character by source environment");
        var request = Cmd("instance",visitor) with { BranchId=cross.Id };
        int accepted = 0;
        Parallel.For(0,2,index =>
        {
            try
            {
                people.Apply(request with { OperationId=Guid.NewGuid(), Name="访客"+index });
                Interlocked.Increment(ref accepted);
            }
            catch (CatalogError) { }
        });
        check(accepted==1 && Find(visitor).Alias!=null && Find(guests.Single(i=>i.SourceInstanceId==visitor).Id).Alias==null,
            "concurrent instance edits cannot overwrite or change clone");
        worlds.Apply(new(Guid.NewGuid(),"archive",w,World(w).Revision));
        Reject(Cmd("edit",card) with { Name="不可写" },"archived world protected");
        check(Find(crossUser.Id).EnvironmentId==area && Latest(crossCard).Text==latest.Text,"independent space after archive");
        Backup.Verify(Backup.Create(p));
        Store.Initialize(p);
        using var verify = new Store(p.Database);
        check(verify.ProfileFragments.All(f=>f.LocalOnly && f.Visibility=="unclassified") &&
            verify.ProfileFragments.Any(f=>f.SourceFragmentId!=null) && verify.ConversationMembers.Count()==3 &&
            verify.Instances.Find(a)?.CardRevisionId==latest.Id,"local fragments, no copied memberships, restart stable");
    }

    static void Upgrade(Profile parent, Action<bool,string> check)
    {
        var p = new Profile(Path.Combine(parent.Root,"preview1"));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        using (var db = new Store(p.Database))
        {
            db.GetService<IMigrator>().Migrate("20261223000006_Worlds");
            var source = Guid.NewGuid();
            foreach (var space in new[]{false,true})
            {
                var world = Guid.NewGuid();
                var branch = Guid.NewGuid();
                db.Worlds.Add(new(world,Guid.NewGuid(),space,false,false,null,1));
                db.WorldRevisions.Add(new(space ? Guid.NewGuid() : source,world,1,"旧世界","",""));
                db.Branches.Add(new(branch,world,"生活","life",true,null,Guid.NewGuid(),0));
                db.LifeEnvironments.Add(new(Guid.NewGuid(),branch,source,null));
            }
            db.SaveChanges();
        }
        try { Store.Initialize(p,stage=>{if(stage=="migration") throw new OperationCanceledException();}); throw new Exception("missing fault"); }
        catch (OperationCanceledException)
        {
            using var original = new Store(p.Database);
            check(original.Database.GetAppliedMigrations().Count()==6 && original.Branches.Count()==2,"preview.1 retained on upgrade failure");
        }
        Store.Initialize(p);
        var users = new People(p).Read().Instances;
        Store.Initialize(p);
        check(users.Length==2 && users.Single(i=>i.Participation=="local").EnvironmentId!=null &&
            users.Single(i=>i.Participation=="remote").EnvironmentId==null &&
            users.All(i=>new People(p).Read().Instances.Contains(i)),"preview.1 backfill stable after restart");
    }
}
