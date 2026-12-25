using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 留存不可复用的来源凭证。这里只保存配置和摘要，原文只在消息版本中保存。
public record ChatPermit(Guid TurnId,Guid OperationId,Guid ConversationId,Guid BranchId,Guid UserId,Guid ActorId,
    Guid MessageId,Guid ChargeId,Guid Provider,Guid Revision,string Selection,string Scope,string Digest,string Proof);

[DbContext(typeof(Store)),Migration("20261225000015_OnlineChat")]
public sealed class OnlineChatSchema : Migration
{
    internal const string MessageRule="Mode IN ('demo','online') AND Sequence>0";
    internal const string TurnRule="Mode IN ('demo','online') AND Number>0 AND Attempt>=0 AND State IN ('waiting','stopped','stale','failed','applied')";
    internal static void Configure(ModelBuilder model)
    {
        var permits=model.Entity<ChatPermit>();
        permits.HasKey(p=>p.TurnId);
        permits.HasIndex(p=>p.OperationId).IsUnique();
        permits.HasIndex(p=>p.ChargeId).IsUnique();
        permits.HasOne<ChatThread>().WithMany().HasForeignKey(p=>p.ConversationId).OnDelete(DeleteBehavior.NoAction);
        permits.HasOne<ChatOperation>().WithMany().HasForeignKey(p=>p.OperationId).OnDelete(DeleteBehavior.NoAction);
    }

    // 仅在备份后的候选库中重建受 Mode 检查限制的两表及其子表。外键始终启用。
    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TEMP TABLE SavedMessages AS SELECT * FROM ChatMessages;
        CREATE TEMP TABLE SavedVersions AS SELECT * FROM ChatVersions;
        CREATE TEMP TABLE SavedTurns AS SELECT * FROM ChatTurns;
        DROP TABLE ChatVersions;
        DROP TABLE ChatTurns;
        DROP TABLE ChatMessages;
        CREATE TABLE ChatMessages(Id TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES ChatThreads(Id),
            Sequence INTEGER NOT NULL,SenderId TEXT NOT NULL,Created TEXT NOT NULL,ResultId TEXT UNIQUE,
            StoryTime INTEGER,Disabled INTEGER NOT NULL,Mode TEXT NOT NULL,CHECK({MessageRule}),UNIQUE(ConversationId,Sequence));
        CREATE TABLE ChatVersions(MessageId TEXT NOT NULL REFERENCES ChatMessages(Id),Number INTEGER NOT NULL,
            Text TEXT NOT NULL,Label TEXT NOT NULL,CardRevisionId TEXT REFERENCES CardRevisions(Id),
            VisualId TEXT REFERENCES Visuals(Id),Avatar TEXT REFERENCES Assets(Id),PRIMARY KEY(MessageId,Number));
        CREATE TABLE ChatTurns(Id TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES ChatThreads(Id),
            Number INTEGER NOT NULL,MessageId TEXT NOT NULL REFERENCES ChatMessages(Id),Attempt INTEGER NOT NULL,
            Sequence INTEGER NOT NULL,History INTEGER NOT NULL,Dependencies TEXT NOT NULL,State TEXT NOT NULL,
            TaskId TEXT UNIQUE REFERENCES ModelCalls(Id),Mode TEXT NOT NULL,CHECK({TurnRule}),
            UNIQUE(ConversationId,Number),UNIQUE(MessageId,Attempt));

        INSERT INTO ChatMessages SELECT * FROM SavedMessages;
        INSERT INTO ChatVersions SELECT * FROM SavedVersions;
        INSERT INTO ChatTurns SELECT * FROM SavedTurns;
        DROP TABLE SavedMessages;
        DROP TABLE SavedVersions;
        DROP TABLE SavedTurns;

