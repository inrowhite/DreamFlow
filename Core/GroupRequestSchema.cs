using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 操作号同时是轮次号。请求只保留重建依据和批准摘要，不保存密钥或再次发送的能力。
internal record GroupRequest(Guid Id,Guid ConversationId,Guid InputId,long Number,Guid? MessageId,int Version,
    Guid? Retry,long Draft,string Query,bool Online,string Scope,string Digest,Guid ChargeId,string Quote,
    string Approval,string? Cost,DateTimeOffset Expires,DateOnly Day);

[DbContext(typeof(Store)),Migration("20261229000020_GroupRequests")]
public sealed class GroupRequestSchema:Migration
{
    const string RoundRule="Start>0 AND Total BETWEEN 0 AND 6 AND State IN ('waiting','sending','candidate','done','empty','stopped','stale','invalid','interrupted','failed')";
    const string RequestRule="Number>0 AND Online IN (0,1) AND length(Approval)=64 AND ((MessageId IS NULL AND Version=0) OR (MessageId IS NOT NULL AND Version>0 AND Retry IS NULL))";
    internal static void Configure(ModelBuilder model)
    {
        var rounds=model.Entity<GroupRound>();
        rounds.Metadata.RemoveCheckConstraint("CK_GroupRound");
        rounds.ToTable("GroupRounds",t=>t.HasCheckConstraint("CK_GroupRound",RoundRule));
        rounds.HasIndex(t=>t.InputId).IsUnique(false);
        var q=model.Entity<GroupRequest>();
        q.ToTable("GroupRequests",t=>t.HasCheckConstraint("CK_GroupRequest",RequestRule));
        q.HasOne<GroupRound>().WithMany().HasForeignKey(x=>x.Id).OnDelete(DeleteBehavior.NoAction);
        q.HasOne<GroupRoom>().WithMany().HasForeignKey(x=>x.ConversationId).OnDelete(DeleteBehavior.NoAction);
        q.HasOne<GroupPost>().WithMany().HasForeignKey(x=>x.InputId).OnDelete(DeleteBehavior.NoAction);
        q.HasOne<GroupPost>().WithMany().HasForeignKey(x=>x.MessageId).OnDelete(DeleteBehavior.NoAction);
        q.HasOne<GroupRound>().WithMany().HasForeignKey(x=>x.Retry).OnDelete(DeleteBehavior.NoAction);
        q.HasIndex(x=>new{x.ConversationId,x.Number}).IsUnique();
        q.HasIndex(x=>x.ChargeId).IsUnique();
        q.HasIndex(x=>x.Retry).IsUnique();
        q.HasIndex(x=>x.InputId).IsUnique().HasFilter("MessageId IS NULL AND Retry IS NULL");
        GroupHistorySchema.Configure(model);
    }

