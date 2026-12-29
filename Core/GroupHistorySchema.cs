using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

// 17 版首版和原始发言快照不可变。修订依次消费一个有效版本，采纳才带有新的台词。
internal record GroupMessageChange(Guid OperationId,Guid ConversationId,Guid MessageId,int Previous,
    long History,long RequestNumber,Guid? RoundId,string? Text,string Digest);
internal record GroupActive(Guid MessageId,int Number,string Text,string Label,Guid? Avatar);

internal static class GroupHistorySchema
{
    const string Rule="Previous>=1 AND History>=0 AND RequestNumber>=0 AND ((RoundId IS NULL AND Text IS NULL) OR (RoundId IS NOT NULL AND Text IS NOT NULL AND length(Text) BETWEEN 1 AND 600))";

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<GroupActive>().HasNoKey().ToView("GroupActiveVersions");
        var changes=model.Entity<GroupMessageChange>();
        changes.ToTable("GroupChanges",t=>t.HasCheckConstraint("CK_GroupChange",Rule));
        changes.HasKey(c=>c.OperationId);
        changes.HasOne<GroupRoom>().WithMany().HasForeignKey(c=>c.ConversationId).OnDelete(DeleteBehavior.NoAction);
        changes.HasOne<GroupPost>().WithMany().HasForeignKey(c=>c.MessageId).OnDelete(DeleteBehavior.NoAction);
        changes.HasOne<GroupRequest>().WithMany().HasForeignKey(c=>c.RoundId).OnDelete(DeleteBehavior.NoAction);
        changes.HasIndex(c=>c.RoundId).IsUnique();
        changes.HasIndex(c=>new{c.MessageId,c.Previous}).IsUnique();
        changes.HasIndex(c=>new{c.ConversationId,c.History}).IsUnique();
    }

    internal const string Sql=$"""
        CREATE TABLE GroupChanges(OperationId TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),
            MessageId TEXT NOT NULL REFERENCES GroupPosts(Id),Previous INTEGER NOT NULL,History INTEGER NOT NULL,
            RequestNumber INTEGER NOT NULL,RoundId TEXT UNIQUE REFERENCES GroupRequests(Id),Text TEXT,Digest TEXT NOT NULL,
            UNIQUE(MessageId,Previous),UNIQUE(ConversationId,History),CHECK({Rule}));

        CREATE VIEW GroupActiveVersions AS
            SELECT f.MessageId,coalesce(c.Previous+1,1) AS Number,coalesce(c.Text,f.Text) AS Text,f.Label,f.Avatar
            FROM GroupVersions f LEFT JOIN GroupChanges c ON c.MessageId=f.MessageId AND
                c.Previous=(SELECT max(Previous) FROM GroupChanges WHERE MessageId=f.MessageId)
            WHERE c.OperationId IS NULL OR c.RoundId IS NOT NULL;

        -- 只在复核影响和收件的写连接上登记本次意图。即使两次操作号不同，也不能重复消费同一个版本。
        CREATE TRIGGER Group20_Change BEFORE INSERT ON GroupChanges WHEN
            EXISTS(SELECT 1 FROM GroupChanges WHERE OperationId=NEW.OperationId OR RoundId=NEW.RoundId)
            OR EXISTS(SELECT 1 FROM GroupOperations WHERE Id=NEW.OperationId)
            OR EXISTS(SELECT 1 FROM GroupRevisions WHERE Id=NEW.OperationId)
            OR EXISTS(SELECT 1 FROM GroupRounds WHERE Id=NEW.OperationId)
            OR NEW.History<>(SELECT max(Number) FROM GroupRevisions WHERE ConversationId=NEW.ConversationId)
                +(SELECT count(*) FROM GroupChanges WHERE ConversationId=NEW.ConversationId)
            OR NEW.RequestNumber<>coalesce((SELECT max(Number) FROM GroupRequests WHERE ConversationId=NEW.ConversationId),0)
            OR NOT EXISTS(
                SELECT 1 FROM GroupPosts p JOIN GroupActiveVersions v ON v.MessageId=p.Id
                JOIN GroupRooms r ON r.Id=p.ConversationId JOIN Instances u ON u.Id=r.UserId
                JOIN Worlds w ON w.Id=u.WorldId
                WHERE p.Id=NEW.MessageId AND p.ConversationId=NEW.ConversationId AND v.Number=NEW.Previous
                AND u.Control='user' AND w.Archived=0
                AND verify_group_change(NEW.OperationId,NEW.MessageId,NEW.Previous,NEW.RoundId,NEW.Text,NEW.Digest)=1
                AND (NEW.RoundId IS NULL OR EXISTS(
                    SELECT 1 FROM GroupRequests q JOIN GroupRounds t ON t.Id=q.Id
                    JOIN GroupDeliveries d ON d.Id=p.Id JOIN GroupRounds src ON src.Id=d.RoundId
                    JOIN ConversationScopes s ON s.Id=r.Id JOIN Instances actor ON actor.Id=p.SenderId
                    JOIN GroupActiveVersions input ON input.MessageId=src.InputId
                    JOIN ModelCalls job ON job.Id=t.TaskId AND job.OperationId=t.Id
                    WHERE q.Id=NEW.RoundId AND q.MessageId=p.Id AND q.Version=v.Number
                    AND q.InputId=src.InputId AND t.InputId=q.InputId AND q.ConversationId=r.Id
                    AND t.ConversationId=r.Id AND src.ConversationId=r.Id AND src.RevisionId=t.RevisionId
                    AND t.Start=s.LastSequence AND t.State='candidate' AND t.Total=1
                    AND actor.Control='agent' AND actor.Id=d.SpeakerId AND actor.Id<>r.UserId
                    AND job.Stage='finished' AND job.ResultState='candidate'
                    AND json_extract(job.Receipt,'$.Outcome')='成功')))
            BEGIN SELECT RAISE(ABORT,'invalid group change'); END;
        CREATE TRIGGER Group20_ChangeFixed BEFORE UPDATE ON GroupChanges BEGIN SELECT RAISE(ABORT,'fixed group change'); END;
        CREATE TRIGGER Group20_ChangeKeep BEFORE DELETE ON GroupChanges BEGIN SELECT RAISE(ABORT,'fixed group change'); END;
        """;
}
