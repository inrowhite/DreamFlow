using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record Workspace(long Revision, JsonElement? State, Guid OperationId = default,
    bool PreserveOriginal = false, bool Invalid = false)
{
    static long RevisionOf(Store store) => long.Parse(store.Settings.Single(s => s.Id == "revision").Value);

    public static Workspace Read(Profile profile)
    {
        lock (Backup.Gate)
        {
            using var store = new Store(profile.Database);
            string? json = store.Settings.Find("workspace")?.Value;
            var revision = RevisionOf(store);
            var last = Guid.TryParse(store.Settings.Find("lastOperation")?.Value, out var id) ? id : Guid.Empty;
            if (json is null) return new(revision, null, last);
            try
            {
                var state = JsonSerializer.Deserialize<JsonElement>(json);
                return new(revision, state, last, Invalid: state.ValueKind != JsonValueKind.Object);
            }
            catch (JsonException) { return new(revision, null, last, Invalid: true); }
        }
    }

    public bool Save(Profile profile)
    {
        lock (Backup.Gate)
        {
            using var store = new Store(profile.Database);
            using var tx = store.Database.BeginTransaction();
            if (State is not { ValueKind: JsonValueKind.Object }) return false;
            var current = RevisionOf(store);
            if (OperationId != Guid.Empty && store.Settings.Find("lastOperation")?.Value == OperationId.ToString())
                return current == Revision + 1 && store.Settings.Find("workspace")?.Value == State.Value.GetRawText();
            if (current != Revision) return false;
            if (PreserveOriginal && store.Settings.Find("workspace")?.Value is string original)
                Write(store, $"workspace.original.{Revision}", original);
            Write(store, "lastOperation", OperationId.ToString());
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