    protected override void Up(MigrationBuilder migration)
    {
        // 同一事务中先保留原始行，再按依赖次序重建。首发、显式重试链及单条重生成有各自的唯一性。
        migration.Sql($"""
            CREATE TEMP TABLE OldDeliveries AS SELECT * FROM GroupDeliveries;
            CREATE TEMP TABLE OldRounds AS SELECT * FROM GroupRounds;
            DROP TABLE GroupDeliveries;
            DROP TABLE GroupRounds;
            CREATE TABLE GroupRounds(Id TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),
              InputId TEXT NOT NULL REFERENCES GroupPosts(Id),RevisionId TEXT NOT NULL REFERENCES GroupRevisions(Id),
              Start INTEGER NOT NULL,Basis TEXT NOT NULL,Digest TEXT NOT NULL,State TEXT NOT NULL,Total INTEGER NOT NULL,
              TaskId TEXT UNIQUE REFERENCES ModelCalls(Id),CHECK({RoundRule}));
            CREATE TABLE GroupDeliveries(Id TEXT NOT NULL PRIMARY KEY REFERENCES GroupPosts(Id) DEFERRABLE INITIALLY DEFERRED,
              RoundId TEXT NOT NULL REFERENCES GroupRounds(Id),ResultId TEXT NOT NULL,Ordinal INTEGER NOT NULL,
              SpeakerId TEXT NOT NULL,OperationId TEXT NOT NULL UNIQUE REFERENCES GroupOperations(Id),
              UNIQUE(ResultId,Ordinal),UNIQUE(RoundId,Ordinal),CHECK(Ordinal BETWEEN 1 AND 6));

            CREATE INDEX IX_GroupRounds_InputId ON GroupRounds(InputId);
            INSERT INTO GroupRounds SELECT * FROM OldRounds;
            INSERT INTO GroupDeliveries SELECT * FROM OldDeliveries;
            DROP TABLE OldDeliveries;
            DROP TABLE OldRounds;
            CREATE TABLE GroupRequests(Id TEXT NOT NULL PRIMARY KEY REFERENCES GroupRounds(Id) DEFERRABLE INITIALLY DEFERRED,
                ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),InputId TEXT NOT NULL REFERENCES GroupPosts(Id),
                Number INTEGER NOT NULL,MessageId TEXT REFERENCES GroupPosts(Id),Version INTEGER NOT NULL,
                Retry TEXT UNIQUE REFERENCES GroupRounds(Id),Draft INTEGER NOT NULL,Query TEXT NOT NULL,Online INTEGER NOT NULL,Scope TEXT NOT NULL,
                Digest TEXT NOT NULL,ChargeId TEXT NOT NULL UNIQUE,Quote TEXT NOT NULL,Approval TEXT NOT NULL,Cost TEXT,
                Expires TEXT NOT NULL,Day TEXT NOT NULL,UNIQUE(ConversationId,Number),CHECK({RequestRule}));
            CREATE UNIQUE INDEX IX_GroupRequests_InputId ON GroupRequests(InputId) WHERE MessageId IS NULL AND Retry IS NULL;
            {GroupHistorySchema.Sql}

            CREATE TRIGGER Group20_Request BEFORE INSERT ON GroupRequests WHEN
              EXISTS(SELECT 1 FROM GroupRounds WHERE Id=NEW.Id)
              OR NEW.Number<>coalesce((SELECT max(Number)+1 FROM GroupRequests WHERE ConversationId=NEW.ConversationId),1)
              OR (NEW.MessageId IS NULL AND NEW.Retry IS NULL AND EXISTS(SELECT 1 FROM GroupRounds WHERE InputId=NEW.InputId))
              OR (NEW.Retry IS NOT NULL AND NOT EXISTS(
                SELECT 1 FROM GroupRounds t LEFT JOIN GroupRequests q ON t.Id=q.Id
                WHERE t.Id=NEW.Retry AND t.InputId=NEW.InputId AND t.ConversationId=NEW.ConversationId
                AND t.State IN ('failed','invalid','interrupted','empty','stopped','stale') AND q.MessageId IS NULL
                AND NOT EXISTS(SELECT 1 FROM GroupDeliveries WHERE RoundId=t.Id)))
              BEGIN SELECT RAISE(ABORT,'invalid group request'); END;
            CREATE TRIGGER Group20_Round BEFORE INSERT ON GroupRounds WHEN NEW.State<>'waiting' OR NEW.TaskId IS NOT NULL
              OR NEW.Total<>0 OR EXISTS(SELECT 1 FROM GroupRounds WHERE Id=NEW.Id
                OR (ConversationId=NEW.ConversationId AND State IN ('waiting','sending','candidate')))
              OR NOT EXISTS(SELECT 1 FROM GroupRooms r JOIN GroupRevisions v ON v.ConversationId=r.Id
                JOIN GroupPosts p ON p.ConversationId=r.Id AND p.SenderId=r.UserId JOIN GroupActiveVersions a ON a.MessageId=p.Id
                JOIN ConversationScopes c ON c.Id=r.Id JOIN GroupRequests q ON q.ConversationId=r.Id AND q.Id=NEW.Id
                WHERE r.Id=NEW.ConversationId AND v.Id=NEW.RevisionId AND p.Id=NEW.InputId AND p.Id=q.InputId
                AND c.LastSequence=NEW.Start AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=r.Id)
                AND v.Model<>'off' AND NOT EXISTS(SELECT 1 FROM GroupEntries e WHERE e.RevisionId=v.Id AND e.Joined>p.Sequence)
                AND ((q.MessageId IS NULL AND NEW.Start=p.Sequence) OR EXISTS(
                    SELECT 1 FROM GroupDeliveries d JOIN GroupRounds src ON src.Id=d.RoundId
                    JOIN GroupActiveVersions target ON target.MessageId=d.Id
                    WHERE d.Id=q.MessageId AND target.Number=q.Version AND src.InputId=q.InputId AND src.RevisionId=v.Id)))
              BEGIN SELECT RAISE(ABORT,'invalid group round'); END;
            CREATE TRIGGER Group20_Progress BEFORE UPDATE ON GroupRounds WHEN
              OLD.State NOT IN ('waiting','sending','candidate') OR OLD.Id<>NEW.Id OR NEW.ConversationId<>OLD.ConversationId
              OR NEW.InputId<>OLD.InputId OR NEW.Start<>OLD.Start OR NEW.Basis<>OLD.Basis OR NEW.RevisionId<>OLD.RevisionId
              OR NEW.Digest<>OLD.Digest OR (OLD.Total>0 AND OLD.Total<>NEW.Total)
              OR (OLD.TaskId IS NOT NULL AND NEW.TaskId IS NOT OLD.TaskId)
              OR (NEW.TaskId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM ModelCalls m LEFT JOIN GroupRequests q ON q.Id=NEW.Id
                 WHERE m.Id=NEW.TaskId AND m.OperationId=NEW.Id AND
                  ((q.Id IS NULL AND m.SimulationChargeId IS NOT NULL) OR
                   (q.Digest=m.Digest AND q.ChargeId=coalesce(m.OnlineChargeId,m.SimulationChargeId)
                    AND q.Online=(m.OnlineChargeId IS NOT NULL)))))
              OR (NEW.State='sending' AND (NEW.Total=0 OR NEW.TaskId IS NULL))
              OR (OLD.State='sending' AND NEW.State IN ('waiting','empty'))
              OR (NEW.State='candidate' AND (OLD.State<>'waiting' OR NEW.Total<>1 OR NOT EXISTS(
                   SELECT 1 FROM GroupRequests q JOIN ModelCalls m ON m.Id=NEW.TaskId AND m.OperationId=q.Id
                   WHERE q.Id=NEW.Id AND q.MessageId IS NOT NULL AND m.Stage='finished' AND m.ResultState='candidate')))
              OR (OLD.State='candidate' AND NEW.State NOT IN ('done','stale','stopped','interrupted'))
              OR (NEW.State='sending' AND EXISTS(SELECT 1 FROM GroupRequests WHERE Id=NEW.Id AND MessageId IS NOT NULL))
              OR (NEW.State='done' AND CASE WHEN OLD.State='candidate' THEN
                    NOT EXISTS(SELECT 1 FROM GroupChanges WHERE RoundId=NEW.Id)
                  ELSE NEW.Total=0 OR NEW.Total<>(SELECT count(*) FROM GroupDeliveries WHERE RoundId=NEW.Id) END)
              BEGIN SELECT RAISE(ABORT,'invalid round progress'); END;
            CREATE TRIGGER Group20_Delivery BEFORE INSERT ON GroupDeliveries WHEN
              EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id) OR NOT EXISTS(
              SELECT 1 FROM GroupRounds t JOIN GroupRooms r ON r.Id=t.ConversationId
              JOIN GroupRevisions v ON v.Id=t.RevisionId JOIN ConversationScopes c ON c.Id=r.Id
              JOIN GroupEntries e ON e.RevisionId=v.Id AND e.InstanceId=NEW.SpeakerId
              JOIN Instances i ON i.Id=e.InstanceId AND i.BranchId=r.BranchId
              JOIN GroupOperations o ON o.Id=NEW.OperationId AND o.ConversationId=r.Id AND o.Result=NEW.Id AND o.Kind='send'
              JOIN ModelCalls m ON m.Id=t.TaskId AND m.OperationId=t.Id AND m.ResultId=NEW.ResultId
              JOIN GroupRequests req ON req.Id=t.Id AND req.MessageId IS NULL AND req.Digest=m.Digest
              JOIN (SELECT Id,Snapshot,State,0 Online FROM SimulationCharges UNION ALL
                    SELECT Id,Snapshot,State,1 Online FROM OnlineCharges) q
                ON q.Id=req.ChargeId AND q.Online=req.Online AND q.Id=coalesce(m.OnlineChargeId,m.SimulationChargeId)
              WHERE t.Id=NEW.RoundId AND t.State='sending' AND NEW.Ordinal<=t.Total
                AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=r.Id)
                AND i.Control='agent' AND i.CardRevisionId IS NOT NULL AND i.Id<>r.UserId AND e.Solo=0
                AND NEW.Ordinal=(SELECT count(*)+1 FROM GroupDeliveries WHERE RoundId=t.Id)
                AND c.LastSequence=t.Start+NEW.Ordinal-1 AND m.Stage='finished' AND m.ResultState='candidate'
                AND json_extract(m.Receipt,'$.Outcome')='成功' AND q.State IN ('settled','pending')
                AND json_extract(q.Snapshot,'$.Origin.Owner.Purpose')=CASE q.Online WHEN 1 THEN 'OnlineGroup' ELSE 'LocalGroup' END
                AND upper(json_extract(q.Snapshot,'$.Origin.Owner.ObjectId'))=r.Id
                AND upper(json_extract(q.Snapshot,'$.Origin.ResultId'))=m.ResultId
                AND upper(json_extract(q.Snapshot,'$.Origin.AttemptId'))=m.AttemptId
                AND json_extract(q.Snapshot,'$.Origin.Owner.Selection')=t.Basis)
              BEGIN SELECT RAISE(ABORT,'invalid group delivery'); END;
            """);
        foreach(var table in new[]{"GroupRequests","GroupDeliveries","GroupRounds"})
        foreach(var action in new[]{"UPDATE","DELETE"})
            if(table!="GroupRounds" || action=="DELETE")
                migration.Sql($"CREATE TRIGGER Keep_{table}_{action} BEFORE {action} ON {table} BEGIN SELECT RAISE(ABORT,'fixed group history'); END;");
    }

    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException();
}
