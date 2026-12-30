using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

// 只有本机作者的选人页能看见来源名。Source 指向实例，缺少实例时指向待放置的卡。
public record GroupBranch(Guid Id,string Name);
public record GroupWorld(Guid Id,string Name,bool Archived,GroupBranch[] Branches);
public record GroupCandidate(Guid? Source,string Kind,string Name,int Edition,Guid? Avatar,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Residence=null);
public record GroupPlan(Guid WorldId,Guid? BranchId,string World,string Branch,string Environment,Guid? Cover,
    GroupCandidate Me,GroupCandidate[] Candidates,string Stamp);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupPick(Guid? Source,string Label,string Medium,string Motive,bool ShowArt);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record OpenGroup(Guid OperationId,Guid Intent,Guid WorldId,Guid? BranchId,string Stamp,string Label,
    string Origin,string Rules,Guid? Cover,GroupPick Me,GroupPick[] Members);
public record GroupResult(string State,Guid? Id=null);

public sealed partial class GroupChat(Profile profile,ModelCallExecutor? simulation=null,Func<Task>? notify=null,ModelCallExecutor? online=null)
{
    static CatalogError Changed()=>new("世界、分支身份或成员已变化，请重新核对来源和称呼。");
    static CatalogError Duplicate()=>new("操作与已保存的内容不同，请核对原操作。");
    T Read<T>(Func<Store,T> read)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        return read(db);
    }

    public GroupWorld[] Sources()=>Read(db=>{
        var branches=db.Branches.Where(b=>b.Purpose=="life").OrderByDescending(b=>b.IsDefault)
            .ThenBy(b=>b.Name).Select(b=>new {b.WorldId,b.Id,b.Name}).ToLookup(b=>b.WorldId);
        return db.Worlds.Where(w=>!w.IsSpace).OrderByDescending(w=>w.Created).Select(w=>new {
            w.Id,w.Archived,Name=db.WorldRevisions.Where(r=>r.WorldId==w.Id).OrderByDescending(r=>r.Number).First().Name
        }).AsEnumerable().Select(w=>new GroupWorld(w.Id,w.Name,w.Archived,
            branches[w.Id].Select(b=>new GroupBranch(b.Id,b.Name)).ToArray())).ToArray();
    });

    public GroupPlan Plan(Guid world,Guid? branch)=>Read(db=>Plan(db,world,branch));
    internal static GroupPlan Plan(Store db,Guid world,Guid? branch)
    {
        if(db.Worlds.Find(world) is not {Archived:false,IsSpace:false} w)throw Changed();
        var latest=db.WorldRevisions.Where(r=>r.WorldId==world).OrderByDescending(r=>r.Number).First();
        var environment=latest;
        Branch? life=null;
        CharacterInstance? user=null;
        if(branch.HasValue)
        {
            life=db.Branches.Find(branch.Value);
            if(life?.WorldId!=world || life.Purpose!="life")throw Changed();
            var env=db.LifeEnvironments.SingleOrDefault(e=>e.BranchId==life.Id)??throw Changed();
            environment=db.WorldRevisions.Find(env.SourceRevisionId)??throw Changed();
            user=db.Instances.SingleOrDefault(i=>i.BranchId==life.Id && i.CardRevisionId==null);
            if(environment.WorldId!=world || user is not {Control:"user",Participation:"local"} || user.EnvironmentId!=env.Id)
                throw new CatalogError("请在世界页选择有本地身份的生活分支，或另建生活分支。");
        }
        else if(db.Branches.Any(b=>b.WorldId==world && b.Purpose=="life"))throw Changed();

        var pictures=db.Visuals.Where(v=>v.Kind=="avatar" || v.WorldId==world ||
            v.Kind=="look" && (v.CardId!=null || db.Instances.Any(i=>i.Id==v.InstanceId && i.BranchId==branch)))
            .OrderByDescending(v=>v.Number).ToArray();
        var own=user==null?null:pictures.FirstOrDefault(v=>v.InstanceId==user.Id && v.Kind=="avatar");
        var avatar=own is {Inherit:false}?own.Avatar:pictures.FirstOrDefault(v=>v.Kind=="avatar" && v.InstanceId==null)?.Avatar;
        var nickname=user?.Alias??(db.Settings.Find("user.profile") is {} row?
            JsonSerializer.Deserialize<UserProfile>(row.Value)!.Nickname:"我");
        var me=new GroupCandidate(user?.Id,user==null?"identity":"existing",nickname,0,avatar);
        var cover=pictures.FirstOrDefault(v=>v.WorldId==world && v.Kind=="cover")?.Avatar;
        var instances=db.Instances.Where(i=>i.BranchId==branch && i.CardRevisionId!=null).OrderBy(i=>i.Id).ToArray();
        var cards=db.CharacterCards.Where(c=>c.WorldId==world || c.WorldId==null &&
            !db.CharacterCards.Any(v=>v.WorldId==world && v.PrototypeId==c.Id)).OrderBy(c=>c.Id).ToArray();
        var keys=cards.Select(c=>c.Id).ToArray();
        var revisions=db.CardRevisions.Where(r=>keys.Contains(r.CardId)).OrderByDescending(r=>r.Number).ToArray();
        var candidates=new List<GroupCandidate>();
        foreach(var card in cards)
        {
            if(Archives.Own(db,"card",card.Id))continue;
            var versions=revisions.Where(r=>r.CardId==card.Id).ToArray();
            var placed=instances.Where(i=>versions.Any(r=>r.Id==i.CardRevisionId)).ToArray();
            if(placed.Length==0)
            {
                var picture=pictures.FirstOrDefault(v=>v.CardId==card.Id);
                candidates.Add(new(card.Id,card.WorldId==null?"prototype":"place",versions[0].Name,
                    versions[0].Number,picture?.Avatar??picture?.Portrait));
            }
            foreach(var i in placed.Where(i=>i.Control=="agent" && i.EnvironmentId==user!.EnvironmentId))
            {
                var revision=versions.Single(r=>r.Id==i.CardRevisionId);
                var picture=pictures.FirstOrDefault(v=>v.InstanceId==i.Id && v.Kind=="look");
                candidates.Add(new(i.Id,"existing",i.Alias??revision.Name,revision.Number,picture?.Avatar??picture?.Portrait));
            }
        }
        var stamp=CallPlan.Hash(new {world,w.Revision,life,environment.Id,people=People.Revision(db),me,cover,candidates,
            user=user?.Revision,auth=user?.AuthorizationRevision,
            sources=instances.Select(i=>new{i.Id,i.Revision,i.AuthorizationRevision,i.Control,i.CardRevisionId,i.EnvironmentId})});
        return new(world,branch,latest.Name,life?.Name??"首个生活分支",
            $"{environment.Name} · 设定第 {environment.Number} 版",cover,me,candidates.ToArray(),stamp);
    }

    static GroupOperation? Replay(Store db,Guid op,string kind,string digest,Guid? intent=null)
    {
        PermanentDelete.GuardGroup(db,op,intent);
        if(op==Guid.Empty || EditedOperation(db,op) || db.GroupRounds.Find(op)!=null || db.GroupRevisions.Any(v=>v.Id==op && v.Number>0))throw Duplicate();
        var prior=db.GroupOperations.Find(op);
        if(prior!=null && (prior.Kind!=kind || prior.Digest!=digest))throw Duplicate();
        if(prior!=null)Check(db,prior.ConversationId);
        return prior;
    }
    static string Digest(OpenGroup cmd)=>CallPlan.Hash(cmd with {OperationId=Guid.Empty});
    public GroupResult OpenStatus(OpenGroup cmd)=>Read(db=>Result(Replay(db,cmd.OperationId,"open",Digest(cmd),cmd.Intent)));
    static GroupResult Result(GroupOperation? receipt)=>receipt==null?new("unknown"):new("committed",receipt.Result);

    public Guid Open(OpenGroup cmd)=>Writes.Run(profile,db=>Open(db,cmd));
    internal static Guid Open(Store db,OpenGroup cmd)
    {
        var digest=Digest(cmd);
        if(Replay(db,cmd.OperationId,"open",digest,cmd.Intent) is {} prior)return prior.Result;
        Guid Remember(Guid id)
        {
            db.GroupOperations.Add(new(cmd.OperationId,"open",digest,id,id));
            return id;
        }
        if(cmd.Intent==Guid.Empty)throw Duplicate();
        if(db.GroupRooms.SingleOrDefault(r=>r.Intent==cmd.Intent) is {} known)
        {
            Check(db,known.Id,true);
            return known.Digest==digest?Remember(known.Id):throw Duplicate();
        }

        var plan=Plan(db,cmd.WorldId,cmd.BranchId);
        if(plan.Stamp!=cmd.Stamp || cmd.Me==null || plan.Me.Source!=cmd.Me.Source ||
            cmd.Cover!=null && cmd.Cover!=plan.Cover)throw Changed();
        if(cmd.Members is not {Length:>=2} || cmd.Members.Any(m=>m==null || m.Source==null) ||
            cmd.Members.Select(m=>m.Source).Distinct().Count()!=cmd.Members.Length)
            throw new CatalogError("请选择至少两个不同的人物实例。");
        static bool Invalid(string? text,int limit)=>string.IsNullOrWhiteSpace(text) || text.Length>limit || text.Any(char.IsControl);
        if(Invalid(cmd.Label,80) || string.IsNullOrWhiteSpace(cmd.Origin) || cmd.Origin.Length>2000 || cmd.Rules is null or {Length:>1000})
            throw new CatalogError("请核对群名、缘起与交流限制。");
        foreach(var pick in cmd.Members.Append(cmd.Me))
            if(Invalid(pick.Label,80) || Invalid(pick.Medium,80) || string.IsNullOrWhiteSpace(pick.Motive) || pick.Motive.Length>1000)
                throw new CatalogError("请逐人核对称呼、媒介与加入动机。");

        var branch=Worlds.EnsureDefault(db,"life",cmd.WorldId,cmd.BranchId).BranchId!.Value;
        db.SaveChanges();
        var user=db.Instances.Single(i=>i.BranchId==branch && i.CardRevisionId==null);
        var id=Guid.NewGuid();
        db.ConversationScopes.Add(new(id,branch,0));
        void Add(Guid instance,GroupPick pick,GroupCandidate source)
        {
            var member=Guid.NewGuid();
            db.ConversationMembers.Add(new(member,id,branch,instance,pick.Label.Trim()));
            db.GroupSeats.Add(new(member,pick.Medium.Trim(),pick.Motive,pick.ShowArt?source.Avatar:null,1));
        }
        Add(user.Id,cmd.Me,plan.Me);
        foreach(var pick in cmd.Members)
        {
            var source=plan.Candidates.SingleOrDefault(c=>c.Source==pick.Source)??throw Changed();
            var key=Place(db,source,cmd.OperationId,cmd.WorldId,branch,user.EnvironmentId);
            Add(key,pick,source);
        }
        // 先刷入所有成员，再由触发器封闭成员集。任何错误均回滚本次补建。
        db.SaveChanges();
        db.GroupRooms.Add(new(id,branch,user.Id,cmd.Intent,digest,cmd.Label.Trim(),cmd.Origin,cmd.Rules,cmd.Cover,DateTimeOffset.UtcNow));
        db.GroupInputs.Add(new(id,0,"",0,0,true));
        return Remember(id);
    }

    static Guid Place(Store db,GroupCandidate source,Guid operation,Guid world,Guid branch,Guid? environment)
    {
        var key=source.Source!.Value;
        if(source.Kind!="existing")
        {
            if(source.Kind=="prototype")
            {
                key=People.ChangeCard(db,new(operation,People.Revision(db),"version",Id:key,
                    WorldId:world,Name:source.Name));
                db.SaveChanges();
            }
            key=People.ChangeCard(db,new(operation,People.Revision(db),"place",Id:key,
                BranchId:branch,EnvironmentId:environment));
            People.Changed(db);
            db.SaveChanges();
        }
        return key;
    }
}
