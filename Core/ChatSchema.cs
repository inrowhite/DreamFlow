using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

public record ChatThread(Guid Id,Guid BranchId,Guid UserId,Guid ActorId,string Label,bool ShowArt,
    long Turn=0,long History=0,string Kind="private",string Mode="demo");
public record ChatMessage(Guid Id,Guid ConversationId,long Sequence,Guid SenderId,DateTimeOffset Created,
    Guid? ResultId=null,long? StoryTime=null,bool Disabled=false,string Mode="demo");
public record ChatVersion(Guid MessageId,int Number,string Text,string Label,Guid? CardRevisionId,
    Guid? VisualId,Guid? Avatar);
public record ChatTurn(Guid Id,Guid ConversationId,long Number,Guid MessageId,int Attempt,long Sequence,
    long History,string Dependencies,string State,Guid? TaskId=null,string Mode="demo");
public record ChatInput(Guid ConversationId,Guid UserId,long Revision,string Text,int Caret,long Anchor,
    bool AlignEnd,string Mode="demo");
public record ChatOperation(Guid Id,string Digest,Guid Target);
public record ChatState(Guid InstanceId,long Epoch);

[DbContext(typeof(Store)),Migration("20261224000013_PrivateChat")]
public sealed class ChatSchema : Migration
{
    const string ThreadRule="Mode='demo' AND Turn>=0 AND History>=0 AND UserId<>ActorId AND Kind IN ('private','group')";
    const string MessageRule="Mode='demo' AND Sequence>0";
    const string TurnRule="Mode='demo' AND Number>0 AND Attempt>=0 AND State IN ('waiting','stopped','stale','failed','applied')";
    const string InputRule="Mode='demo' AND Revision>=0 AND Anchor>=0 AND Caret>=0";
    internal static void Configure(ModelBuilder model)
    {
        var rooms=model.Entity<ChatThread>();
        rooms.ToTable("ChatThreads",t=>t.HasCheckConstraint("CK_Thread",ThreadRule));
        rooms.HasOne<ConversationScope>().WithMany().HasForeignKey(r=>new{r.BranchId,r.Id})
            .HasPrincipalKey(s=>new{s.BranchId,s.Id}).OnDelete(DeleteBehavior.NoAction);
        rooms.HasIndex(r=>new{r.BranchId,r.UserId,r.ActorId}).IsUnique().HasFilter("Kind='private'");
        var messages=model.Entity<ChatMessage>();
        messages.ToTable("ChatMessages",t=>t.HasCheckConstraint("CK_Message",OnlineChatSchema.MessageRule));
        messages.HasOne<ChatThread>().WithMany().HasForeignKey(m=>m.ConversationId).OnDelete(DeleteBehavior.NoAction);
        messages.HasIndex(m=>new{m.ConversationId,m.Sequence}).IsUnique();
        messages.HasIndex(m=>m.ResultId).IsUnique();
        var versions=model.Entity<ChatVersion>();
        versions.HasKey(v=>new{v.MessageId,v.Number});
        versions.HasOne<ChatMessage>().WithMany().HasForeignKey(v=>v.MessageId).OnDelete(DeleteBehavior.NoAction);
        versions.HasOne<CardRevision>().WithMany().HasForeignKey(v=>v.CardRevisionId).OnDelete(DeleteBehavior.NoAction);
        versions.HasOne<Visual>().WithMany().HasForeignKey(v=>v.VisualId).OnDelete(DeleteBehavior.NoAction);
        versions.HasOne<Asset>().WithMany().HasForeignKey(v=>v.Avatar).OnDelete(DeleteBehavior.NoAction);
        var turns=model.Entity<ChatTurn>();
        turns.ToTable("ChatTurns",t=>t.HasCheckConstraint("CK_Turn",OnlineChatSchema.TurnRule));
        turns.HasOne<ChatThread>().WithMany().HasForeignKey(t=>t.ConversationId).OnDelete(DeleteBehavior.NoAction);
        turns.HasOne<ChatMessage>().WithMany().HasForeignKey(t=>t.MessageId).OnDelete(DeleteBehavior.NoAction);
        turns.HasOne<ModelCall>().WithMany().HasForeignKey(t=>t.TaskId).OnDelete(DeleteBehavior.NoAction);
        turns.HasIndex(t=>new{t.ConversationId,t.Number}).IsUnique();
        turns.HasIndex(t=>new{t.MessageId,t.Attempt}).IsUnique();
        turns.HasIndex(t=>t.TaskId).IsUnique();
        var inputs=model.Entity<ChatInput>();
        inputs.ToTable("ChatInputs",t=>t.HasCheckConstraint("CK_Input",InputRule));
        inputs.HasKey(i=>i.ConversationId);
        inputs.HasOne<ChatThread>().WithMany().HasForeignKey(i=>i.ConversationId).OnDelete(DeleteBehavior.NoAction);
        var states=model.Entity<ChatState>();
        states.HasKey(s=>s.InstanceId);
        states.HasOne<CharacterInstance>().WithMany().HasForeignKey(s=>s.InstanceId).OnDelete(DeleteBehavior.NoAction);
    }

