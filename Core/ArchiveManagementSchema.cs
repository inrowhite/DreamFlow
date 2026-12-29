using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 回执和修订只存稳定标识及摘要。对象被安全移除后仍能核对原命令。
public record ArchiveState(string Kind,Guid Id,Guid Revision,bool Archived);
public record ArchiveOperation(Guid Id,string Digest);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class ArchiveManagementSchema : Migration
{
    public const string Id="20261229000021_ArchiveManagement";
    const string StateRule="Kind IN ('world','card','private','group') AND Archived IN (0,1)";
    const string ReceiptRule="length(Digest)=64";

    internal static void Configure(ModelBuilder model)
    {
        var state=model.Entity<ArchiveState>();
        state.HasKey(s=>new{s.Kind,s.Id});
        state.ToTable("ArchiveStates",t=>t.HasCheckConstraint("CK_ArchiveState",StateRule));
        model.Entity<ArchiveOperation>().ToTable("ArchiveOperations",t=>t.HasCheckConstraint("CK_ArchiveOperation",ReceiptRule));
    }

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql($"""
            CREATE TABLE ArchiveStates(Kind TEXT NOT NULL,Id TEXT NOT NULL,Revision TEXT NOT NULL,Archived INTEGER NOT NULL,
              PRIMARY KEY(Kind,Id),CHECK({StateRule}));
            CREATE TABLE ArchiveOperations(Id TEXT NOT NULL PRIMARY KEY,Digest TEXT NOT NULL CHECK({ReceiptRule}));
            CREATE TRIGGER Archive21_Receipt BEFORE UPDATE ON ArchiveOperations BEGIN SELECT RAISE(ABORT,'archive receipt'); END;
            CREATE TRIGGER Archive21_Keep BEFORE DELETE ON ArchiveOperations BEGIN SELECT RAISE(ABORT,'archive receipt'); END;
            CREATE VIEW PausedConversations AS
              SELECT t.Id FROM ChatThreads t JOIN Branches b ON b.Id=t.BranchId JOIN Worlds w ON w.Id=b.WorldId
              JOIN Instances i ON i.Id=t.ActorId JOIN CardRevisions c ON c.Id=i.CardRevisionId
              WHERE w.Archived=1 OR EXISTS(SELECT 1 FROM ArchiveStates s
                WHERE s.Archived=1 AND ((s.Kind='private' AND s.Id=t.Id) OR (s.Kind='card' AND s.Id=c.CardId)))
              UNION ALL
              SELECT g.Id FROM GroupRooms g JOIN Branches b ON b.Id=g.BranchId JOIN Worlds w ON w.Id=b.WorldId
              WHERE w.Archived=1 OR EXISTS(SELECT 1 FROM ArchiveStates s WHERE s.Kind='group' AND s.Id=g.Id AND s.Archived=1)
                OR EXISTS(SELECT 1 FROM GroupEntries e JOIN Instances i ON i.Id=e.InstanceId
                  JOIN CardRevisions c ON c.Id=i.CardRevisionId JOIN ArchiveStates s ON s.Kind='card' AND s.Id=c.CardId
                  WHERE s.Archived=1 AND e.RevisionId=(SELECT v.Id FROM GroupRevisions v
                    WHERE v.ConversationId=g.Id ORDER BY v.Number DESC LIMIT 1));
            """);
        // 业务层先验修订与资格。库内只兜底禁止新发言和修订，保留收件及费用恢复通路。
        foreach(var (table,room) in new[]{
            ("ChatMessages","NEW.ConversationId"),("ChatTurns","NEW.ConversationId"),
            ("ChatChanges","(SELECT ConversationId FROM ChatMessages WHERE Id=NEW.MessageId)"),
            ("GroupPosts","NEW.ConversationId"),("GroupRequests","NEW.ConversationId"),
            ("GroupChanges","(SELECT ConversationId FROM GroupPosts WHERE Id=NEW.MessageId)")})
            migration.Sql($"""
                CREATE TRIGGER Archive21_{table} BEFORE INSERT ON {table}
                WHEN EXISTS(SELECT 1 FROM PausedConversations p WHERE p.Id={room})
                BEGIN SELECT RAISE(ABORT,'conversation archived'); END;
                """);
        PermanentDelete.Configure(migration);
    }
}
