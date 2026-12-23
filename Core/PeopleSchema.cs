using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 原型不归属世界。世界版本独立持有修订，原型只提供来源和图鉴分组。
public record CharacterCard(Guid Id, Guid? WorldId, Guid? PrototypeId);
public record CardRevision(Guid Id, Guid CardId, int Number, string Name, Guid? SourceRevisionId)
{
    public string Level { get; init; } = "normal";
}
public record ProfileFragment(Guid Id, Guid RevisionId, string Section, string Text,
    string Visibility, bool LocalOnly, Guid? SourceFragmentId)
{
    public int Position { get; init; }
    public Guid? ProviderId { get; init; }
    public Guid? ProviderRevision { get; init; }
}

// 仅默认用户没有人物修订。Alias 和 Notes 在用户实例上分别为昵称、简介覆盖，null 表示继承。
public record CharacterInstance(Guid Id, Guid BranchId, Guid? CardRevisionId, Guid? EnvironmentId,
    Guid? SourceInstanceId, string? Alias, string? Notes, string? Participation,
    Guid Revision, Guid AuthorizationRevision, string Control)
{
    public required Guid WorldId { get; init; }
    public required string Purpose { get; init; }
}
public record InitialRelation(Guid Id, Guid BranchId, Guid FromId, Guid ToId, string Kind,
    string Description, Guid? SourceRelationId);
public record ConversationScope(Guid Id, Guid BranchId, long LastSequence);
public record ConversationMember(Guid Id, Guid ConversationId, Guid BranchId, Guid InstanceId, string? Nickname);
public record PersonOperation(Guid Id, string Digest, Guid ResultId);

