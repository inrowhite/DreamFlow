using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 主动发言没有“原提问”。只给已经送达的每一条正式消息留凭据，不为未发候选预占消息序号。
internal record LifeDelivery(Guid Id,Guid BranchId,Guid RoomId,Guid ActorId,Guid OperationId,DateOnly Day,
    int Ordinal,Guid TaskId,long StoryTicks,Guid ResultId,bool Group,bool Online,long Sequence,
    string Stamp,string Selection,string BodyHash,Guid? PrivateId,Guid? GroupId,Guid? GroupOperationId);
internal record LifeRoomEpoch(Guid Id,Guid Revision);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class LifeDeliverySchema : Migration
{
    public const string Id="20261230000025_LifeDeliveries";
    const string Rule="""
        Online IN (0,1) AND Sequence>0 AND StoryTicks BETWEEN 0 AND 3155378975999999999
        AND length(Stamp)=64 AND length(BodyHash)=64 AND length(Selection)>0
        AND (("Group"=0 AND Ordinal=1 AND PrivateId IS Id AND GroupId IS NULL AND GroupOperationId IS NULL)
          OR ("Group"=1 AND Ordinal BETWEEN 1 AND 3 AND PrivateId IS NULL AND GroupId IS Id AND GroupOperationId IS NOT NULL))
        """;
    internal static void Configure(ModelBuilder model)
    {
        var delivery=model.Entity<LifeDelivery>();
        delivery.ToTable("LifeDeliveries",t=>t.HasCheckConstraint("CK_LifeDelivery",Rule));
        delivery.HasOne<LifeJob>().WithMany().HasForeignKey(d=>d.OperationId).OnDelete(DeleteBehavior.Restrict);
        delivery.HasOne<ModelCall>().WithMany().HasForeignKey(d=>d.TaskId).OnDelete(DeleteBehavior.Restrict);
        delivery.HasOne<ConversationScope>().WithMany().HasForeignKey(d=>new{d.BranchId,d.RoomId})
            .HasPrincipalKey(c=>new{c.BranchId,c.Id}).OnDelete(DeleteBehavior.Restrict);
        delivery.HasOne<CharacterInstance>().WithMany().HasForeignKey(d=>new{d.BranchId,d.ActorId})
            .HasPrincipalKey(i=>new{i.BranchId,i.Id}).OnDelete(DeleteBehavior.Restrict);
        delivery.HasOne<ChatMessage>().WithMany().HasForeignKey(d=>d.PrivateId).OnDelete(DeleteBehavior.NoAction);
        delivery.HasOne<GroupPost>().WithMany().HasForeignKey(d=>d.GroupId).OnDelete(DeleteBehavior.NoAction);
        delivery.HasOne<GroupOperation>().WithMany().HasForeignKey(d=>d.GroupOperationId).OnDelete(DeleteBehavior.Restrict);
        delivery.HasIndex(d=>new{d.OperationId,d.Ordinal}).IsUnique();
        delivery.HasIndex(d=>new{d.ResultId,d.Ordinal}).IsUnique();
        delivery.HasIndex(d=>new{d.RoomId,d.Sequence}).IsUnique();
        delivery.HasIndex(d=>new{d.RoomId,d.Day});
        delivery.HasIndex(d=>d.GroupOperationId).IsUnique();
        // 免打扰和撤权往返不可复用旧确认。只随空会话删除派生修订，消息凭据永远不能级联删除。
        var epoch=model.Entity<LifeRoomEpoch>();
        epoch.ToTable("LifeRoomEpochs");
        epoch.HasOne<ConversationScope>().WithMany().HasForeignKey(e=>e.Id).OnDelete(DeleteBehavior.Cascade);
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE LifeRoomEpochs(Id TEXT NOT NULL PRIMARY KEY REFERENCES ConversationScopes(Id) ON DELETE CASCADE,
          Revision TEXT NOT NULL);
        CREATE TABLE LifeDeliveries(Id TEXT NOT NULL PRIMARY KEY,BranchId TEXT NOT NULL,RoomId TEXT NOT NULL,
          ActorId TEXT NOT NULL,OperationId TEXT NOT NULL REFERENCES LifeJobs(Id) ON DELETE RESTRICT,Day TEXT NOT NULL,
          Ordinal INTEGER NOT NULL,TaskId TEXT NOT NULL REFERENCES ModelCalls(Id) ON DELETE RESTRICT,
          StoryTicks INTEGER NOT NULL,ResultId TEXT NOT NULL,"Group" INTEGER NOT NULL,Online INTEGER NOT NULL,
          Sequence INTEGER NOT NULL,Stamp TEXT NOT NULL,Selection TEXT NOT NULL,BodyHash TEXT NOT NULL,
          PrivateId TEXT REFERENCES ChatMessages(Id) DEFERRABLE INITIALLY DEFERRED,
          GroupId TEXT REFERENCES GroupPosts(Id) DEFERRABLE INITIALLY DEFERRED,
          GroupOperationId TEXT UNIQUE REFERENCES GroupOperations(Id) ON DELETE RESTRICT,
          FOREIGN KEY(BranchId,RoomId) REFERENCES ConversationScopes(BranchId,Id) ON DELETE RESTRICT,
          FOREIGN KEY(BranchId,ActorId) REFERENCES Instances(BranchId,Id) ON DELETE RESTRICT,
          UNIQUE(OperationId,Ordinal),UNIQUE(ResultId,Ordinal),UNIQUE(RoomId,Sequence),CHECK({Rule}));
        CREATE INDEX IX_LifeDeliveries_RoomDay ON LifeDeliveries(RoomId,Day);
        CREATE TRIGGER Life25_Fixed BEFORE UPDATE ON LifeDeliveries BEGIN SELECT RAISE(ABORT,'fixed delivery'); END;
        CREATE TRIGGER Life25_Keep BEFORE DELETE ON LifeDeliveries BEGIN SELECT RAISE(ABORT,'fixed delivery'); END;
        CREATE TRIGGER Life25_Delivery BEFORE INSERT ON LifeDeliveries WHEN
          verify_life_delivery(NEW.Id,NEW.TaskId,NEW.Ordinal,NEW.Stamp,NEW.Selection,NEW.BodyHash)<>1
          OR EXISTS(SELECT 1 FROM LifeDeliveries WHERE Id=NEW.Id OR GroupOperationId=NEW.GroupOperationId
            OR (RoomId=NEW.RoomId AND Sequence=NEW.Sequence) OR (ResultId=NEW.ResultId AND Ordinal=NEW.Ordinal))
          OR EXISTS(SELECT 1 FROM ChatMessages WHERE Id=NEW.Id OR ResultId=NEW.ResultId)
          OR EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id OR OperationId=NEW.GroupOperationId)
          OR NEW.Ordinal<>(SELECT count(*)+1 FROM LifeDeliveries WHERE OperationId=NEW.OperationId)
          OR EXISTS(SELECT 1 FROM LifeDeliveries d WHERE d.OperationId=NEW.OperationId AND
            (d.TaskId<>NEW.TaskId OR d.ResultId<>NEW.ResultId OR d.RoomId<>NEW.RoomId OR d.ActorId<>NEW.ActorId
            OR d.Sequence-d.Ordinal<>NEW.Sequence-NEW.Ordinal OR d.BodyHash<>NEW.BodyHash))
          OR NOT EXISTS(
            SELECT 1 FROM LifeJobs j JOIN ModelCalls m ON m.Id=j.TaskId AND m.OperationId=j.Id
            JOIN (SELECT Id,Snapshot,State,0 Online FROM SimulationCharges UNION ALL
                  SELECT Id,Snapshot,State,1 Online FROM OnlineCharges) q
              ON q.Id=coalesce(m.OnlineChargeId,m.SimulationChargeId) AND q.Online=(m.OnlineChargeId IS NOT NULL)
            JOIN ClockTargets t ON t.BranchId=j.BranchId JOIN BranchClocks b ON b.Id=t.BranchId
            JOIN ConversationScopes c ON c.BranchId=j.BranchId AND c.Id=j.RoomId
            JOIN Instances i ON i.BranchId=j.BranchId AND i.Id=j.ActorId
            WHERE j.Id=NEW.OperationId AND j.Kind='speak' AND j.State='delivering'
              AND j.ActorId=NEW.ActorId AND j.RoomId=NEW.RoomId AND j.BranchId=NEW.BranchId
              AND m.Id=NEW.TaskId AND m.ResultId=NEW.ResultId AND m.Stage='finished' AND m.ResultState='candidate'
              AND j.Proof=m.Digest AND j.Basis=NEW.Selection
              AND json_extract(m.Receipt,'$.Outcome')='成功' AND json_extract(m.Receipt,'$.BodyHash')=NEW.BodyHash
              AND q.State IN ('settled','pending') AND q.Online=NEW.Online
              AND json_extract(q.Snapshot,'$.Origin.Owner.Purpose')='Life'
              AND upper(json_extract(q.Snapshot,'$.Origin.Owner.ObjectId'))=j.BranchId
              AND upper(json_extract(q.Snapshot,'$.Origin.Owner.ObjectRevision'))=j.Id
              AND json_extract(q.Snapshot,'$.Origin.Owner.Selection')=NEW.Selection
              AND upper(json_extract(q.Snapshot,'$.Origin.ResultId'))=m.ResultId
              AND upper(json_extract(q.Snapshot,'$.Origin.AttemptId'))=m.AttemptId
              AND t.Sleeping=0 AND t.Revision=j.ClockRevision AND b.Paused=0 AND c.LastSequence+1=NEW.Sequence
              AND i.Control='agent' AND i.CardRevisionId IS NOT NULL
              AND ((NEW."Group"=0 AND EXISTS(SELECT 1 FROM ChatThreads r JOIN Instances u ON u.Id=r.UserId
                    WHERE r.Id=c.Id AND r.ActorId=i.Id AND r.Kind='private' AND u.Control='user'))
                OR (NEW."Group"=1 AND EXISTS(SELECT 1 FROM GroupRooms r JOIN Instances u ON u.Id=r.UserId
                  JOIN GroupRevisions v ON v.ConversationId=r.Id JOIN GroupEntries e ON e.RevisionId=v.Id
                  JOIN GroupOperations o ON o.ConversationId=r.Id
                  WHERE r.Id=c.Id AND u.Control='user' AND e.InstanceId=i.Id AND v.Model<>'off'
                    AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=r.Id)
                    AND o.Id=NEW.GroupOperationId AND o.Kind='send' AND o.Result=NEW.Id))))
          BEGIN SELECT RAISE(ABORT,'invalid life delivery'); END;

        -- 保留第 15 和 19 版的全部前台来源检查。生活消息必须在同一事务先登记不可复用的送达凭据。
        DROP TRIGGER Chat15_Source;
        CREATE TRIGGER Life25_Private BEFORE INSERT ON ChatMessages WHEN
            typeof(NEW.Sequence)<>'integer' OR EXISTS(SELECT 1 FROM ChatMessages m
              WHERE m.Id=NEW.Id OR (m.ConversationId=NEW.ConversationId AND m.Sequence=NEW.Sequence))
            OR (NEW.StoryTime IS NOT NULL AND NOT EXISTS(SELECT 1 FROM LifeDeliveries WHERE Id=NEW.Id AND PrivateId=NEW.Id))
            OR NOT EXISTS(SELECT 1 FROM ChatThreads r WHERE r.Id=NEW.ConversationId AND (
              (NEW.SenderId=r.UserId AND NEW.ResultId IS NULL AND (NEW.Mode='demo' OR EXISTS(
                 SELECT 1 FROM ChatPermits p WHERE p.ConversationId=r.Id AND p.MessageId=NEW.Id))) OR
              (NEW.SenderId=r.ActorId AND EXISTS(
                SELECT 1 FROM Chat15_Sources c JOIN ChatTurns t ON t.TaskId=c.TaskId
                JOIN ChatMessages q ON q.Id=t.MessageId
                WHERE c.ResultId=NEW.ResultId AND c.OperationId=t.Id AND c.Room=r.Id
                  AND t.ConversationId=r.Id AND c.Selection=t.Dependencies AND t.State='waiting'
                  AND t.Number=r.Turn AND t.History=r.History AND q.Disabled=0 AND t.Mode=NEW.Mode AND c.Mode=NEW.Mode AND q.Mode=NEW.Mode
                  AND NEW.Sequence=t.Sequence+1 AND c.Stage='finished' AND c.ResultState='candidate' AND c.Outcome='成功'))
              OR (NEW.SenderId=r.ActorId AND EXISTS(SELECT 1 FROM LifeDeliveries d
                  WHERE d.Id=NEW.Id AND d.PrivateId=NEW.Id AND d.RoomId=r.Id AND d.ActorId=r.ActorId AND d.Sequence=NEW.Sequence
                    AND d.ResultId=NEW.ResultId AND d.StoryTicks=NEW.StoryTime AND d.Online=(NEW.Mode='online')))))
            BEGIN SELECT RAISE(ABORT,'invalid chat message source'); END;
        CREATE TRIGGER Life25_Story BEFORE UPDATE OF StoryTime ON ChatMessages
            WHEN NEW.StoryTime IS NOT OLD.StoryTime
            BEGIN SELECT RAISE(ABORT,'fixed story time'); END;
        DROP TRIGGER Group19_Post;
        CREATE TRIGGER Life25_Group BEFORE INSERT ON GroupPosts WHEN
              EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id OR OperationId=NEW.OperationId)
              OR NOT EXISTS(SELECT 1 FROM GroupRooms r JOIN ConversationScopes c ON c.Id=r.Id
                JOIN Instances i ON i.Id=r.UserId JOIN Worlds w ON i.WorldId=w.Id
                JOIN GroupOperations o ON o.ConversationId=r.Id AND o.Kind='send'
                LEFT JOIN GroupDeliveries d ON d.Id=NEW.Id
                LEFT JOIN LifeDeliveries l ON l.Id=NEW.Id AND l.GroupId=NEW.Id
                WHERE r.Id=NEW.ConversationId AND i.Control='user' AND i.CardRevisionId IS NULL
                AND (i.Participation='local' OR (w.IsSpace=1 AND i.Participation IN ('remote','independent'))) AND w.Archived=0
                AND o.Id=NEW.OperationId AND o.Result=NEW.Id AND NEW.Sequence=c.LastSequence+1
                AND ((d.Id IS NULL AND l.Id IS NULL AND NEW.SenderId=r.UserId)
                 OR (l.Id IS NULL AND d.SpeakerId=NEW.SenderId AND d.OperationId=o.Id)
                 OR (d.Id IS NULL AND l.RoomId=r.Id AND l.ActorId=NEW.SenderId AND l.Sequence=NEW.Sequence AND l.GroupOperationId=o.Id)))
              BEGIN SELECT RAISE(ABORT,'invalid group source'); END;
        """);

    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException("请从升级前备份恢复。");
}
