using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record WorldCommand(Guid OperationId, string Action, Guid? WorldId = null, Guid? Revision = null,
    string Name = "", string Background = "", string Rules = "", bool IsMain = false, bool IsSpace = false,
    string Purpose = "", Guid? BranchId = null, Guid[]? Sources = null, bool IncludeBranches = false,
    // 旧命令缺少此字段时保持原序列化摘要，已提交的旧操作仍能重放。
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? PeopleRevision = null,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Picture? Cover = null);
public record WorldResult(Guid WorldId, Guid? BranchId);
public sealed class CopySourceChanged() : CatalogError("复制来源已变化，请重新核对来源后再确认复制。");
public record RevisionInfo(Guid WorldId, Guid RevisionId, string Name, int Number);
public record EnvironmentInfo(Guid Id, RevisionInfo Source, Guid? SourceEnvironmentId);
public record BranchInfo(Guid Id, string Name, string Purpose, bool IsDefault, Guid? SourceBranchId,
    EnvironmentInfo[] Environments);
public record WorldInfo(Guid Id, Guid Revision, bool IsSpace, bool IsMain, bool Archived,
    RevisionInfo? Source, WorldRevision Settings, BranchInfo[] Branches, Guid PeopleRevision, Guid? Cover);

public sealed class Worlds(Profile profile)
{
    static WorldRevision Latest(Store db, Guid id) =>
        db.WorldRevisions.Where(r => r.WorldId == id).OrderByDescending(r => r.Number).First();

    public WorldInfo[] List()
    {
        using var db = new Store(profile.Database);
        using var snapshot = db.Database.BeginTransaction();
        var peopleRevision = People.Revision(db);
        var worlds = db.Worlds.AsNoTracking().OrderByDescending(w => w.Created).ThenBy(w => w.Id).ToArray();
        var branches = db.Branches.AsNoTracking().OrderByDescending(b => b.IsDefault).ThenBy(b => b.Name).ToLookup(b => b.WorldId);
        var environments = db.LifeEnvironments.AsNoTracking().ToLookup(e => e.BranchId);
        var revisions = db.WorldRevisions.AsNoTracking()
            .Select(r => new RevisionInfo(r.WorldId, r.Id, r.Name, r.Number)).ToDictionary(r => r.RevisionId);
        var current = db.WorldRevisions.AsNoTracking()
            .Where(r => !db.WorldRevisions.Any(n => n.WorldId == r.WorldId && n.Number > r.Number))
            .ToDictionary(r => r.WorldId);
        var covers = Visuals.Latest(db).Where(v=>v.Kind=="cover").ToDictionary(v=>v.WorldId!.Value,v=>v.Avatar);
        return worlds.Select(w => new WorldInfo(w.Id, w.Revision, w.IsSpace, w.IsMain, w.Archived,
            w.SourceRevisionId is Guid source ? revisions[source] : null, current[w.Id],
            branches[w.Id].Select(b => new BranchInfo(b.Id, b.Name, b.Purpose, b.IsDefault, b.SourceBranchId,
                environments[b.Id].Select(e => new EnvironmentInfo(e.Id, revisions[e.SourceRevisionId],
                    e.SourceEnvironmentId)).ToArray())).ToArray(), peopleRevision,covers.GetValueOrDefault(w.Id))).ToArray();
    }

