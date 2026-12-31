using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 已发生的送达、话题、用量不可改写。旧版按操作单独保存可证明的事件消费，允许多个旧操作指向同一事件。
internal record LifeRun(Guid Id,Guid? LegacyEvent,int MaxLines,string Expected,string Reason="",long? Started=null);
internal record LifeBatch(Guid Id,long Started,int Events,int Deliveries,string Outcome);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class LifeRunSchema : Migration
{
    public const string Id="20261230000028_LifeRuns";
    const string RunRule="MaxLines BETWEEN 0 AND 3 AND (MaxLines=0 OR (LegacyEvent IS NULL AND length(Expected)=64)) AND length(Reason)<=100";
    const string BatchRule="Started>=0 AND Events>=0 AND Deliveries>=0 AND length(Outcome) BETWEEN 1 AND 80";

    internal static void Configure(ModelBuilder model)
    {
        var run=model.Entity<LifeRun>();
        run.ToTable("LifeRuns",t=>t.HasCheckConstraint("CK_LifeRun",RunRule));
        run.HasOne<LifeJob>().WithMany().HasForeignKey(r=>r.Id).OnDelete(DeleteBehavior.Restrict);
        run.HasOne<LifeOccurrence>().WithMany().HasForeignKey(r=>r.LegacyEvent).OnDelete(DeleteBehavior.Restrict);
        run.HasIndex(r=>r.LegacyEvent);
        var batch=model.Entity<LifeBatch>();
        batch.ToTable("LifeBatches",t=>t.HasCheckConstraint("CK_LifeBatch",BatchRule));
        batch.HasOne<LifeJob>().WithMany().HasForeignKey(r=>r.Id).OnDelete(DeleteBehavior.Restrict);
    }
    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE LifeRuns(Id TEXT NOT NULL PRIMARY KEY REFERENCES LifeJobs(Id) ON DELETE RESTRICT,
          LegacyEvent TEXT REFERENCES LifeOccurrences(Id) ON DELETE RESTRICT, MaxLines INTEGER NOT NULL,
          Expected TEXT NOT NULL, Reason TEXT NOT NULL, Started INTEGER, CHECK({RunRule}));
        CREATE INDEX IX_LifeRuns_LegacyEvent ON LifeRuns(LegacyEvent);
        CREATE TABLE LifeBatches(Id TEXT NOT NULL PRIMARY KEY REFERENCES LifeJobs(Id) ON DELETE RESTRICT,
          Started INTEGER NOT NULL, Events INTEGER NOT NULL, Deliveries INTEGER NOT NULL, Outcome TEXT NOT NULL,
          CHECK({BatchRule}));
        INSERT INTO LifeRuns(Id,LegacyEvent,MaxLines,Expected,Reason)
          SELECT j.Id,e.Id,0,'',CASE WHEN e.Id IS NULL THEN '旧版未证实事件来源'
            WHEN t.Id IS NULL THEN '旧版已确认沉默' ELSE '旧版已送达' END
          FROM LifeJobs j
          LEFT JOIN LifeTopics t ON t.Id=j.Id
          LEFT JOIN LifeOccurrences e ON e.Id=j.Source AND e.BranchId=j.BranchId AND e.State='occurred'
            AND e.Public=1 AND j.Source<>j.ActorId AND j.Source<>j.Id
            AND EXISTS(SELECT 1 FROM LifeExperiences k WHERE k.BranchId=j.BranchId AND k.ActorId=j.ActorId
              AND k.EventId=e.Id AND k.ToldBy IS NULL AND k.Learned IS NOT NULL)
          WHERE j.Kind='speak' AND (
              (t.Kind='legacy' AND EXISTS(SELECT 1 FROM LifeDeliveries d WHERE d.OperationId=j.Id))
              OR (t.Id IS NULL AND j.State='done' AND EXISTS(SELECT 1 FROM ModelCalls m WHERE m.Id=j.TaskId
                AND m.OperationId=j.Id AND m.Stage='finished' AND m.ResultState='applied' AND m.Digest=j.Proof)
                AND NOT EXISTS(SELECT 1 FROM LifeDeliveries d WHERE d.OperationId=j.Id)));
        CREATE TRIGGER Life28_Fixed BEFORE UPDATE OF Id,LegacyEvent,MaxLines ON LifeRuns
          BEGIN SELECT RAISE(ABORT,'fixed origin'); END;
        CREATE TRIGGER Life28_Keep BEFORE DELETE ON LifeRuns BEGIN SELECT RAISE(ABORT,'life history'); END;
        CREATE TRIGGER Life28_New BEFORE INSERT ON LifeRuns WHEN NEW.MaxLines=0 OR NOT EXISTS(
          SELECT 1 FROM LifeJobs j WHERE j.Id=NEW.Id AND j.Kind='speak' AND j.State='ready')
          BEGIN SELECT RAISE(ABORT,'invalid speaking contract'); END;
        CREATE TRIGGER Life28_Limit BEFORE INSERT ON LifeDeliveries WHEN NOT EXISTS(
          SELECT 1 FROM LifeRuns r WHERE r.Id=NEW.OperationId AND NEW.Ordinal<=r.MaxLines)
          BEGIN SELECT RAISE(ABORT,'invalid delivery limit'); END;
        CREATE TRIGGER Life28_Batch BEFORE INSERT ON LifeBatches WHEN NOT EXISTS(
          SELECT 1 FROM LifeJobs j WHERE j.Id=NEW.Id AND j.Kind IN ('opportunity','note') AND j.Background=1)
          BEGIN SELECT RAISE(ABORT,'invalid batch'); END;
        """);
    protected override void Down(MigrationBuilder migration)=>migration.Sql("""
        DROP TRIGGER Life28_Limit;
        DROP TABLE LifeBatches;
        DROP TABLE LifeRuns;
        """);
}
