using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

public record ChatRegeneration(Guid TurnId,Guid MessageId,int Version,long Last);
public record ChatChange(Guid OperationId,Guid MessageId,int Previous,long History,Guid? TurnId);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class ChatRevisionSchema : Migration
{
    internal const string Id="20261226000016_ChatRevisions";

    internal static void Configure(ModelBuilder model)
    {
        var requests=model.Entity<ChatRegeneration>();
        requests.HasKey(x=>x.TurnId);
        requests.HasOne<ChatTurn>().WithMany().HasForeignKey(x=>x.TurnId).OnDelete(DeleteBehavior.NoAction);
        requests.HasOne<ChatVersion>().WithMany().HasForeignKey(x=>new{x.MessageId,x.Version}).OnDelete(DeleteBehavior.NoAction);
        var changes=model.Entity<ChatChange>();
        changes.HasKey(x=>x.OperationId);
        changes.HasIndex(x=>x.TurnId).IsUnique();
        changes.HasIndex(x=>new{x.MessageId,x.Previous}).IsUnique();
        changes.HasOne<ChatRegeneration>().WithMany().HasForeignKey(x=>x.TurnId).OnDelete(DeleteBehavior.NoAction);
        changes.HasOne<ChatOperation>().WithMany().HasForeignKey(x=>x.OperationId).OnDelete(DeleteBehavior.NoAction);
        changes.HasOne<ChatVersion>().WithMany().HasForeignKey(x=>new{x.MessageId,x.Previous}).OnDelete(DeleteBehavior.NoAction);
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql("""
        CREATE TEMP TABLE Audit16(ok INTEGER NOT NULL CONSTRAINT invalid_chat_source CHECK(ok=1));
        INSERT INTO Audit16 SELECT 0 WHERE
          EXISTS(SELECT 1 FROM ChatVersions WHERE Number<>1)
          OR EXISTS(SELECT 1 FROM ChatMessages m JOIN ChatThreads r ON r.Id=m.ConversationId
            WHERE m.Disabled NOT IN (0,1) OR NOT EXISTS(SELECT 1 FROM ChatVersions v WHERE v.MessageId=m.Id)
            OR (m.ResultId IS NULL AND (m.SenderId<>r.UserId OR NOT EXISTS(
              SELECT 1 FROM ChatTurns t WHERE t.MessageId=m.Id AND t.Attempt=0 AND t.Sequence=m.Sequence
                AND t.ConversationId=r.Id AND t.Mode=m.Mode)))
            OR (m.ResultId IS NOT NULL AND (m.SenderId<>r.ActorId OR NOT EXISTS(
              SELECT 1 FROM ChatTurns t JOIN Chat15_Sources c ON c.TaskId=t.TaskId
              JOIN ChatMessages q ON q.Id=t.MessageId WHERE t.Id=c.OperationId AND t.ConversationId=r.Id
                AND c.Room=r.Id AND c.Selection=t.Dependencies AND t.State='applied' AND c.ResultState='applied'
                AND c.Outcome='成功' AND c.Mode=m.Mode AND t.Mode=m.Mode AND m.ResultId=c.ResultId
                AND q.ConversationId=r.Id AND q.SenderId=r.UserId AND q.Mode=m.Mode AND q.Sequence=t.Sequence
                AND t.Sequence+1=m.Sequence))))
          OR EXISTS(SELECT 1 FROM ChatTurns t JOIN ChatMessages q ON q.Id=t.MessageId
            WHERE t.ConversationId<>q.ConversationId OR q.ResultId IS NOT NULL OR q.Sequence<>t.Sequence
            OR t.Mode<>q.Mode OR (t.State='applied' AND NOT EXISTS(
              SELECT 1 FROM ModelCalls c JOIN ChatMessages m ON m.ResultId=c.ResultId WHERE c.Id=t.TaskId)));
        DROP TABLE Audit16;
        INSERT INTO Settings(Id,Value)
          SELECT 'chat.read.'||lower(replace(r.Id,'-','')),CAST(s.LastSequence AS TEXT)
          FROM ChatThreads r JOIN ConversationScopes s ON s.Id=r.Id WHERE r.Kind='private';

        CREATE TABLE ChatRegenerations(TurnId TEXT NOT NULL PRIMARY KEY REFERENCES ChatTurns(Id),
            MessageId TEXT NOT NULL,Version INTEGER NOT NULL,Last INTEGER NOT NULL,
            FOREIGN KEY(MessageId,Version) REFERENCES ChatVersions(MessageId,Number));
        CREATE TABLE ChatChanges(OperationId TEXT NOT NULL PRIMARY KEY REFERENCES ChatOperations(Id),
            MessageId TEXT NOT NULL,Previous INTEGER NOT NULL,History INTEGER NOT NULL,
            TurnId TEXT UNIQUE REFERENCES ChatRegenerations(TurnId),UNIQUE(MessageId,Previous),
            FOREIGN KEY(MessageId,Previous) REFERENCES ChatVersions(MessageId,Number));

        -- 在本事务末尾检查首版，允许 EF 先写消息再写版本。
        CREATE TABLE ChatFirst(MessageId TEXT NOT NULL PRIMARY KEY REFERENCES ChatMessages(Id),
            Number INTEGER NOT NULL CHECK(Number=1),
            FOREIGN KEY(MessageId,Number) REFERENCES ChatVersions(MessageId,Number) DEFERRABLE INITIALLY DEFERRED);
        INSERT INTO ChatFirst SELECT Id,1 FROM ChatMessages;
        CREATE TRIGGER Chat16_First AFTER INSERT ON ChatMessages BEGIN
          INSERT INTO ChatFirst VALUES(NEW.Id,1);
        END;
        CREATE TRIGGER Chat16_KeepFirst BEFORE DELETE ON ChatFirst BEGIN SELECT RAISE(ABORT,'fixed first'); END;
        CREATE TRIGGER Chat16_New BEFORE INSERT ON ChatMessages WHEN NEW.Disabled<>0 OR
          EXISTS(SELECT 1 FROM ChatRegenerations g JOIN ChatTurns t ON t.Id=g.TurnId
            JOIN ModelCalls c ON c.Id=t.TaskId WHERE c.ResultId=NEW.ResultId)
          BEGIN SELECT RAISE(ABORT,'invalid initial message'); END;

        CREATE TRIGGER Chat16_Regenerate BEFORE INSERT ON ChatRegenerations WHEN
          EXISTS(SELECT 1 FROM ChatRegenerations WHERE TurnId=NEW.TurnId) OR NOT EXISTS(
            SELECT 1 FROM ChatTurns t JOIN ChatThreads r ON r.Id=t.ConversationId
            JOIN ConversationScopes s ON s.Id=r.Id JOIN ChatMessages m ON m.ConversationId=r.Id
            JOIN ChatMessages q ON q.Id=t.MessageId
            WHERE t.Id=NEW.TurnId AND t.State='waiting' AND t.TaskId IS NULL AND r.History=t.History AND r.Turn=t.Number
              AND t.Attempt>0 AND m.Id=NEW.MessageId AND m.Disabled=0 AND q.Disabled=0 AND q.Sequence+1=m.Sequence
              AND m.SenderId=r.ActorId AND m.Mode=t.Mode AND s.LastSequence=NEW.Last
              AND NOT EXISTS(SELECT 1 FROM ChatChanges WHERE MessageId=m.Id AND Previous=NEW.Version))
          BEGIN SELECT RAISE(ABORT,'invalid regeneration'); END;
        CREATE TRIGGER Chat16_FixedTarget BEFORE UPDATE ON ChatRegenerations BEGIN SELECT RAISE(ABORT,'fixed target'); END;
        CREATE TRIGGER Chat16_KeepTarget BEFORE DELETE ON ChatRegenerations BEGIN SELECT RAISE(ABORT,'fixed target'); END;

        -- 应用仅在已核验的短事务连接上注册本次意图和候选正文。外部直写没有该授权。
        CREATE TRIGGER Chat16_Change BEFORE INSERT ON ChatChanges WHEN
          EXISTS(SELECT 1 FROM ChatChanges WHERE OperationId=NEW.OperationId OR TurnId=NEW.TurnId
            OR (MessageId=NEW.MessageId AND Previous=NEW.Previous))
          OR NOT EXISTS(SELECT 1 FROM ChatMessages m JOIN ChatThreads r ON r.Id=m.ConversationId
              JOIN ChatOperations op ON op.Id=NEW.OperationId AND op.Target=m.Id
              JOIN Instances a ON a.Id=r.ActorId AND a.Control='agent'
              JOIN Instances u ON u.Id=r.UserId AND u.Control='user'
              WHERE m.Id=NEW.MessageId AND m.Disabled=0 AND r.History=NEW.History
              AND verify_chat_change(op.Id,m.Id,NEW.Previous,NEW.TurnId)=1
              AND (NEW.TurnId IS NULL OR EXISTS(
                SELECT 1 FROM ChatRegenerations g JOIN ChatTurns t ON t.Id=g.TurnId
                JOIN Chat15_Sources c ON c.TaskId=t.TaskId JOIN ChatMessages q ON q.Id=t.MessageId
                JOIN ConversationScopes s ON s.Id=r.Id JOIN ModelCalls task ON task.Id=t.TaskId
                WHERE g.TurnId=NEW.TurnId AND g.MessageId=m.Id AND g.Version=NEW.Previous
                  AND s.LastSequence=g.Last AND q.Disabled=0 AND q.Sequence+1=m.Sequence AND q.ConversationId=r.Id
                  AND q.SenderId=r.UserId AND m.SenderId=r.ActorId AND t.History=r.History AND t.Number=r.Turn
                  AND t.State='waiting' AND t.ConversationId=r.Id AND t.Mode=m.Mode AND q.Mode=m.Mode
                  AND c.Room=r.Id AND c.OperationId=t.Id AND c.Selection=t.Dependencies AND c.Mode=t.Mode
                  AND c.Stage='finished' AND c.Outcome='成功' AND c.ResultState='candidate'
                  AND chat_body_hash()=json_extract(task.Receipt,'$.BodyHash'))))
          BEGIN SELECT RAISE(ABORT,'invalid change'); END;
        CREATE TRIGGER Chat16_KeepChange BEFORE UPDATE ON ChatChanges BEGIN SELECT RAISE(ABORT,'fixed change'); END;
        CREATE TRIGGER Chat16_NoDelete BEFORE DELETE ON ChatChanges BEGIN SELECT RAISE(ABORT,'fixed change'); END;
        CREATE TRIGGER Chat16_Operation BEFORE UPDATE ON ChatOperations WHEN EXISTS(
          SELECT 1 FROM ChatChanges WHERE OperationId=OLD.Id) BEGIN SELECT RAISE(ABORT,'fixed operation'); END;
        CREATE TRIGGER Chat16_ReplaceOp BEFORE INSERT ON ChatOperations WHEN EXISTS(
          SELECT 1 FROM ChatChanges WHERE OperationId=NEW.Id) BEGIN SELECT RAISE(ABORT,'fixed operation'); END;

        DROP TRIGGER Chat15_Version;
        CREATE TRIGGER Chat16_Version BEFORE INSERT ON ChatVersions WHEN
          typeof(NEW.Number)<>'integer' OR NEW.Number<1 OR
          EXISTS(SELECT 1 FROM ChatVersions WHERE MessageId=NEW.MessageId AND Number=NEW.Number)
          OR (NEW.Number>1 AND NOT EXISTS(SELECT 1 FROM ChatChanges WHERE MessageId=NEW.MessageId
            AND Previous=NEW.Number-1 AND TurnId IS NOT NULL))
          BEGIN SELECT RAISE(ABORT,'unauthorized version'); END;
        CREATE TRIGGER Chat16_History BEFORE UPDATE OF History ON ChatThreads WHEN
          NEW.History<>OLD.History+1 OR NOT EXISTS(
            SELECT 1 FROM ChatChanges c JOIN ChatMessages m ON m.Id=c.MessageId
            WHERE m.ConversationId=OLD.Id AND c.History=OLD.History)
          BEGIN SELECT RAISE(ABORT,'unauthorized history'); END;
        CREATE TRIGGER Chat16_Disable BEFORE UPDATE OF Disabled ON ChatMessages WHEN
          OLD.Disabled<>0 OR NEW.Disabled<>1 OR NOT EXISTS(
            SELECT 1 FROM ChatChanges WHERE MessageId=NEW.Id AND TurnId IS NULL)
          BEGIN SELECT RAISE(ABORT,'unauthorized deletion'); END;
        -- 删除沿用 Chat15_History。只有采纳才在这里推进。
        CREATE TRIGGER Chat16_Delete AFTER INSERT ON ChatChanges WHEN NEW.TurnId IS NULL BEGIN
          UPDATE ChatMessages SET Disabled=1 WHERE Id=NEW.MessageId;
        END;
        CREATE TRIGGER Chat16_Adopt AFTER INSERT ON ChatChanges WHEN NEW.TurnId IS NOT NULL BEGIN
          INSERT INTO ChatVersions SELECT MessageId,Number+1,chat_body(),Label,CardRevisionId,VisualId,Avatar
            FROM ChatVersions WHERE MessageId=NEW.MessageId AND Number=NEW.Previous;
          UPDATE ChatThreads SET History=History+1 WHERE Id=(SELECT ConversationId FROM ChatMessages WHERE Id=NEW.MessageId);
        END;
        """);

    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException("请从升级前的备份恢复。");
}
