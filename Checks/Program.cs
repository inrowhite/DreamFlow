using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

if(args is ["--director-cut",var pointName])
{
    await DirectorRecovery.Child(pointName);
    return;
}
if(args is ["--social-child",var socialRoot])
{
    await SocialChecks.Child(socialRoot);
    return;
}

if(args is ["--long-chat"])
{
    await ChatQuality.LongChat(Check);
    return;
}

if(args is ["--chat-quality-cold"])
{
    ChatQuality.Cold();
    return;
}

if(args is ["--chat-quality", ..])
{
    if(args.Length>2)throw new ArgumentException("可指定一组 B2-01 至 B2-10。");
    await ChatQuality.Run(Check,args.ElementAtOrDefault(1));
    return;
}

if(args is ["--receipt-r2"] or ["--receipt-r2",_])
{
    var sample=new Profile(Directory.CreateTempSubdirectory("DreamFlow-receipt-r2-").FullName);
    try { await SqliteReceiptChecks.Manual(sample,Check,args.ElementAtOrDefault(1)); }
    finally { Directory.Delete(sample.Root,true); }
    return;
}

if(args is ["--receipt-r1-child",var r1Root,var action])
{
    await SqliteReceiptChecks.RevisionChild(new(r1Root),action);
    return;
}

if(args is ["--receipt-r1"] or ["--receipt-r1",_])
{
    var sample=new Profile(Directory.CreateTempSubdirectory("DreamFlow-receipt-r1-").FullName);
    try { await SqliteReceiptChecks.Revision(sample,Check,args.ElementAtOrDefault(1)); }
    finally { Directory.Delete(sample.Root,true); }
    return;
}

if(args is ["--sqlite-child",var sqliteRoot,var point])
{
    await SqliteReceiptChecks.Child(new(sqliteRoot),point);
    return;
}

if(args is ["--v15",var samples])
{
    await Preview3Checks.UpgradeFixtures(samples,Check);
    return;
}

if(args is ["--preview3-compat",var originalCore])
{
    await Preview3Checks.Run(originalCore,Check);
    return;
}

if(args is ["--modern-cold-child",var modernRoot,var modernMode])
{
    await ModernCold.Child(new Profile(modernRoot),modernMode);
    return;
}

if(args is ["--legacy-cold-child",var legacyRoot,var legacyMode])
{
    await LegacyCold.Child(new Profile(legacyRoot),legacyMode);
    return;
}

if(args is ["--crash",var root,var stage])
{
    if(stage.StartsWith("body-",StringComparison.Ordinal))await RecoveryViews.Child(new Profile(root),stage[5..]);
    else await CrashChecks.Child(root,stage);
    return;
}

if(args is ["--journal-lock",var file])
{
    CallJournalConcurrencyChecks.LockFile(file);
    return;
}

