using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;

namespace DreamFlow.Core;

public static class Backup
{
    public static readonly object Gate = new();
    record Entry(string Path, long Length, string Hash);
    record Manifest(int Format, string[] Migrations, Entry[] Files);

    static IEnumerable<string> Resources(string root)
    {
        foreach (var item in Directory.EnumerateFileSystemEntries(root))
        {
            var flags = File.GetAttributes(item);
            if (flags.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持链接");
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
        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
        using var rows = command.ExecuteReader();
        var ids = new List<string>();
        while (rows.Read()) ids.Add(rows.GetString(0));
        using var store = new Store(file);
        if (ids.Count == 0 || !store.Database.GetMigrations().Take(ids.Count).SequenceEqual(ids))
            throw new InvalidDataException("数据库版本不兼容");
        return ids.ToArray();
    }

    public static void Verify(string root)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(root, "manifest.json")))!;
        var profile = new Profile(root);
        var files = Resources(Path.Combine(root, "Resources")).Prepend(profile.Database);
        if (manifest.Format != 1 || !manifest.Migrations.SequenceEqual(Inspect(profile.Database)) ||
            !files.Select(f => Describe(root, f)).OrderBy(x => x.Path, StringComparer.Ordinal)
                .SequenceEqual(manifest.Files.OrderBy(x => x.Path, StringComparer.Ordinal)))
            throw new InvalidDataException("副本校验失败");
    }

    public static string Create(Profile profile, Action<string>? stage = null, long? availableBytes = null)
    {
        lock (Gate)
        {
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
