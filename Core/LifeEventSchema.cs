using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 约定保留原时间。只有结算后，StoryTicks 才是实际发生时点。私下交流不存逐句对话。
internal sealed record LifeOccurrence(Guid Id,Guid BranchId,Guid Revision,Guid EnvironmentId,Guid? UserId,
    string Kind,string State,string Source,long Created,long StoryTicks,long? Planned,long UtcTicks,
    string Place,string Text,bool Public,bool Notified,string Basis,string Scene);

// 一个实例对同一件事只有一份经历。转述者只授予原文片段，不复制当事人的感受、名单或活动过程。
internal sealed record LifeExperience(Guid BranchId,Guid EventId,Guid ActorId,Guid? ToldBy,
    long? Learned,string Excerpt,string Feeling);

[DbContext(typeof(Store)),Migration(Id)]
public sealed class LifeEventSchema : Migration
{
    public const string Id="20261230000026_LifeEvents";
    const string EventRule="""
        Kind IN ('daily','meeting','weather','private','romance','breakup','resign','move','death','leave','other','activity')
        AND State IN ('review','declined','planned','active','cancelled','occurred')
        AND Source IN ('local','explicit','approved','appointment','immersive','summary')
        AND length(Text) BETWEEN 1 AND 1000 AND length(Place)<=120 AND length(Basis)=64
        AND Created BETWEEN 0 AND 3155378975999999999 AND StoryTicks BETWEEN 0 AND 3155378975999999999
        AND (Planned IS NULL OR Planned BETWEEN 0 AND 3155378975999999999)
        AND (Kind='activity')=(Planned IS NOT NULL) AND (State NOT IN ('planned','active','cancelled') OR Kind='activity')
        AND (State NOT IN ('review','declined') OR Kind NOT IN ('daily','meeting','weather','private','activity'))
        AND (Public=0 OR (Public=1 AND State='occurred' AND Kind IN ('daily','meeting','weather')))
        AND Notified IN (0,1) AND json_valid(Scene) AND json_type(Scene)='array'
        """;
    const string ExperienceRule="""
        length(Feeling)<=500 AND (Learned IS NULL OR Learned BETWEEN 0 AND 3155378975999999999)
        AND ((ToldBy IS NULL AND Excerpt='') OR
            (ToldBy IS NOT NULL AND ToldBy<>ActorId AND length(Excerpt) BETWEEN 1 AND 1000 AND Feeling='' AND Learned IS NOT NULL))
        """;

    internal static void Configure(ModelBuilder model)
    {
        var events=model.Entity<LifeOccurrence>();
        events.ToTable("LifeOccurrences",t=>t.HasCheckConstraint("CK_LifeEvent",EventRule));
        events.HasAlternateKey(e=>new{e.BranchId,e.Id});
        events.HasIndex(e=>new{e.BranchId,e.State,e.StoryTicks});
        events.HasOne<LifeEnvironment>().WithMany().HasForeignKey(e=>new{e.BranchId,e.EnvironmentId})
            .HasPrincipalKey(p=>new{p.BranchId,p.Id}).OnDelete(DeleteBehavior.Restrict);
        events.HasOne<CharacterInstance>().WithMany().HasForeignKey(e=>new{e.BranchId,e.UserId})
            .HasPrincipalKey(p=>new{p.BranchId,p.Id}).OnDelete(DeleteBehavior.Restrict);
        var people=model.Entity<LifeExperience>();
        people.ToTable("LifeExperiences",t=>t.HasCheckConstraint("CK_LifeExperience",ExperienceRule));
        people.HasKey(k=>new{k.BranchId,k.EventId,k.ActorId});
        people.HasIndex(k=>new{k.BranchId,k.ActorId,k.EventId});
        people.HasOne<LifeOccurrence>().WithMany().HasForeignKey(k=>new{k.BranchId,k.EventId})
            .HasPrincipalKey(e=>new{e.BranchId,e.Id}).OnDelete(DeleteBehavior.Restrict);
        people.HasOne<CharacterInstance>().WithMany().HasForeignKey(k=>new{k.BranchId,k.ActorId})
            .HasPrincipalKey(i=>new{i.BranchId,i.Id}).OnDelete(DeleteBehavior.Restrict);
        people.HasOne<CharacterInstance>().WithMany().HasForeignKey(k=>new{k.BranchId,k.ToldBy})
            .HasPrincipalKey(i=>new{i.BranchId,i.Id}).OnDelete(DeleteBehavior.Restrict);
    }

