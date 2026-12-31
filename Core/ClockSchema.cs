using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 故事日期是无时区的作者日历。UtcTicks 只用于跨进程或挂起区间，Stamp 只在本次运行内有效。
public record BranchClock(Guid Id,Guid WorldId,string Purpose,string Label,string Mode,string Offline,
    bool Paused,long StoryTicks,long UtcTicks,long Stamp,string Notice);
public record ClockTarget(int Id,Guid? BranchId,Guid Revision,bool Sleeping);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class ClockSchema : Migration
{
    public const string Id="20261230000023_BranchClocks";
    const string Rule="""
        Purpose='life' AND length(Label)<=40 AND Mode IN ('real','frozen')
        AND Offline IN ('advance','freeze') AND Paused IN (0,1)
        AND StoryTicks BETWEEN 0 AND 3155378975999999999 AND UtcTicks BETWEEN 0 AND 3155378975999999999
        """;
    const string Singleton="Id=1 AND Sleeping IN (0,1)";

    internal static void Configure(ModelBuilder model)
    {
        var clock=model.Entity<BranchClock>();
        clock.ToTable("BranchClocks",t=>t.HasCheckConstraint("CK_BranchClock",Rule));
        clock.HasOne<Branch>().WithMany().HasForeignKey(c=>new{c.Id,c.WorldId,c.Purpose})
            .HasPrincipalKey(b=>new{b.Id,b.WorldId,b.Purpose}).OnDelete(DeleteBehavior.Restrict);
        var target=model.Entity<ClockTarget>();
        target.ToTable("ClockTargets",t=>t.HasCheckConstraint("CK_ClockTarget",Singleton));
        target.Property(t=>t.Id).ValueGeneratedNever();
        target.HasOne<BranchClock>().WithMany().HasForeignKey(t=>t.BranchId).OnDelete(DeleteBehavior.Restrict);
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE BranchClocks(Id TEXT NOT NULL PRIMARY KEY,WorldId TEXT NOT NULL,Purpose TEXT NOT NULL,
          Label TEXT NOT NULL,Mode TEXT NOT NULL,Offline TEXT NOT NULL,Paused INTEGER NOT NULL,
          StoryTicks INTEGER NOT NULL,UtcTicks INTEGER NOT NULL,Stamp INTEGER NOT NULL,Notice TEXT NOT NULL,
          FOREIGN KEY(Id,WorldId,Purpose) REFERENCES Branches(Id,WorldId,Purpose) ON DELETE RESTRICT,
          CHECK({Rule}));
        CREATE TABLE ClockTargets(Id INTEGER NOT NULL PRIMARY KEY,
          BranchId TEXT REFERENCES BranchClocks(Id) ON DELETE RESTRICT,
          Revision TEXT NOT NULL,Sleeping INTEGER NOT NULL,CHECK({Singleton}));
        INSERT INTO ClockTargets VALUES(1,NULL,'{Guid.Empty}',0);
        CREATE TRIGGER Clock23_Keep BEFORE DELETE ON ClockTargets BEGIN SELECT RAISE(ABORT,'clock target'); END;
        CREATE TRIGGER Clock23_Select BEFORE UPDATE OF BranchId ON ClockTargets
          WHEN NEW.BranchId IS NOT NULL AND NOT EXISTS(
            SELECT 1 FROM BranchClocks c JOIN Worlds w ON c.WorldId=w.Id WHERE c.Id=NEW.BranchId AND w.Archived=0)
          BEGIN SELECT RAISE(ABORT,'inactive world'); END;
        CREATE TRIGGER Clock23_Archive BEFORE UPDATE OF Archived ON Worlds
          WHEN NEW.Archived<>0 AND EXISTS(
            SELECT 1 FROM ClockTargets t JOIN BranchClocks c ON c.Id=t.BranchId WHERE c.WorldId=NEW.Id)
          BEGIN SELECT RAISE(ABORT,'active clock'); END;
        """);
    protected override void Down(MigrationBuilder migration)=>migration.Sql("""
        DROP TRIGGER Clock23_Archive;
        DROP TABLE ClockTargets;
        DROP TABLE BranchClocks;
        """);
}
