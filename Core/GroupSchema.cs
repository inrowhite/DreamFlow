using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 建群意图只标识一次确认。群没有固定演员，发送人属于单条消息。
public record GroupRoom(Guid Id,Guid BranchId,Guid UserId,Guid Intent,string Digest,string Label,
    string Origin,string Rules,Guid? Cover,DateTimeOffset Created);
public record GroupSeat(Guid MemberId,string Medium,string Motive,Guid? Avatar,long Joined);
public record GroupInput(Guid ConversationId,long Revision,string Text,int Caret,long Anchor,bool AlignEnd);
public record GroupOperation(Guid Id,string Kind,string Digest,Guid ConversationId,Guid Result);
public record GroupPost(Guid Id,Guid ConversationId,long Sequence,Guid SenderId,Guid OperationId,DateTimeOffset Created);
public record GroupVersion(Guid MessageId,int Number,string Text,string Label,Guid? Avatar);

[DbContext(typeof(Store)),Migration("20261229000017_LocalGroups")]
public sealed class GroupSchema : Migration
{
    const string SeatRule="Joined=1 AND length(Medium)>0";
    const string InputRule="Revision>=0 AND Anchor>=0 AND Caret>=0";
    const string OperationRule="Kind IN ('open','input','send')";
    const string PostRule="Sequence>0";
    const string VersionRule="Number=1 AND length(Text)>0";

