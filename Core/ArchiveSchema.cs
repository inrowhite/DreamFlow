using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 披露只作用于指定实例所持的一个片段，空内容是撤销记录。
public record Disclosure(long Id, Guid BranchId, Guid SubjectId, Guid ViewerId, Guid FragmentId, string Excerpt);

[DbContext(typeof(Store)), Migration("20261223000010_Profiles")]
public sealed class ArchiveSchema : Migration
{
    const string Level = "Level IN ('extra','normal','major','core')";
    const string Policy = """
        Position>=0 AND Section IN ('basic','appearance','personality','history','belief','speech','life')
        AND Visibility IN ('public','private','author','mixed','unclassified')
        AND ((LocalOnly=1 AND ProviderId IS NULL AND ProviderRevision IS NULL)
          OR (LocalOnly=0 AND Visibility IN ('public','private','author') AND ProviderId IS NOT NULL AND ProviderRevision IS NOT NULL))
        """;

    internal static void Configure(ModelBuilder model)
    {
        var revisions=model.Entity<CardRevision>();
        revisions.Property(r=>r.Level).HasDefaultValue("normal");
        revisions.ToTable("CardRevisions",t=>t.HasCheckConstraint("CK_Level",Level));
        var fragments=model.Entity<ProfileFragment>();
        fragments.Property(f=>f.Position).HasDefaultValue(0);
        fragments.ToTable("ProfileFragments",t=>t.HasCheckConstraint("CK_Policy",Policy));
        fragments.HasIndex(f=>new{f.RevisionId,f.Position}).IsUnique();
        var grants=model.Entity<Disclosure>();
        grants.HasOne<ProfileFragment>().WithMany().HasForeignKey(g=>g.FragmentId).OnDelete(DeleteBehavior.NoAction);
        grants.HasOne<CharacterInstance>().WithMany().HasForeignKey(g=>new{g.BranchId,g.SubjectId})
            .HasPrincipalKey(i=>new{i.BranchId,i.Id}).OnDelete(DeleteBehavior.NoAction);
        grants.HasOne<CharacterInstance>().WithMany().HasForeignKey(g=>new{g.BranchId,g.ViewerId})
            .HasPrincipalKey(i=>new{i.BranchId,i.Id}).OnDelete(DeleteBehavior.NoAction);
        grants.HasIndex(g=>new{g.SubjectId,g.FragmentId,g.ViewerId,g.Id});
    }

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql($"""
            ALTER TABLE CardRevisions ADD COLUMN Level TEXT NOT NULL DEFAULT 'normal' CHECK({Level});
            ALTER TABLE ProfileFragments ADD COLUMN ProviderId TEXT;
            ALTER TABLE ProfileFragments ADD COLUMN ProviderRevision TEXT;
            ALTER TABLE ProfileFragments ADD COLUMN Position INTEGER NOT NULL DEFAULT 0 CHECK({Policy});
            CREATE UNIQUE INDEX IX_FragmentPosition ON ProfileFragments(RevisionId,Position);
            CREATE TABLE Disclosures(Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, BranchId TEXT NOT NULL,
                SubjectId TEXT NOT NULL, ViewerId TEXT NOT NULL, FragmentId TEXT NOT NULL REFERENCES ProfileFragments(Id),
                Excerpt TEXT NOT NULL, FOREIGN KEY(BranchId,SubjectId) REFERENCES Instances(BranchId,Id),
                FOREIGN KEY(BranchId,ViewerId) REFERENCES Instances(BranchId,Id));
            CREATE INDEX IX_Disclosures ON Disclosures(SubjectId,FragmentId,ViewerId,Id);
            CREATE TRIGGER ValidateDisclosure BEFORE INSERT ON Disclosures WHEN NOT EXISTS(
                SELECT 1 FROM Instances i JOIN ProfileFragments f ON f.RevisionId=i.CardRevisionId
                WHERE i.Id=NEW.SubjectId AND f.Id=NEW.FragmentId AND f.Visibility IN ('private','author')
                AND (NEW.Excerpt='' OR instr(f.Text,NEW.Excerpt)>0))
                BEGIN SELECT RAISE(ABORT,'invalid disclosure'); END;
            """);
        foreach(var table in new[]{"CardRevisions","ProfileFragments","Disclosures"})
        foreach(var action in new[]{"UPDATE","DELETE"})
            migration.Sql($"CREATE TRIGGER Immutable_{table}_{action} BEFORE {action} ON {table} BEGIN SELECT RAISE(ABORT,'immutable profile'); END;");
    }

    protected override void Down(MigrationBuilder migration)
    {
        foreach(var table in new[]{"CardRevisions","ProfileFragments","Disclosures"})
        foreach(var action in new[]{"UPDATE","DELETE"})
            migration.Sql($"DROP TRIGGER Immutable_{table}_{action};");
        migration.Sql("""
            DROP TABLE Disclosures;
            DROP INDEX IX_FragmentPosition;
            ALTER TABLE ProfileFragments DROP COLUMN Position;
            ALTER TABLE ProfileFragments DROP COLUMN ProviderRevision;
            ALTER TABLE ProfileFragments DROP COLUMN ProviderId;
            ALTER TABLE CardRevisions DROP COLUMN Level;
            """);
    }
}