    protected override void Up(MigrationBuilder migration) => migration.Sql($"""
        CREATE TABLE ChatThreads(Id TEXT NOT NULL PRIMARY KEY,BranchId TEXT NOT NULL,UserId TEXT NOT NULL,
            ActorId TEXT NOT NULL,Label TEXT NOT NULL,ShowArt INTEGER NOT NULL,Turn INTEGER NOT NULL,
            History INTEGER NOT NULL,Kind TEXT NOT NULL,Mode TEXT NOT NULL,CHECK({ThreadRule}),
            FOREIGN KEY(BranchId,Id) REFERENCES ConversationScopes(BranchId,Id));
        CREATE UNIQUE INDEX IX_PrivatePair ON ChatThreads(BranchId,UserId,ActorId) WHERE Kind='private';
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
        CREATE TABLE ChatInputs(ConversationId TEXT NOT NULL PRIMARY KEY REFERENCES ChatThreads(Id),UserId TEXT NOT NULL,
            Revision INTEGER NOT NULL,Text TEXT NOT NULL,Caret INTEGER NOT NULL,Anchor INTEGER NOT NULL,
            AlignEnd INTEGER NOT NULL,Mode TEXT NOT NULL,CHECK({InputRule}));
        CREATE TABLE ChatOperations(Id TEXT NOT NULL PRIMARY KEY,Digest TEXT NOT NULL,Target TEXT NOT NULL);
        CREATE TABLE ChatStates(InstanceId TEXT NOT NULL PRIMARY KEY REFERENCES Instances(Id),Epoch INTEGER NOT NULL);

        CREATE TRIGGER Validate_Thread BEFORE INSERT ON ChatThreads WHEN
            NOT EXISTS(SELECT 1 FROM Instances WHERE Id=NEW.UserId AND BranchId=NEW.BranchId AND CardRevisionId IS NULL)
            OR NOT EXISTS(SELECT 1 FROM Instances WHERE Id=NEW.ActorId AND BranchId=NEW.BranchId AND CardRevisionId IS NOT NULL)
            OR (SELECT count(*) FROM ConversationMembers WHERE ConversationId=NEW.Id AND InstanceId IN (NEW.UserId,NEW.ActorId))<>2
            OR (NEW.Kind='private' AND (SELECT count(*) FROM ConversationMembers WHERE ConversationId=NEW.Id)<>2)
            BEGIN SELECT RAISE(ABORT,'invalid participants'); END;
        CREATE TRIGGER Keep_Thread BEFORE UPDATE OF Id,BranchId,UserId,ActorId,Kind,Mode ON ChatThreads
            BEGIN SELECT RAISE(ABORT,'fixed participants'); END;
        CREATE TRIGGER Private_Member_Insert BEFORE INSERT ON ConversationMembers
            WHEN EXISTS(SELECT 1 FROM ChatThreads WHERE Id=NEW.ConversationId AND Kind='private')
            BEGIN SELECT RAISE(ABORT,'private participants'); END;
        CREATE TRIGGER Private_Member_Update BEFORE UPDATE ON ConversationMembers
            WHEN EXISTS(SELECT 1 FROM ChatThreads WHERE Id IN (OLD.ConversationId,NEW.ConversationId) AND Kind='private')
            BEGIN SELECT RAISE(ABORT,'private participants'); END;
        CREATE TRIGGER Private_Member_Delete BEFORE DELETE ON ConversationMembers
            WHEN EXISTS(SELECT 1 FROM ChatThreads WHERE Id=OLD.ConversationId AND Kind='private')
            BEGIN SELECT RAISE(ABORT,'private participants'); END;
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
        CREATE TRIGGER Validate_Input BEFORE INSERT ON ChatInputs WHEN
            NOT EXISTS(SELECT 1 FROM ChatThreads WHERE Id=NEW.ConversationId AND UserId=NEW.UserId)
            BEGIN SELECT RAISE(ABORT,'invalid input'); END;
        CREATE TRIGGER Keep_Input BEFORE UPDATE OF ConversationId,UserId ON ChatInputs
            BEGIN SELECT RAISE(ABORT,'fixed input'); END;
        CREATE TRIGGER Chat_Control AFTER UPDATE OF Control ON Instances WHEN NEW.Control<>OLD.Control
            BEGIN INSERT INTO ChatStates VALUES(NEW.Id,1) ON CONFLICT(InstanceId) DO UPDATE SET Epoch=Epoch+1; END;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER Chat_Control;
        DROP TRIGGER Private_Member_Insert;
        DROP TRIGGER Private_Member_Update;
        DROP TRIGGER Private_Member_Delete;
        DROP TABLE ChatStates; DROP TABLE ChatOperations; DROP TABLE ChatInputs; DROP TABLE ChatTurns;
        DROP TABLE ChatVersions; DROP TABLE ChatMessages; DROP TABLE ChatThreads;
        """);
}