    protected override void Up(MigrationBuilder migration)=>migration.Sql($"""
        CREATE TABLE LifeOccurrences(
          Id TEXT NOT NULL PRIMARY KEY,BranchId TEXT NOT NULL,Revision TEXT NOT NULL,EnvironmentId TEXT NOT NULL,
          UserId TEXT,Kind TEXT NOT NULL,State TEXT NOT NULL,Source TEXT NOT NULL,Created INTEGER NOT NULL,
          StoryTicks INTEGER NOT NULL,Planned INTEGER,UtcTicks INTEGER NOT NULL,Place TEXT NOT NULL,Text TEXT NOT NULL,
          Public INTEGER NOT NULL,Notified INTEGER NOT NULL,Basis TEXT NOT NULL,Scene TEXT NOT NULL,
          UNIQUE(BranchId,Id),CHECK({EventRule}),
          FOREIGN KEY(BranchId,EnvironmentId) REFERENCES LifeEnvironments(BranchId,Id) ON DELETE RESTRICT,
          FOREIGN KEY(BranchId,UserId) REFERENCES Instances(BranchId,Id) ON DELETE RESTRICT);
        CREATE INDEX IX_LifeOccurrences_BranchId_State_StoryTicks ON LifeOccurrences(BranchId,State,StoryTicks);
        CREATE TABLE LifeExperiences(
          BranchId TEXT NOT NULL,EventId TEXT NOT NULL,ActorId TEXT NOT NULL,ToldBy TEXT,
          Learned INTEGER,Excerpt TEXT NOT NULL,Feeling TEXT NOT NULL,
          PRIMARY KEY(BranchId,EventId,ActorId),CHECK({ExperienceRule}),
          FOREIGN KEY(BranchId,EventId) REFERENCES LifeOccurrences(BranchId,Id) ON DELETE RESTRICT,
          FOREIGN KEY(BranchId,ActorId) REFERENCES Instances(BranchId,Id) ON DELETE RESTRICT,
          FOREIGN KEY(BranchId,ToldBy) REFERENCES Instances(BranchId,Id) ON DELETE RESTRICT);
        CREATE INDEX IX_LifeExperiences_BranchId_ActorId_EventId ON LifeExperiences(BranchId,ActorId,EventId);
        CREATE TRIGGER Life26_Retell BEFORE INSERT ON LifeExperiences
          WHEN NEW.ToldBy IS NOT NULL AND NOT EXISTS(
            SELECT 1 FROM LifeOccurrences e JOIN LifeExperiences k ON k.EventId=e.Id
              JOIN Instances i ON i.BranchId=e.BranchId AND i.Id=NEW.ActorId
            WHERE e.BranchId=NEW.BranchId AND e.Id=NEW.EventId AND e.State='occurred' AND e.Public=1
              AND k.ActorId=NEW.ToldBy AND k.ToldBy IS NULL AND k.Learned<=NEW.Learned
              AND i.EnvironmentId=e.EnvironmentId AND instr(e.Text,NEW.Excerpt)>0)
          BEGIN SELECT RAISE(ABORT,'life retelling'); END;
        CREATE TRIGGER Life26_Source BEFORE UPDATE ON LifeExperiences
          WHEN OLD.ToldBy IS NOT NULL OR NEW.ToldBy IS NOT NULL OR OLD.BranchId<>NEW.BranchId
            OR OLD.EventId<>NEW.EventId OR OLD.ActorId<>NEW.ActorId OR OLD.Excerpt<>NEW.Excerpt
            OR (OLD.Learned IS NOT NULL AND OLD.Learned IS NOT NEW.Learned)
          BEGIN SELECT RAISE(ABORT,'life source'); END;
        CREATE TRIGGER Life26_SingleDecision BEFORE UPDATE ON LifeOccurrences
          WHEN OLD.Id<>NEW.Id OR OLD.BranchId<>NEW.BranchId OR OLD.UserId IS NOT NEW.UserId
            OR OLD.EnvironmentId<>NEW.EnvironmentId OR OLD.Kind<>NEW.Kind OR OLD.Public<>NEW.Public
            OR OLD.Text<>NEW.Text OR OLD.Place<>NEW.Place OR OLD.Created<>NEW.Created OR OLD.Revision=NEW.Revision
            OR (OLD.State='review' AND NEW.State NOT IN ('declined','occurred'))
            OR (OLD.State='planned' AND NEW.State NOT IN ('planned','active','cancelled','occurred'))
            OR (OLD.State='active' AND NEW.State NOT IN ('active','cancelled','occurred'))
            OR (OLD.State IN ('cancelled','declined','occurred') AND NEW.State<>OLD.State)
          BEGIN SELECT RAISE(ABORT,'life decision'); END;
        """);

    protected override void Down(MigrationBuilder migration)=>
        migration.Sql("DROP TABLE LifeExperiences; DROP TABLE LifeOccurrences;");
}
