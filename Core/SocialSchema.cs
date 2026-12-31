using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 每个首条送达或明确沉默只消耗一次话题机会，按真实来源而非模型生成文字划分话题。
internal record LifeTopic(Guid Id,Guid BranchId,Guid RoomId,Guid ActorId,Guid Topic,string Kind,
    int Round,long Boundary,long Posted,bool Silent);
internal record LifeLine(Guid Id,Guid BranchId,Guid RoomId,string Fingerprint,long Posted);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class SocialSchema : Migration
{
    public const string Id="20261230000027_LifeTopics";
    const string TopicRule="Kind IN ('interest','event','input','reply','legacy') AND Round BETWEEN 1 AND 3 AND Boundary>=0 AND Silent IN (0,1)";
    const string LineRule="length(Fingerprint)=64 AND Posted>=0";

    internal static void Configure(ModelBuilder model)
    {
        var topics=model.Entity<LifeTopic>();
        topics.ToTable("LifeTopics",t=>t.HasCheckConstraint("CK_LifeTopic",TopicRule));
        topics.HasOne<LifeJob>().WithMany().HasForeignKey(x=>x.Id).OnDelete(DeleteBehavior.Restrict);
        topics.HasIndex(x=>new{x.BranchId,x.Topic,x.Round}).IsUnique();
        topics.HasIndex(x=>new{x.BranchId,x.Topic,x.ActorId}).IsUnique();
        topics.HasIndex(x=>new{x.RoomId,x.Boundary});
        var lines=model.Entity<LifeLine>();
        lines.ToTable("LifeLines",t=>t.HasCheckConstraint("CK_LifeLine",LineRule));
        lines.HasOne<LifeDelivery>().WithMany().HasForeignKey(x=>x.Id).OnDelete(DeleteBehavior.Restrict);
        lines.HasIndex(x=>new{x.BranchId,x.Fingerprint,x.Posted});
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE LifeTopics(Id TEXT NOT NULL PRIMARY KEY REFERENCES LifeJobs(Id) ON DELETE RESTRICT,
          BranchId TEXT NOT NULL,RoomId TEXT NOT NULL,ActorId TEXT NOT NULL,Topic TEXT NOT NULL,Kind TEXT NOT NULL,
          Round INTEGER NOT NULL,Boundary INTEGER NOT NULL,Posted INTEGER NOT NULL,Silent INTEGER NOT NULL,
          UNIQUE(BranchId,Topic,Round),UNIQUE(BranchId,Topic,ActorId),CHECK({TopicRule}));
        CREATE INDEX IX_LifeTopics_RoomId_Boundary ON LifeTopics(RoomId,Boundary);
        CREATE TABLE LifeLines(Id TEXT NOT NULL PRIMARY KEY REFERENCES LifeDeliveries(Id) ON DELETE RESTRICT,
          BranchId TEXT NOT NULL,RoomId TEXT NOT NULL,Fingerprint TEXT NOT NULL,Posted INTEGER NOT NULL,CHECK({LineRule}));
        CREATE INDEX IX_LifeLines_BranchId_Fingerprint_Posted ON LifeLines(BranchId,Fingerprint,Posted);
        INSERT INTO LifeTopics SELECT j.Id,j.BranchId,j.RoomId,j.ActorId,j.Id,'legacy',1,max(d.Sequence),j.Created,0
          FROM LifeJobs j JOIN LifeDeliveries d ON d.OperationId=j.Id GROUP BY j.Id;
        CREATE TRIGGER Life27_Topic BEFORE INSERT ON LifeTopics WHEN NOT EXISTS(
            SELECT 1 FROM LifeJobs j WHERE j.Id=NEW.Id AND j.BranchId=NEW.BranchId AND j.ActorId=NEW.ActorId
            AND j.RoomId=NEW.RoomId AND j.Source=NEW.Topic AND j.Kind='speak' AND j.State IN ('running','delivering'))
          OR (NEW.Round>1 AND NOT EXISTS(SELECT 1 FROM LifeTopics WHERE BranchId=NEW.BranchId AND RoomId=NEW.RoomId
            AND Topic=NEW.Topic AND Round=NEW.Round-1 AND Silent=0))
          BEGIN SELECT RAISE(ABORT,'invalid topic'); END;
        CREATE TRIGGER Life27_Line BEFORE INSERT ON LifeLines WHEN NOT EXISTS(
          SELECT 1 FROM LifeDeliveries d JOIN LifeTopics t ON t.Id=d.OperationId
          WHERE d.Id=NEW.Id AND d.BranchId=NEW.BranchId AND d.RoomId=NEW.RoomId AND t.Silent=0)
          BEGIN SELECT RAISE(ABORT,'invalid life line'); END;
        CREATE TRIGGER Life27_Fixed BEFORE UPDATE ON LifeTopics BEGIN SELECT RAISE(ABORT,'fixed topic'); END;
        CREATE TRIGGER Life27_Keep BEFORE DELETE ON LifeTopics BEGIN SELECT RAISE(ABORT,'fixed topic'); END;
        CREATE TRIGGER Life27_NoEdit BEFORE UPDATE ON LifeLines BEGIN SELECT RAISE(ABORT,'fixed line'); END;
        CREATE TRIGGER Life27_NoDelete BEFORE DELETE ON LifeLines BEGIN SELECT RAISE(ABORT,'fixed line'); END;
        """);
    protected override void Down(MigrationBuilder migration)=>migration.Sql("DROP TABLE LifeLines; DROP TABLE LifeTopics;");
}