        CREATE TABLE ChatPermits(TurnId TEXT NOT NULL PRIMARY KEY, OperationId TEXT NOT NULL UNIQUE REFERENCES ChatOperations(Id),
            ConversationId TEXT NOT NULL REFERENCES ChatThreads(Id),BranchId TEXT NOT NULL,UserId TEXT NOT NULL,
            ActorId TEXT NOT NULL,MessageId TEXT NOT NULL,ChargeId TEXT NOT NULL UNIQUE,Provider TEXT NOT NULL,
            Revision TEXT NOT NULL,Selection TEXT NOT NULL,Scope TEXT NOT NULL,Digest TEXT NOT NULL,Proof TEXT NOT NULL);
        CREATE TRIGGER Chat15_Permit BEFORE INSERT ON ChatPermits WHEN
            EXISTS(SELECT 1 FROM ChatPermits WHERE TurnId=NEW.TurnId OR OperationId=NEW.OperationId OR ChargeId=NEW.ChargeId)
            OR NOT EXISTS(SELECT 1 FROM ChatThreads r JOIN ChatOperations op ON op.Id=NEW.OperationId
               WHERE op.Target=NEW.TurnId AND r.Id=NEW.ConversationId AND r.BranchId=NEW.BranchId
               AND r.UserId=NEW.UserId AND r.ActorId=NEW.ActorId AND r.Kind='private'
               AND length(NEW.Selection)=64 AND length(NEW.Digest)=64 AND length(NEW.Scope)=64 AND json_valid(NEW.Proof))
            BEGIN SELECT RAISE(ABORT,'invalid online provenance'); END;
        CREATE TRIGGER Chat15_Fixed BEFORE UPDATE ON ChatPermits BEGIN SELECT RAISE(ABORT,'fixed permit'); END;
        CREATE TRIGGER Chat15_Keep BEFORE DELETE ON ChatPermits BEGIN SELECT RAISE(ABORT,'fixed permit'); END;
        CREATE TRIGGER Chat15_Operation BEFORE UPDATE ON ChatOperations WHEN EXISTS(
            SELECT 1 FROM ChatPermits WHERE OperationId=OLD.Id) BEGIN SELECT RAISE(ABORT,'fixed operation'); END;
        CREATE TRIGGER Chat15_ReplaceOp BEFORE INSERT ON ChatOperations WHEN EXISTS(
            SELECT 1 FROM ChatPermits WHERE OperationId=NEW.Id) BEGIN SELECT RAISE(ABORT,'fixed operation'); END;

