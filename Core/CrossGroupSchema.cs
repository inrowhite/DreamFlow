using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 仅跨界成员补充信息。留下理由和陌生态度只在本机作者设置中读取。
public record GroupIntroduction(Guid RevisionId,Guid InstanceId,string Period,string Understanding,string Stay,string Attitude);

[DbContext(typeof(Store)),Migration("20261229000019_CrossGroups")]
public sealed class CrossGroupSchema:Migration
{
    internal static void Configure(ModelBuilder model)
    {
        var intro=model.Entity<GroupIntroduction>();
        intro.HasKey(x=>new{x.RevisionId,x.InstanceId});
        intro.HasOne<GroupEntry>().WithMany().HasForeignKey(x=>new{x.RevisionId,x.InstanceId}).OnDelete(DeleteBehavior.NoAction);
    }

    protected override void Up(MigrationBuilder migration)
    {
        // 保留 17 的封座、18 的区间、收件与控制权防线。环境归属还受第 8 版组合外键保护。
        migration.Sql("""
            CREATE TABLE GroupIntroductions(RevisionId TEXT NOT NULL,InstanceId TEXT NOT NULL,
              Period TEXT NOT NULL,Understanding TEXT NOT NULL,Stay TEXT NOT NULL,Attitude TEXT NOT NULL,
              PRIMARY KEY(RevisionId,InstanceId),FOREIGN KEY(RevisionId,InstanceId) REFERENCES GroupEntries(RevisionId,InstanceId));
            CREATE TRIGGER Group19_NoEdit BEFORE UPDATE ON GroupIntroductions BEGIN SELECT RAISE(ABORT,'fixed introduction'); END;
            CREATE TRIGGER Group19_NoDelete BEFORE DELETE ON GroupIntroductions BEGIN SELECT RAISE(ABORT,'fixed introduction'); END;
            DROP TRIGGER Group17_Room;
            DROP TRIGGER Group18_Revision;
            DROP TRIGGER Group18_Post;
            CREATE TRIGGER Group19_Room BEFORE INSERT ON GroupRooms WHEN
              EXISTS(SELECT 1 FROM ChatThreads WHERE Id=NEW.Id)
              OR EXISTS(SELECT 1 FROM GroupRooms WHERE Id=NEW.Id OR Intent=NEW.Intent)
              OR NOT EXISTS(SELECT 1 FROM Branches b JOIN Worlds w ON b.WorldId=w.Id
                 JOIN Instances i ON i.BranchId=b.Id JOIN ConversationMembers m ON i.Id=m.InstanceId
                 JOIN ConversationScopes c ON c.Id=m.ConversationId
                 WHERE c.Id=NEW.Id AND c.LastSequence=0 AND b.Id=NEW.BranchId AND b.Purpose='life'
                 AND w.Archived=0 AND i.Id=NEW.UserId AND i.CardRevisionId IS NULL
                 AND (i.Participation='local' OR (w.IsSpace=1 AND i.Participation IN ('remote','independent')))  AND i.Control='user')
              OR (SELECT count(*) FROM ConversationMembers WHERE ConversationId=NEW.Id)<3
              OR EXISTS(SELECT 1 FROM ConversationMembers m LEFT JOIN GroupSeats s ON s.MemberId=m.Id
                 WHERE m.ConversationId=NEW.Id AND (s.MemberId IS NULL OR coalesce(m.Nickname,'')=''))
              BEGIN SELECT RAISE(ABORT,'invalid local group'); END;
            CREATE TRIGGER Group19_Revision BEFORE INSERT ON GroupRevisions WHEN
              EXISTS(SELECT 1 FROM GroupRevisions WHERE Id=NEW.Id)
              OR NEW.Number<>coalesce((SELECT max(Number)+1 FROM GroupRevisions WHERE ConversationId=NEW.ConversationId),0)
              OR NEW.Boundary<>(SELECT LastSequence FROM ConversationScopes WHERE Id=NEW.ConversationId)
              OR (SELECT count(*) FROM GroupEntries WHERE RevisionId=NEW.Id)<3
              OR NOT EXISTS(SELECT 1 FROM GroupEntries e JOIN GroupRooms r ON r.UserId=e.InstanceId
                 WHERE e.RevisionId=NEW.Id AND r.Id=NEW.ConversationId AND e.Solo=0)
              OR EXISTS(SELECT 1 FROM GroupEntries e JOIN GroupRooms r ON r.Id=NEW.ConversationId
                 JOIN Worlds w ON w.Id=(SELECT WorldId FROM Branches WHERE Id=r.BranchId)
                 JOIN Instances u ON u.Id=r.UserId JOIN Instances i ON i.Id=e.InstanceId
                 LEFT JOIN GroupRevisions p ON p.ConversationId=r.Id AND p.Number=NEW.Number-1
                 LEFT JOIN GroupEntries old ON old.RevisionId=p.Id AND old.InstanceId=i.Id
                 WHERE e.RevisionId=NEW.Id AND (i.BranchId<>r.BranchId OR w.Archived<>0 OR u.Control<>'user'
                   OR (w.IsSpace=0 AND (i.EnvironmentId IS NOT u.EnvironmentId OR u.Participation<>'local'))
                   OR (i.CardRevisionId IS NOT NULL AND NOT EXISTS(
                     SELECT 1 FROM LifeEnvironments l JOIN WorldRevisions v ON v.Id=l.SourceRevisionId
                     JOIN Worlds source ON source.Id=v.WorldId
                     WHERE l.BranchId=r.BranchId AND i.EnvironmentId=l.Id AND source.IsSpace=0))
                   OR e.Joined<>coalesce(old.Joined,NEW.Boundary+1) OR e.Since<>coalesce(old.Since,NEW.Number)
                   OR (i.Id<>u.Id AND (i.CardRevisionId IS NULL OR (old.InstanceId IS NULL AND i.Control<>'agent')))))
              BEGIN SELECT RAISE(ABORT,'invalid group revision'); END;
            CREATE TRIGGER Group19_Post BEFORE INSERT ON GroupPosts WHEN
              EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id OR OperationId=NEW.OperationId)
              OR NOT EXISTS(SELECT 1 FROM GroupRooms r JOIN ConversationScopes c ON c.Id=r.Id
                JOIN Instances i ON i.Id=r.UserId JOIN Worlds w ON i.WorldId=w.Id
                JOIN GroupOperations o ON o.ConversationId=r.Id AND o.Kind='send'
                LEFT JOIN GroupDeliveries d ON d.Id=NEW.Id
                WHERE r.Id=NEW.ConversationId AND i.Control='user' AND i.CardRevisionId IS NULL
                AND (i.Participation='local' OR (w.IsSpace=1 AND i.Participation IN ('remote','independent'))) AND w.Archived=0 AND o.Id=NEW.OperationId AND o.Result=NEW.Id
                AND NEW.Sequence=c.LastSequence+1 AND ((d.Id IS NULL AND NEW.SenderId=r.UserId)
                 OR (d.SpeakerId=NEW.SenderId AND d.OperationId=o.Id)))
              BEGIN SELECT RAISE(ABORT,'invalid group source'); END;
            """);
    }
}