if (args is ["--archive"] or ["--archive-upgrade"] or ["--delete"] or ["--group-meter"] or ["--group-online"] or ["--group-history"] or ["--group-online-crash"] or ["--cross"] or ["--group-replies"] or ["--group-crash"] or ["--groups"] or ["--sqlite-receipts"] or ["--journal-concurrency"] or ["--trial-recovery"] or ["--character-trial"] or ["--revisions"] or ["--preview-order"] or ["--http-crash"] or ["--estimates"] or ["--online-chat"] or ["--context"] or ["--models"] or ["--schema"] or ["--executor"] or ["--a31"] or ["--creation"] or ["--chat"] or ["--tp01"])
{
    var temporary = new Profile(Directory.CreateTempSubdirectory("DreamFlow-checks-").FullName);
    try
    {
        Store.Initialize(temporary);
        if (args[0]=="--archive") { await ArchiveChecks.Run(temporary,Check); await ArchiveSourceChecks.Run(temporary,Check); }
        if (args[0]=="--archive-upgrade") ArchiveChecks.Upgrade(temporary,Check);
        if (args[0]=="--delete") DeleteChecks.Run(temporary,Check);
        if (args[0]=="--group-meter") await GroupReplyChecks.GroupMeter(temporary,Check);
        if (args[0]=="--group-online") await GroupOnlineChecks.Run(temporary,Check);
        if (args[0]=="--group-history") await GroupHistoryChecks.Run(temporary,Check);
        if (args[0]=="--group-online-crash") await GroupReplyChecks.OnlineCrash(temporary,Check);
        if (args[0]=="--cross") await GroupReplyChecks.Cross(temporary,Check);
        if (args[0]=="--group-replies") await GroupReplyChecks.Run(temporary,Check);
        if (args[0]=="--group-crash") await GroupReplyChecks.Crash(temporary,Check);
        if (args[0]=="--groups") await GroupChecks.Run(temporary,Check);
        if (args[0]=="--sqlite-receipts") await SqliteReceiptChecks.Run(temporary,Check);
        if (args[0]=="--journal-concurrency") await CallJournalConcurrencyChecks.Run(temporary,Check);
        if (args[0]=="--character-trial") await CharacterTrialChecks.Run(temporary,Check);
        if (args[0] is "--character-trial" or "--trial-recovery") await TrialRecoveryChecks.Run(temporary,Check);
        if (args[0]=="--revisions") { await RevisionChecks.Run(temporary,Check); await RevisionCrash.Run(temporary,Check); }
        if (args[0]=="--schema") { SchemaChecks.Run(temporary,Check); await ChatIntegrityChecks.Upgrade(temporary,Check); }
        if (args[0] is "--online-chat" or "--preview-order") await ChatPreviewRaces.Run(temporary,Check);
        if (args[0]=="--online-chat") await OnlineChatChecks.Run(temporary,Check);
        if (args[0]=="--context") await ChatContextChecks.Run(temporary,Check);
        if (args[0] is "--context" or "--estimates") await OnlineEstimateChecks.Run(temporary,Check);
        if (args[0]=="--chat") { await ChatChecks.Run(temporary,Check); await ChatIntegrityChecks.Run(temporary,Check); await ReceiptChecks.Run(temporary,Check); }
        if (args[0]=="--tp01") { await ChatRaces.Run(temporary,Check); await OnlineChatRaces.Run(temporary,Check); }
        if (args[0]=="--executor") await ExecutorChecks.Run(temporary,Check);
        if (args[0]=="--models")
        {
            BillingChecks.Run(temporary,Check);
            await GatewayChecks.Run(temporary,Check);
            await OnlineChecks.Run(temporary,Check);
        }
        if (args[0]=="--creation") await CreationChecks.Run(temporary,Check);
        if (args[0]=="--http-crash") await CrashChecks.BeforeResponse(temporary,Check);
        if (args[0]=="--a31") await CrashChecks.Run(temporary,Check);
    }
    finally { Directory.Delete(temporary.Root,true); }
    return;
}

if(args is ["--automatic"] or ["--director-race"] or ["--director-cold"] or ["--director"] or ["--rounds"] or ["--social"] or ["--life"] or ["--clock"] or ["--examples"] or ["--model-audit"] or ["--backup-audit"] or
    ["--modern-cold"] or ["--legacy-cold"] or ["--recovery-edges"] or ["--recovery-views"])
{
    await Alpha6(args[0]);
    return;
}

static async Task Alpha6(string suite)
{
    var sample=new Profile(Directory.CreateTempSubdirectory("DreamFlow-"+suite[2..]+"-").FullName);
    try
    {
        Store.Initialize(sample);
        switch(suite)
        {
            case "--clock": await ClockChecks.Run(sample,Check); break;
            case "--automatic": await AutomationChecks.Run(sample,Check); break;
            case "--director": await DirectorChecks.Run(sample,Check); break;
            case "--director-race": await DirectorChecks.Race(sample,Check); break;
            case "--director-cold": await DirectorRecovery.Run(sample,Check); break;
            case "--rounds":
                await LegacyTopicChecks.Run(sample,Check);
                await LifeRoundChecks.Run(sample,Check);
                break;
            case "--social":
                await SocialChecks.Run(sample,Check);
                await PaceChecks.Run(sample,Check);
                break;
            case "--life":
                await LifeChecks.Run(sample,Check);
                await LifeEventChecks.Run(sample,Check);
                await LifeChatChecks.Run(sample,Check);
                await LifeRaceChecks.Run(sample,Check);
                break;
            case "--modern-cold": await ModernCold.Run(sample,Check); break;
            case "--legacy-cold": await LegacyCold.Run(sample,Check); break;
            case "--recovery-edges": await RecoveryEdges.Run(sample,Check); break;
            case "--recovery-views": await RecoveryViews.Run(sample,Check); break;
            case "--examples": await ExampleChecks.Run(sample,Check); break;
            case "--model-audit": await ModelAudit.Run(sample,Check); break;
            case "--backup-audit": await BackupAudit.Run(sample,Check); break;
            default: throw new ArgumentException();
        }
    }
    finally { Directory.Delete(sample.Root,true); }
}

