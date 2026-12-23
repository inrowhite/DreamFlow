using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

static class WorldChecks
{
    public static void Run(Profile parent, Action<bool,string> check)
    {
        var p = new Profile(Path.Combine(parent.Root, "worlds"));
        Store.Initialize(p);
        var catalog = new Worlds(p);
        void Reject(Action change, string label)
        {
            try { change(); throw new Exception(label); }
            catch (CatalogError) { check(true, label); }
        }
        WorldInfo Read(Guid id) => catalog.List().Single(w => w.Id == id);
        WorldCommand Command(WorldInfo w, string action, string name = "") =>
            new(Guid.NewGuid(), action, w.Id, w.Revision, name,
                PeopleRevision:action is "copy" or "clone" ? w.PeopleRevision : null);

        check(catalog.List().Length == 0, "empty catalog does not create a world");
        var results = new WorldResult[10];
        Parallel.For(0, results.Length, i => results[i] = Writes.Run(p,
            db => Worlds.EnsureDefault(db, i % 2 == 0 ? "creation" : "life")));
        var first = catalog.List().Single();
        check(results.Distinct().Count() == 2 && first.Branches.Length == 2 &&
            first.Branches.All(b => b.IsDefault && b.Environments.Length == (b.Purpose == "life" ? 1 : 0)),
            "concurrent default entries share world and purpose");
        var manual = new WorldCommand(Guid.NewGuid(), "create", Name:"九州仙途", Background:"旧背景", IsMain:true);
        var origin = catalog.Apply(manual);
        check(catalog.Apply(manual) == origin && Read(origin.WorldId) is { IsMain:true, Branches.Length:0 },
            "manual world is branchless and save is idempotent");
        Reject(() => catalog.Apply(manual with { Name="改名" }), "reject changed operation replay");
        var world = Read(origin.WorldId);
        var branch = catalog.Apply(Command(world, "branch", "生活线") with { Purpose="life" });
        Reject(() => catalog.Apply(Command(world, "edit", "过期")), "reject stale world edit");
        world = Read(world.Id);
        var clone = catalog.Apply(Command(world, "clone", "副本") with { BranchId=branch.BranchId });
        var updated = Read(world.Id);
        var old = updated.Branches.Single(b => b.Id == branch.BranchId);
        var copied = updated.Branches.Single(b => b.Id == clone.BranchId);
        check(copied.SourceBranchId == old.Id && copied.Environments.Single().SourceEnvironmentId == old.Environments.Single().Id
            && !copied.IsDefault, "branch copy remaps environments");
        catalog.Apply(Command(updated, "default") with { BranchId=copied.Id });
        check(Writes.Run(p, db => Worlds.EnsureDefault(db,"life",world.Id)) == clone &&
            Writes.Run(p, db => Worlds.EnsureDefault(db,"life",world.Id,old.Id)) == branch, "default and explicit reuse");
        Reject(() => Writes.Run(p, db => Worlds.EnsureDefault(db,"creation",world.Id,old.Id)), "wrong purpose rejected");
        Reject(() => catalog.Apply(Command(Read(world.Id), "clone","越界") with { BranchId=first.Branches[0].Id }),
            "cross-world branch rejected");
        var space = catalog.Apply(new(Guid.NewGuid(),"create",Name:"听雨阁",IsSpace:true,
            Sources:[world.Settings.Id,first.Settings.Id]));
        var spaceInfo = Read(space.WorldId);
        Reject(() => catalog.Apply(Command(spaceInfo,"branch","创作") with { Purpose="creation" }), "no creation in space");
        var copy = catalog.Apply(Command(spaceInfo,"copy","平行听雨阁") with { IncludeBranches=true });
        var parallel = Read(copy.WorldId);
        var envs = parallel.Branches.Single().Environments;
        check(parallel.IsSpace && parallel.Source?.RevisionId == spaceInfo.Settings.Id && envs.Length == 2 &&
            envs.All(e => spaceInfo.Branches.Single().Environments.Any(s => s.Id == e.SourceEnvironmentId &&
                s.Source == e.Source && s.Id != e.Id)), "copy space retains fixed sources and new ids");
        var before = Read(world.Id);
        catalog.Apply(Command(before,"edit","新九州") with { Rules="新规则" });
        var latest = Read(world.Id);
        check(latest.Settings.Number == 2 && latest.Settings.Id != before.Settings.Id, "world revisions immutable");
        Reject(() => catalog.Apply(new(Guid.NewGuid(), "create",Name:"过期来源",IsSpace:true,Sources:[before.Settings.Id])),
            "reject stale source selection");
        catalog.Apply(Command(latest,"archive"));
        check(Read(world.Id).Archived && Read(space.WorldId).Branches[0].Environments.Any(e =>
            e.Source.Name == "九州仙途") && catalog.List().Length == 4, "archive preserves space, failed create rolls back");
        Reject(() => Writes.Run(p, db => Worlds.EnsureDefault(db,"life",world.Id)), "archived world rejects implicit use");
        catalog.Apply(Command(Read(world.Id),"restore"));
        check(!Read(world.Id).Archived && Read(world.Id).Branches.Length == 2, "restore without losing branches");
        Backup.Verify(Backup.Create(p));
        Store.Initialize(p);
        check(Read(copy.WorldId).Branches.Single().Id == parallel.Branches.Single().Id, "stable ids after backup and restart");

        var afterEdit = Read(world.Id);
        var staleClone = Command(afterEdit,"clone","固定旧稿") with { BranchId=old.Id };
        var staleCopy = Command(afterEdit,"copy","独立世界") with { IncludeBranches=true };
        var people = new People(p);
        var prototype = new PersonCommand(Guid.NewGuid(),people.Read().Revision,"prototype",Name:"原型");
        var root = people.Apply(prototype);
        people.Apply(new(Guid.NewGuid(),people.Read().Revision,"version",root,world.Id,Name:"新加入"));
        Reject(()=>catalog.Apply(staleClone),"stale branch copy after character edit");
        Reject(()=>catalog.Apply(staleCopy),"stale world copy after character edit");
        Reject(()=>catalog.Apply(staleCopy with { PeopleRevision=null }),"old unfinished copy needs review");
        check(Read(world.Id).Branches.Length==2 && catalog.List().Length==4, "stale copies rolled back");
        var freshClone = staleClone with { OperationId=Guid.NewGuid(),PeopleRevision=Read(world.Id).PeopleRevision };
        var pinnedClone = catalog.Apply(freshClone);
        var cloned = Read(world.Id).Branches.Single(b=>b.Id==pinnedClone.BranchId).Environments.Single();
        check(cloned.Source==old.Environments.Single().Source && cloned.SourceEnvironmentId==old.Environments.Single().Id,
            "ordinary clone stays on first world revision after edit");
        catalog.Apply(Command(Read(world.Id),"branch","新版生活") with { Purpose="life" });
        var freshCopy = Command(Read(world.Id),"copy","独立世界") with { IncludeBranches=true };
        var mapped = catalog.Apply(freshCopy);
        var fork = Read(mapped.WorldId);
        var mappedEnvs = fork.Branches.SelectMany(b=>b.Environments).ToArray();
        check(mappedEnvs.Length==4 && mappedEnvs.All(e=>e.Source.WorldId==mapped.WorldId && e.SourceEnvironmentId!=null)
            && mappedEnvs.Count(e=>e.Source.RevisionId==fork.Settings.Id)==1 &&
            mappedEnvs.Where(e=>e.Source.Number==1).Select(e=>e.Source.RevisionId).Distinct().Count()==1 &&
            fork.Settings.Name=="独立世界" && fork.Settings.Rules=="新规则" &&
            people.Read().Cards.Count(c=>c.WorldId==fork.Id)==1,"map current and pinned environments once in new world");
        Store.Initialize(p);
        check(new Worlds(p).Apply(freshCopy)==mapped && new Worlds(p).Apply(freshClone)==pinnedClone &&
            new People(p).Apply(prototype)==root && new Worlds(p).Apply(manual)==origin,
            "copy and person replay precede revision checks after restart");

        var previous = new Profile(Path.Combine(parent.Root, "previous"));
        Directory.CreateDirectory(Path.GetDirectoryName(previous.Database)!);
        const string legacy = """{"schema":1,"drafts":{"1/demo-1/life":{"text":"旧草稿"}}}""";
        var charge = new Charge(Guid.NewGuid(), new DateOnly(2026,12,23), """{"legacy":true}""", "pending","结果不明");
        using (var db = new Store(previous.Database))
        {
            db.GetService<IMigrator>().Migrate("20261222000005_OnlineCharges");
            db.Charges(true).Add(charge);
            db.Settings.Add(new("workspace",legacy));
            db.Settings.Add(new("online.budget","{}"));
            db.SaveChanges();
        }
        foreach (var point in new[]{"migration","switch"})
        {
            try
            {
                Store.Initialize(previous, step => { if (step == point) throw new OperationCanceledException(); });
                throw new Exception("missing fault");
            }
            catch (OperationCanceledException)
            {
                using var oldDb = new Store(previous.Database);
                check(oldDb.Database.GetAppliedMigrations().Count() == 5 && oldDb.Charges(true).Single() == charge &&
                    oldDb.Settings.Find("workspace")?.Value == legacy, "alpha.2 untouched after " + point);
            }
        }
        Store.Initialize(previous);
        using var upgraded = new Store(previous.Database);
        check(!upgraded.Worlds.Any() && upgraded.Charges(true).Single() == charge &&
            upgraded.Settings.Find("online.budget")?.Value == "{}" && upgraded.Settings.Find("workspace")?.Value == legacy,
            "alpha.2 upgrade preserves raw snapshot and settings");

        // 让第六次迁移在执行 SQL 的中途失败，区别于迁移完成后注入的切换故障。
        var collision = new Profile(Path.Combine(parent.Root, "migration-collision"));
        Directory.CreateDirectory(Path.GetDirectoryName(collision.Database)!);
        using (var seed = new Store(collision.Database))
        {
            seed.GetService<IMigrator>().Migrate("20261222000005_OnlineCharges");
            seed.Database.ExecuteSqlRaw("CREATE TABLE Branches (Marker TEXT)");
            seed.Settings.Add(new("workspace",legacy));
            seed.Charges(true).Add(charge);
            seed.SaveChanges();
        }
        try { Store.Initialize(collision); throw new Exception("expected schema collision"); }
        catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteErrorCode == 1 &&
            error.Message.Contains("Branches",StringComparison.OrdinalIgnoreCase))
        {
            using var original = new Store(collision.Database);
            check(original.Database.GetAppliedMigrations().Count()==5 && original.Charges(true).Single()==charge &&
                original.Settings.Find("workspace")?.Value==legacy &&
                original.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE name='Worlds'").Single()==0,
                "DDL failure leaves original alpha.2 schema intact");
            var directory = Directory.GetDirectories(Path.Combine(collision.Root,"Backups")).Single();
            Backup.Verify(directory);
            using var fallback = new Store(new Profile(directory).Database);
            check(fallback.Charges(true).Single()==charge && fallback.Settings.Find("workspace")?.Value==legacy,
                "verified backup readable after DDL failure");
        }
    }
}
