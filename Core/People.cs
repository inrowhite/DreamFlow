using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record UserProfile(string Nickname, string Introduction);
public record PersonCommand(Guid OperationId, Guid Revision, string Action, Guid? Id = null, Guid? WorldId = null,
    Guid? BranchId = null, Guid? EnvironmentId = null, string? Name = null, string? Text = null,
    string? Mode = null, Guid? OtherId = null, Guid[]? Selected = null, Guid? RelationId = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Picture? Picture = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Outfit? Outfit = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ProfileInput? Archive = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Guid? FragmentId = null);
public record CardText(Guid Id, Guid CardId, int Number, string Name, string Text, Guid? SourceRevisionId, string Level);
public record CardInfo(Guid Id,Guid? WorldId,Guid? PrototypeId,bool Archived);
public record Roster(Guid Revision, UserProfile Profile, CardInfo[] Cards, CardText[] Revisions,
    CharacterInstance[] Instances, InitialRelation[] Relations, Look[] Looks, ProfileFragment[] Fragments, Disclosure[] Disclosures, Receiver[] Receivers);

public sealed class People(Profile profile)
{
    const string UserKey = "user.profile";
    const string RevisionKey = "people.revision";
    internal static Guid Revision(Store db) => db.Settings.Find(RevisionKey) is { } row ? Guid.Parse(row.Value) : Guid.Empty;
    internal static void Changed(Store db) => Workspace.Write(db, RevisionKey, Guid.NewGuid().ToString());

    // 仅供本机作者管理。个人资料页不加载角色文本。模型请求不能使用此视图。
    public Roster Read(bool identityOnly = false)
    {
        using var db = new Store(profile.Database);
        using var snapshot = db.Database.BeginTransaction();
        var user = db.Settings.Find(UserKey) is { } row
            ? JsonSerializer.Deserialize<UserProfile>(row.Value)! : new UserProfile("我", "");
        var instances = db.Instances.AsNoTracking().Where(i => !identityOnly || i.CardRevisionId == null).ToArray();
        if (identityOnly) return new(Revision(db), user, [], [], instances, [], Visuals.Read(db,true), [], [], []);
        var revisions = db.CardRevisions.AsNoTracking().Where(r =>
            !db.CardRevisions.Any(n => n.CardId == r.CardId && n.Number > r.Number)
            || db.Instances.Any(i => i.CardRevisionId == r.Id))
            .OrderByDescending(r => r.Number)
            .Select(r => new CardText(r.Id, r.CardId, r.Number, r.Name,
                db.ProfileFragments.Where(f => f.RevisionId == r.Id && f.Position == 0)
                    .Select(f => f.Text).FirstOrDefault() ?? "", r.SourceRevisionId,r.Level)).ToArray();
        var keys=revisions.Select(r=>r.Id).ToArray();
        var fragments=db.ProfileFragments.AsNoTracking().Where(f=>keys.Contains(f.RevisionId)).OrderBy(f=>f.Position).ToArray();
        var receivers=db.Providers.AsNoTracking().AsEnumerable()
            .Select(p=>new Receiver(p.Id,p.Revision,ModelCatalog.Decode(p).Name)).ToArray();
        var cards=db.CharacterCards.AsNoTracking().ToArray()
            .Select(c=>new CardInfo(c.Id,c.WorldId,c.PrototypeId,Archives.Own(db,"card",c.Id))).ToArray();
        return new(Revision(db), user, cards, revisions,
            instances, db.InitialRelations.AsNoTracking().ToArray(), Visuals.Read(db,false),fragments,
            CharacterProfiles.Active(db).ToArray(),receivers);
    }

