using System.Text.Json;

namespace DreamFlow.Core;

// 每个页面实例只更新自己的恢复副本。写入串行，积压时只保留最新快照。
public sealed class DraftJournal(Profile profile, bool creation=false, Guid? chat=null)
{
    readonly object gate = new();
    readonly Guid id = Guid.NewGuid();
    Task? writer;
    internal Action? BeforeWrite { get; init; }
    string? latest;
    public bool Failed { get; private set; }

    static string Folder(Profile profile,bool creation,Guid? room) => room.HasValue
        ? Path.Combine(profile.Root,"Recovery","Private",room.Value.ToString("N")) : creation?Path.Combine(profile.Root,"Recovery","Creation"):
        Path.Combine(profile.Root,"Recovery");
    static string FileName(Profile profile, Guid id,bool creation,Guid? room=null) => Path.Combine(Folder(profile,creation,room), $"{id:N}.json");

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
                BeforeWrite?.Invoke();
                var path = FileName(profile, id,creation,chat);
                if (json == "null") File.Delete(path);
                else
                {
                    Directory.CreateDirectory(Folder(profile,creation,chat));
                    File.WriteAllText(path + ".new", json);
                    File.Move(path + ".new", path, true);
                }
                Failed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lock(gate)
                {
                    Failed=true;
                    if(latest!=null) continue;
                    // 保留失败快照供下一次冲刷重试，不在后台无限重写。
                    latest=json;
                    writer=null;
                    return;
                }
            }
        }
    }

    public bool Flush(TimeSpan limit)
    {
        Task? pending;
        lock(gate)
        {
            if(latest!=null && writer==null)writer=Task.Run(Drain);
            pending=writer;
        }
        if(pending!=null && !pending.Wait(limit))return false;
        lock(gate) return !Failed && latest==null && writer==null;
    }

    public record Copy(Guid Id, DateTime Time, Dictionary<string,string> Texts,string? Kind=null,Guid? DraftId=null,bool Newer=false);

    public static List<Copy> Read(Profile profile) => Read(profile,false);
    static List<Copy> Read(Profile profile,bool creation,Guid? room=null)
    {
        var result = new List<Copy>();
        if (!Directory.Exists(Folder(profile,creation,room))) return result;
        foreach (var file in Directory.EnumerateFiles(Folder(profile,creation,room), "*.json"))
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

    // 仅向作者展示待核对文字。没有写入手稿、恢复授权、恢复图片或重新发送的入口。
    public static List<Copy> ReadCreation(Profile profile)
    {
        var result=new List<Copy>();
        using var db=new Store(profile.Database);
        foreach(var copy in Read(profile,true))
        {
            var fields=copy.Texts;
            if(!fields.Remove("id",out var id) || !Guid.TryParse(id,out var key) || key==Guid.Empty ||
                !fields.Remove("revision",out var rev) || !Guid.TryParse(rev,out var revision) ||
                !fields.Remove("kind",out var kind) || kind is not ("person" or "world") || fields.Count==0) continue;
            var row=db.CreationDrafts.Find(key);
            if(row==null && revision!=Guid.Empty || row!=null && (row.Kind!=kind || row.Data==null)) continue;
            result.Add(copy with {Kind=kind,DraftId=key,Newer=row!=null && row.Revision!=revision});
        }
        return result;
    }

    public static List<Copy> ChatCopies(Profile profile,Guid room)=>Read(profile,false,room);
    public static void DiscardChat(Profile profile,Guid room,Guid id)=>File.Delete(FileName(profile,id,false,room));

    public static void Discard(Profile profile, Guid id,bool creation=false) => File.Delete(FileName(profile, id,creation));
}
