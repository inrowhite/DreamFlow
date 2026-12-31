using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;
using System.Text.Json;
using SkiaSharp;

static class SchemaChecks
{
    const string Tables = """
        ('Worlds','WorldRevisions','Branches','LifeEnvironments','WorldOperations',
         'CharacterCards','CardRevisions','ProfileFragments','Instances','InitialRelations',
         'ConversationScopes','ConversationMembers','PersonOperations','Assets','ImageSizes','Visuals','AlbumItems','Disclosures','ModelCalls',
         'CreationDrafts','CreationJobs','ChatThreads','ChatMessages','ChatVersions','ChatTurns','ChatInputs','ChatOperations','ChatStates','ChatPermits','ChatRegenerations','ChatChanges',
         'GroupRooms','GroupSeats','GroupPosts','GroupVersions','GroupInputs','GroupOperations','GroupRevisions','GroupEntries','GroupRounds','GroupDeliveries','GroupIntroductions','GroupRequests','GroupChanges','ArchiveStates','ArchiveOperations','ExampleBatches','ExampleReceipts','BranchClocks','ClockTargets','LifeSettings','LifeJobs','LifeDeliveries','LifeRoomEpochs','LifeOccurrences','LifeExperiences','LifeTopics','LifeLines','LifeRuns','LifeBatches')
        """;

