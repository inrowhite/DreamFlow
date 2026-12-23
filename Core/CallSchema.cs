using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 旧版没有任务资料，不从名称、日期或测试类型反推来源。两本账分别以真实外键关联。
public record ModelCall(Guid Id, Guid OperationId, Guid AttemptId, Guid ResultId, Guid? OnlineChargeId,
    Guid? SimulationChargeId, string Digest, DateTimeOffset Created, string Stage="reserved",
    string ResultState="waiting", DateTimeOffset? Sent=null, DateTimeOffset? Ended=null, string? Receipt=null)
{
    public Guid ChargeId => OnlineChargeId ?? SimulationChargeId!.Value;
}

[DbContext(typeof(Store)), Migration("20261223000011_ModelCalls")]
public sealed class CallSchema : Migration
{
    const string Ledger="(OnlineChargeId IS NULL) <> (SimulationChargeId IS NULL)";
    const string State="""
        (Stage='reserved' AND Sent IS NULL AND Receipt IS NULL AND Ended IS NULL AND ResultState='waiting')
        OR (Stage='sent' AND Sent IS NOT NULL AND Receipt IS NULL AND Ended IS NULL AND ResultState='waiting')
        OR (Stage IN ('received','accounted') AND Sent IS NOT NULL AND Receipt IS NOT NULL AND Ended IS NULL AND ResultState='waiting')
        OR (Stage='finished' AND Ended IS NOT NULL AND Receipt IS NOT NULL AND
            (ResultState='draft' OR (Sent IS NOT NULL AND ResultState IN ('candidate','stale','applied'))))
        """;

    internal static void Configure(ModelBuilder model)
    {
        var calls=model.Entity<ModelCall>();
        calls.ToTable("ModelCalls",table=>{
            table.HasCheckConstraint("CK_CallLedger",Ledger);
            table.HasCheckConstraint("CK_CallState",State);
        });
        calls.HasIndex(c=>c.OperationId).IsUnique();
        calls.HasIndex(c=>c.AttemptId).IsUnique();
        calls.HasIndex(c=>c.ResultId).IsUnique();
        calls.HasIndex(c=>c.Stage);
        calls.HasIndex(c=>c.OnlineChargeId).IsUnique();
        calls.HasIndex(c=>c.SimulationChargeId).IsUnique();
        calls.HasOne("OnlineCharges",null).WithMany().HasForeignKey(nameof(ModelCall.OnlineChargeId)).OnDelete(DeleteBehavior.NoAction);
        calls.HasOne("SimulationCharges",null).WithMany().HasForeignKey(nameof(ModelCall.SimulationChargeId)).OnDelete(DeleteBehavior.NoAction);
    }

    protected override void Up(MigrationBuilder migration) => migration.Sql($"""
        CREATE TABLE ModelCalls(Id TEXT NOT NULL PRIMARY KEY, OperationId TEXT NOT NULL UNIQUE,
            AttemptId TEXT NOT NULL UNIQUE, ResultId TEXT NOT NULL UNIQUE,
            OnlineChargeId TEXT UNIQUE REFERENCES OnlineCharges(Id),
            SimulationChargeId TEXT UNIQUE REFERENCES SimulationCharges(Id),
            Digest TEXT NOT NULL, Created TEXT NOT NULL, Stage TEXT NOT NULL, ResultState TEXT NOT NULL,
            Sent TEXT, Ended TEXT, Receipt TEXT, CHECK({Ledger}), CHECK({State}));
        CREATE INDEX IX_ModelCalls_Stage ON ModelCalls(Stage);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE ModelCalls;");
}
