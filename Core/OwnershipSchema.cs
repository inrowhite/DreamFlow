using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

[DbContext(typeof(Store)), Migration("20261223000008_OwnershipIntegrity")]
public sealed class OwnershipSchema : Migration
{
    internal const string Identity = """
        (CardRevisionId IS NOT NULL AND Participation IS NULL AND Control IN ('agent','user'))
        OR (CardRevisionId IS NULL AND Control='user' AND Participation IS NOT NULL
            AND Participation IN ('local','remote','independent') AND ((Participation='local') = (EnvironmentId IS NOT NULL)))
        """;
    internal const string InstancePurpose = """
        (Purpose='creation' AND CardRevisionId IS NOT NULL AND EnvironmentId IS NULL)
        OR (Purpose='life' AND (CardRevisionId IS NULL OR EnvironmentId IS NOT NULL))
        """;

    // 迁移前按旧列检查，不能用 INNER JOIN 静默跳过缺少父行的数据。
    internal const string InvalidOwners = """
        SELECT 'branch' AS Kind,b.Id FROM Branches b JOIN Worlds w ON w.Id=b.WorldId
        WHERE (w.IsSpace=1 AND b.Purpose<>'life')
          OR (SELECT count(*) FROM Instances i WHERE i.BranchId=b.Id AND i.CardRevisionId IS NULL)<>(b.Purpose='life')
          OR (b.Purpose='life' AND NOT EXISTS(SELECT 1 FROM LifeEnvironments e WHERE e.BranchId=b.Id))
        UNION ALL
        SELECT 'environment',e.Id FROM LifeEnvironments e JOIN Branches b ON b.Id=e.BranchId
          JOIN Worlds w ON w.Id=b.WorldId JOIN WorldRevisions r ON r.Id=e.SourceRevisionId
          JOIN Worlds origin ON origin.Id=r.WorldId
        WHERE b.Purpose<>'life' OR origin.IsSpace<>0 OR (w.IsSpace=0 AND r.WorldId<>w.Id)
           OR EXISTS(SELECT 1 FROM LifeEnvironments other JOIN WorldRevisions v ON v.Id=other.SourceRevisionId
                     WHERE other.BranchId=b.Id AND other.Id<>e.Id AND v.WorldId=r.WorldId)
        UNION ALL
        SELECT 'prototype',c.Id FROM CharacterCards c JOIN CharacterCards p ON p.Id=c.PrototypeId
        WHERE p.WorldId IS NOT NULL
        UNION ALL
        SELECT 'instance',i.Id FROM Instances i JOIN Branches b ON b.Id=i.BranchId JOIN Worlds w ON w.Id=b.WorldId
          LEFT JOIN CardRevisions r ON r.Id=i.CardRevisionId LEFT JOIN CharacterCards c ON c.Id=r.CardId
        WHERE (i.CardRevisionId IS NOT NULL AND (c.WorldId IS NOT b.WorldId OR
                (b.Purpose='life')<>(i.EnvironmentId IS NOT NULL)))
           OR (i.CardRevisionId IS NULL AND (b.Purpose<>'life' OR (w.IsSpace=0 AND i.Participation<>'local')))
        UNION ALL
        SELECT 'conversation',s.Id FROM ConversationScopes s JOIN Branches b ON b.Id=s.BranchId WHERE b.Purpose<>'life'
        """;

