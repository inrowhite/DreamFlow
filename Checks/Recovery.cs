using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.Sqlite;

static class Recovery
{
    // 已交付的库只允许前进。用同一批样例从指定的历史结构开始，保留当前库继续做集成检查。
    public static Profile LegacyCopy(Profile source, string migration)
    {
        var legacy = new Profile(Path.Combine(source.Root, migration));
        foreach (var name in new[] { "Database", "Resources", "Temp", "Backups", "Logs" })
            Directory.CreateDirectory(Path.Combine(legacy.Root, name));
        using var db = new Store(source.Database);
        using var initial = new Store(legacy.Database);
        initial.GetService<IMigrator>().Migrate(migration);
        initial.Messages.AddRange(db.Messages.AsNoTracking());
        initial.Sources.AddRange(db.Sources.AsNoTracking());
        initial.SaveChanges();
        return legacy;
    }

    public static void Run(Profile profile, Action<bool, string> check)
    {
        Parallel.For(0, 6, i =>
        {
            using var db = new Store(profile.Database);
            db.Settings.Add(new($"parallel{i}", "ok"));
            db.SaveChanges();
        });
        using (var db = new Store(profile.Database))
        {
            check(db.Settings.Count(s => s.Id.StartsWith("parallel")) == 6, "concurrent writes");
            using var tx = db.Database.BeginTransaction();
            using var blocked = new Store(profile.Database);
            try
            {
                blocked.Database.ExecuteSqlRaw("UPDATE Settings SET Value='blocked'");
                throw new Exception("lock");
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 5) { check(true, "busy timeout"); }
            tx.Rollback();
        }

        profile = LegacyCopy(profile, "20261222000001_Initial");
        File.WriteAllText(Path.Combine(profile.Root, "Resources", "cover.txt"), "示例资源");
        var backups = Path.Combine(profile.Root, "Backups");
        var dbDir = Path.Combine(profile.Root, "Database");
        string unknown = Path.Combine(backups, "unrelated.partial");
        Directory.CreateDirectory(unknown);
        File.WriteAllText(Path.Combine(dbDir, "external.tmp"), "keep");
        try { Backup.Create(profile, availableBytes: 0); throw new Exception("space"); }
        catch (BackupSpaceException) { check(true, "space preflight"); }
        foreach (string point in new[] { "database", "copy", "manifest", "verify", "migration", "switch" })
        {
            try
            {
                Store.Initialize(profile, phase => { if (point == phase) throw new OperationCanceledException(); });
                throw new Exception(point);
            }
            catch (OperationCanceledException)
            {
                check(Directory.GetDirectories(backups, "*.partial").SequenceEqual([unknown]) &&
                    Directory.GetFiles(dbDir, "*.tmp").Select(Path.GetFileName).SequenceEqual(["external.tmp"]), "cleanup " + point);
                using var original = new Store(profile.Database);
                check(original.Database.GetAppliedMigrations().Count() == 1 && original.Messages.Count() == 7, point);
            }
        }
        var abandoned = Guid.NewGuid().ToString("N");
        var marker = Path.Combine(profile.Root, "Temp", $"dreamflow-{abandoned}.stage");
        File.WriteAllText(marker, "DreamFlow-stage-v1");
        var partial = Directory.CreateDirectory(Path.Combine(backups, abandoned + ".partial"));
        var candidate = Path.Combine(dbDir, abandoned + ".tmp");
        File.WriteAllText(candidate,"test");
        Store.Initialize(profile);
        check(!File.Exists(marker) && !File.Exists(candidate) && !Directory.Exists(partial.FullName) &&
            Directory.Exists(unknown) && File.Exists(Path.Combine(dbDir,"external.tmp")), "restart removes marked leftovers only");
        var saves = Directory.GetDirectories(Path.Combine(profile.Root, "Backups"))
            .Where(p => !p.EndsWith(".partial")).ToList();
        check(saves.Count == 3, "complete backups");
        foreach (var save in saves) Backup.Verify(save);
        var restored = new Profile(Path.Combine(profile.Root, "restored"));
        Directory.CreateDirectory(Path.GetDirectoryName(restored.Database)!);
        File.Copy(new Profile(saves[0]).Database, restored.Database);
        Directory.CreateDirectory(Path.Combine(restored.Root, "Resources"));
        string file = Path.Combine(restored.Root, "Resources", "cover.txt");
        File.Copy(Path.Combine(saves[0], "Resources", "cover.txt"), file);
        Store.Initialize(restored);
        using var recovered = new Store(restored.Database);
        check(recovered.Messages.Count() == 7 && File.ReadAllText(file) == "示例资源" &&
            recovered.Database.GetAppliedMigrations().SequenceEqual(recovered.Database.GetMigrations()), "upgrade restored copy");
        var manual = Backup.Create(profile);
        File.AppendAllText(Path.Combine(manual, "Resources", "cover.txt"), "changed");
        try { Backup.Verify(manual); throw new Exception("hash"); }
        catch (InvalidDataException) { check(true, "reject damaged backup"); }
    }
}