    internal static void Configure(ModelBuilder model)
    {
        var rooms=model.Entity<GroupRoom>();
        rooms.HasOne<ConversationScope>().WithMany().HasForeignKey(r=>new{r.BranchId,r.Id})
            .HasPrincipalKey(s=>new{s.BranchId,s.Id}).OnDelete(DeleteBehavior.NoAction);
        rooms.HasIndex(r=>r.Intent).IsUnique();
        rooms.HasOne<Asset>().WithMany().HasForeignKey(r=>r.Cover).OnDelete(DeleteBehavior.NoAction);
        var seats=model.Entity<GroupSeat>();
        seats.HasKey(s=>s.MemberId);
        seats.ToTable("GroupSeats",t=>t.HasCheckConstraint("CK_GroupSeat",SeatRule));
        seats.HasOne<ConversationMember>().WithMany().HasForeignKey(s=>s.MemberId).OnDelete(DeleteBehavior.NoAction);
        seats.HasOne<Asset>().WithMany().HasForeignKey(s=>s.Avatar).OnDelete(DeleteBehavior.NoAction);
        var inputs=model.Entity<GroupInput>();
        inputs.HasKey(d=>d.ConversationId);
        inputs.ToTable("GroupInputs",t=>t.HasCheckConstraint("CK_GroupInput",InputRule));
        inputs.HasOne<GroupRoom>().WithMany().HasForeignKey(d=>d.ConversationId).OnDelete(DeleteBehavior.NoAction);
        var ops=model.Entity<GroupOperation>();
        ops.ToTable("GroupOperations",t=>t.HasCheckConstraint("CK_GroupOperation",OperationRule));
        ops.HasOne<GroupRoom>().WithMany().HasForeignKey(o=>o.ConversationId).OnDelete(DeleteBehavior.NoAction);
        var posts=model.Entity<GroupPost>();
        posts.ToTable("GroupPosts",t=>t.HasCheckConstraint("CK_GroupPost",PostRule));
        posts.HasOne<GroupRoom>().WithMany().HasForeignKey(m=>m.ConversationId).OnDelete(DeleteBehavior.NoAction);
        posts.HasOne<GroupOperation>().WithMany().HasForeignKey(m=>m.OperationId).OnDelete(DeleteBehavior.NoAction);
        posts.HasIndex(m=>m.OperationId).IsUnique();
        posts.HasIndex(m=>new{m.ConversationId,m.Sequence}).IsUnique();
        var versions=model.Entity<GroupVersion>();
        versions.HasKey(v=>new{v.MessageId,v.Number});
        versions.ToTable("GroupVersions",t=>t.HasCheckConstraint("CK_GroupVersion",VersionRule));
        versions.HasOne<GroupPost>().WithMany().HasForeignKey(v=>v.MessageId).OnDelete(DeleteBehavior.NoAction);
        versions.HasOne<Asset>().WithMany().HasForeignKey(v=>v.Avatar).OnDelete(DeleteBehavior.NoAction);
    }

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql($"""
            CREATE TABLE GroupRooms(Id TEXT NOT NULL PRIMARY KEY,BranchId TEXT NOT NULL,UserId TEXT NOT NULL,
              Intent TEXT NOT NULL UNIQUE,Digest TEXT NOT NULL,Label TEXT NOT NULL,Origin TEXT NOT NULL,
              Rules TEXT NOT NULL,Cover TEXT REFERENCES Assets(Id),Created TEXT NOT NULL,
              FOREIGN KEY(BranchId,Id) REFERENCES ConversationScopes(BranchId,Id));
            CREATE TABLE GroupSeats(MemberId TEXT NOT NULL PRIMARY KEY REFERENCES ConversationMembers(Id),
              Medium TEXT NOT NULL,Motive TEXT NOT NULL,Avatar TEXT REFERENCES Assets(Id),Joined INTEGER NOT NULL,CHECK({SeatRule}));
            CREATE TABLE GroupInputs(ConversationId TEXT NOT NULL PRIMARY KEY REFERENCES GroupRooms(Id),
              Revision INTEGER NOT NULL,Text TEXT NOT NULL,Caret INTEGER NOT NULL,Anchor INTEGER NOT NULL,
              AlignEnd INTEGER NOT NULL,CHECK({InputRule}));
            CREATE TABLE GroupOperations(Id TEXT NOT NULL PRIMARY KEY,Kind TEXT NOT NULL,Digest TEXT NOT NULL,
              ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),Result TEXT NOT NULL,CHECK({OperationRule}));
            CREATE TABLE GroupPosts(Id TEXT NOT NULL PRIMARY KEY,ConversationId TEXT NOT NULL REFERENCES GroupRooms(Id),
              Sequence INTEGER NOT NULL,SenderId TEXT NOT NULL,OperationId TEXT NOT NULL UNIQUE REFERENCES GroupOperations(Id),
              Created TEXT NOT NULL,UNIQUE(ConversationId,Sequence),CHECK({PostRule}));
            CREATE TABLE GroupVersions(MessageId TEXT NOT NULL REFERENCES GroupPosts(Id),Number INTEGER NOT NULL,
              Text TEXT NOT NULL,Label TEXT NOT NULL,Avatar TEXT REFERENCES Assets(Id),PRIMARY KEY(MessageId,Number),CHECK({VersionRule}));

            CREATE TRIGGER Group17_Room BEFORE INSERT ON GroupRooms WHEN
              EXISTS(SELECT 1 FROM ChatThreads WHERE Id=NEW.Id)
              OR EXISTS(SELECT 1 FROM GroupRooms WHERE Id=NEW.Id OR Intent=NEW.Intent)
              OR NOT EXISTS(SELECT 1 FROM Branches b JOIN Worlds w ON b.WorldId=w.Id
                 JOIN Instances i ON i.BranchId=b.Id JOIN ConversationMembers m ON i.Id=m.InstanceId
                 JOIN ConversationScopes c ON c.Id=m.ConversationId
                 WHERE c.Id=NEW.Id AND c.LastSequence=0 AND b.Id=NEW.BranchId AND b.Purpose='life'
                 AND w.Archived=0 AND w.IsSpace=0 AND i.Id=NEW.UserId AND i.CardRevisionId IS NULL
                 AND i.Participation='local' AND i.Control='user')
              OR (SELECT count(*) FROM ConversationMembers WHERE ConversationId=NEW.Id)<3
              OR EXISTS(SELECT 1 FROM ConversationMembers m LEFT JOIN GroupSeats s ON s.MemberId=m.Id
                 WHERE m.ConversationId=NEW.Id AND (s.MemberId IS NULL OR coalesce(m.Nickname,'')=''))
              BEGIN SELECT RAISE(ABORT,'invalid local group'); END;
            CREATE TRIGGER Group17_NoThread BEFORE INSERT ON ChatThreads WHEN EXISTS(
              SELECT 1 FROM GroupRooms WHERE Id=NEW.Id)
              BEGIN SELECT RAISE(ABORT,'group scope'); END;
            CREATE TRIGGER Group17_Seats BEFORE INSERT ON GroupSeats WHEN EXISTS(
              SELECT 1 FROM ConversationMembers m JOIN ChatThreads r ON r.Id=m.ConversationId WHERE m.Id=NEW.MemberId)
              OR EXISTS(SELECT 1 FROM GroupSeats WHERE MemberId=NEW.MemberId)
              BEGIN SELECT RAISE(ABORT,'invalid group seat'); END;
            CREATE TRIGGER Group17_Add BEFORE INSERT ON ConversationMembers WHEN
              EXISTS(SELECT 1 FROM GroupRooms WHERE Id=NEW.ConversationId)
              BEGIN SELECT RAISE(ABORT,'fixed group members'); END;
            CREATE TRIGGER Group17_Move BEFORE UPDATE ON ConversationMembers WHEN
              EXISTS(SELECT 1 FROM GroupRooms WHERE Id IN (OLD.ConversationId,NEW.ConversationId))
              BEGIN SELECT RAISE(ABORT,'fixed group members'); END;
            CREATE TRIGGER Group17_Post BEFORE INSERT ON GroupPosts WHEN
              EXISTS(SELECT 1 FROM GroupPosts WHERE Id=NEW.Id OR OperationId=NEW.OperationId)
              OR NOT EXISTS(SELECT 1 FROM GroupRooms r JOIN ConversationScopes c ON c.Id=r.Id
                JOIN ConversationMembers m ON m.ConversationId=r.Id AND m.InstanceId=r.UserId
                JOIN Instances i ON i.Id=r.UserId JOIN Worlds w ON i.WorldId=w.Id
                JOIN GroupOperations o ON o.ConversationId=r.Id AND o.Kind='send'
                WHERE r.Id=NEW.ConversationId AND r.UserId=NEW.SenderId AND i.Control='user'
                AND i.CardRevisionId IS NULL AND i.Participation='local' AND w.Archived=0
                AND o.Id=NEW.OperationId AND o.Result=NEW.Id AND NEW.Sequence=c.LastSequence+1)
              BEGIN SELECT RAISE(ABORT,'invalid group source'); END;
            CREATE TRIGGER Group17_Sequence AFTER INSERT ON GroupPosts BEGIN
              UPDATE ConversationScopes SET LastSequence=NEW.Sequence WHERE Id=NEW.ConversationId;
            END;
            CREATE TRIGGER Group17_Cursor BEFORE UPDATE OF LastSequence ON ConversationScopes WHEN
              EXISTS(SELECT 1 FROM GroupRooms WHERE Id=OLD.Id) AND (NEW.LastSequence<>OLD.LastSequence+1 OR
              NOT EXISTS(SELECT 1 FROM GroupPosts WHERE ConversationId=OLD.Id AND Sequence=NEW.LastSequence))
              BEGIN SELECT RAISE(ABORT,'invalid group sequence'); END;
            CREATE TRIGGER Group17_Version BEFORE INSERT ON GroupVersions WHEN
              EXISTS(SELECT 1 FROM GroupVersions WHERE MessageId=NEW.MessageId) OR NOT EXISTS(
                SELECT 1 FROM GroupPosts p JOIN ConversationMembers m ON p.ConversationId=m.ConversationId
                  AND p.SenderId=m.InstanceId JOIN GroupSeats s ON m.Id=s.MemberId
                WHERE p.Id=NEW.MessageId AND m.Nickname=NEW.Label AND s.Avatar IS NEW.Avatar)
              BEGIN SELECT RAISE(ABORT,'invalid group snapshot'); END;
            CREATE TRIGGER Group17_Receipt BEFORE INSERT ON GroupOperations WHEN
              EXISTS(SELECT 1 FROM GroupOperations WHERE Id=NEW.Id)
              BEGIN SELECT RAISE(ABORT,'fixed group receipt'); END;
            """);
        foreach(var table in new[]{"GroupRooms","GroupSeats","GroupOperations","GroupPosts","GroupVersions"})
        foreach(var action in new[]{"UPDATE","DELETE"})
            migration.Sql($"CREATE TRIGGER Keep_{table}_{action} BEFORE {action} ON {table} BEGIN SELECT RAISE(ABORT,'fixed group record'); END;");
    }

    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException();
}
