using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;

namespace DreamFlow.Core;

public static class Backup
{
    record Entry(string Path, long Length, string Hash);
    record Manifest(int Format, string[] Migrations, Entry[] Files);

    // 资料库位置由用户选择。库内受管目录和文件都不能借联接越出该范围。
    static FileAttributes Local(string path)
    {
        var flags = File.GetAttributes(path);
        if (flags.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("备份不支持链接，请检查资料目录。");
        return flags;
    }

    static IEnumerable<string> Resources(string root)
    {
        foreach (var item in Directory.EnumerateFileSystemEntries(root))
        {
            var flags = Local(item);
            if (flags.HasFlag(FileAttributes.Directory))
            {
                foreach (var file in Resources(item)) yield return file;
            }
            else yield return item;
        }
    }

    static Entry Describe(string root, string file)
    {
        using var stream = File.OpenRead(file);
        return new(Path.GetRelativePath(root, file), stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
    }

    static SqliteConnection Open(string file, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = false, Mode = mode, DefaultTimeout = 2
        }.ToString());
        connection.Open();
        return connection;
    }

    static string[] Inspect(string file)
    {
        using var connection = Open(file, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if ((string?)command.ExecuteScalar() != "ok") throw new InvalidDataException();
        command.CommandText = "PRAGMA foreign_key_check";
        if (command.ExecuteScalar() != null) throw new InvalidDataException("数据库外键检查失败。");
        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
        var ids = new List<string>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) ids.Add(rows.GetString(0));
        using var store = new Store(file);
        if (ids.Count == 0 || !store.Database.GetMigrations().Take(ids.Count).SequenceEqual(ids))
            throw new InvalidDataException("数据库版本不兼容");
        if (ids.Contains("20261223000008_OwnershipIntegrity")) AuditOwners(connection);
        if (ids.Contains(ClockSchema.Id))
        {
            command.CommandText="""
                SELECT count(*) FROM ClockTargets t
                LEFT JOIN BranchClocks c ON c.Id=t.BranchId LEFT JOIN Worlds w ON w.Id=c.WorldId
                WHERE t.Id=1 AND (t.BranchId IS NULL OR (c.Purpose='life' AND w.Archived=0))
                """;
            if ((long)command.ExecuteScalar()! != 1) throw new InvalidDataException("后台时钟归属异常。");
        }
        if(ids.Contains(LifeSchema.Id))
        {
            command.CommandText="""
                SELECT 1 FROM LifeJobs j LEFT JOIN ModelCalls m ON j.TaskId=m.Id
                  WHERE (j.TaskId IS NOT NULL AND (m.Id IS NULL OR m.OperationId<>j.Id OR m.Digest<>j.Proof))
                  OR (j.ActorId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Instances WHERE Id=j.ActorId AND BranchId=j.BranchId))
                  OR (j.RoomId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM ConversationScopes WHERE Id=j.RoomId AND BranchId=j.BranchId))
                  LIMIT 1
                """;
            if(command.ExecuteScalar()!=null)throw new InvalidDataException("生活任务归属异常。");
        }
        if(ids.Contains(LifeDeliverySchema.Id))
        {
            command.CommandText="""
                SELECT 1 FROM LifeDeliveries d JOIN LifeJobs j ON j.Id=d.OperationId
                  WHERE j.TaskId IS NOT d.TaskId OR j.RoomId IS NOT d.RoomId OR j.ActorId IS NOT d.ActorId OR j.BranchId<>d.BranchId
                  OR NOT EXISTS (SELECT 1 FROM ModelCalls m WHERE m.Id=d.TaskId AND m.ResultId=d.ResultId)
                  OR (d."Group"=0 AND NOT EXISTS(SELECT 1 FROM ChatMessages m WHERE m.Id=d.Id AND m.ConversationId=d.RoomId
                        AND m.Sequence=d.Sequence AND m.SenderId=d.ActorId AND m.ResultId=d.ResultId))
                  OR (d."Group"=1 AND NOT EXISTS(SELECT 1 FROM GroupPosts m WHERE m.Id=d.Id AND m.ConversationId=d.RoomId
                        AND m.Sequence=d.Sequence AND m.SenderId=d.ActorId AND m.OperationId=d.GroupOperationId))
                  LIMIT 1
                """;
            if(command.ExecuteScalar()!=null)throw new InvalidDataException("生活消息与送达凭据不匹配。");
        }
        if(ids.Contains(SocialSchema.Id))
        {
            command.CommandText="""
                SELECT 1 FROM LifeTopics t JOIN LifeJobs j ON j.Id=t.Id
                WHERE j.RoomId IS NOT t.RoomId OR j.ActorId IS NOT t.ActorId OR j.BranchId<>t.BranchId
                   OR t.Kind<>'legacy' AND j.Source<>t.Topic
                   OR t.Silent=0 AND NOT EXISTS(SELECT 1 FROM LifeDeliveries d WHERE d.OperationId=t.Id)
                UNION ALL SELECT 1 FROM LifeDeliveries d LEFT JOIN LifeTopics t ON t.Id=d.OperationId
                  WHERE t.Id IS NULL OR t.Silent<>0 OR t.Kind<>'legacy' AND NOT EXISTS(
                    SELECT 1 FROM LifeLines l WHERE l.Id=d.Id AND l.BranchId=d.BranchId AND l.RoomId=d.RoomId)
                LIMIT 1
                """;
            if(command.ExecuteScalar()!=null)throw new InvalidDataException("生活话题与送达记录不匹配。");
        }
        if(ids.Contains(LifeRunSchema.Id))
        {
            command.CommandText="""
                SELECT 1 FROM LifeRuns r JOIN LifeJobs j ON j.Id=r.Id
                WHERE j.Kind<>'speak' OR r.LegacyEvent IS NOT NULL AND (
                  j.Source<>r.LegacyEvent OR NOT EXISTS(SELECT 1 FROM LifeOccurrences e
                    JOIN LifeExperiences k ON k.EventId=e.Id AND k.BranchId=e.BranchId
                    WHERE e.Id=r.LegacyEvent AND e.BranchId=j.BranchId AND e.State='occurred'
                      AND e.Public=1 AND k.ActorId=j.ActorId AND k.ToldBy IS NULL AND k.Learned IS NOT NULL))
                  OR r.MaxLines>0 AND EXISTS(SELECT 1 FROM LifeDeliveries d WHERE d.OperationId=j.Id AND d.Ordinal>r.MaxLines)
                UNION ALL SELECT 1 FROM LifeBatches b JOIN LifeJobs j ON j.Id=b.Id
                  WHERE j.Background<>1 OR j.Kind NOT IN ('opportunity','note')
                LIMIT 1
                """;
            if(command.ExecuteScalar()!=null)throw new InvalidDataException("生活轮次与来源不匹配。");
        }
        return ids.ToArray();
    }