[DbContext(typeof(Store)), Migration("20261223000007_People")]
public sealed class PeopleSchema : Migration
{
    internal static void Configure(ModelBuilder model)
    {
        var cards = model.Entity<CharacterCard>();
        cards.ToTable("CharacterCards", t => {
            t.HasCheckConstraint("CK_CardRoot","(WorldId IS NULL) = (PrototypeId IS NULL)");
            t.HasCheckConstraint("CK_NotSelf","PrototypeId <> Id");
        });
        cards.HasIndex(c => c.WorldId);
        cards.HasIndex(c => c.PrototypeId);
        cards.HasOne<World>().WithMany().HasForeignKey(c => c.WorldId).OnDelete(DeleteBehavior.NoAction);
        cards.HasOne<CharacterCard>().WithMany().HasForeignKey(c => c.PrototypeId).OnDelete(DeleteBehavior.NoAction);
        var revisions = model.Entity<CardRevision>();
        revisions.ToTable("CardRevisions", t => t.HasCheckConstraint("CK_RevisionNumber","Number > 0"));
        revisions.HasOne<CharacterCard>().WithMany().HasForeignKey(r => r.CardId).OnDelete(DeleteBehavior.NoAction);
        revisions.HasIndex(r => new { r.CardId, r.Number }).IsUnique();
        revisions.HasOne<CardRevision>().WithMany().HasForeignKey(r => r.SourceRevisionId).OnDelete(DeleteBehavior.NoAction);
        var fragments = model.Entity<ProfileFragment>();
        fragments.HasIndex(f => f.RevisionId);
        fragments.HasOne<CardRevision>().WithMany().HasForeignKey(f => f.RevisionId).OnDelete(DeleteBehavior.NoAction);
        fragments.HasOne<ProfileFragment>().WithMany().HasForeignKey(f => f.SourceFragmentId).OnDelete(DeleteBehavior.NoAction);
        var instances = model.Entity<CharacterInstance>();
        instances.ToTable("Instances", t => {
            t.HasCheckConstraint("CK_Identity", OwnershipSchema.Identity);
            t.HasCheckConstraint("CK_InstancePurpose", OwnershipSchema.InstancePurpose);
        });
        instances.HasAlternateKey(i => new { i.BranchId, i.Id });
        instances.HasIndex(i => i.CardRevisionId);
        instances.HasIndex(i => i.BranchId).IsUnique().HasFilter("CardRevisionId IS NULL");
        instances.HasOne<Branch>().WithMany().HasForeignKey(i => new { i.BranchId, i.WorldId, i.Purpose })
            .HasPrincipalKey(b => new { b.Id, b.WorldId, b.Purpose }).OnDelete(DeleteBehavior.NoAction);
        instances.HasOne<CardRevision>().WithMany().HasForeignKey(i => i.CardRevisionId).OnDelete(DeleteBehavior.NoAction);
        instances.HasOne<LifeEnvironment>().WithMany().HasForeignKey(i => new { i.BranchId, i.EnvironmentId })
            .HasPrincipalKey(e => new { e.BranchId, e.Id }).OnDelete(DeleteBehavior.NoAction);
        instances.HasOne<CharacterInstance>().WithMany().HasForeignKey(i => i.SourceInstanceId).OnDelete(DeleteBehavior.NoAction);
        var relations = model.Entity<InitialRelation>();
        relations.ToTable("InitialRelations", t => {
            t.HasCheckConstraint("CK_Kind","Kind IN ('fact','attitude')");
            t.HasCheckConstraint("CK_Distinct","FromId <> ToId");
        });
        relations.HasIndex(r => r.BranchId);
        relations.HasOne<InitialRelation>().WithMany().HasForeignKey(r => r.SourceRelationId).OnDelete(DeleteBehavior.NoAction);
        relations.HasOne<CharacterInstance>().WithMany().HasForeignKey(r => new { r.BranchId, r.FromId })
            .HasPrincipalKey(i => new { i.BranchId, i.Id }).OnDelete(DeleteBehavior.NoAction);
        relations.HasOne<CharacterInstance>().WithMany().HasForeignKey(r => new { r.BranchId, r.ToId })
            .HasPrincipalKey(i => new { i.BranchId, i.Id }).OnDelete(DeleteBehavior.NoAction);
        var scopes = model.Entity<ConversationScope>();
        scopes.HasAlternateKey(s => new { s.BranchId, s.Id });
        scopes.HasOne<Branch>().WithMany().HasForeignKey(s => s.BranchId).OnDelete(DeleteBehavior.NoAction);
        var members = model.Entity<ConversationMember>();
        members.HasOne<ConversationScope>().WithMany().HasForeignKey(m => new { m.BranchId, m.ConversationId })
            .HasPrincipalKey(s => new { s.BranchId, s.Id }).OnDelete(DeleteBehavior.NoAction);
        members.HasOne<CharacterInstance>().WithMany().HasForeignKey(m => new { m.BranchId, m.InstanceId })
            .HasPrincipalKey(i => new { i.BranchId, i.Id }).OnDelete(DeleteBehavior.NoAction);
        members.HasIndex(m => new { m.ConversationId, m.InstanceId }).IsUnique();
    }

    const string NewId = """
        (hex(randomblob(4))||'-'||hex(randomblob(2))||'-'||hex(randomblob(2))||'-'||hex(randomblob(2))||'-'||hex(randomblob(6)))
        """;