    static IEnumerable<string> Read(SqliteConnection connection, string query)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = query;
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
            yield return string.Join("|", Enumerable.Range(0,rows.FieldCount).Select(i=>rows.GetValue(i)));
    }

    static string[] Contract(SqliteConnection db)
    {
        var entries = new List<string>();
        entries.AddRange(Read(db,$"""
            SELECT s.name,'column',c.name,c.type,c.[notnull],c.pk,c.dflt_value
            FROM sqlite_schema s,pragma_table_info(s.name) c WHERE s.name IN {Tables}
            """));
        entries.AddRange(Read(db,$"""
            SELECT s.name,'fk',group_concat(f.[from] ORDER BY f.seq),f.[table],
                group_concat(f.[to] ORDER BY f.seq),f.on_update,f.on_delete
            FROM sqlite_schema s,pragma_foreign_key_list(s.name) f WHERE s.name IN {Tables}
            GROUP BY s.name,f.id
            """));
        entries.AddRange(Read(db,$"""
            SELECT s.name,'index',i.[unique],group_concat(k.name ORDER BY k.seqno),
                CASE WHEN i.partial=1 THEN substr(z.sql,instr(z.sql,'WHERE ')+6) ELSE '' END
            FROM sqlite_schema s,pragma_index_list(s.name) i,pragma_index_info(i.name) k
            LEFT JOIN sqlite_schema z ON i.name=z.name
            WHERE s.name IN {Tables} AND i.origin<>'pk' GROUP BY s.name,i.name
            """));
        foreach (var table in Read(db,$"SELECT name,sql FROM sqlite_schema WHERE name IN {Tables}"))
        {
            var parts = table.Split('|',2);
            string sql = Regex.Replace(parts[1], @"\s+", "");
            // 平衡括号，保留 IN 列表和嵌套布尔条件。
            foreach (Match m in Regex.Matches(sql,@"CHECK\((?:[^()]|(?<open>\()|(?<-open>\)))*(?(open)(?!))\)"))
                entries.Add(parts[0]+"|"+m.Value);
        }
        return entries.Order(StringComparer.Ordinal).ToArray();
    }

    public static void Run(Profile parent, Action<bool,string> check)
    {
        using var model = new Store(":memory:");
        using var expected = new SqliteConnection("Data Source=:memory:");
        expected.Open();
        using var command = expected.CreateCommand();
        command.CommandText = model.Database.GenerateCreateScript();
        command.ExecuteNonQuery();
        var contract = Contract(expected);
        check(contract.Count(x=>x.Contains("|CHECK("))==46,"46 model checks including life reports and topic protection");
        string[]? baseline = null;
        foreach (var from in new[]{0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27})
        {
            var profile = new Profile(Path.Combine(parent.Root,"schema-"+from));
            if (from>0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(profile.Database)!);
                using var old = new Store(profile.Database);
                old.GetService<IMigrator>().Migrate(old.Database.GetMigrations().ElementAt(from-1));
            }
            Store.Initialize(profile);
            using var db = new SqliteConnection($"Data Source={profile.Database};Pooling=False");
            db.Open();
            var actual = Contract(db);
            if (!actual.SequenceEqual(contract))
                throw new Exception("EF only: "+string.Join(", ",contract.Except(actual))+
                    " SQL only: "+string.Join(", ",actual.Except(contract)));
            check(true,$"EF keys, checks, indexes, columns and FK actions from {from}");
            var schema = Read(db,"SELECT type,name,sql FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%' ORDER BY type,name").ToArray();
            baseline ??= schema;
            check(baseline.SequenceEqual(schema) && schema.Any(s=>s.StartsWith("trigger|Validate_Instances_INSERT|")) &&
                Read(db,"PRAGMA integrity_check").Single()=="ok" && !Read(db,"PRAGMA foreign_key_check").Any() &&
                Read(db,"SELECT count(*) FROM __EFMigrationsHistory").Single()=="28",$"identical SQLite schema and triggers from {from}");
        }
        UpgradeCalls(parent,check);
        UpgradeCreation(parent,check);
        ChatChecks.Upgrade(parent,check);
    }

    static void UpgradeCreation(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"creation-upgrade"));
        foreach(var dir in new[]{"Temp","Resources","Database","Backups"}) Directory.CreateDirectory(Path.Combine(p.Root,dir));
        using(var old=new Store(p.Database))
            old.GetService<IMigrator>().Migrate("20261223000011_ModelCalls");
        using var image=new SKBitmap(8,8);
        image.Erase(SKColors.Teal);
        using var data=image.Encode(SKEncodedImageFormat.Png,100);
        var asset=new Images(p).Import(new MemoryStream(data.ToArray())).GetAwaiter().GetResult();
        var people=new People(p);
        var card=people.Apply(new(Guid.NewGuid(),Guid.Empty,"prototype",Name:"旧版角色",Outfit:new("旧衣","",asset.Id,null,[]),
            Archive:new("major",[new(null,"basic","旧版本文","author")])));
        using(var engine=new ModelCallExecutor(p,new MockCompletions()))
        {
            var job=engine.Submit(ExecutorChecks.Preview(engine,"旧任务"),true,_=>true);
            job.Finished.GetAwaiter().GetResult();
        }
        ModelCall call;
        Charge log;
        using(var before=new Store(p.Database))
        {
            call=before.ModelCalls.Single();
            log=before.Charges(false).Single();
        }
        foreach(string point in new[]{"migration","switch","ok"})
        {
            try {Store.Initialize(p,s=>{if(s==point) throw new OperationCanceledException();});}
            catch(OperationCanceledException) when(point!="ok") { }
            using var db=new Store(p.Database);
            check(db.Database.GetAppliedMigrations().Count()==(point=="ok"?28:11) && db.ModelCalls.Single()==call &&
                db.Charges(false).Single()==log && db.CardRevisions.Single().CardId==card &&
                db.ProfileFragments.Single() is {Text:"旧版本文",Visibility:"author",LocalOnly:true} &&
                db.Visuals.Single().Avatar==asset.Id &&
                new Images(p).Read(asset.Id,false).GetAwaiter().GetResult().Bytes.SequenceEqual(data.ToArray()),
                "eleventh to current preserves calls, ledger, permissions and art "+point);
        }
    }

    static void UpgradeCalls(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"call-upgrade"));
        foreach(var dir in new[]{"Temp","Resources","Database","Backups"}) Directory.CreateDirectory(Path.Combine(p.Root,dir));
        using(var old=new Store(p.Database))
            old.GetService<IMigrator>().Migrate("20261223000010_Profiles");
        using var image=new SKBitmap(12,12);
        image.Erase(SKColors.SkyBlue);
        using var data=image.Encode(SKEncodedImageFormat.Png,100);
        var asset=new Images(p).Import(new MemoryStream(data.ToArray())).GetAwaiter().GetResult();
        var people=new People(p);
        var card=people.Apply(new(Guid.NewGuid(),Guid.Empty,"prototype",Name:"旧稿人物",Text:"升级前的档案"));
        var ledger=new Billing(p);
        Guid Seed(bool complete)
        {
            var id=Guid.NewGuid();
            ledger.Reserve(ledger.Preview(new(id,Guid.Empty,"demo",32,64,false)),true);
            ledger.Dispatch(id);
            ledger.Finish(id,complete?"成功":"超时",complete?new(10,8,1):null);
            return id;
        }
        Seed(true);
        var lost=Seed(false);
        var baseline=ledger.Capture().Entries.OrderBy(c=>c.Id).ToArray();
        var trial=Path.Combine(p.Root,"Temp","trial.json");
        var prior=new TrialTurn(lost,"actor",Guid.Empty,Agents.Demo,Guid.Empty,"试聊输入","","running","",DateTimeOffset.UtcNow,false);
        File.WriteAllText(trial,JsonSerializer.Serialize(prior).Replace(",\"TaskId\":null",""));
        using(var writer=new BinaryWriter(File.Create(trial+".parts")))
        {
            writer.Write(lost.ToByteArray());
            var bytes=System.Text.Encoding.UTF8.GetBytes("旧版片段");
            writer.Write(bytes.Length);
            writer.Write(bytes);
            writer.Write(20);
        }
        foreach(string step in new[]{"migration","switch"})
        {
            try {Store.Initialize(p,s=>{if(s==step) throw new OperationCanceledException();});throw new Exception(step);}
            catch(OperationCanceledException)
            {
                using var original=new Store(p.Database);
                check(original.Database.GetAppliedMigrations().Count()==10 &&
                    original.Charges(false).OrderBy(c=>c.Id).ToArray().SequenceEqual(baseline),"tenth ledger intact at "+step);
            }
        }
        Store.Initialize(p);
        ledger.Recover();
        using(var gateway=new ModelGateway(p,new MockCompletions()))
            check(gateway.Read() is {Turn.State:"draft",Turn.Reply:"旧版片段",BillingState:"pending",Amount:null},
                "legacy trial and broken tail after tenth upgrade");
        using(var upgraded=new Store(p.Database))
            check(!upgraded.ModelCalls.Any() && upgraded.Charges(false).OrderBy(c=>c.Id).ToArray().SequenceEqual(baseline) &&
                baseline.All(c=>c.Details.Origin==null),"old ledger unchanged and no synthetic origin");
        var backup=Backup.Create(p);
        Backup.Verify(backup);
        var copy=new Profile(backup);
        check(new People(copy).Read().Revisions.Single(r=>r.CardId==card).Text=="升级前的档案" &&
            new Images(copy).Read(asset.Id,false).GetAwaiter().GetResult().Bytes.SequenceEqual(data.ToArray()) &&
            new Billing(copy).Capture().Entries.OrderBy(c=>c.Id).SequenceEqual(baseline) &&
            !Directory.Exists(Path.Combine(copy.Root,"Temp")),"backup includes images profiles and charges but no recovery text");

        var broken=new Profile(Path.Combine(parent.Root,"call-collision"));
        Directory.CreateDirectory(Path.GetDirectoryName(broken.Database)!);
        using(var old=new Store(broken.Database))
        {
            old.GetService<IMigrator>().Migrate("20261223000010_Profiles");
            old.Database.ExecuteSqlRaw("CREATE TABLE ModelCalls(Legacy TEXT); INSERT INTO ModelCalls VALUES ('keep');");
        }
        try {Store.Initialize(broken);throw new Exception("collision");}
        catch(SqliteException e) when(e.SqliteErrorCode==1)
        {
            using var original=new Store(broken.Database);
            check(original.Database.GetAppliedMigrations().Count()==10 &&
                original.Database.SqlQueryRaw<string>("SELECT Legacy AS Value FROM ModelCalls").Single()=="keep",
                "SQL failure during eleventh migration preserves original");
        }
    }
}
