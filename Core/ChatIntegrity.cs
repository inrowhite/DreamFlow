using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 第 13 版已交付。约束只追加到候选库，不重建互相引用的消息、版本、轮次或流水表。
[DbContext(typeof(Store)),Migration("20261224000014_ChatIntegrity")]
public sealed class ChatIntegrity : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE VIEW ChatTaskSources AS
          SELECT c.Id AS TaskId,c.OperationId,c.ResultId,c.Stage,c.ResultState,
                 CASE WHEN json_valid(c.Receipt) THEN json_extract(c.Receipt,'$.Outcome') END AS Outcome,
                 upper(json_extract(s.Snapshot,'$.Origin.Owner.ObjectId')) AS Room,
                 json_extract(s.Snapshot,'$.Origin.Owner.Selection') AS Selection
          FROM ModelCalls c JOIN SimulationCharges s ON s.Id=c.SimulationChargeId
          WHERE CASE WHEN json_valid(s.Snapshot) THEN
            json_extract(s.Snapshot,'$.Origin.Owner.Purpose')='LocalChat'
            AND json_extract(s.Snapshot,'$.Origin.Owner.AgentId')='actor'
            AND upper(json_extract(s.Snapshot,'$.Origin.Owner.ObjectRevision'))=c.OperationId
            AND upper(json_extract(s.Snapshot,'$.Origin.TaskId'))=c.Id
            AND upper(json_extract(s.Snapshot,'$.Origin.OperationId'))=c.OperationId
            AND upper(json_extract(s.Snapshot,'$.Origin.ResultId'))=c.ResultId
            AND upper(json_extract(s.Snapshot,'$.Origin.AttemptId'))=c.AttemptId
            AND upper(json_extract(s.Snapshot,'$.Quote.Request.Id'))=s.Id END;

        -- 既有正式历史有矛盾时中止整次切换。在途任务的损坏流水交由逐笔恢复隔离。
        CREATE TEMP TABLE AuditChat14(ok INTEGER NOT NULL CONSTRAINT invalid_chat_history CHECK(ok=1));
        INSERT INTO AuditChat14 SELECT 0 WHERE
          EXISTS(SELECT 1 FROM ChatVersions WHERE Number<>1)
          OR EXISTS(SELECT 1 FROM ChatMessages WHERE typeof(Sequence)<>'integer' OR Sequence<1)
          OR EXISTS(SELECT 1 FROM ChatStates WHERE typeof(Epoch)<>'integer' OR Epoch<0)
          OR EXISTS(SELECT 1 FROM ChatTurns t JOIN ChatMessages m ON m.Id=t.MessageId
             JOIN ChatThreads r ON r.Id=t.ConversationId WHERE
             typeof(t.Number)<>'integer' OR typeof(t.Attempt)<>'integer'
             OR typeof(t.Sequence)<>'integer' OR typeof(t.History)<>'integer' OR t.Sequence<1 OR t.History<0
             OR t.Sequence<>m.Sequence OR m.SenderId<>r.UserId OR m.ConversationId<>t.ConversationId
             OR (t.TaskId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM ModelCalls c
                WHERE c.Id=t.TaskId AND c.OperationId=t.Id AND c.SimulationChargeId IS NOT NULL))
             OR (t.State='applied' AND NOT EXISTS(SELECT 1 FROM ChatMessages a JOIN ModelCalls c
                 ON c.ResultId=a.ResultId WHERE c.Id=t.TaskId AND a.ConversationId=t.ConversationId)))
          OR EXISTS(SELECT 1 FROM ChatMessages m JOIN ChatThreads r ON r.Id=m.ConversationId
             WHERE NOT EXISTS(SELECT 1 FROM ChatVersions v WHERE v.MessageId=m.Id AND v.Number=1)
             OR (m.ResultId IS NULL AND m.SenderId<>r.UserId)
             OR (m.ResultId IS NOT NULL AND (m.SenderId<>r.ActorId OR NOT EXISTS(
                SELECT 1 FROM ChatTurns t JOIN ChatTaskSources c ON c.TaskId=t.TaskId
                WHERE t.ConversationId=m.ConversationId AND t.Id=c.OperationId AND c.Room=t.ConversationId
                AND c.Selection=t.Dependencies AND c.ResultId=m.ResultId AND t.Sequence+1=m.Sequence
                AND t.State='applied' AND c.ResultState='applied' AND c.Outcome='成功'))));
        DROP TABLE AuditChat14;

        CREATE TRIGGER Chat14_Turn BEFORE INSERT ON ChatTurns WHEN
            NEW.TaskId IS NOT NULL OR NEW.State<>'waiting' OR NEW.Sequence<1 OR NEW.History<0
            OR EXISTS(SELECT 1 FROM ChatTurns t WHERE t.Id=NEW.Id
              OR (t.ConversationId=NEW.ConversationId AND t.Number=NEW.Number)
              OR (t.MessageId=NEW.MessageId AND t.Attempt=NEW.Attempt))
            OR typeof(NEW.Sequence)<>'integer' OR typeof(NEW.History)<>'integer'
            OR typeof(NEW.Number)<>'integer' OR typeof(NEW.Attempt)<>'integer'
            OR NOT EXISTS(SELECT 1 FROM ChatMessages m JOIN ChatThreads r ON r.Id=m.ConversationId
              WHERE m.Id=NEW.MessageId AND m.Sequence=NEW.Sequence AND m.Disabled=0
              AND m.ResultId IS NULL AND r.History=NEW.History AND r.Id=NEW.ConversationId)
            BEGIN SELECT RAISE(ABORT,'invalid turn baseline'); END;
        CREATE TRIGGER Chat14_Bind BEFORE UPDATE OF TaskId ON ChatTurns WHEN
            OLD.State<>'waiting' OR NOT EXISTS(SELECT 1 FROM ChatTaskSources c JOIN ChatThreads r ON r.Id=c.Room
              WHERE c.TaskId=NEW.TaskId AND c.OperationId=NEW.Id AND c.Stage='reserved'
              AND c.Room=NEW.ConversationId AND c.Selection=NEW.Dependencies
              AND r.Turn=NEW.Number AND r.History=NEW.History)
            BEGIN SELECT RAISE(ABORT,'unverified chat task'); END;
        CREATE TRIGGER Chat14_Source BEFORE INSERT ON ChatMessages WHEN
            typeof(NEW.Sequence)<>'integer' OR EXISTS(SELECT 1 FROM ChatMessages m
              WHERE m.Id=NEW.Id OR (m.ConversationId=NEW.ConversationId AND m.Sequence=NEW.Sequence))
            OR NOT EXISTS(SELECT 1 FROM ChatThreads r WHERE r.Id=NEW.ConversationId AND (
              (NEW.SenderId=r.UserId AND NEW.ResultId IS NULL) OR
              (NEW.SenderId=r.ActorId AND EXISTS(
                SELECT 1 FROM ChatTaskSources c JOIN ChatTurns t ON t.TaskId=c.TaskId
                JOIN ChatMessages q ON q.Id=t.MessageId
                WHERE c.ResultId=NEW.ResultId AND c.OperationId=t.Id AND c.Room=r.Id
                  AND t.ConversationId=r.Id AND c.Selection=t.Dependencies AND t.State='waiting'
                  AND t.Number=r.Turn AND t.History=r.History AND q.Disabled=0
                  AND NEW.Sequence=t.Sequence+1 AND c.Stage='finished' AND c.ResultState='candidate' AND c.Outcome='成功'))))
            BEGIN SELECT RAISE(ABORT,'invalid chat message source'); END;
        -- SQLite 的 REPLACE 可能隐式删除已有行，不能只防 UPDATE。
        CREATE TRIGGER Chat14_ReplaceCall BEFORE INSERT ON ModelCalls
            WHEN EXISTS(SELECT 1 FROM ChatTurns WHERE TaskId=NEW.Id)
            BEGIN SELECT RAISE(ABORT,'fixed chat task'); END;
        CREATE TRIGGER Chat14_ProtectCall BEFORE UPDATE OF Id,OperationId,ResultId,AttemptId,SimulationChargeId,OnlineChargeId ON ModelCalls
            WHEN EXISTS(SELECT 1 FROM ChatTurns WHERE TaskId=OLD.Id)
            BEGIN SELECT RAISE(ABORT,'fixed chat task'); END;
        CREATE TRIGGER Chat14_ProtectTurn BEFORE DELETE ON ChatTurns WHEN OLD.TaskId IS NOT NULL
            BEGIN SELECT RAISE(ABORT,'fixed chat turn'); END;
        CREATE TRIGGER Chat14_Version BEFORE INSERT ON ChatVersions WHEN NEW.Number<>1 OR
            EXISTS(SELECT 1 FROM ChatVersions WHERE MessageId=NEW.MessageId)
            BEGIN SELECT RAISE(ABORT,'chat revision not supported'); END;
        CREATE TRIGGER Chat14_Epoch BEFORE INSERT ON ChatStates WHEN NEW.Epoch<0 OR typeof(NEW.Epoch)<>'integer'
            BEGIN SELECT RAISE(ABORT,'invalid chat epoch'); END;
        CREATE TRIGGER Chat14_Advance BEFORE UPDATE ON ChatStates WHEN NEW.Epoch<OLD.Epoch
            OR typeof(NEW.Epoch)<>'integer' OR NEW.InstanceId<>OLD.InstanceId
            BEGIN SELECT RAISE(ABORT,'invalid chat epoch'); END;
        CREATE TRIGGER Chat14_History AFTER UPDATE OF Disabled ON ChatMessages WHEN OLD.Disabled<>NEW.Disabled
            BEGIN UPDATE ChatThreads SET History=History+1 WHERE Id=NEW.ConversationId; END;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER Chat14_History; DROP TRIGGER Chat14_Advance; DROP TRIGGER Chat14_Epoch;
        DROP TRIGGER Chat14_Version; DROP TRIGGER Chat14_ProtectTurn; DROP TRIGGER Chat14_ProtectCall;
        DROP TRIGGER Chat14_ReplaceCall;
        DROP TRIGGER Chat14_Source; DROP TRIGGER Chat14_Bind; DROP TRIGGER Chat14_Turn;
        DROP VIEW ChatTaskSources;
        """);
}
