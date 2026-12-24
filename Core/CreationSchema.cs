using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

// 关闭后只保留归属和幂等回执。图片为真实外键，世界封面复用 Avatar 槽。
public record CreationDraft(Guid Id,Guid Revision,string Kind,Guid? CardId,Guid? BaseRevision,
    string? Data,Guid? Avatar,Guid? Portrait,Guid? SavedId=null,Guid? DirectionSource=null);
public record CreationJob(Guid Id,Guid DraftId,string Contract,string? Original,string Accepted="",bool Dismissed=false,bool Invalidated=false);

[DbContext(typeof(Store)),Migration("20261223000012_Creation")]
public sealed class CreationSchema : Migration
{
    internal static void Configure(ModelBuilder model)
    {
        var drafts=model.Entity<CreationDraft>();
        drafts.HasOne<CardRevision>().WithMany().HasForeignKey(d=>d.BaseRevision).OnDelete(DeleteBehavior.NoAction);
        drafts.HasOne<CharacterCard>().WithMany().HasForeignKey(d=>d.CardId).OnDelete(DeleteBehavior.NoAction);
        drafts.HasOne<Asset>().WithMany().HasForeignKey(d=>d.Avatar).OnDelete(DeleteBehavior.NoAction);
        drafts.HasOne<Asset>().WithMany().HasForeignKey(d=>d.Portrait).OnDelete(DeleteBehavior.NoAction);
        var jobs=model.Entity<CreationJob>();
        jobs.HasOne<ModelCall>().WithMany().HasForeignKey(j=>j.Id).OnDelete(DeleteBehavior.NoAction);
        jobs.HasOne<CreationDraft>().WithMany().HasForeignKey(j=>j.DraftId).OnDelete(DeleteBehavior.NoAction);
        jobs.HasIndex(j=>j.DraftId);
    }

    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE CreationDrafts(Id TEXT NOT NULL PRIMARY KEY, Revision TEXT NOT NULL, Kind TEXT NOT NULL,
            CardId TEXT REFERENCES CharacterCards(Id), BaseRevision TEXT REFERENCES CardRevisions(Id), Data TEXT,
            Avatar TEXT REFERENCES Assets(Id), Portrait TEXT REFERENCES Assets(Id), SavedId TEXT, DirectionSource TEXT);
        CREATE TABLE CreationJobs(Id TEXT NOT NULL PRIMARY KEY REFERENCES ModelCalls(Id),
            DraftId TEXT NOT NULL REFERENCES CreationDrafts(Id), Contract TEXT NOT NULL, Original TEXT, Accepted TEXT NOT NULL, Dismissed INTEGER NOT NULL,
            Invalidated INTEGER NOT NULL);
        CREATE INDEX IX_CreationJobs_DraftId ON CreationJobs(DraftId);
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE CreationJobs; DROP TABLE CreationDrafts;");
}
