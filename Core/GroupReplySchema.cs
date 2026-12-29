using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 每版有完整的有效成员。Joined 为首次可见序号，Since 是本次入群的版本。
// 连续两版之间的差集即退出记录，即使期间没有消息也能辨别再次加入。
public record GroupRevision(Guid Id,Guid ConversationId,long Number,long Boundary,string Digest,string Label,
    string Origin,string Rules,Guid? Cover,string Model,DateTimeOffset Created);
public record GroupEntry(Guid RevisionId,Guid InstanceId,long Joined,long Since,string Label,string Medium,
    string Motive,Guid? Avatar,bool Solo);
public record GroupRound(Guid Id,Guid ConversationId,Guid InputId,Guid RevisionId,long Start,string Basis,
    string Digest,string State,int Total=0,Guid? TaskId=null);
public record GroupDelivery(Guid Id,Guid RoundId,Guid ResultId,int Ordinal,Guid SpeakerId,Guid OperationId);

[DbContext(typeof(Store)),Migration("20261229000018_GroupReplies")]
public sealed class GroupReplySchema:Migration
{
    const string RevisionRule="Number>=0 AND Boundary>=0 AND length(Label)>0 AND Model IN ('inherit','demo','off')";
    const string EntryRule="Joined>=1 AND Since>=0 AND length(Label)>0 AND length(Medium)>0 AND Solo IN (0,1)";
    const string RoundRule="Start>0 AND Total BETWEEN 0 AND 6 AND State IN ('waiting','sending','done','empty','stopped','stale','invalid','interrupted','failed')";
    const string DeliveryRule="Ordinal BETWEEN 1 AND 6";
    internal static void Configure(ModelBuilder model)
    {
        var revisions=model.Entity<GroupRevision>();
        revisions.ToTable("GroupRevisions",t=>t.HasCheckConstraint("CK_GroupRevision",RevisionRule));
        revisions.HasOne<GroupRoom>().WithMany().HasForeignKey(x=>x.ConversationId).OnDelete(DeleteBehavior.NoAction);
        revisions.HasOne<Asset>().WithMany().HasForeignKey(x=>x.Cover).OnDelete(DeleteBehavior.NoAction);
        revisions.HasIndex(x=>new{x.ConversationId,x.Number}).IsUnique();
        var entries=model.Entity<GroupEntry>();
        entries.ToTable("GroupEntries",t=>t.HasCheckConstraint("CK_GroupEntry",EntryRule));
        entries.HasKey(x=>new{x.RevisionId,x.InstanceId});
        entries.HasOne<GroupRevision>().WithMany().HasForeignKey(x=>x.RevisionId).OnDelete(DeleteBehavior.NoAction);
        entries.HasOne<CharacterInstance>().WithMany().HasForeignKey(x=>x.InstanceId).OnDelete(DeleteBehavior.NoAction);
        entries.HasOne<Asset>().WithMany().HasForeignKey(x=>x.Avatar).OnDelete(DeleteBehavior.NoAction);
        var rounds=model.Entity<GroupRound>();
        rounds.ToTable("GroupRounds",t=>t.HasCheckConstraint("CK_GroupRound",RoundRule));
        rounds.HasOne<GroupRoom>().WithMany().HasForeignKey(x=>x.ConversationId).OnDelete(DeleteBehavior.NoAction);
        rounds.HasOne<GroupRevision>().WithMany().HasForeignKey(x=>x.RevisionId).OnDelete(DeleteBehavior.NoAction);
        rounds.HasOne<GroupPost>().WithMany().HasForeignKey(x=>x.InputId).OnDelete(DeleteBehavior.NoAction);
        rounds.HasOne<ModelCall>().WithMany().HasForeignKey(x=>x.TaskId).OnDelete(DeleteBehavior.NoAction);
        rounds.HasIndex(x=>x.TaskId).IsUnique();
        rounds.HasIndex(x=>x.InputId).IsUnique();
        var deliveries=model.Entity<GroupDelivery>();
        deliveries.ToTable("GroupDeliveries",t=>t.HasCheckConstraint("CK_GroupDelivery",DeliveryRule));
        deliveries.HasOne<GroupRound>().WithMany().HasForeignKey(x=>x.RoundId).OnDelete(DeleteBehavior.NoAction);
        deliveries.HasOne<GroupOperation>().WithMany().HasForeignKey(x=>x.OperationId).OnDelete(DeleteBehavior.NoAction);
        deliveries.HasOne<GroupPost>().WithMany().HasForeignKey(x=>x.Id).OnDelete(DeleteBehavior.NoAction);
        deliveries.HasIndex(x=>x.OperationId).IsUnique();
        deliveries.HasIndex(x=>new{x.ResultId,x.Ordinal}).IsUnique();
        deliveries.HasIndex(x=>new{x.RoundId,x.Ordinal}).IsUnique();
    }