    // 组合外键保护分支归属。跨多张表的条件由 SQLite 触发器校验，父对象的归属建立后不能改绑。
    static readonly (string Table,string Invalid)[] InsertRules =
    [
        ("Branches", "NEW.Purpose='creation' AND EXISTS(SELECT 1 FROM Worlds WHERE Id=NEW.WorldId AND IsSpace<>0)"),
        ("CharacterCards", """
            NEW.PrototypeId IS NOT NULL AND NOT EXISTS(
              SELECT 1 FROM CharacterCards WHERE Id=NEW.PrototypeId AND WorldId IS NULL)
            """),
        ("LifeEnvironments", """
            NOT EXISTS(SELECT 1 FROM Branches b JOIN Worlds w ON w.Id=b.WorldId
              JOIN WorldRevisions r ON r.Id=NEW.SourceRevisionId JOIN Worlds origin ON origin.Id=r.WorldId
              WHERE b.Id=NEW.BranchId AND b.Purpose='life' AND origin.IsSpace=0
                AND (w.IsSpace=1 OR r.WorldId=b.WorldId)
                AND NOT EXISTS(SELECT 1 FROM LifeEnvironments e JOIN WorldRevisions v ON v.Id=e.SourceRevisionId
                    WHERE e.BranchId=b.Id AND v.WorldId=r.WorldId))
            """),
        ("ConversationScopes","NOT EXISTS(SELECT 1 FROM Branches WHERE Id=NEW.BranchId AND Purpose='life')")
    ];
    static readonly (string Table,string Columns)[] FixedOwners =
    [
        ("Worlds","IsSpace"), ("WorldRevisions","WorldId"), ("Branches","WorldId,Purpose"),
        ("LifeEnvironments","BranchId,SourceRevisionId"), ("CharacterCards","WorldId,PrototypeId"),
        ("CardRevisions","CardId"), ("Instances","BranchId,WorldId,Purpose"), ("ConversationScopes","BranchId")
    ];
    const string InvalidInstance = """
        (NEW.CardRevisionId IS NOT NULL AND NOT EXISTS(
           SELECT 1 FROM CardRevisions r JOIN CharacterCards c ON c.Id=r.CardId
           WHERE r.Id=NEW.CardRevisionId AND c.WorldId=NEW.WorldId))
        OR (NEW.CardRevisionId IS NULL AND NEW.Participation<>'local'
            AND EXISTS(SELECT 1 FROM Worlds WHERE Id=NEW.WorldId AND IsSpace=0))
        """;

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql($"""
            CREATE TEMP TABLE OwnershipAudit(Invalid INTEGER CHECK(Invalid=0));
            INSERT INTO OwnershipAudit SELECT EXISTS(SELECT 1 FROM pragma_foreign_key_check)
                OR EXISTS({InvalidOwners});
            DROP TABLE OwnershipAudit;
            CREATE UNIQUE INDEX IX_BranchOwner ON Branches(Id,WorldId,Purpose);
            """);
        Rebuild(migration, true);
        foreach (var (table,invalid) in InsertRules)
            migration.Sql($"""
                CREATE TRIGGER Validate_{table} BEFORE INSERT ON {table} WHEN {invalid}
                BEGIN SELECT RAISE(ABORT,'invalid {table} owner'); END;
                """);
        foreach (var (table,columns) in FixedOwners)
        {
            var changed = string.Join(" OR ", columns.Split(',').Select(c => $"OLD.{c} IS NOT NEW.{c}"));
            migration.Sql($"""
                CREATE TRIGGER Keep_{table} BEFORE UPDATE OF {columns} ON {table} WHEN {changed}
                BEGIN SELECT RAISE(ABORT,'immutable {table} owner'); END;
                """);
        }
        foreach (var action in new[]{"INSERT","UPDATE"})
            migration.Sql($"""
                CREATE TRIGGER Validate_Instances_{action} BEFORE {action} ON Instances WHEN {InvalidInstance}
                BEGIN SELECT RAISE(ABORT,'invalid instance owner'); END;
                """);
    }

    // 保持外键启用，先暂存引用实例的两张子表。迁移事务失败时全部回滚。
    static void Rebuild(MigrationBuilder migration, bool upgrade)
    {
        var branch = upgrade ? "BranchId TEXT NOT NULL, WorldId TEXT NOT NULL, Purpose TEXT NOT NULL"
            : "BranchId TEXT NOT NULL REFERENCES Branches(Id)";
        var owner = upgrade ? $"""
            FOREIGN KEY(BranchId,WorldId,Purpose) REFERENCES Branches(Id,WorldId,Purpose),
            CHECK({InstancePurpose}),
            """ : "";
        var values = upgrade ? "b.WorldId,b.Purpose," : "";
        migration.Sql($"""
            CREATE TABLE NextInstances(
                Id TEXT PRIMARY KEY NOT NULL, {branch},
                CardRevisionId TEXT REFERENCES CardRevisions(Id), EnvironmentId TEXT,
                SourceInstanceId TEXT REFERENCES NextInstances(Id), Alias TEXT, Notes TEXT,
                Participation TEXT, Revision TEXT NOT NULL, AuthorizationRevision TEXT NOT NULL, Control TEXT NOT NULL,
                {owner}
                UNIQUE(BranchId,Id), FOREIGN KEY(BranchId,EnvironmentId) REFERENCES LifeEnvironments(BranchId,Id),
                CHECK({Identity}));
            INSERT INTO NextInstances SELECT i.Id,i.BranchId,{values}i.CardRevisionId,i.EnvironmentId,i.SourceInstanceId,
                i.Alias,i.Notes,i.Participation,i.Revision,i.AuthorizationRevision,i.Control
                FROM Instances i LEFT JOIN Branches b ON b.Id=i.BranchId;
            CREATE TEMP TABLE SavedMembers AS SELECT * FROM ConversationMembers;
            CREATE TEMP TABLE SavedRelations AS SELECT * FROM InitialRelations;
            DROP TABLE ConversationMembers;
            DROP TABLE InitialRelations;
            DROP TABLE Instances;
            ALTER TABLE NextInstances RENAME TO Instances;
            CREATE UNIQUE INDEX IX_DefaultUser ON Instances(BranchId) WHERE CardRevisionId IS NULL;
            CREATE INDEX IX_Instances_Revision ON Instances(CardRevisionId);
            CREATE TABLE InitialRelations(
                Id TEXT PRIMARY KEY NOT NULL, BranchId TEXT NOT NULL, FromId TEXT NOT NULL, ToId TEXT NOT NULL,
                Kind TEXT NOT NULL CHECK(Kind IN ('fact','attitude')), Description TEXT NOT NULL,
                SourceRelationId TEXT REFERENCES InitialRelations(Id), CHECK(FromId <> ToId),
                FOREIGN KEY(BranchId,FromId) REFERENCES Instances(BranchId,Id),
                FOREIGN KEY(BranchId,ToId) REFERENCES Instances(BranchId,Id));
            CREATE INDEX IX_Relations_Branch ON InitialRelations(BranchId);
            CREATE TABLE ConversationMembers(
                Id TEXT PRIMARY KEY NOT NULL, ConversationId TEXT NOT NULL, BranchId TEXT NOT NULL,
                InstanceId TEXT NOT NULL, Nickname TEXT, UNIQUE(ConversationId,InstanceId),
                FOREIGN KEY(BranchId,ConversationId) REFERENCES ConversationScopes(BranchId,Id),
                FOREIGN KEY(BranchId,InstanceId) REFERENCES Instances(BranchId,Id));
            INSERT INTO InitialRelations SELECT * FROM SavedRelations;
            INSERT INTO ConversationMembers SELECT * FROM SavedMembers;
            DROP TABLE SavedRelations;
            DROP TABLE SavedMembers;
            """);
    }

    protected override void Down(MigrationBuilder migration)
    {
        foreach (var rule in InsertRules) migration.Sql($"DROP TRIGGER Validate_{rule.Table};");
        foreach (var rule in FixedOwners) migration.Sql($"DROP TRIGGER Keep_{rule.Table};");
        migration.Sql("DROP TRIGGER Validate_Instances_INSERT; DROP TRIGGER Validate_Instances_UPDATE;");
        Rebuild(migration, false);
        migration.Sql("DROP INDEX IX_BranchOwner;");
    }
}
