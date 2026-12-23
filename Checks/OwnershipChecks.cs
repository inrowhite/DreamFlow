using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

static class OwnershipChecks
{
    // 模拟第七版的原始行，避免依赖新版实体映射。
    const string Seed = """
        INSERT INTO Worlds VALUES ('A','1',0,0,0,NULL,1),('B','2',0,0,0,NULL,2),('S','3',1,0,0,NULL,3);
        INSERT INTO WorldRevisions VALUES ('ra','A',1,'A','',''),('rb','B',1,'B','',''),('rs','S',1,'S','','');
        INSERT INTO Branches VALUES ('a','A','a','life',1,NULL,'1',0),('b','B','b','life',1,NULL,'2',0),
          ('s','S','s','life',1,NULL,'3',0),('w','A','w','creation',1,NULL,'4',0);
        INSERT INTO LifeEnvironments VALUES ('ea','a','ra',NULL),('eb','b','rb',NULL),('es','s','ra',NULL);
        INSERT INTO CharacterCards VALUES ('root',NULL,NULL),('ca','A','root'),('cs','S','root');
        INSERT INTO CardRevisions VALUES ('rr','root',1,'root',NULL),('r','ca',1,'A','rr'),('sc','cs',1,'S','rr');
        INSERT INTO ProfileFragments VALUES ('f','r','basic','示例','unclassified',1,NULL);
        INSERT INTO Instances VALUES
          ('u','a',NULL,'ea',NULL,NULL,NULL,'local','1','2','user'),
          ('v','b',NULL,'eb',NULL,NULL,'','local','1','2','user'),
          ('t','s',NULL,NULL,NULL,NULL,NULL,'remote','1','2','user'),
          ('i','a','r','ea',NULL,'别名','备注',NULL,'1','2','agent'),
          ('j','w','r',NULL,'i',NULL,NULL,NULL,'1','2','agent');
        INSERT INTO InitialRelations VALUES ('rel','a','i','u','fact','师徒',NULL),('att','a','u','i','attitude','信任','rel');
        INSERT INTO ConversationScopes VALUES ('chat','a',3);
        INSERT INTO ConversationMembers VALUES ('m','chat','a','i','昵称');
        """;