if (args.Length == 1)
{
    var existing = new Profile(args[0]);
    Store.Initialize(existing);
    using var store = new Store(existing.Database);
    if (!store.Settings.Any(x => x.Id == "marker"))
    {
        store.Settings.Add(new("marker", "九州仙途"));
        store.SaveChanges();
        Console.WriteLine("seeded");
    }
    else Check(store.Settings.Single(x => x.Id == "marker").Value == "九州仙途", "replacement");
    return;
}

var fixture = Fixture.Load();
var fake = new FakeModel(fixture.Responses);
Check(await fake.ReplyAsync() == fixture.Responses[0] && await fake.ReplyAsync() == fixture.Responses[1], "mock");
var actor = fixture.Find("阿远").Single();
Check(fixture.Find("林").Single() == actor, "alias");
var edited = actor with { Version = "v4", Name = "林远之" };
Check(edited.Id == actor.Id && actor.Version == "v2" && actor.Name == "林远", "version");
var profile = new Profile(Directory.CreateTempSubdirectory("DreamFlow-tests-").FullName);
try
{
    Store.Initialize(profile);
    using (var db = new Store(profile.Database))
    {
        db.Messages.AddRange(Enumerable.Range(1, 5).Select(i => new Message("a", i, $"request{i}", "示例")));
        db.Messages.Add(new("b", 1, "other", "其他会话"));
        db.Sources.Add(new("v1", "sample"));
        db.SaveChanges();
        var page = db.Page("a", null, 2);
        db.Messages.Add(new("a", 6, "late", "新消息"));
        db.SaveChanges();
        Check(page.Select(x => x.Sequence).SequenceEqual([5L,4L]) &&
            db.Page("a", page.Last().Sequence, 2).Select(x => x.Sequence).SequenceEqual([3L,2L]), "cursor");
        db.Database.OpenConnection();
        using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode";
        Check((string?)cmd.ExecuteScalar() == "wal", "WAL");
        cmd.CommandText = "EXPLAIN QUERY PLAN SELECT Target FROM Sources WHERE SourceVersion='v1'";
        using var reader = cmd.ExecuteReader();
        Check(reader.Read() && reader.GetString(3).Contains("IX_Sources_SourceVersion"), "source index");
    }
    foreach (var duplicate in new[] { new Message("a", 1, "new", ""), new Message("c", 1, "late", "") })
    {
        using var db = new Store(profile.Database);
        db.Messages.Add(duplicate);
        try { db.SaveChanges(); throw new Exception("duplicate"); }
        catch (DbUpdateException e) when (e.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            Check(true, "unique");
        }
    }
    Store.Initialize(profile);
    Recovery.Run(profile, Check);
    WorldChecks.Run(profile, Check);
    PeopleChecks.Run(profile, Check);
    OwnershipChecks.Run(profile, Check);
    SchemaChecks.Run(profile, Check);
    await ChatIntegrityChecks.Upgrade(profile,Check);
    await ImageChecks.Run(profile, Check);
    ProfileChecks.Run(profile, Check);
    CatalogChecks.Run(profile, Check);
    await DirectoryChecks.Run(profile, Check);
    BillingChecks.Run(profile, Check);
    await GatewayChecks.Run(profile, Check);
    await ExecutorChecks.Run(profile, Check);
    await CreationChecks.Run(profile, Check);
    await CharacterTrialChecks.Run(profile,Check);
    await TrialRecoveryChecks.Run(profile,Check);
    await RevisionChecks.Run(profile,Check);
    await RevisionCrash.Run(profile,Check);
    await ChatContextChecks.Run(profile,Check);
    await OnlineEstimateChecks.Run(profile,Check);
    await OnlineChatChecks.Run(profile,Check);
    await ChatPreviewRaces.Run(profile,Check);
    await ChatChecks.Run(profile, Check);
    await GroupChecks.Run(profile,Check);
    await GroupReplyChecks.Cross(profile,Check);
    await GroupReplyChecks.Run(profile,Check);
    await GroupReplyChecks.Crash(profile,Check);
    await GroupOnlineChecks.Run(profile,Check);
    await GroupHistoryChecks.Run(profile,Check);
    await GroupReplyChecks.OnlineCrash(profile,Check);
    await ArchiveChecks.Run(profile,Check);
    await ArchiveSourceChecks.Run(profile,Check);
    ArchiveChecks.Upgrade(profile,Check);
    DeleteChecks.Run(profile,Check);
    await ChatIntegrityChecks.Run(profile,Check);
    await ReceiptChecks.Run(profile,Check);
    await CallJournalConcurrencyChecks.Run(profile,Check);
    await SqliteReceiptChecks.Run(profile,Check);
    await SqliteReceiptChecks.Revision(profile,Check);
    await SqliteReceiptChecks.Manual(profile,Check);
    await ChatRaces.Run(profile, Check);
    await OnlineChatRaces.Run(profile,Check);
    await ChatQuality.Run(Check);
    await Alpha6("--examples");
    await Alpha6("--clock");
    await Alpha6("--life");
    await Alpha6("--social");
    await Alpha6("--rounds");
    await Alpha6("--director");
    await Alpha6("--director-race");
    await Alpha6("--director-cold");
    await Alpha6("--automatic");
    await Alpha6("--model-audit");
    await Alpha6("--backup-audit");
    await Alpha6("--modern-cold");
    await Alpha6("--legacy-cold");
    await Alpha6("--recovery-edges");
    await Alpha6("--recovery-views");
    await CrashChecks.Run(profile, Check);
    await OnlineChecks.Run(profile, Check);
    var first = Workspace.Read(profile) with { State = System.Text.Json.JsonSerializer.SerializeToElement(new { sample = 1 }) };
    Check(first.Save(profile) && !first.Save(profile), "stale workspace rejected");
    var op = first with { Revision = first.Revision + 1, OperationId = Guid.NewGuid() };
    Check(op.Save(profile) && op.Save(profile) && Workspace.Read(profile).Revision == op.Revision + 1,
        "idempotent replay");
    Check(!(op with { OperationId = Guid.NewGuid() }).Save(profile) &&
        !(op with { State = System.Text.Json.JsonSerializer.SerializeToElement(new { sample = 2 }) }).Save(profile),
        "conflict and changed replay rejected");
    var journal = new DraftJournal(profile);
    journal.Queue("""{"0//":"一"}""");
    journal.Queue("""{"0//":"最后一字"}""");
    Check(journal.Flush(TimeSpan.FromSeconds(2)) && DraftJournal.Read(profile).Single().Texts["0//"] == "最后一字",
        "last edit on bounded shutdown");
    var other = new DraftJournal(profile);
    other.Queue("""{"1//":"另一页"}""");
    other.Queue("null");
    Check(other.Flush(TimeSpan.FromSeconds(2)) && DraftJournal.Read(profile).Count == 1, "ack only clears own copy");
    using (var broken = new Store(profile.Database))
    {
        Workspace.Write(broken, "workspace", "{broken");
        broken.SaveChanges();
    }
    var invalid = Workspace.Read(profile);
    Check(invalid.Invalid && (invalid with { OperationId = Guid.NewGuid(), State = op.State, PreserveOriginal = true }).Save(profile),
        "invalid workspace fallback");
    using (var verify = new Store(profile.Database))
        Check(verify.Settings.Find($"workspace.original.{invalid.Revision}")?.Value == "{broken", "preserve original");
    using var reopened = new Store(profile.Database);
    Check(reopened.Messages.Count() == 7, "reopen");
}
finally { Directory.Delete(profile.Root, true); }
