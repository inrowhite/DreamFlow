using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 来源是历史凭据，不对可单独删除的业务对象建外键。批次只允许从在用变为已移除。
public record ExampleBatch(Guid Id,string Version,Guid WorldId,Guid BranchId,Guid GroupId,
    string Manifest,string Baseline,bool Removed);
public record ExampleReceipt(Guid Id,string Digest,Guid BatchId,string Action);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class ExampleSchema : Migration
{
    public const string Id="20261229000022_Examples";
    const string BatchRule="Removed IN (0,1) AND length(Version)>0 AND length(Manifest)>0 AND length(Baseline)>0";
    const string ReceiptRule="length(Digest)=64 AND Action IN ('import','remove')";

    internal static void Configure(ModelBuilder model)
    {
        var batch=model.Entity<ExampleBatch>();
        batch.ToTable("ExampleBatches",t=>t.HasCheckConstraint("CK_ExampleBatch",BatchRule));
        batch.HasIndex(b=>b.Removed).IsUnique().HasFilter("Removed=0");
        var receipt=model.Entity<ExampleReceipt>();
        receipt.ToTable("ExampleReceipts",t=>t.HasCheckConstraint("CK_ExampleReceipt",ReceiptRule));
        receipt.HasIndex(r=>r.BatchId);
        receipt.HasOne<ExampleBatch>().WithMany().HasForeignKey(r=>r.BatchId).OnDelete(DeleteBehavior.Restrict);
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE ExampleBatches(Id TEXT NOT NULL PRIMARY KEY,Version TEXT NOT NULL,
          WorldId TEXT NOT NULL,BranchId TEXT NOT NULL,GroupId TEXT NOT NULL,Manifest TEXT NOT NULL,
          Baseline TEXT NOT NULL,Removed INTEGER NOT NULL,CHECK({BatchRule}));
        CREATE UNIQUE INDEX IX_ExampleBatches_Removed ON ExampleBatches(Removed) WHERE Removed=0;
        CREATE TABLE ExampleReceipts(Id TEXT NOT NULL PRIMARY KEY,Digest TEXT NOT NULL,
          BatchId TEXT NOT NULL REFERENCES ExampleBatches(Id) ON DELETE RESTRICT,Action TEXT NOT NULL,CHECK({ReceiptRule}));
        CREATE INDEX IX_ExampleReceipts_BatchId ON ExampleReceipts(BatchId);
        CREATE TRIGGER Example22_Close BEFORE UPDATE ON ExampleBatches
          WHEN OLD.Removed<>0 OR NEW.Removed<>1 OR OLD.Id<>NEW.Id OR OLD.Version<>NEW.Version
            OR OLD.WorldId<>NEW.WorldId OR OLD.BranchId<>NEW.BranchId OR OLD.GroupId<>NEW.GroupId
            OR OLD.Manifest<>NEW.Manifest OR OLD.Baseline<>NEW.Baseline
          BEGIN SELECT RAISE(ABORT,'example batch'); END;
        CREATE TRIGGER Example22_Keep BEFORE DELETE ON ExampleBatches BEGIN SELECT RAISE(ABORT,'example batch'); END;
        CREATE TRIGGER Example22_Receipt BEFORE UPDATE ON ExampleReceipts BEGIN SELECT RAISE(ABORT,'example receipt'); END;
        CREATE TRIGGER Example22_History BEFORE DELETE ON ExampleReceipts BEGIN SELECT RAISE(ABORT,'example receipt'); END;
        """);

    protected override void Down(MigrationBuilder migration)=>migration.Sql("DROP TABLE ExampleReceipts; DROP TABLE ExampleBatches;");
}
