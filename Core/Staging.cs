namespace DreamFlow.Core;

public sealed class BackupSpaceException : IOException
{
    public BackupSpaceException() : base("可用空间不足，请释放资料所在磁盘的空间后重试。") { }

    public static bool Matches(Exception error) =>
        error is BackupSpaceException or Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 }
        || error is IOException && (error.HResult & 0xffff) is 39 or 112;
}

// 标记只记录本次操作的随机标识，不接受外部路径。启动时已持有资料库独占锁。
internal sealed class Staging : IDisposable
{
    // 只检查资料库内部受管路径。首次创建时目录、数据库或 SQLite 侧文件可能还不存在。
    // 必须在清理残留、检查旧库和新建数据库之前完成，不能等到开始复制才拒绝联接。
    internal static void CheckProfile(Profile profile)
    {
        static void Check(string path)
        {
            try
            {
                if (Linked(path)) throw new IOException("资料库内部不支持链接，请检查资料目录。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        foreach (var dir in new[] { "Database", "Resources", "Backups", "Temp", "Logs" })
            Check(Path.Combine(profile.Root, dir));
        Check(Path.Combine(profile.Root, "Resources", "Images"));
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            Check(profile.Database + suffix);
    }

    readonly string marker;
    public string Partial { get; }
    public string Candidate { get; }
    readonly Profile profile;

    Staging(Profile profile, Guid id)
    {
        this.profile = profile;
        marker = Path.Combine(profile.Root, "Temp", $"dreamflow-{id:N}.stage");
        Partial = Path.Combine(profile.Root, "Backups", $"{id:N}.partial");
        Candidate = Path.Combine(profile.Root, "Database", $"{id:N}.tmp");
    }

    public static Staging Begin(Profile profile, long bytes, long? available = null)
    {
        var free = available ?? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(profile.Root))!).AvailableFreeSpace;
        if (free < bytes) throw new BackupSpaceException();
        var stage = new Staging(profile, Guid.NewGuid());
        using var mark = File.Open(stage.marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        mark.Write("DreamFlow-stage-v1"u8);
        return stage;
    }

    public static void Recover(Profile profile)
    {
        var folder = Path.Combine(profile.Root, "Temp");
        if (Linked(folder)) return;
        foreach (string file in Directory.EnumerateFiles(folder, "dreamflow-*.stage"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length == 42 && Guid.TryParseExact(name[10..], "N", out var id))
                new Staging(profile, id).Dispose();
        }
    }

    static bool Linked(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    static bool TreeIsLocal(string path)
    {
        if (Linked(path)) return false;
        foreach (var item in Directory.EnumerateFileSystemEntries(path))
            if (Linked(item) || Directory.Exists(item) && !TreeIsLocal(item)) return false;
        return true;
    }

    public void Dispose()
    {
        try
        {
            if (new[] { "Temp", "Database", "Backups" }.Any(dir => Linked(Path.Combine(profile.Root, dir)))
                || Linked(marker) || new FileInfo(marker).Length != 18 || File.ReadAllText(marker) != "DreamFlow-stage-v1")
                return;
            if (Directory.Exists(Partial))
            {
                if (!TreeIsLocal(Partial)) return;
                Directory.Delete(Partial, true);
            }
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                var file = Candidate + suffix;
                if (File.Exists(file) && !Linked(file)) File.Delete(file);
            }
            File.Delete(marker);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 保留标记，下次启动再尝试，不能掩盖原始异常。
        }
    }
}
