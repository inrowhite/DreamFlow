using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record Workspace(long Revision, JsonElement? State)
{
    static long RevisionOf(Store store) => long.Parse(store.Settings.Single(s => s.Id == "revision").Value);

    public static Workspace Read(Profile profile)
    {
        lock (Backup.Gate)
        {
            using var store = new Store(profile.Database);
            string? json = store.Settings.Find("workspace")?.Value;
            return new(RevisionOf(store), json is null ? null : JsonSerializer.Deserialize<JsonElement>(json));
        }
    }

    public bool Save(Profile profile)
    {
        lock (Backup.Gate)
        {
            using var store = new Store(profile.Database);
            using var tx = store.Database.BeginTransaction();
            if (RevisionOf(store) != Revision || State is not { ValueKind: JsonValueKind.Object }) return false;
            Write(store, "workspace", State.Value.GetRawText());
            Write(store, "revision", (Revision + 1).ToString());
            store.SaveChanges();
            tx.Commit();
            return true;
        }
    }

    public static void Write(Store store, string id, string value)
    {
        var previous = store.Settings.Find(id);
        if (previous is null) store.Settings.Add(new(id, value));
        else store.Entry(previous).Property(s => s.Value).CurrentValue = value;
    }
}
