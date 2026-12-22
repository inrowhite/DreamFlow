using System.Text.Json;

namespace DreamFlow.Core;

// 每个页面实例只更新自己的恢复副本。写入串行，积压时只保留最新快照。
public sealed class DraftJournal(Profile profile)
{
    readonly object gate = new();
    readonly Guid id = Guid.NewGuid();
    Task? writer;
    string? latest;
    public bool Failed { get; private set; }

    static string Folder(Profile profile) => Path.Combine(profile.Root, "Recovery");
    static string FileName(Profile profile, Guid id) => Path.Combine(Folder(profile), $"{id:N}.json");

    public void Queue(string json)
    {
        lock (gate)
        {
            latest = json;
            writer ??= Task.Run(Drain);
        }
    }

    void Drain()
    {
        while (true)
        {
            string json;
            lock (gate)
            {
                if (latest is null) { writer = null; return; }
                json = latest;
                latest = null;
            }
            try
            {
                var path = FileName(profile, id);
                if (json == "null") File.Delete(path);
                else
                {
                    Directory.CreateDirectory(Folder(profile));
                    File.WriteAllText(path + ".new", json);
                    File.Move(path + ".new", path, true);
                }
                Failed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed = true; }
        }
    }

    public bool Flush(TimeSpan limit)
    {
        Task? pending;
        lock (gate) pending = writer;
        return (pending?.Wait(limit) ?? true) && !Failed;
    }

    public record Copy(Guid Id, DateTime Time, Dictionary<string,string> Texts);

    public static List<Copy> Read(Profile profile)
    {
        var result = new List<Copy>();
        if (!Directory.Exists(Folder(profile))) return result;
        foreach (var file in Directory.EnumerateFiles(Folder(profile), "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var key)) continue;
            try
            {
                var texts = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(file));
                if (texts?.Count > 0) result.Add(new(key, File.GetLastWriteTimeUtc(file), texts));
            }
            catch (Exception e) when (e is JsonException or FileNotFoundException) { }
        }
        return result.OrderByDescending(item => item.Time).ToList();
    }

    public static void Discard(Profile profile, Guid id) => File.Delete(FileName(profile, id));
}