    protected override void Up(MigrationBuilder migration) => migration.Sql($"""
        CREATE TABLE CharacterCards(
            Id TEXT PRIMARY KEY NOT NULL, WorldId TEXT REFERENCES Worlds(Id),
            PrototypeId TEXT REFERENCES CharacterCards(Id),
            CHECK((WorldId IS NULL) = (PrototypeId IS NULL)), CHECK(PrototypeId <> Id));
        CREATE INDEX IX_Cards_World ON CharacterCards(WorldId);
        CREATE INDEX IX_Cards_Prototype ON CharacterCards(PrototypeId);
        CREATE TABLE CardRevisions(
            Id TEXT PRIMARY KEY NOT NULL, CardId TEXT NOT NULL REFERENCES CharacterCards(Id),
            Number INTEGER NOT NULL CHECK(Number > 0), Name TEXT NOT NULL,
            SourceRevisionId TEXT REFERENCES CardRevisions(Id), UNIQUE(CardId,Number));
        CREATE TABLE ProfileFragments(
            Id TEXT PRIMARY KEY NOT NULL, RevisionId TEXT NOT NULL REFERENCES CardRevisions(Id),
            Section TEXT NOT NULL, Text TEXT NOT NULL, Visibility TEXT NOT NULL, LocalOnly INTEGER NOT NULL,
            SourceFragmentId TEXT REFERENCES ProfileFragments(Id));
        CREATE INDEX IX_Fragments_Revision ON ProfileFragments(RevisionId);
        CREATE UNIQUE INDEX IX_Environment_Branch ON LifeEnvironments(BranchId,Id);
        CREATE TABLE Instances(
            Id TEXT PRIMARY KEY NOT NULL, BranchId TEXT NOT NULL REFERENCES Branches(Id),
            CardRevisionId TEXT REFERENCES CardRevisions(Id), EnvironmentId TEXT,
            SourceInstanceId TEXT REFERENCES Instances(Id), Alias TEXT, Notes TEXT,
            Participation TEXT, Revision TEXT NOT NULL, AuthorizationRevision TEXT NOT NULL, Control TEXT NOT NULL,
            UNIQUE(BranchId,Id), FOREIGN KEY(BranchId,EnvironmentId) REFERENCES LifeEnvironments(BranchId,Id),
            CHECK((CardRevisionId IS NOT NULL AND Participation IS NULL AND Control IN ('agent','user'))
               OR (CardRevisionId IS NULL AND Control='user' AND Participation IS NOT NULL
                   AND Participation IN ('local','remote','independent') AND ((Participation='local') = (EnvironmentId IS NOT NULL)))));
        CREATE UNIQUE INDEX IX_DefaultUser ON Instances(BranchId) WHERE CardRevisionId IS NULL;
        CREATE INDEX IX_Instances_Revision ON Instances(CardRevisionId);
        CREATE TABLE InitialRelations(
            Id TEXT PRIMARY KEY NOT NULL, BranchId TEXT NOT NULL, FromId TEXT NOT NULL, ToId TEXT NOT NULL,
            Kind TEXT NOT NULL CHECK(Kind IN ('fact','attitude')), Description TEXT NOT NULL,
            SourceRelationId TEXT REFERENCES InitialRelations(Id), CHECK(FromId <> ToId),
            FOREIGN KEY(BranchId,FromId) REFERENCES Instances(BranchId,Id),
            FOREIGN KEY(BranchId,ToId) REFERENCES Instances(BranchId,Id));
        CREATE INDEX IX_Relations_Branch ON InitialRelations(BranchId);
        CREATE TABLE ConversationScopes(
            Id TEXT PRIMARY KEY NOT NULL, BranchId TEXT NOT NULL REFERENCES Branches(Id),
            LastSequence INTEGER NOT NULL, UNIQUE(BranchId,Id));
        CREATE TABLE ConversationMembers(
            Id TEXT PRIMARY KEY NOT NULL, ConversationId TEXT NOT NULL, BranchId TEXT NOT NULL,
            InstanceId TEXT NOT NULL, Nickname TEXT, UNIQUE(ConversationId,InstanceId),
            FOREIGN KEY(BranchId,ConversationId) REFERENCES ConversationScopes(BranchId,Id),
            FOREIGN KEY(BranchId,InstanceId) REFERENCES Instances(BranchId,Id));
        CREATE TABLE PersonOperations(Id TEXT PRIMARY KEY NOT NULL, Digest TEXT NOT NULL, ResultId TEXT NOT NULL);

        INSERT INTO Instances(Id,BranchId,EnvironmentId,Participation,Revision,AuthorizationRevision,Control)
        SELECT {NewId},b.Id,CASE WHEN w.IsSpace=0 THEN e.Id END,
            CASE WHEN w.IsSpace=1 THEN 'remote' ELSE 'local' END,{NewId},{NewId},'user'
        FROM Branches b JOIN Worlds w ON w.Id=b.WorldId
        LEFT JOIN LifeEnvironments e ON e.BranchId=b.Id AND w.IsSpace=0 WHERE b.Purpose='life';
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE PersonOperations;
        DROP TABLE ConversationMembers;
        DROP TABLE ConversationScopes;
        DROP TABLE InitialRelations;
        DROP TABLE Instances;
        DROP INDEX IX_Environment_Branch;
        DROP TABLE ProfileFragments;
        DROP TABLE CardRevisions;
        DROP TABLE CharacterCards;
        """);
}
