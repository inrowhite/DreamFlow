using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

public record Asset(Guid Id, string Hash, long Bytes, string MediaType, string Origin);
public record ImageSize(Guid Id, int Width, int Height);

// 每次选择都追加快照。同一对象的最大序号是当前展示，每个 Slot 的最大序号是可选外观。
public record Visual(Guid Id, int Number, string Kind, Guid? WorldId, Guid? CardId, Guid? InstanceId,
    Guid? Slot, string Name, string Description, Guid? Avatar, Guid? Portrait, bool Inherit, Guid? SourceId);
public record AlbumItem(Guid VisualId, int Position, Guid AssetId);

[DbContext(typeof(Store)), Migration("20261223000009_Visuals")]
public sealed class VisualSchema : Migration
{
    const string Owner = """
        (Kind='cover' AND WorldId IS NOT NULL AND CardId IS NULL AND InstanceId IS NULL)
        OR (Kind='avatar' AND WorldId IS NULL AND CardId IS NULL)
        OR (Kind='look' AND WorldId IS NULL AND ((CardId IS NULL) <> (InstanceId IS NULL)))
        """;
    const string Roles = """
        Number>0 AND (Slot IS NOT NULL)=(Kind='look') AND (Portrait IS NULL OR Kind='look')
        AND (Inherit=0 OR (Kind='avatar' AND InstanceId IS NOT NULL AND Avatar IS NULL))
        """;
    const string Size = "Width BETWEEN 1 AND 8192 AND Height BETWEEN 1 AND 8192 AND Width*Height<=40000000";
    const string Content = "length(Hash)=64 AND Hash NOT GLOB '*[^0-9A-F]*' AND Bytes BETWEEN 1 AND 31457280 AND MediaType IN ('image/png','image/jpeg','image/webp')";