    protected override void Up(MigrationBuilder migration)
    {
        const string seed="""
            INSERT INTO GroupEntries SELECT r.Id,m.InstanceId,1,0,m.Nickname,s.Medium,s.Motive,s.Avatar,0
              FROM GroupRooms r JOIN ConversationMembers m ON m.ConversationId=r.Id JOIN GroupSeats s ON s.MemberId=m.Id
              WHERE r.Id=NEW.Id;
            INSERT INTO GroupRevisions SELECT Id,Id,0,0,Digest,Label,Origin,Rules,Cover,'inherit',Created
              FROM GroupRooms WHERE Id=NEW.Id;
            """;
        migration.Sql($"""
            CREATE TABLE GroupRevisions(Id TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),
              Number INTEGER NOT NULL,Boundary INTEGER NOT NULL,Digest TEXT NOT NULL,Label TEXT NOT NULL,Origin TEXT NOT NULL,
              Rules TEXT NOT NULL,Cover TEXT REFERENCES Assets(Id),Model TEXT NOT NULL,Created TEXT NOT NULL,
              UNIQUE(ConversationId,Number),CHECK({RevisionRule}));
            CREATE TABLE GroupEntries(RevisionId TEXT NOT NULL REFERENCES GroupRevisions(Id) DEFERRABLE INITIALLY DEFERRED,
              InstanceId TEXT NOT NULL REFERENCES Instances(Id),Joined INTEGER NOT NULL,Since INTEGER NOT NULL,
              Label TEXT NOT NULL,Medium TEXT NOT NULL,Motive TEXT NOT NULL,Avatar TEXT REFERENCES Assets(Id),
              Solo INTEGER NOT NULL,PRIMARY KEY(RevisionId,InstanceId),CHECK({EntryRule}));
            CREATE TABLE GroupRounds(Id TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),
              InputId TEXT NOT NULL UNIQUE REFERENCES GroupPosts(Id),RevisionId TEXT NOT NULL REFERENCES GroupRevisions(Id),
              Start INTEGER NOT NULL,Basis TEXT NOT NULL,Digest TEXT NOT NULL,State TEXT NOT NULL,Total INTEGER NOT NULL,
              TaskId TEXT UNIQUE REFERENCES ModelCalls(Id),CHECK({RoundRule}));
            CREATE TABLE GroupDeliveries(Id TEXT NOT NULL PRIMARY KEY REFERENCES GroupPosts(Id) DEFERRABLE INITIALLY DEFERRED,
              RoundId TEXT NOT NULL REFERENCES GroupRounds(Id),ResultId TEXT NOT NULL,Ordinal INTEGER NOT NULL,
              SpeakerId TEXT NOT NULL,OperationId TEXT NOT NULL UNIQUE REFERENCES GroupOperations(Id),
              UNIQUE(ResultId,Ordinal),UNIQUE(RoundId,Ordinal),CHECK({DeliveryRule}));

            {seed.Replace("WHERE r.Id=NEW.Id","").Replace(" WHERE Id=NEW.Id","")}
            CREATE TRIGGER Group18_Seed AFTER INSERT ON GroupRooms BEGIN
              {seed}
            END;
            CREATE TRIGGER Group18_Entry BEFORE INSERT ON GroupEntries WHEN
              EXISTS(SELECT 1 FROM GroupRevisions WHERE Id=NEW.RevisionId)
              BEGIN SELECT RAISE(ABORT,'sealed membership'); END;
            CREATE TRIGGER Group18_Revision BEFORE INSERT ON GroupRevisions WHEN
              EXISTS(SELECT 1 FROM GroupRevisions WHERE Id=NEW.Id)
              OR NEW.Number<>coalesce((SELECT max(Number)+1 FROM GroupRevisions WHERE ConversationId=NEW.ConversationId),0)
              OR NEW.Boundary<>(SELECT LastSequence FROM ConversationScopes WHERE Id=NEW.ConversationId)
              OR (SELECT count(*) FROM GroupEntries WHERE RevisionId=NEW.Id)<3
              OR NOT EXISTS(SELECT 1 FROM GroupEntries e JOIN GroupRooms r ON r.UserId=e.InstanceId
                 WHERE e.RevisionId=NEW.Id AND r.Id=NEW.ConversationId AND e.Solo=0)
              OR EXISTS(SELECT 1 FROM GroupEntries e JOIN GroupRooms r ON r.Id=NEW.ConversationId
                 JOIN Instances u ON u.Id=r.UserId JOIN Instances i ON i.Id=e.InstanceId
                 LEFT JOIN GroupRevisions p ON p.ConversationId=r.Id AND p.Number=NEW.Number-1
                 LEFT JOIN GroupEntries old ON old.RevisionId=p.Id AND old.InstanceId=i.Id
                 WHERE e.RevisionId=NEW.Id AND (i.BranchId<>r.BranchId OR i.EnvironmentId IS NOT u.EnvironmentId
                   OR e.Joined<>coalesce(old.Joined,NEW.Boundary+1) OR e.Since<>coalesce(old.Since,NEW.Number)
                   OR (i.Id<>u.Id AND (i.CardRevisionId IS NULL OR (old.InstanceId IS NULL AND i.Control<>'agent')))))
              BEGIN SELECT RAISE(ABORT,'invalid group revision'); END;
            CREATE TRIGGER Group18_Round BEFORE INSERT ON GroupRounds WHEN NEW.State<>'waiting' OR NEW.TaskId IS NOT NULL
              OR NEW.Total<>0 OR EXISTS(SELECT 1 FROM GroupRounds WHERE Id=NEW.Id OR InputId=NEW.InputId)
              OR NOT EXISTS(SELECT 1 FROM GroupRooms r JOIN GroupRevisions v ON v.ConversationId=r.Id
                JOIN GroupPosts p ON p.ConversationId=r.Id AND p.SenderId=r.UserId
                JOIN ConversationScopes c ON c.Id=r.Id
                WHERE r.Id=NEW.ConversationId AND v.Id=NEW.RevisionId AND p.Id=NEW.InputId AND NEW.Start=p.Sequence
                AND c.LastSequence=NEW.Start AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=r.Id)
                AND v.Model<>'off' AND NOT EXISTS(SELECT 1 FROM GroupEntries e WHERE e.RevisionId=v.Id AND e.Joined>NEW.Start))
              BEGIN SELECT RAISE(ABORT,'invalid group round'); END;
            CREATE TRIGGER Group18_Progress BEFORE UPDATE ON GroupRounds WHEN
              OLD.State NOT IN ('waiting','sending') OR OLD.Id<>NEW.Id OR NEW.ConversationId<>OLD.ConversationId
              OR NEW.InputId<>OLD.InputId OR NEW.Start<>OLD.Start OR NEW.Basis<>OLD.Basis OR NEW.RevisionId<>OLD.RevisionId
              OR NEW.Digest<>OLD.Digest OR (OLD.Total>0 AND OLD.Total<>NEW.Total)
              OR (OLD.TaskId IS NOT NULL AND NEW.TaskId IS NOT OLD.TaskId)
              OR (NEW.TaskId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM ModelCalls WHERE Id=NEW.TaskId
                 AND OperationId=NEW.Id AND SimulationChargeId IS NOT NULL))
              OR (NEW.State='sending' AND (NEW.Total=0 OR NEW.TaskId IS NULL))
              OR (OLD.State='sending' AND NEW.State IN ('waiting','empty'))
              OR (NEW.State='done' AND (NEW.Total=0 OR NEW.Total<>(SELECT count(*) FROM GroupDeliveries WHERE RoundId=NEW.Id)))
              BEGIN SELECT RAISE(ABORT,'invalid round progress'); END;
            CREATE TRIGGER Group18_Delivery BEFORE INSERT ON GroupDeliveries WHEN
              EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id) OR NOT EXISTS(
              SELECT 1 FROM GroupRounds t JOIN GroupRooms r ON r.Id=t.ConversationId
              JOIN GroupRevisions v ON v.Id=t.RevisionId JOIN ConversationScopes c ON c.Id=r.Id
              JOIN GroupEntries e ON e.RevisionId=v.Id AND e.InstanceId=NEW.SpeakerId
              JOIN Instances i ON i.Id=e.InstanceId AND i.BranchId=r.BranchId
              JOIN GroupOperations o ON o.Id=NEW.OperationId AND o.ConversationId=r.Id AND o.Result=NEW.Id AND o.Kind='send'
              JOIN ModelCalls m ON m.Id=t.TaskId AND m.OperationId=t.Id AND m.ResultId=NEW.ResultId
              JOIN SimulationCharges q ON q.Id=m.SimulationChargeId
              WHERE t.Id=NEW.RoundId AND t.State='sending' AND NEW.Ordinal<=t.Total
                AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=r.Id)
                AND i.Control='agent' AND i.CardRevisionId IS NOT NULL AND i.Id<>r.UserId AND e.Solo=0
                AND NEW.Ordinal=(SELECT count(*)+1 FROM GroupDeliveries WHERE RoundId=t.Id)
                AND c.LastSequence=t.Start+NEW.Ordinal-1 AND m.Stage='finished' AND m.ResultState='candidate'
                AND json_extract(m.Receipt,'$.Outcome')='成功' AND q.State IN ('settled','pending')
                AND json_extract(q.Snapshot,'$.Origin.Owner.Purpose')='LocalGroup'
                AND upper(json_extract(q.Snapshot,'$.Origin.Owner.ObjectId'))=r.Id
                AND upper(json_extract(q.Snapshot,'$.Origin.ResultId'))=m.ResultId
                AND upper(json_extract(q.Snapshot,'$.Origin.AttemptId'))=m.AttemptId
                AND json_extract(q.Snapshot,'$.Origin.Owner.Selection')=t.Basis)
              BEGIN SELECT RAISE(ABORT,'invalid group delivery'); END;
            CREATE TRIGGER Group18_Control AFTER UPDATE OF Control,AuthorizationRevision,CardRevisionId,EnvironmentId ON Instances
              WHEN OLD.Control<>NEW.Control OR OLD.AuthorizationRevision<>NEW.AuthorizationRevision
                OR OLD.CardRevisionId IS NOT NEW.CardRevisionId OR OLD.EnvironmentId IS NOT NEW.EnvironmentId
              BEGIN
                INSERT INTO Settings(Id,Value)
                  SELECT 'group.fence.'||lower(replace(v.ConversationId,'-','')),hex(randomblob(16))
                  FROM GroupEntries e JOIN GroupRevisions v ON v.Id=e.RevisionId
                  WHERE e.InstanceId=NEW.Id AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=v.ConversationId)
                  ON CONFLICT(Id) DO UPDATE SET Value=excluded.Value;
              END;
            DROP TRIGGER Group17_Post;
            DROP TRIGGER Group17_Version;
            CREATE TRIGGER Group18_Post BEFORE INSERT ON GroupPosts WHEN
              EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id OR OperationId=NEW.OperationId)
              OR NOT EXISTS(SELECT 1 FROM GroupRooms r JOIN ConversationScopes c ON c.Id=r.Id
                JOIN Instances i ON i.Id=r.UserId JOIN Worlds w ON i.WorldId=w.Id
                JOIN GroupOperations o ON o.ConversationId=r.Id AND o.Kind='send'
                LEFT JOIN GroupDeliveries d ON d.Id=NEW.Id
                WHERE r.Id=NEW.ConversationId AND i.Control='user' AND i.CardRevisionId IS NULL
                AND i.Participation='local' AND w.Archived=0 AND o.Id=NEW.OperationId AND o.Result=NEW.Id
                AND NEW.Sequence=c.LastSequence+1 AND ((d.Id IS NULL AND NEW.SenderId=r.UserId)
                 OR (d.SpeakerId=NEW.SenderId AND d.OperationId=o.Id)))
              BEGIN SELECT RAISE(ABORT,'invalid group source'); END;
            CREATE TRIGGER Group18_Version BEFORE INSERT ON GroupVersions WHEN
              EXISTS(SELECT 1 FROM GroupVersions WHERE MessageId=NEW.MessageId) OR NOT EXISTS(
                SELECT 1 FROM GroupPosts p JOIN GroupRevisions v ON v.ConversationId=p.ConversationId
                  JOIN GroupEntries e ON e.RevisionId=v.Id AND e.InstanceId=p.SenderId
                WHERE p.Id=NEW.MessageId AND e.Label=NEW.Label AND e.Avatar IS NEW.Avatar
                  AND v.Number=(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=p.ConversationId))
              BEGIN SELECT RAISE(ABORT,'invalid group snapshot'); END;
            """);
        foreach(var table in new[]{"GroupRevisions","GroupEntries","GroupDeliveries","GroupRounds"})
        foreach(var action in new[]{"UPDATE","DELETE"})
            if(table!="GroupRounds" || action=="DELETE")
                migration.Sql($"CREATE TRIGGER Keep_{table}_{action} BEFORE {action} ON {table} BEGIN SELECT RAISE(ABORT,'fixed group history'); END;");
    }

    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException();
}