    static string Name(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 80 || value.Any(char.IsControl))
            throw new CatalogError("请填写 1 至 80 字的名称。");
        return value.Trim();
    }

    static WorldRevision Set(Store db, Guid id, int number, string name, string background, string rules)
    {
        if (background is null or { Length: > 20000 } || rules is null or { Length: > 20000 })
            throw new CatalogError("背景和规则各限 20000 字。");
        var settings = new WorldRevision(Guid.NewGuid(), id, number, Name(name), background, rules);
        db.WorldRevisions.Add(settings);
        return settings;
    }

    static void Update(Store db, World world, World next) =>
        db.Entry(world).CurrentValues.SetValues(next with { Revision = Guid.NewGuid() });

    static Branch AddBranch(Store db, World world, string name, string purpose, bool first,
        Guid revisionId, Guid[]? sources = null, Branch? origin = null, Dictionary<Guid,Guid>? revisions = null)
    {
        if (purpose is not ("life" or "creation") || (world.IsSpace && purpose != "life"))
            throw new CatalogError("请选择合适的分支用途。跨界空间只支持生活分支。");
        name = Name(name);
        if (db.Branches.Any(b => b.WorldId == world.Id && b.Name == name))
            throw new CatalogError("本世界已有同名分支，请更换名称。");
        var branch = new Branch(Guid.NewGuid(), world.Id, name, purpose, first, origin?.Id, Guid.NewGuid(), 0);
        db.Branches.Add(branch);
        if (purpose != "life")
        {
            PeopleBranches.Initialize(db, world, branch, origin, revisions);
            return branch;
        }

        void Attach(Guid source, Guid? previous = null) =>
            db.LifeEnvironments.Add(new(Guid.NewGuid(), branch.Id, source, previous));

        if (origin != null)
        {
            foreach (var e in db.LifeEnvironments.Where(e => e.BranchId == origin.Id).ToArray())
                Attach(world.IsSpace || origin.WorldId == world.Id ? e.SourceRevisionId : revisionId, e.Id);
        }
        else if (!world.IsSpace) Attach(revisionId);
        else
        {
            if (sources is not { Length: > 0 } || sources.Distinct().Count() != sources.Length)
                throw new CatalogError("请选择互不重复的来源世界。");
            foreach (var source in sources)
            {
                var version = db.WorldRevisions.Find(source);
                if (version == null || db.Worlds.Find(version.WorldId) is not { Archived:false, IsSpace:false }
                    || Latest(db, version.WorldId).Id != source)
                    throw new CatalogError("来源设定已改变或不可用，请刷新后重新选择。");
                Attach(source);
            }
        }
        PeopleBranches.Initialize(db, world, branch, origin, revisions);
        return branch;
    }

    internal static Branch IndependentLife(Store db,World world,Branch origin,string name)
    {
        var mapped=PeopleBranches.CopyFixed(db,origin);
        var branch=AddBranch(db,world,name,"life",false,Latest(db,world.Id).Id,origin:origin,revisions:mapped);
        Update(db,world,world);
        return branch;
    }

    // 正式入口与手动新建分开。调用者可传入现有业务事务，浏览和临时试聊不会进入这里。
    internal static WorldResult EnsureDefault(Store db, string purpose, Guid? worldId = null, Guid? branchId = null)
    {
        if (purpose is not ("creation" or "life")) throw new CatalogError("分支用途无效。");
        var world = worldId.HasValue
            ? db.Worlds.Find(worldId.Value) ?? throw new CatalogError("所选世界已不存在。")
            : db.Worlds.Where(w => !w.Archived && !w.IsSpace).OrderBy(w => w.Created).ThenBy(w => w.Id).FirstOrDefault();
        if (world?.Archived == true) throw new CatalogError("请先恢复已归档的世界。");
        if (branchId.HasValue && (worldId == null || world == null))
            throw new CatalogError("请选择分支所属世界。");
        Guid revision;
        if (world == null)
        {
            world = new(Guid.NewGuid(), Guid.NewGuid(), false, false, false, null, DateTime.UtcNow.Ticks);
            db.Worlds.Add(world);
            revision = Set(db, world.Id, 1, "默认世界", "", "").Id;
        }
        else
        {
            var branches = db.Branches.Where(b => b.WorldId == world.Id && b.Purpose == purpose);
            var existing = branchId.HasValue ? branches.SingleOrDefault(b => b.Id == branchId)
                : branches.SingleOrDefault(b => b.IsDefault);
            if (existing != null) return new(world.Id, existing.Id);
            if (branchId.HasValue || world.IsSpace) throw new CatalogError("请先选择有效的分支和生活环境。");
            revision = Latest(db, world.Id).Id;
            Update(db, world, world);
        }
        string title = purpose == "creation" ? "默认创作" : "默认生活";
        var name = title;
        var names = db.Branches.Where(b => b.WorldId == world.Id).Select(b => b.Name).ToHashSet();
        for (int n = 2; names.Contains(name); n++) name = $"{title} {n}";
        People.Changed(db);
        return new(world.Id, AddBranch(db, world, name, purpose, true, revision).Id);
    }

    public WorldResult Apply(WorldCommand command)
    {
        if (command.OperationId == Guid.Empty) throw new CatalogError("缺少操作标识。");
        string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command)));
        return Writes.Run(profile, db =>
        {
            if (db.WorldOperations.Find(command.OperationId) is { } saved)
            {
                if (saved.Digest != digest) throw new CatalogError("保存内容已变化，请核对后重新操作。");
                return new WorldResult(saved.WorldId, saved.BranchId);
            }
            var result = Execute(db, command);
            People.Changed(db);
            db.WorldOperations.Add(new(command.OperationId, digest, result.WorldId, result.BranchId));
            return result;
        });
    }

    internal static WorldResult Execute(Store db, WorldCommand c)
    {
        World Current()
        {
            if (c.WorldId is not Guid id || db.Worlds.Find(id) is not { } w || w.Revision != c.Revision)
                throw c.Action is "copy" or "clone" ? new CopySourceChanged() : new CatalogError("世界已变化，请刷新后核对。");
            if (w.Archived != (c.Action == "restore")) throw new CatalogError("世界归档状态已变化。");
            return w;
        }

        if ((c.Action=="clone" || (c.Action=="copy" && c.IncludeBranches)) && c.PeopleRevision!=People.Revision(db))
            throw new CopySourceChanged();

        if (c.Action is "create" or "copy")
        {
            var origin = c.Action == "copy" ? Current() : null;
            var source = origin == null ? null : Latest(db, origin.Id);
            var world = new World(Guid.NewGuid(), Guid.NewGuid(), origin?.IsSpace ?? c.IsSpace,
                c.IsMain, false, source?.Id, DateTime.UtcNow.Ticks);
            db.Worlds.Add(world);
            if (origin!=null) Visuals.Copy(db,origin.Id,world.Id,"world","world");
            else if (c.Cover!=null) Visuals.SetPicture(db,c.Cover,world.Id);
            // 普通世界副本先重建仍有环境使用的旧设定，最后建立新名称的当前设定。
            var versions = new Dictionary<Guid, Guid>();
            if (origin is { IsSpace:false } && c.IncludeBranches)
            {
                var currentId = source!.Id;
                var pinned = db.WorldRevisions.Where(r => r.WorldId == origin.Id && r.Id != currentId &&
                    db.LifeEnvironments.Any(e => e.SourceRevisionId == r.Id &&
                        db.Branches.Any(b => b.Id == e.BranchId && b.WorldId == origin.Id)))
                    .OrderBy(r => r.Number).ToArray();
                foreach (var r in pinned)
                    versions.Add(r.Id, Set(db, world.Id, versions.Count+1, r.Name, r.Background, r.Rules).Id);
            }
            var version = Set(db, world.Id, versions.Count+1, c.Name, source?.Background ?? c.Background, source?.Rules ?? c.Rules);
            if (origin != null && c.IncludeBranches)
            {
                versions.Add(source!.Id, version.Id);
                var revisions = PeopleBranches.CopyCards(db, origin.Id, world.Id);
                foreach (var b in db.Branches.Where(b => b.WorldId == origin.Id).ToArray())
                {
                    var mapped = version.Id;
                    if (!origin.IsSpace && b.Purpose=="life")
                        mapped = versions[db.LifeEnvironments.Single(e => e.BranchId==b.Id).SourceRevisionId];
                    AddBranch(db, world, b.Name, b.Purpose, b.IsDefault, mapped, origin:b, revisions:revisions);
                }
            }
            else if (origin == null && world.IsSpace && c.Sources is { Length: > 0 })
                return new(world.Id, AddBranch(db, world, "默认生活", "life", true, version.Id, c.Sources).Id);
            return new(world.Id, null);
        }

        var current = Current();
        var settings = Latest(db, current.Id);
        var branches = db.Branches.Where(b => b.WorldId == current.Id);
        switch (c.Action)
        {
            case "edit":
                if (c.Cover!=null) Visuals.SetPicture(db,c.Cover,current.Id);
                Set(db, current.Id, settings.Number + 1, c.Name, c.Background, c.Rules);
                Update(db, current, current with { IsMain = c.IsMain });
                break;
            case "archive":
            case "restore":
                Archives.WorldChanged(db,current.Id,c.Action=="archive");
                // 任何世界归档后，即使立即恢复也不能重获旧请求的提交资格。
                if(c.Action=="archive")
                    foreach(var life in branches.ToArray())
                        db.Entry(life).Property(b=>b.Revision).CurrentValue=Guid.NewGuid();
                Update(db, current, current with { Archived = c.Action == "archive" });
                break;
            case "branch":
            case "clone":
                var source = c.Action == "clone" ? branches.SingleOrDefault(b => b.Id == c.BranchId)
                    ?? throw new CatalogError("来源分支不属于当前世界。") : null;
                var purpose = source?.Purpose ?? c.Purpose;
                var added = AddBranch(db, current, c.Name, purpose, !branches.Any(b => b.Purpose == purpose),
                    settings.Id, c.Sources, source);
                Update(db, current, current);
                return new(current.Id, added.Id);
            case "default":
                var selected = branches.SingleOrDefault(b => b.Id == c.BranchId)
                    ?? throw new CatalogError("请选择当前世界中的分支。");
                var previous = branches.Single(b => b.Purpose == selected.Purpose && b.IsDefault);
                if (previous.Id != selected.Id)
                {
                    db.Entry(previous).Property(b => b.IsDefault).CurrentValue = false;
                    db.SaveChanges(); // 同一事务内先腾出默认位置，避免部分唯一索引冲突。
                    db.Entry(selected).Property(b => b.IsDefault).CurrentValue = true;
                    Update(db, current, current);
                }
                return new(current.Id, selected.Id);
            default: throw new CatalogError("无法识别世界操作。");
        }
        return new(current.Id, null);
    }
}