    internal static void Configure(ModelBuilder model)
    {
        var assets = model.Entity<Asset>();
        assets.ToTable("Assets", t=>t.HasCheckConstraint("CK_Content",Content));
        assets.HasIndex(a=>a.Hash).IsUnique();
        var size = model.Entity<ImageSize>();
        size.ToTable("ImageSizes", t=>t.HasCheckConstraint("CK_Size",Size));
        size.HasOne<Asset>().WithOne().HasForeignKey<ImageSize>(s=>s.Id).OnDelete(DeleteBehavior.NoAction);
        var v = model.Entity<Visual>();
        v.ToTable("Visuals", t=>{
            t.HasCheckConstraint("CK_VisualOwner",Owner);
            t.HasCheckConstraint("CK_Roles",Roles);
        });
        v.HasOne<World>().WithMany().HasForeignKey(x=>x.WorldId).OnDelete(DeleteBehavior.NoAction);
        v.HasOne<CharacterCard>().WithMany().HasForeignKey(x=>x.CardId).OnDelete(DeleteBehavior.NoAction);
        v.HasOne<CharacterInstance>().WithMany().HasForeignKey(x=>x.InstanceId).OnDelete(DeleteBehavior.NoAction);
        v.HasOne<Visual>().WithMany().HasForeignKey(x=>x.SourceId).OnDelete(DeleteBehavior.NoAction);
        v.HasOne<ImageSize>().WithMany().HasForeignKey(x=>x.Avatar).OnDelete(DeleteBehavior.NoAction);
        v.HasOne<ImageSize>().WithMany().HasForeignKey(x=>x.Portrait).OnDelete(DeleteBehavior.NoAction);
        v.HasIndex(x=>new{x.WorldId,x.Number}).IsUnique().HasFilter("WorldId IS NOT NULL");
        v.HasIndex(x=>new{x.CardId,x.Number}).IsUnique().HasFilter("CardId IS NOT NULL");
        v.HasIndex(x=>new{x.InstanceId,x.Number}).IsUnique().HasFilter("InstanceId IS NOT NULL");
        v.HasIndex(x=>x.Number).IsUnique().HasFilter("Kind='avatar' AND InstanceId IS NULL");
        var album = model.Entity<AlbumItem>();
        album.HasKey(x=>new{x.VisualId,x.Position});
        album.HasIndex(x=>new{x.VisualId,x.AssetId}).IsUnique();
        album.HasOne<Visual>().WithMany().HasForeignKey(x=>x.VisualId).OnDelete(DeleteBehavior.NoAction);
        album.HasOne<ImageSize>().WithMany().HasForeignKey(x=>x.AssetId).OnDelete(DeleteBehavior.NoAction);
    }

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql($"""
            CREATE TABLE Assets(Id TEXT PRIMARY KEY NOT NULL, Hash TEXT NOT NULL UNIQUE,
                Bytes INTEGER NOT NULL, MediaType TEXT NOT NULL, Origin TEXT NOT NULL, CHECK({Content}));
            CREATE TABLE ImageSizes(Id TEXT PRIMARY KEY NOT NULL REFERENCES Assets(Id),
                Width INTEGER NOT NULL, Height INTEGER NOT NULL, CHECK({Size}));
            CREATE TABLE Visuals(Id TEXT PRIMARY KEY NOT NULL, Number INTEGER NOT NULL, Kind TEXT NOT NULL,
                WorldId TEXT REFERENCES Worlds(Id), CardId TEXT REFERENCES CharacterCards(Id),
                InstanceId TEXT REFERENCES Instances(Id), Slot TEXT, Name TEXT NOT NULL, Description TEXT NOT NULL,
                Avatar TEXT REFERENCES ImageSizes(Id), Portrait TEXT REFERENCES ImageSizes(Id),
                Inherit INTEGER NOT NULL, SourceId TEXT REFERENCES Visuals(Id), CHECK({Owner}), CHECK({Roles}));
            CREATE UNIQUE INDEX IX_VisualWorld ON Visuals(WorldId,Number) WHERE WorldId IS NOT NULL;
            CREATE UNIQUE INDEX IX_VisualCard ON Visuals(CardId,Number) WHERE CardId IS NOT NULL;
            CREATE UNIQUE INDEX IX_VisualInstance ON Visuals(InstanceId,Number) WHERE InstanceId IS NOT NULL;
            CREATE UNIQUE INDEX IX_VisualGlobal ON Visuals(Number) WHERE Kind='avatar' AND InstanceId IS NULL;
            CREATE TABLE AlbumItems(VisualId TEXT NOT NULL REFERENCES Visuals(Id), Position INTEGER NOT NULL,
                AssetId TEXT NOT NULL REFERENCES ImageSizes(Id), PRIMARY KEY(VisualId,Position), UNIQUE(VisualId,AssetId));
            CREATE TRIGGER VisualInstance BEFORE INSERT ON Visuals WHEN NEW.InstanceId IS NOT NULL
                AND EXISTS(SELECT 1 FROM Instances WHERE Id=NEW.InstanceId AND (CardRevisionId IS NULL)<>(NEW.Kind='avatar'))
                BEGIN SELECT RAISE(ABORT,'invalid visual owner'); END;
            CREATE TRIGGER AlbumOwner BEFORE INSERT ON AlbumItems WHEN NEW.Position<0 OR
                EXISTS(SELECT 1 FROM Visuals WHERE Id=NEW.VisualId AND Kind<>'look')
                BEGIN SELECT RAISE(ABORT,'invalid album'); END;
            """);
        foreach (var table in new[]{"Assets","ImageSizes","Visuals","AlbumItems"})
            migration.Sql($"CREATE TRIGGER Keep_{table} BEFORE UPDATE ON {table} BEGIN SELECT RAISE(ABORT,'immutable visual'); END;");
        foreach (var table in new[]{"Visuals","AlbumItems"})
            migration.Sql($"CREATE TRIGGER Preserve_{table} BEFORE DELETE ON {table} BEGIN SELECT RAISE(ABORT,'historical visual'); END;");
    }

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE AlbumItems; DROP TABLE Visuals; DROP TABLE ImageSizes; DROP TABLE Assets;");
}