    static void AuditOwners(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = OwnershipSchema.InvalidOwners + " LIMIT 1";
        using var row = command.ExecuteReader();
        if (!row.Read()) return;
        var id = Guid.TryParse(row.GetString(1), out var key) ? key.ToString() : "无效标识";
        throw new InvalidDataException($"资料归属异常（{row.GetString(0)}，{id}），已停止操作并保留原库。");
    }

    public static void Verify(string root)
    {
        var profile = new Profile(root);
        Staging.CheckProfile(profile);
        var path = Path.Combine(root, "manifest.json");
        Local(path);
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path))!;
        var files = Resources(Path.Combine(root, "Resources")).Prepend(profile.Database);
        if (manifest.Format != 1 || !manifest.Migrations.SequenceEqual(Inspect(profile.Database)) ||
            !files.Select(f => Describe(root, f)).OrderBy(x => x.Path, StringComparer.Ordinal)
                .SequenceEqual(manifest.Files.OrderBy(x => x.Path, StringComparer.Ordinal)))
            throw new InvalidDataException("副本校验失败");
        if (manifest.Migrations.Contains("20261223000009_Visuals"))
        {
            using var db=new Store(profile.Database);
            var entries=manifest.Files.ToDictionary(e=>e.Path);
            foreach (var asset in db.Assets.AsNoTracking())
                if (!entries.TryGetValue(Images.Relative(asset.Hash), out var item) ||
                    item.Length!=asset.Bytes || item.Hash!=asset.Hash)
                    throw new InvalidDataException("原图缺失或损坏，已停止备份。");
        }
    }

    public static string Create(Profile profile, Action<string>? stage = null, long? availableBytes = null)
    {
        lock (Writes.Gate)
        {
            Staging.CheckProfile(profile);
            var name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            string final = Path.Combine(profile.Root, "Backups", name);
            var resources = Resources(Path.Combine(profile.Root, "Resources")).ToArray();
            long bytes = new FileInfo(profile.Database).Length + resources.Sum(f => new FileInfo(f).Length);
            if (File.Exists(profile.Database + "-wal")) bytes += new FileInfo(profile.Database + "-wal").Length;
            using var staging = Staging.Begin(profile, bytes, availableBytes);
            var copy = new Profile(staging.Partial);
            Directory.CreateDirectory(Path.GetDirectoryName(copy.Database)!);
            Directory.CreateDirectory(Path.Combine(copy.Root, "Resources"));
            using (var source = Open(profile.Database, SqliteOpenMode.ReadOnly))
            using (var destination = Open(copy.Database, SqliteOpenMode.ReadWriteCreate))
                source.BackupDatabase(destination);
            stage?.Invoke("database");
            var entries = new List<Entry> { Describe(copy.Root, copy.Database) };
            foreach (var file in resources)
            {
                var entry = Describe(profile.Root, file);
                var target = Path.Combine(copy.Root, entry.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
                entries.Add(entry);
                stage?.Invoke("copy");
            }
            var manifest = new Manifest(1, Inspect(copy.Database), entries.ToArray());
            stage?.Invoke("manifest");
            File.WriteAllText(Path.Combine(copy.Root, "manifest.json"), JsonSerializer.Serialize(manifest));
            stage?.Invoke("verify");
            Verify(copy.Root);
            Directory.Move(copy.Root, final);
            return final;
        }
    }

    internal static void Upgrade(Profile profile, Action<string>? stage)
    {
        var versions = Inspect(profile.Database);
        using var db = new Store(profile.Database);
        if (versions.SequenceEqual(db.Database.GetMigrations())) return;
        string backup = Create(profile, stage);
        using var staging = Staging.Begin(profile, new FileInfo(new Profile(backup).Database).Length);
        var candidate = staging.Candidate;
        File.Copy(new Profile(backup).Database, candidate);
        if (versions[^1] == "20261223000007_People")
        {
            using var source = Open(candidate, SqliteOpenMode.ReadOnly);
            AuditOwners(source);
        }
        using (var next = new Store(candidate)) next.Database.Migrate();
        stage?.Invoke("migration");
        if (!Inspect(candidate).SequenceEqual(db.Database.GetMigrations())) throw new InvalidDataException();
        foreach (var file in new[] { candidate, profile.Database })
        {
            using var connection = Open(file, SqliteOpenMode.ReadWrite);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=DELETE";
            if ((string?)cmd.ExecuteScalar() != "delete") throw new IOException();
        }
        stage?.Invoke("switch");
        File.Replace(candidate, profile.Database, null);
    }
}
