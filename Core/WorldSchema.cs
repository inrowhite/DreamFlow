using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

public record World(Guid Id, Guid Revision, bool IsSpace, bool IsMain, bool Archived,
    Guid? SourceRevisionId, long Created);
public record WorldRevision(Guid Id, Guid WorldId, int Number, string Name, string Background, string Rules);
public record Branch(Guid Id, Guid WorldId, string Name, string Purpose, bool IsDefault,
    Guid? SourceBranchId, Guid Revision, long Generation);
public record LifeEnvironment(Guid Id, Guid BranchId, Guid SourceRevisionId, Guid? SourceEnvironmentId);
public record WorldOperation(Guid Id, string Digest, Guid WorldId, Guid? BranchId);

[DbContext(typeof(Store)), Migration("20261223000006_Worlds")]
public sealed class WorldSchema : Migration
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<World>().HasOne<WorldRevision>().WithMany()
            .HasForeignKey(x => x.SourceRevisionId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<WorldRevision>().HasOne<World>().WithMany()
            .HasForeignKey(x => x.WorldId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<WorldRevision>().HasIndex(x => new { x.WorldId, x.Number }).IsUnique();
        var branches = model.Entity<Branch>();
        branches.ToTable("Branches", t => t.HasCheckConstraint("CK_Purpose","Purpose IN ('creation','life')"));
        branches.HasAlternateKey(b => new { b.Id, b.WorldId, b.Purpose });
        branches.HasOne<World>().WithMany().HasForeignKey(x => x.WorldId).OnDelete(DeleteBehavior.Restrict);
        branches.HasOne<Branch>().WithMany().HasForeignKey(x => x.SourceBranchId).OnDelete(DeleteBehavior.Restrict);
        branches.HasIndex(x => new { x.WorldId, x.Purpose }).IsUnique().HasFilter("IsDefault = 1");
        branches.HasIndex(x => new { x.WorldId, x.Name }).IsUnique();
        var environments = model.Entity<LifeEnvironment>();
        environments.HasAlternateKey(e => new { e.BranchId, e.Id });
        environments.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        environments.HasOne<WorldRevision>().WithMany().HasForeignKey(x => x.SourceRevisionId).OnDelete(DeleteBehavior.Restrict);
        environments.HasOne<LifeEnvironment>().WithMany().HasForeignKey(x => x.SourceEnvironmentId).OnDelete(DeleteBehavior.Restrict);
        environments.HasIndex(x => new { x.BranchId, x.SourceRevisionId }).IsUnique();
    }

    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE Worlds(
            Id TEXT PRIMARY KEY NOT NULL, Revision TEXT NOT NULL, IsSpace INTEGER NOT NULL,
            IsMain INTEGER NOT NULL, Archived INTEGER NOT NULL,
            SourceRevisionId TEXT REFERENCES WorldRevisions(Id) ON DELETE RESTRICT, Created INTEGER NOT NULL);
        CREATE TABLE WorldRevisions(
            Id TEXT PRIMARY KEY NOT NULL, WorldId TEXT NOT NULL REFERENCES Worlds(Id) ON DELETE RESTRICT,
            Number INTEGER NOT NULL, Name TEXT NOT NULL, Background TEXT NOT NULL, Rules TEXT NOT NULL,
            UNIQUE(WorldId,Number));
        CREATE TABLE Branches(
            Id TEXT PRIMARY KEY NOT NULL, WorldId TEXT NOT NULL REFERENCES Worlds(Id) ON DELETE RESTRICT,
            Name TEXT NOT NULL, Purpose TEXT NOT NULL CHECK(Purpose IN ('creation','life')),
            IsDefault INTEGER NOT NULL, SourceBranchId TEXT REFERENCES Branches(Id) ON DELETE RESTRICT,
            Revision TEXT NOT NULL, Generation INTEGER NOT NULL, UNIQUE(WorldId,Name));
        CREATE UNIQUE INDEX IX_Branches_Default ON Branches(WorldId,Purpose) WHERE IsDefault = 1;
        CREATE TABLE LifeEnvironments(
            Id TEXT PRIMARY KEY NOT NULL, BranchId TEXT NOT NULL REFERENCES Branches(Id) ON DELETE RESTRICT,
            SourceRevisionId TEXT NOT NULL REFERENCES WorldRevisions(Id) ON DELETE RESTRICT,
            SourceEnvironmentId TEXT REFERENCES LifeEnvironments(Id) ON DELETE RESTRICT,
            UNIQUE(BranchId,SourceRevisionId));
        CREATE TABLE WorldOperations(
            Id TEXT PRIMARY KEY NOT NULL, Digest TEXT NOT NULL, WorldId TEXT NOT NULL, BranchId TEXT NULL);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE WorldOperations;
        DROP TABLE LifeEnvironments;
        DROP TABLE Branches;
        UPDATE Worlds SET SourceRevisionId = NULL;
        DROP TABLE WorldRevisions;
        DROP TABLE Worlds;
        """);
}