    public static void Run(Profile parent, Action<bool,string> check)
    {
        var p = new Profile(Path.Combine(parent.Root,"ownership"));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        using (var old = new Store(p.Database))
        {
            old.GetService<IMigrator>().Migrate("20261223000007_People");
            old.Database.ExecuteSqlRaw(Seed);
        }
        foreach (var point in new[]{"migration","switch"})
        {
            try { Store.Initialize(p, s=>{ if (s==point) throw new OperationCanceledException(); }); throw new Exception(point); }
            catch (OperationCanceledException)
            {
                using var original = new Store(p.Database);
                check(original.Database.GetAppliedMigrations().Count()==7 && Count(original,"InitialRelations")==2 &&
                    Count(original,"ConversationMembers")==1,"seventh schema still readable at "+point);
            }
        }
        Store.Initialize(p);
        Store.Initialize(p);
        using var db = new Store(p.Database);
        check(Count(db,"Instances")==5 && Count(db,"InitialRelations")==2 &&
            Count(db,"Instances WHERE Id='i' AND Alias='别名' AND Notes='备注' AND Revision='1' AND AuthorizationRevision='2' AND EnvironmentId='ea' AND CardRevisionId='r'")==1 &&
            Count(db,"Instances WHERE Id='j' AND SourceInstanceId='i' AND WorldId='A' AND Purpose='creation'")==1 &&
            Count(db,"Instances WHERE Id='v' AND Alias IS NULL AND Notes=''")==1 &&
            Count(db,"InitialRelations WHERE Id='att' AND SourceRelationId='rel' AND Description='信任'")==1 &&
            Count(db,"ConversationMembers WHERE Id='m' AND InstanceId='i' AND ConversationId='chat' AND Nickname='昵称'")==1 &&
            Count(db,"ProfileFragments WHERE Id='f' AND RevisionId='r' AND Text='示例'")==1, "seventh data, history and identity retained");
        Backup.Verify(Backup.Create(p));
        void Reject(string sql, string label)
        {
            using var tx = db.Database.BeginTransaction();
            try { db.Database.ExecuteSqlRaw(sql); throw new Exception("accepted: "+label); }
            catch (SqliteException e) when (e.SqliteErrorCode==19) { check(true,label); }
        }
        Reject("UPDATE Instances SET CardRevisionId='sc' WHERE Id='i'", "reject cross world revision");
        Reject("UPDATE Instances SET CardRevisionId='rr' WHERE Id='i'", "reject prototype instance");
        Reject("UPDATE Instances SET EnvironmentId=NULL WHERE Id='i'", "reject life without environment");
        Reject("UPDATE Instances SET EnvironmentId='eb' WHERE Id='i'", "reject foreign environment");
        Reject("UPDATE Instances SET Participation='remote',EnvironmentId=NULL WHERE Id='u'", "reject ordinary remote user");
        Reject("UPDATE Instances SET CardRevisionId=NULL,Control='user',Participation='remote' WHERE Id='j'", "reject creation user");
        Reject("UPDATE CharacterCards SET WorldId='B' WHERE Id='ca'", "no reparenting card");
        Reject("UPDATE CardRevisions SET CardId='cs' WHERE Id='r'", "no reparenting revision");
        Reject("INSERT INTO CharacterCards VALUES ('bad','B','ca')", "reject nested prototype");
        Reject("INSERT INTO Branches VALUES ('bad','S','bad','creation',1,NULL,'5',0)", "space life only");
        Reject("INSERT INTO LifeEnvironments VALUES ('bad','w','ra',NULL)", "creation excludes environment rows");
        Reject("INSERT INTO LifeEnvironments VALUES ('bad','a','rb',NULL)", "ordinary environment source");
        Reject("INSERT INTO LifeEnvironments VALUES ('bad','s','rs',NULL)", "no nested space");
        Reject("UPDATE InitialRelations SET FromId='v' WHERE Id='rel'", "reject foreign relation in database");
        Reject("UPDATE ConversationMembers SET InstanceId='v' WHERE Id='m'", "reject foreign member after rebuild");
        Reject("INSERT INTO ConversationScopes VALUES ('bad','w',0)", "no creation conversation");
        Reject("UPDATE Instances SET WorldId='S',CardRevisionId='sc' WHERE Id='i'", "reject owner mutation");
        Reject("INSERT INTO Instances SELECT 'bad','a','S','life','sc','ea',NULL,NULL,NULL,NULL,'1','2','agent'", "reject spoofed world");
        Reject("INSERT INTO Instances SELECT 'bad','a','A','creation','r',NULL,NULL,NULL,NULL,NULL,'1','2','agent'", "reject spoofed purpose");
        Reject("INSERT INTO Instances SELECT 'bad','a','A','life','sc','ea',NULL,NULL,NULL,NULL,'1','2','agent'", "reject mismatched card on insert");
        Reject("UPDATE Branches SET Purpose='life' WHERE Id='w'", "branch purpose fixed");
        Reject("UPDATE Worlds SET IsSpace=1 WHERE Id='A'", "world kind fixed");
        Reject("UPDATE LifeEnvironments SET SourceRevisionId='rs' WHERE Id='es'", "no environment reassignment");
        db.Database.ExecuteSqlRaw("UPDATE Instances SET Participation='independent' WHERE Id='t'");
        check(Count(db,"Instances WHERE Id='t' AND Participation='independent' AND EnvironmentId IS NULL")==1,
            "space independent user accepted");
        foreach (var (name,sql) in new[]{
            ("wrong-card","UPDATE Instances SET CardRevisionId='sc' WHERE Id='i'"),
            ("no-user","DELETE FROM Instances WHERE Id='v'"),
            ("missing-environment","UPDATE Instances SET EnvironmentId=NULL WHERE Id='i'"),
            ("invalid-origin","UPDATE LifeEnvironments SET SourceRevisionId='rs' WHERE Id='es'"),
            ("ddl","CREATE TABLE NextInstances(Occupied TEXT)")})
        {
            var bad = new Profile(Path.Combine(parent.Root,"legacy-"+name));
            Directory.CreateDirectory(Path.GetDirectoryName(bad.Database)!);
            using (var old = new Store(bad.Database))
            {
                old.GetService<IMigrator>().Migrate("20261223000007_People");
                old.Database.ExecuteSqlRaw(Seed);
                old.Database.ExecuteSqlRaw(sql);
            }
            try { Store.Initialize(bad); throw new Exception("invalid upgrade accepted"); }
            catch (Exception error) when (name=="ddl" ? error is SqliteException {SqliteErrorCode:1} : error is InvalidDataException)
            {
                using var old = new Store(bad.Database);
                Backup.Verify(Directory.GetDirectories(Path.Combine(bad.Root,"Backups")).Single());
                check(old.Database.GetAppliedMigrations().Count()==7 && Count(old,"ConversationMembers")==1 &&
                    Count(old,"Instances")== (name=="no-user" ? 4 : 5),"legacy upgrade stopped with backup "+name);
            }
        }
        db.Database.ExecuteSqlRaw("DELETE FROM Instances WHERE Id='v'");
        try { Backup.Create(p); throw new Exception("invalid backup accepted"); }
        catch (InvalidDataException) { check(true,"backup rejects missing default user"); }
    }

    static int Count(Store db, string from)
    {
        // 查询只使用上面的固定测试表和条件，包含旧版实体未映射的列。
        var sql = "SELECT count(*) AS Value FROM "+from;
        return db.Database.SqlQueryRaw<int>(sql).Single();
    }
}