    public Guid Apply(PersonCommand command)
    {
        if (command.OperationId == Guid.Empty) throw new CatalogError("缺少操作标识。");
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command)));
        return Writes.Run(profile, db =>
        {
            if (db.PersonOperations.Find(command.OperationId) is { } prior)
            {
                if (prior.Digest != digest) throw new CatalogError("上次操作已提交，请刷新后核对。");
                return prior.ResultId;
            }
            if (command.Revision != Revision(db)) throw new CatalogError("资料已变化，请保留输入并刷新后核对。");
            var id = Execute(db, command);
            Changed(db);
            db.PersonOperations.Add(new(command.OperationId, digest, id));
            return id;
        });
    }

    static T Require<T>(T? value) where T:class => value ?? throw new CatalogError("资料不存在或已失效。");
    static World Active(Store db, Guid? id) =>
        id is Guid key && db.Worlds.Find(key) is { Archived:false } w ? w : throw new CatalogError("请选择未归档的世界。");
    static string Name(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 80 && !name.Any(char.IsControl)
            ? name.Trim() : throw new CatalogError("名称须为 1 至 80 字。");
    static string Text(string? text) => text?.Length > 6000 ? throw new CatalogError("资料请控制在 6000 字以内。") : text ?? "";
    static string? Alias(string? value) => string.IsNullOrWhiteSpace(value) ? null : Name(value);

    static Guid WriteRevision(Store db, Guid cardId, PersonCommand cmd, CardRevision? source, int number)
    {
        var hasIdea=cmd.Outfit?.Portrait!=null || cmd.Outfit?.Avatar!=null || !string.IsNullOrWhiteSpace(cmd.Text)
            || cmd.Archive?.Fragments?.Any(f=>!string.IsNullOrWhiteSpace(f?.Text))==true;
        var name=cmd.Action=="prototype" && string.IsNullOrWhiteSpace(cmd.Name) && hasIdea?"未命名角色":Name(cmd.Name);
        var revision = new CardRevision(Guid.NewGuid(),cardId,number,name,source?.Id)
            {Level=cmd.Archive?.Level??source?.Level??"normal"};
        db.CardRevisions.Add(revision);
        CharacterProfiles.Save(db,revision,cmd,source);
        return cardId;
    }

    internal static Guid ChangeCard(Store db, PersonCommand cmd)
    {
        if (cmd.Action == "prototype")
        {
            var prototype = new CharacterCard(Guid.NewGuid(), null, null);
            db.CharacterCards.Add(prototype);
            if (cmd.Outfit!=null) Visuals.Dress(db,prototype.Id,null,null,cmd);
            return WriteRevision(db, prototype.Id, cmd, null, 1);
        }

        var card = Require(db.CharacterCards.Find(cmd.Id));
        Archives.RequireCard(db,card.Id);
        if (card.WorldId.HasValue) Active(db, card.WorldId);
        var latest = db.CardRevisions.Where(r => r.CardId == card.Id).OrderByDescending(r => r.Number).First();
        if (cmd.Action == "edit")
            return WriteRevision(db, card.Id, cmd, latest, latest.Number + 1);
        if (cmd.Action == "version")
        {
            var world = Active(db, cmd.WorldId);
            var independent = new CharacterCard(Guid.NewGuid(), world.Id, card.PrototypeId ?? card.Id);
            db.CharacterCards.Add(independent);
            Visuals.Copy(db,card.Id,independent.Id,"card","card");
            return WriteRevision(db, independent.Id, cmd, latest, 1);
        }
        if (card.WorldId == null) throw new CatalogError("请先建立世界版本。");
        if (cmd.Action == "apply")
        {
            if (cmd.OtherId != latest.Id || cmd.Selected is not { Length: > 0 } ids ||
                ids.Distinct().Count() != ids.Length) throw new CatalogError("请重新预览并选择需要更新的实例。");
            foreach (var id in ids)
            {
                var item = Require(db.Instances.Find(id));
                if (item.CardRevisionId == null || item.CardRevisionId == latest.Id ||
                    Require(db.CardRevisions.Find(item.CardRevisionId)).CardId != card.Id ||
                    Require(db.Branches.Find(item.BranchId)).WorldId != card.WorldId)
                    throw new CatalogError("实例与待应用的世界版本不匹配。");
                db.Entry(item).CurrentValues.SetValues(item with { CardRevisionId=latest.Id,
                    Revision=Guid.NewGuid(), AuthorizationRevision=Guid.NewGuid() });
            }
            return card.Id;
        }

        var branch = Require(db.Branches.Find(cmd.BranchId));
        if (branch.WorldId != card.WorldId) throw new CatalogError("分支与人物必须属于同一世界。");
        if (branch.Purpose == "life") CheckEnvironment(db, branch, cmd.EnvironmentId);
        else if (cmd.EnvironmentId != null) throw new CatalogError("创作分支不关联生活环境。");
        var instance = new CharacterInstance(Guid.NewGuid(), branch.Id, latest.Id, cmd.EnvironmentId,
            null, Alias(cmd.Name), Text(cmd.Text), null, Guid.NewGuid(), Guid.NewGuid(), "agent")
            { WorldId=branch.WorldId, Purpose=branch.Purpose };
        db.Instances.Add(instance);
        Visuals.Copy(db,card.Id,instance.Id,"card","instance");
        return instance.Id;
    }

    static void CheckEnvironment(Store db, Branch branch, Guid? environment)
    {
        if (!environment.HasValue || db.LifeEnvironments.Find(environment)?.BranchId != branch.Id)
            throw new CatalogError("请选择当前分支内的生活环境。");
    }

    static Guid Execute(Store db, PersonCommand cmd)
    {
        switch (cmd.Action)
        {
            case "prototype": case "version": case "edit": case "place": case "apply":
                return ChangeCard(db, cmd);
            case "look" when cmd.BranchId==null:
                var card=Require(db.CharacterCards.Find(cmd.Id));
                Archives.RequireCard(db,card.Id);
                if (card.WorldId.HasValue) Active(db,card.WorldId);
                Visuals.Dress(db,card.Id,null,card.PrototypeId,cmd);
                return card.Id;
            case "profile":
                if (cmd.Picture!=null) Visuals.SetPicture(db,cmd.Picture);
                var previousProfile=db.Settings.Find(UserKey) is {} saved
                    ? JsonSerializer.Deserialize<UserProfile>(saved.Value)! : new UserProfile("我","");
                var updatedProfile=new UserProfile(Name(cmd.Name),Text(cmd.Text));
                Workspace.Write(db, UserKey, JsonSerializer.Serialize(updatedProfile));
                foreach (var user in db.Instances.Where(i => i.CardRevisionId == null && (i.Alias == null || i.Notes == null)).ToArray())
                {
                    var changed=user.Alias==null && previousProfile.Nickname!=updatedProfile.Nickname ||
                        user.Notes==null && previousProfile.Introduction!=updatedProfile.Introduction;
                    db.Entry(user).CurrentValues.SetValues(user with { Revision=Guid.NewGuid(),
                        AuthorizationRevision=changed?Guid.NewGuid():user.AuthorizationRevision });
                }
                return cmd.OperationId;
            case "disclose": case "look": case "identity": case "instance": case "relation": case "editRelation":
                break;
            default: throw new CatalogError("无法识别人物操作。");
        }
        var current = Require(db.Instances.Find(cmd.Id));
        var branch = Require(db.Branches.Find(current.BranchId));
        var world = Active(db, branch.WorldId);
        if (cmd.BranchId != branch.Id) throw new CatalogError("实例与所选分支不匹配。");
        if(Archives.Paused(db,current) || cmd.OtherId is Guid viewer && db.Instances.Find(viewer) is {} receiver && Archives.Paused(db,receiver))
            throw new CatalogError("关联人物版本已归档，请先恢复。");
        var next = current with { Revision=Guid.NewGuid() };
        if (cmd.Action=="disclose")
        {
            CharacterProfiles.Tell(db,current,cmd);
            next=next with {AuthorizationRevision=Guid.NewGuid()};
        }
        else if (cmd.Action=="look")
        {
            if (current.CardRevisionId==null) throw new CatalogError("用户头像请在个人资料设置。");
            Visuals.Dress(db,null,current.Id,Require(db.CardRevisions.Find(current.CardRevisionId)).CardId,cmd);
        }
        else if (cmd.Action == "identity")
        {
            if (current.CardRevisionId != null || branch.Purpose != "life" ||
                cmd.Mode is not ("local" or "remote" or "independent") || (!world.IsSpace && cmd.Mode != "local"))
                throw new CatalogError("参与方式与分支不匹配。");
            if (cmd.Mode == "local") CheckEnvironment(db, branch, cmd.EnvironmentId);
            else if (cmd.EnvironmentId != null) throw new CatalogError("远程或独立参与者不能绑定生活环境。");
            if (cmd.Picture!=null) Visuals.SetPicture(db,cmd.Picture,user:current.Id);
            next = next with { Alias=cmd.Name == null ? null : Name(cmd.Name),
                Notes=cmd.Text == null ? null : Text(cmd.Text), Participation=cmd.Mode,
                EnvironmentId=cmd.EnvironmentId };
            if(next.Alias!=current.Alias || next.Notes!=current.Notes ||
                next.Participation!=current.Participation || next.EnvironmentId!=current.EnvironmentId)
                next=next with {AuthorizationRevision=Guid.NewGuid()};
        }
        else if (cmd.Action == "instance")
        {
            if (current.CardRevisionId == null) throw new CatalogError("请在个人资料中修改本人身份。");
            next = next with { Alias=Alias(cmd.Name), Notes=Text(cmd.Text) };
        }
        else
        {
            var other = Require(db.Instances.Find(cmd.OtherId));
            if (other.Id == current.Id || other.BranchId != current.BranchId ||
                cmd.Mode is not ("fact" or "attitude") || string.IsNullOrWhiteSpace(cmd.Text))
                throw new CatalogError("请填写关系，并选择同一分支中的另一位人物。");
            var description = Text(cmd.Text.Trim());
            if (cmd.Action == "editRelation")
            {
                var link = Require(db.InitialRelations.Find(cmd.RelationId));
                if (link.FromId != current.Id || link.ToId != other.Id || link.Kind != cmd.Mode)
                    throw new CatalogError("关系来源已变化。");
                db.Entry(link).Property(r => r.Description).CurrentValue = description;
            }
            else db.InitialRelations.Add(new(Guid.NewGuid(),branch.Id,current.Id,other.Id,cmd.Mode,description,null));
            db.Entry(other).Property(i => i.Revision).CurrentValue = Guid.NewGuid();
        }
        db.Entry(current).CurrentValues.SetValues(next);
        return current.Id;
    }
}