        CREATE VIEW Chat15_Sources AS
          SELECT *, 'demo' AS Mode FROM ChatTaskSources
          UNION ALL
          SELECT c.Id,c.OperationId,c.ResultId,c.Stage,c.ResultState,
            CASE WHEN json_valid(c.Receipt) THEN json_extract(c.Receipt,'$.Outcome') END,
            p.ConversationId,p.Selection,'online'
          FROM ModelCalls c JOIN OnlineCharges s ON s.Id=c.OnlineChargeId
          JOIN ChatPermits p ON p.TurnId=c.OperationId AND p.ChargeId=s.Id AND p.Digest=c.Digest
          JOIN ChatOperations op ON op.Id=p.OperationId AND op.Target=p.TurnId
          JOIN ChatTurns t ON t.Id=p.TurnId AND t.MessageId=p.MessageId AND t.ConversationId=p.ConversationId
          JOIN ChatThreads r ON r.Id=t.ConversationId AND r.UserId=p.UserId AND r.ActorId=p.ActorId AND r.BranchId=p.BranchId
          WHERE t.Mode='online' AND ((c.Stage='reserved' AND s.State='reserved') OR
            (c.Stage='finished' AND s.State IN ('pending','settled'))) AND CASE WHEN json_valid(s.Snapshot) THEN
            json_extract(s.Snapshot,'$.Origin.Owner.Purpose')='OnlineChat'
            AND json_extract(s.Snapshot,'$.Origin.Owner.AgentId')='actor'
            AND json_extract(s.Snapshot,'$.Origin.Approval')='explicit'
            AND json_extract(s.Snapshot,'$.Origin.Owner.Selection')=p.Selection
            AND upper(json_extract(s.Snapshot,'$.Origin.Owner.ObjectId'))=p.ConversationId
            AND upper(json_extract(s.Snapshot,'$.Origin.Owner.ObjectRevision'))=c.OperationId
            AND upper(json_extract(s.Snapshot,'$.Origin.TaskId'))=c.Id
            AND upper(json_extract(s.Snapshot,'$.Origin.OperationId'))=c.OperationId
            AND upper(json_extract(s.Snapshot,'$.Origin.ResultId'))=c.ResultId
            AND upper(json_extract(s.Snapshot,'$.Origin.AttemptId'))=c.AttemptId
            AND upper(json_extract(s.Snapshot,'$.Quote.Request.Id'))=s.Id
            AND upper(json_extract(s.Snapshot,'$.Quote.Request.Provider'))=p.Provider
            AND upper(json_extract(s.Snapshot,'$.Quote.ProviderRevision'))=p.Revision END;
        CREATE TRIGGER Validate_Sender BEFORE INSERT ON ChatMessages WHEN
            NOT EXISTS(SELECT 1 FROM ConversationMembers WHERE ConversationId=NEW.ConversationId AND InstanceId=NEW.SenderId)
            BEGIN SELECT RAISE(ABORT,'invalid sender'); END;
        CREATE TRIGGER Keep_Message BEFORE UPDATE OF Id,ConversationId,SenderId,Sequence,Created,ResultId,Mode ON ChatMessages
            BEGIN SELECT RAISE(ABORT,'fixed message'); END;
        CREATE TRIGGER Keep_ChatVersion BEFORE UPDATE ON ChatVersions BEGIN SELECT RAISE(ABORT,'fixed version'); END;
        CREATE TRIGGER Keep_ChatVersion_Delete BEFORE DELETE ON ChatVersions BEGIN SELECT RAISE(ABORT,'fixed version'); END;
        CREATE TRIGGER Validate_Turn BEFORE INSERT ON ChatTurns WHEN NOT EXISTS(
            SELECT 1 FROM ChatMessages m JOIN ChatThreads t ON t.Id=m.ConversationId WHERE m.Id=NEW.MessageId
            AND m.ConversationId=NEW.ConversationId AND m.SenderId=t.UserId)
            BEGIN SELECT RAISE(ABORT,'invalid trigger'); END;
        CREATE TRIGGER Keep_ChatTurn BEFORE UPDATE OF Id,ConversationId,Number,MessageId,Attempt,Sequence,History,Dependencies,Mode ON ChatTurns
            BEGIN SELECT RAISE(ABORT,'fixed trigger'); END;
        CREATE TRIGGER Validate_ChatTask BEFORE UPDATE OF TaskId ON ChatTurns WHEN
            OLD.TaskId IS NOT NULL OR NOT EXISTS(SELECT 1 FROM ModelCalls WHERE Id=NEW.TaskId AND OperationId=NEW.Id)
            BEGIN SELECT RAISE(ABORT,'invalid task'); END;
        CREATE TRIGGER Chat15_Turn BEFORE INSERT ON ChatTurns WHEN
            NEW.TaskId IS NOT NULL OR (NEW.Mode='online' AND NOT EXISTS(
              SELECT 1 FROM ChatPermits p WHERE p.TurnId=NEW.Id AND p.MessageId=NEW.MessageId
                AND p.ConversationId=NEW.ConversationId AND p.Selection=NEW.Dependencies))
            OR NEW.State<>'waiting' OR NEW.Sequence<1 OR NEW.History<0
            OR EXISTS(SELECT 1 FROM ChatTurns t WHERE t.Id=NEW.Id
              OR (t.ConversationId=NEW.ConversationId AND t.Number=NEW.Number)
              OR (t.MessageId=NEW.MessageId AND t.Attempt=NEW.Attempt))
            OR typeof(NEW.Sequence)<>'integer' OR typeof(NEW.History)<>'integer'
            OR typeof(NEW.Number)<>'integer' OR typeof(NEW.Attempt)<>'integer'
            OR NOT EXISTS(SELECT 1 FROM ChatMessages m JOIN ChatThreads r ON r.Id=m.ConversationId
              WHERE m.Id=NEW.MessageId AND m.Sequence=NEW.Sequence AND m.Disabled=0 AND m.Mode=NEW.Mode
              AND m.ResultId IS NULL AND r.History=NEW.History AND r.Id=NEW.ConversationId)
            BEGIN SELECT RAISE(ABORT,'invalid turn baseline'); END;
        CREATE TRIGGER Chat15_Bind BEFORE UPDATE OF TaskId ON ChatTurns WHEN
            OLD.State<>'waiting' OR NOT EXISTS(SELECT 1 FROM Chat15_Sources c JOIN ChatThreads r ON r.Id=c.Room
              WHERE c.TaskId=NEW.TaskId AND c.OperationId=NEW.Id AND c.Stage='reserved' AND c.Mode=NEW.Mode
              AND c.Room=NEW.ConversationId AND c.Selection=NEW.Dependencies
              AND r.Turn=NEW.Number AND r.History=NEW.History)
            BEGIN SELECT RAISE(ABORT,'unverified chat task'); END;
        CREATE TRIGGER Chat15_Source BEFORE INSERT ON ChatMessages WHEN
            typeof(NEW.Sequence)<>'integer' OR EXISTS(SELECT 1 FROM ChatMessages m
              WHERE m.Id=NEW.Id OR (m.ConversationId=NEW.ConversationId AND m.Sequence=NEW.Sequence))
            OR NOT EXISTS(SELECT 1 FROM ChatThreads r WHERE r.Id=NEW.ConversationId AND (
              (NEW.SenderId=r.UserId AND NEW.ResultId IS NULL AND (NEW.Mode='demo' OR EXISTS(
                 SELECT 1 FROM ChatPermits p WHERE p.ConversationId=r.Id AND p.MessageId=NEW.Id))) OR
              (NEW.SenderId=r.ActorId AND EXISTS(
                SELECT 1 FROM Chat15_Sources c JOIN ChatTurns t ON t.TaskId=c.TaskId
                JOIN ChatMessages q ON q.Id=t.MessageId
                WHERE c.ResultId=NEW.ResultId AND c.OperationId=t.Id AND c.Room=r.Id
                  AND t.ConversationId=r.Id AND c.Selection=t.Dependencies AND t.State='waiting'
                  AND t.Number=r.Turn AND t.History=r.History AND q.Disabled=0 AND t.Mode=NEW.Mode AND c.Mode=NEW.Mode AND q.Mode=NEW.Mode
                  AND NEW.Sequence=t.Sequence+1 AND c.Stage='finished' AND c.ResultState='candidate' AND c.Outcome='成功'))))
            BEGIN SELECT RAISE(ABORT,'invalid chat message source'); END;
        CREATE TRIGGER Chat15_ProtectTurn BEFORE DELETE ON ChatTurns WHEN OLD.TaskId IS NOT NULL
            BEGIN SELECT RAISE(ABORT,'fixed chat turn'); END;
        CREATE TRIGGER Chat15_Version BEFORE INSERT ON ChatVersions WHEN NEW.Number<>1 OR
            EXISTS(SELECT 1 FROM ChatVersions WHERE MessageId=NEW.MessageId)
            BEGIN SELECT RAISE(ABORT,'chat revision not supported'); END;
        CREATE TRIGGER Chat15_History AFTER UPDATE OF Disabled ON ChatMessages WHEN OLD.Disabled<>NEW.Disabled
            BEGIN UPDATE ChatThreads SET History=History+1 WHERE Id=NEW.ConversationId; END;
        """);

    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException("请从升级前的备份恢复。");
}
