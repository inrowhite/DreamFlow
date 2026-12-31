using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

internal record LifeSetting(Guid Id,Guid Revision,string Content);
internal record LifeJob(Guid Id,Guid BranchId,Guid? ActorId,Guid? RoomId,string Kind,Guid Source,Guid Batch,
    long Planned,long Wake,long Created,int Priority,string State,Guid Revision,Guid ClockRevision,
    string Proof="",string Basis="",Guid? TaskId=null,bool Background=false);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class LifeSchema : Migration
{
    public const string Id="20261230000024_LifeQueue";
    const string Settings="json_valid(Content)";
    const string Rules="""
        Kind IN ('appointment','opportunity','schedule','speak','note') AND
        State IN ('waiting','pending','ready','running','delivering','done','cancelled','skipped','stale','failed') AND
        Planned>=0 AND Wake>=0 AND Priority BETWEEN 0 AND 4 AND Background IN (0,1)
        AND (Kind!='speak' OR (ActorId IS NOT NULL AND RoomId IS NOT NULL))
        AND (Kind!='schedule' OR ActorId IS NOT NULL)
        """;

    internal static void Configure(ModelBuilder model)
    {
        var settings=model.Entity<LifeSetting>();
        settings.ToTable("LifeSettings",t=>t.HasCheckConstraint("CK_LifeSettings",Settings));
        settings.HasOne<BranchClock>().WithMany().HasForeignKey(s=>s.Id).OnDelete(DeleteBehavior.Restrict);
        var jobs=model.Entity<LifeJob>();
        jobs.ToTable("LifeJobs",t=>t.HasCheckConstraint("CK_LifeJobs",Rules));
        jobs.HasOne<BranchClock>().WithMany().HasForeignKey(j=>j.BranchId).OnDelete(DeleteBehavior.Restrict);
        jobs.HasOne<CharacterInstance>().WithMany().HasForeignKey(j=>j.ActorId).OnDelete(DeleteBehavior.Restrict);
        jobs.HasOne<ConversationScope>().WithMany().HasForeignKey(j=>j.RoomId).OnDelete(DeleteBehavior.Restrict);
        jobs.HasOne<ModelCall>().WithMany().HasForeignKey(j=>j.TaskId).OnDelete(DeleteBehavior.Restrict);
        jobs.HasIndex(j=>new{j.BranchId,j.Kind,j.Source,j.Batch}).IsUnique();
        jobs.HasIndex(j=>new{j.BranchId,j.State,j.Wake});
        jobs.HasIndex(j=>j.TaskId).IsUnique();
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE LifeSettings(Id TEXT NOT NULL PRIMARY KEY REFERENCES BranchClocks(Id) ON DELETE RESTRICT,
          Revision TEXT NOT NULL,Content TEXT NOT NULL,CHECK({Settings}));
        CREATE TABLE LifeJobs(Id TEXT NOT NULL PRIMARY KEY,
          BranchId TEXT NOT NULL REFERENCES BranchClocks(Id) ON DELETE RESTRICT,
          ActorId TEXT REFERENCES Instances(Id) ON DELETE RESTRICT, RoomId TEXT REFERENCES ConversationScopes(Id) ON DELETE RESTRICT,
          Kind TEXT NOT NULL, Source TEXT NOT NULL, Batch TEXT NOT NULL, Planned INTEGER NOT NULL,
          Wake INTEGER NOT NULL,Created INTEGER NOT NULL,Priority INTEGER NOT NULL,State TEXT NOT NULL,
          Revision TEXT NOT NULL,ClockRevision TEXT NOT NULL,Proof TEXT NOT NULL,Basis TEXT NOT NULL,
          TaskId TEXT REFERENCES ModelCalls(Id) ON DELETE RESTRICT,Background INTEGER NOT NULL,
          UNIQUE(BranchId,Kind,Source,Batch), UNIQUE(TaskId),CHECK({Rules}));
        CREATE INDEX IX_LifeDue ON LifeJobs(BranchId,State,Wake);
        CREATE TRIGGER Life24_Owner BEFORE INSERT ON LifeJobs WHEN
          (NEW.ActorId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Instances WHERE Id=NEW.ActorId AND BranchId=NEW.BranchId))
          OR (NEW.RoomId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM ConversationScopes WHERE Id=NEW.RoomId AND BranchId=NEW.BranchId))
          BEGIN SELECT RAISE(ABORT,'life owner'); END;
        CREATE TRIGGER Life24_Fixed BEFORE UPDATE OF Id,BranchId,ActorId,RoomId,Kind,Source,Batch,Planned,Created,ClockRevision,Proof,Background
          ON LifeJobs BEGIN SELECT RAISE(ABORT,'life source'); END;
        CREATE TRIGGER Life24_Call BEFORE UPDATE OF TaskId ON LifeJobs WHEN OLD.TaskId IS NOT NULL OR NOT EXISTS(
          SELECT 1 FROM ModelCalls WHERE Id=NEW.TaskId AND OperationId=NEW.Id)
          BEGIN SELECT RAISE(ABORT,'life call'); END;
        CREATE TRIGGER Life24_Keep BEFORE DELETE ON LifeJobs BEGIN SELECT RAISE(ABORT,'life history'); END;
        """);
    protected override void Down(MigrationBuilder migration)=>migration.Sql("DROP TABLE LifeJobs; DROP TABLE LifeSettings;");
}
