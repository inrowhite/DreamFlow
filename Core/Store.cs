using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

public sealed record Message(string Conversation, long Sequence, string RequestId, string Text);
public sealed record SourceLink(string SourceVersion, string Target);
public sealed record Setting(string Id, string Value);

public sealed class Store(string file) : DbContext
{
    // 默认事务立即申请 SQLite 写锁。纯查询只在第一次 SELECT 固定 WAL 视图。
    // UseTransaction 不拥有外部事务，先解除 EF 绑定，再释放原生事务和连接。
    internal IDisposable ReadSnapshot()
    {
        Database.OpenConnection();
        try
        {
            var tx=((SqliteConnection)Database.GetDbConnection()).BeginTransaction(deferred:true);
            try { return new Snapshot(this,tx,Database.UseTransaction(tx)!); }
            catch { tx.Dispose(); throw; }
        }
        catch { Database.CloseConnection(); throw; }
    }

    sealed class Snapshot(Store db,SqliteTransaction tx,IDisposable binding) : IDisposable
    {
        public void Dispose()
        {
            try { binding.Dispose(); }
            finally { try { tx.Dispose(); } finally { db.Database.CloseConnection(); } }
        }
    }

    public DbSet<Message> Messages => Set<Message>();
    public DbSet<ChatRegeneration> ChatRegenerations => Set<ChatRegeneration>();
    public DbSet<ChatChange> ChatChanges => Set<ChatChange>();
    // 只为升级测试保留旧库读取路径。已升级的库若缺表必须报错。
    public DbSet<ArchiveState> ArchiveStates => Set<ArchiveState>();
    public DbSet<ArchiveOperation> ArchiveOperations => Set<ArchiveOperation>();
    public DbSet<ExampleBatch> ExampleBatches => Set<ExampleBatch>();
    public DbSet<ExampleReceipt> ExampleReceipts => Set<ExampleReceipt>();
    public DbSet<BranchClock> BranchClocks => Set<BranchClock>();
    public DbSet<ClockTarget> ClockTargets => Set<ClockTarget>();
    internal TimeProvider ClockTime { get; init; } = TimeProvider.System;
    internal bool ClockRecoveryPending { get; init; }
    internal bool HasClocks => Database.GetAppliedMigrations().Contains(ClockSchema.Id);
    bool? archives;
    internal bool HasArchives => archives??=Database.GetAppliedMigrations().Contains(ArchiveManagementSchema.Id);
    bool? revisions;
    internal bool HasRevisions => revisions??=Database.GetAppliedMigrations().Contains(ChatRevisionSchema.Id);
    internal IQueryable<ChatVersion> CurrentVersions => HasRevisions
        ? ChatVersions.Where(v=>ChatMessages.Any(m=>m.Id==v.MessageId && !m.Disabled) && !ChatChanges.Any(c=>c.MessageId==v.MessageId && c.Previous==v.Number))
        : ChatVersions.Where(v=>v.Number==1);
    public DbSet<GroupIntroduction> GroupIntroductions => Set<GroupIntroduction>();
    public DbSet<GroupRevision> GroupRevisions => Set<GroupRevision>();
    public DbSet<GroupEntry> GroupEntries => Set<GroupEntry>();
    public DbSet<GroupRound> GroupRounds => Set<GroupRound>();
    public DbSet<GroupDelivery> GroupDeliveries => Set<GroupDelivery>();
    public DbSet<GroupRoom> GroupRooms => Set<GroupRoom>();
    public DbSet<GroupSeat> GroupSeats => Set<GroupSeat>();
    public DbSet<GroupPost> GroupPosts => Set<GroupPost>();
    public DbSet<GroupVersion> GroupVersions => Set<GroupVersion>();
    public DbSet<GroupInput> GroupInputs => Set<GroupInput>();
    public DbSet<GroupOperation> GroupOperations => Set<GroupOperation>();
    public DbSet<ChatPermit> ChatPermits => Set<ChatPermit>();
    public DbSet<ChatThread> ChatThreads => Set<ChatThread>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<ChatVersion> ChatVersions => Set<ChatVersion>();
    public DbSet<ChatTurn> ChatTurns => Set<ChatTurn>();
    public DbSet<ChatInput> ChatInputs => Set<ChatInput>();
    public DbSet<ChatOperation> ChatOperations => Set<ChatOperation>();
    public DbSet<ChatState> ChatStates => Set<ChatState>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<ProviderRow> Providers => Set<ProviderRow>();
    public DbSet<ModelCall> ModelCalls => Set<ModelCall>();
    public DbSet<CreationDraft> CreationDrafts => Set<CreationDraft>();
    public DbSet<CreationJob> CreationJobs => Set<CreationJob>();
    public DbSet<Charge> Charges(bool online) => Set<Charge>(online ? "OnlineCharges" : "SimulationCharges");
    public DbSet<SourceLink> Sources => Set<SourceLink>();
    public DbSet<World> Worlds => Set<World>();
    public DbSet<WorldRevision> WorldRevisions => Set<WorldRevision>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<LifeEnvironment> LifeEnvironments => Set<LifeEnvironment>();
    public DbSet<WorldOperation> WorldOperations => Set<WorldOperation>();
    public DbSet<CharacterCard> CharacterCards => Set<CharacterCard>();
    public DbSet<CardRevision> CardRevisions => Set<CardRevision>();
    public DbSet<ProfileFragment> ProfileFragments => Set<ProfileFragment>();
    public DbSet<CharacterInstance> Instances => Set<CharacterInstance>();
    public DbSet<InitialRelation> InitialRelations => Set<InitialRelation>();
    public DbSet<ConversationScope> ConversationScopes => Set<ConversationScope>();
    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();
    public DbSet<PersonOperation> PersonOperations => Set<PersonOperation>();

