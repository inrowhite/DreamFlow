using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

static class SchemaChecks
{
    const string Tables = """
        ('Worlds','WorldRevisions','Branches','LifeEnvironments','WorldOperations',
         'CharacterCards','CardRevisions','ProfileFragments','Instances','InitialRelations',
         'ConversationScopes','ConversationMembers','PersonOperations','Assets','ImageSizes','Visuals','AlbumItems','Disclosures')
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
        check(contract.Count(x=>x.Contains("|CHECK("))==14,"fourteen model checks including instance purpose");
        string[]? baseline = null;
        foreach (var from in new[]{0,5,6,7,8,9})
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
                Read(db,"SELECT count(*) FROM __EFMigrationsHistory").Single()=="10",$"identical SQLite schema and triggers from {from}");
        }
    }
}