    public DbSet<Disclosure> Disclosures => Set<Disclosure>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<ImageSize> ImageSizes => Set<ImageSize>();
    public DbSet<Visual> Visuals => Set<Visual>();
    public DbSet<AlbumItem> AlbumItems => Set<AlbumItem>();

    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = false, DefaultTimeout = 2
        }.ToString(), sqlite => sqlite.CommandTimeout(2));

    // 索引由各结构配置显式列出，与手写迁移保持一致。
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Conventions.Remove(typeof(Microsoft.EntityFrameworkCore.Metadata.Conventions.ForeignKeyIndexConvention));

    protected override void OnModelCreating(ModelBuilder model)
    {
        WorldSchema.Configure(model);
        PeopleSchema.Configure(model);
        VisualSchema.Configure(model);
        ArchiveSchema.Configure(model);
        model.Entity<Message>().HasKey(x => new { x.Conversation, x.Sequence });
        model.Entity<Message>().HasIndex(x => x.RequestId).IsUnique();
        model.Entity<SourceLink>().HasKey(x => new { x.Target, x.SourceVersion });
        model.Entity<SourceLink>().HasIndex(x => x.SourceVersion);
        foreach (var table in new[]{"SimulationCharges","OnlineCharges"})
        {
            var charges=model.SharedTypeEntity<Charge>(table).ToTable(table);
            charges.HasKey(x=>x.Id);
            charges.HasIndex(x=>x.Day);
        }
        CallSchema.Configure(model);
        CreationSchema.Configure(model);
        ChatSchema.Configure(model);
        OnlineChatSchema.Configure(model);
        ChatRevisionSchema.Configure(model);
        GroupSchema.Configure(model);
        GroupReplySchema.Configure(model);
        CrossGroupSchema.Configure(model);
        GroupRequestSchema.Configure(model);
        ArchiveManagementSchema.Configure(model);
        ExampleSchema.Configure(model);
        ClockSchema.Configure(model);
        LifeSchema.Configure(model);
        LifeDeliverySchema.Configure(model);
        LifeEventSchema.Configure(model);
        SocialSchema.Configure(model);
        LifeRunSchema.Configure(model);
    }

    public List<Message> Page(string conversation, long? before, int size) =>
        Messages.AsNoTracking().Where(m => m.Conversation == conversation &&
            (before == null || m.Sequence < before))
            .OrderByDescending(m => m.Sequence).Take(Math.Clamp(size, 1, 100)).ToList();

    public static void Initialize(Profile profile, Action<string>? stage = null)
    {
        Staging.CheckProfile(profile);
        foreach (var dir in new[] { "Database", "Resources", "Logs", "Temp", "Backups" })
            Directory.CreateDirectory(Path.Combine(profile.Root, dir));
        Staging.Recover(profile);
        using var db = new Store(profile.Database);
        if (File.Exists(profile.Database)) Backup.Upgrade(profile, stage);
        else db.Database.Migrate();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL");
    }
}

[DbContext(typeof(Store)), Migration("20261222000001_Initial")]
public sealed class Initial : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE Settings(Id TEXT PRIMARY KEY NOT NULL, Value TEXT NOT NULL);
        CREATE TABLE Messages(Conversation TEXT NOT NULL, Sequence INTEGER NOT NULL,
            RequestId TEXT NOT NULL, Text TEXT NOT NULL, PRIMARY KEY(Conversation, Sequence));
        CREATE UNIQUE INDEX IX_Messages_RequestId ON Messages(RequestId);
        CREATE TABLE Sources(SourceVersion TEXT NOT NULL, Target TEXT NOT NULL,
            PRIMARY KEY(Target, SourceVersion));
        CREATE INDEX IX_Sources_SourceVersion ON Sources(SourceVersion);
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE Sources; DROP TABLE Messages; DROP TABLE Settings;");
}

[DbContext(typeof(Store)), Migration("20261222000002_WorkspaceRevision")]
public sealed class WorkspaceRevision : Migration
{
    protected override void Up(MigrationBuilder migration) =>
        migration.Sql("INSERT INTO Settings(Id, Value) VALUES ('revision', '0')");
    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DELETE FROM Settings WHERE Id='revision'");
}

[DbContext(typeof(Store)), Migration("20261222000003_Providers")]
public sealed class Providers : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE Providers(Id TEXT PRIMARY KEY NOT NULL, Revision TEXT NOT NULL,
            Configuration TEXT NOT NULL, Credential TEXT NULL);
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE Providers");
}

[DbContext(typeof(Store)), Migration("20261222000004_Charges")]
public sealed class Charges : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE SimulationCharges(Id TEXT PRIMARY KEY NOT NULL, Day TEXT NOT NULL, Snapshot TEXT NOT NULL,
            State TEXT NOT NULL, Outcome TEXT NOT NULL, Usage TEXT NULL, Amount TEXT NULL, DurationMs INTEGER NULL);
        CREATE INDEX IX_SimulationCharges_Day ON SimulationCharges(Day);
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE SimulationCharges");
}

[DbContext(typeof(Store)), Migration("20261222000005_OnlineCharges")]
public sealed class OnlineCharges : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE OnlineCharges(Id TEXT PRIMARY KEY NOT NULL, Day TEXT NOT NULL, Snapshot TEXT NOT NULL,
            State TEXT NOT NULL, Outcome TEXT NOT NULL, Usage TEXT NULL, Amount TEXT NULL, DurationMs INTEGER NULL);
        CREATE INDEX IX_OnlineCharges_Day ON OnlineCharges(Day);
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE OnlineCharges");
}
