using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

public record CrossPlace(Guid Id,Guid WorldId,Guid Revision,string Title,bool Existing,Guid? Cover);
public record CrossSource(Guid Id,Guid? WorldId,Guid Revision,string Name,int Edition,Guid? Avatar,
    Guid? Environment,bool Existing,string[] Shared);
public record CrossPlan(string Path,Guid? WorldId,Guid? BranchId,string Space,string Branch,CrossPlace[] Places,
    CrossSource[] People,GroupCandidate Me,string Mode,Guid? Home,string[] Shared,int Relations,int Grants,Guid? Cover,string Stamp);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Introduction(string Period,string Understanding,string Stay,string Attitude);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CrossPick(GroupPick Pick,Guid? Environment,Introduction Intro);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CrossOpen(Guid OperationId,Guid Intent,string Path,Guid? WorldId,Guid? BranchId,string Stamp,string Name,
    string Label,string Origin,string Rules,Guid? Cover,string Mode,CrossPick Me,CrossPick[] Members,string Proof="");
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record MemberChat(Guid OperationId,Guid ConversationId,Guid InstanceId,string Stamp,string Label);

public sealed partial class GroupChat
{
    internal const string Limits="共用生活分支时钟，各自按固定环境生活。跨环境只交流文字和知识，同名地点也不能碰面、赴约或交易。";
    public GroupWorld[] Spaces()=>Read(db=>db.Worlds.Where(w=>w.IsSpace && !w.Archived).OrderByDescending(w=>w.Created)
        .ToArray().Select(w=>new GroupWorld(w.Id,Title(db,w.Id).Name,false,db.Branches.Where(b=>b.WorldId==w.Id && b.Purpose=="life")
            .OrderByDescending(b=>b.IsDefault).ThenBy(b=>b.Name).Select(b=>new GroupBranch(b.Id,b.Name)).ToArray())).ToArray());
    static WorldRevision Title(Store db,Guid world)=>db.WorldRevisions.Where(r=>r.WorldId==world).OrderByDescending(r=>r.Number).First();
    static string PlaceTitle(WorldRevision v)=>$"{v.Name} · 设定第 {v.Number} 版";
    static string Residence(Store db,CharacterInstance i)=>i.Participation switch {
        "remote"=>"现实身份 · 远程","independent"=>"独立参与者 · 无本地环境",
        _=>(i.Participation=="local"?"所属世界 · ":"")+PlaceTitle(db.WorldRevisions.Find(db.LifeEnvironments.Find(i.EnvironmentId)!.SourceRevisionId)!)
    };

    public CrossPlan Cross(string path,Guid? world=null,Guid? branch=null)=>Read(db=>Cross(db,path,world,branch));

    // 本机作者选人用。只返回可辨识的版本、环境与会话称呼，无消息、草稿或档案正文。
    static CrossPlan Cross(Store db,string path,Guid? world,Guid? branch)
    {
        World? space=null;
        Branch? life=null;
        CharacterInstance? user=null;
        var places=new List<CrossPlace>();
        var pictures=Visuals.Latest(db).ToArray();
        Guid? Cover(Guid id)=>pictures.FirstOrDefault(v=>v.Kind=="cover" && v.WorldId==id)?.Avatar;
        var people=new List<CrossSource>();
        var shared=new List<(Guid Instance,Guid Room,string Name,long Revision)>();
        CharacterInstance[] instances=[];
        if(path=="new")
        {
            if(world!=null || branch!=null)throw Changed();
        }
        else
        {
            if(path is not ("reuse" or "copy") || world==null || branch==null ||
                db.Worlds.Find(world) is not {IsSpace:true,Archived:false} w ||
                db.Branches.Find(branch) is not {Purpose:"life"} b || b.WorldId!=world)throw Changed();
            space=w;
            life=b;
            foreach(var env in db.LifeEnvironments.Where(e=>e.BranchId==branch).OrderBy(e=>e.Id))
            {
                var v=db.WorldRevisions.Find(env.SourceRevisionId)??throw Changed();
                if(db.Worlds.Find(v.WorldId) is not {IsSpace:false})throw Changed();
                places.Add(new(env.Id,v.WorldId,v.Id,PlaceTitle(v),true,null));
            }
            instances=db.Instances.Where(i=>i.BranchId==branch).OrderBy(i=>i.Id).ToArray();
            if(instances.Any(i=>!LifeContact.Valid(db,w,b,i)))throw Changed();
            user=instances.SingleOrDefault(i=>i.CardRevisionId==null)??throw Changed();
            foreach(var r in db.GroupRooms.Where(r=>r.BranchId==branch && r.UserId==user.Id).OrderBy(r=>r.Id).ToArray())
            {
                var a=Check(db,r.Id);
                foreach(var m in a.Members)shared.Add((m.Id,r.Id,"群聊 · "+a.Version.Label,a.Version.Number));
            }
            foreach(var t in db.ChatThreads.Where(t=>t.BranchId==branch && t.UserId==user.Id && t.Kind=="private" &&
                t.Mode=="demo").OrderBy(t=>t.Id).ToArray())
                foreach(var key in new[]{user.Id,t.ActorId})shared.Add((key,t.Id,"私聊 · "+t.Label,0));
            foreach(var i in instances.Where(i=>i.CardRevisionId!=null && (path=="copy" || i.Control=="agent")))
            {
                if(Archives.Paused(db,i))
                {
                    if(path=="copy")throw new CatalogError("来源分支含已归档人物版本，请先恢复。");
                    continue;
                }
                var r=db.CardRevisions.Find(i.CardRevisionId)!;
                var v=pictures.FirstOrDefault(x=>x.InstanceId==i.Id && x.Kind=="look");
                people.Add(new(i.Id,world,r.Id,i.Alias??r.Name,r.Number,v?.Avatar??v?.Portrait,i.EnvironmentId,true,
                    shared.Where(x=>x.Instance==i.Id).Select(x=>x.Name).ToArray()));
            }
        }
        if(path!="copy")
        {
            var active=db.Worlds.Where(w=>!w.IsSpace && !w.Archived).OrderBy(w=>w.Created).Select(w=>w.Id).ToArray();
            foreach(var id in active.Where(id=>places.All(p=>p.WorldId!=id)))
            {
                var v=Title(db,id);
                places.Add(new(v.Id,id,v.Id,PlaceTitle(v),false,Cover(id)));
            }
            var cards=db.CharacterCards.Where(c=>c.WorldId==null || active.Contains(c.WorldId.Value)).OrderBy(c=>c.Id).ToArray();
            var ids=cards.Select(c=>c.Id).ToArray();
            var latest=db.CardRevisions.Where(r=>ids.Contains(r.CardId) &&
                !db.CardRevisions.Any(n=>n.CardId==r.CardId && n.Number>r.Number)).ToDictionary(r=>r.CardId);
            foreach(var c in cards)
            {
                if(Archives.Own(db,"card",c.Id))continue;
                var r=latest[c.Id];
                var v=pictures.FirstOrDefault(x=>x.CardId==c.Id);
                people.Add(new(c.Id,c.WorldId,r.Id,r.Name,r.Number,v?.Avatar??v?.Portrait,
                    places.FirstOrDefault(p=>p.WorldId==c.WorldId)?.Id,false,[]));
            }
        }
        var own=pictures.FirstOrDefault(v=>v.Kind=="avatar" && v.InstanceId==user?.Id);
        var avatar=own is {Inherit:false}?own.Avatar:pictures.FirstOrDefault(v=>v.Kind=="avatar" && v.InstanceId==null)?.Avatar;
        var name=user?.Alias??(db.Settings.Find("user.profile") is {} row?JsonSerializer.Deserialize<UserProfile>(row.Value)!.Nickname:"我");
        var me=new GroupCandidate(user?.Id,user==null?"identity":"existing",name,0,avatar);
        var relations=db.InitialRelations.Where(r=>r.BranchId==branch).OrderBy(r=>r.Id).ToArray();
        var grants=CharacterProfiles.Active(db).Where(g=>g.BranchId==branch).OrderBy(g=>g.Id).ToArray();
        var cover=world==null?null:Cover(world.Value);
        var stamp=CallPlan.Hash(new {path,revision=People.Revision(db),life,space,places,people,me,instances,cover,relations,grants,
            links=shared.Select(x=>new{x.Instance,x.Room,x.Name,x.Revision})});
        return new(path,world,branch,world==null?"":Title(db,world.Value).Name,life?.Name??"默认生活",places.ToArray(),
            people.ToArray(),me,user?.Participation??"remote",user?.EnvironmentId,shared.Where(x=>x.Instance==user?.Id)
                .Select(x=>x.Name).ToArray(),relations.Length,grants.Length,cover,stamp);
    }

    static bool InvalidField(string? text,int max=80)=>string.IsNullOrWhiteSpace(text) || text.Length>max || text.Any(char.IsControl);
    static GroupIntroduction IntroductionFor(Guid version,Guid member,Introduction? info)
    {
        if(info==null || InvalidField(info.Period) || InvalidField(info.Understanding,200) ||
            InvalidField(info.Stay,500) || InvalidField(info.Attitude,500))
            throw new CatalogError("请逐人填写时期或别名、媒介理解、留下理由和对陌生人的态度。");
        return new(version,member,info.Period.Trim(),info.Understanding.Trim(),info.Stay.Trim(),info.Attitude.Trim());
    }
    static CrossPlan Validate(Store db,CrossOpen c)
    {
        var p=Cross(db,c.Path,c.WorldId,c.BranchId);
        if(c.Stamp!=p.Stamp || c.Intent==Guid.Empty || c.OperationId==Guid.Empty || c.Me?.Pick==null ||
            c.Me.Pick.Source!=p.Me.Source || c.Mode is not ("remote" or "local" or "independent") ||
            (c.Mode=="local")!=(c.Me.Environment!=null) || c.Path=="reuse" && (c.Mode!=p.Mode || c.Me.Environment!=p.Home))
            throw Changed();
        if((c.Path=="reuse"?c.Name!="":InvalidField(c.Name)) || InvalidField(c.Label) ||
            string.IsNullOrWhiteSpace(c.Origin) || c.Origin.Length>2000 || c.Rules is null or {Length:>1000})
            throw new CatalogError("请核对空间或副本名称、群名、缘起和交流约定。");
        if(c.Members is not {Length:>=2} || c.Members.Any(m=>m?.Pick?.Source==null || m.Environment==null) ||
            c.Members.DistinctBy(m=>m.Pick.Source).Count()!=c.Members.Length)
            throw new CatalogError("请选择至少两位不同的人物，并核对各自的环境。");
        foreach(var row in c.Members.Append(c.Me))
        {
            var pick=row.Pick;
            if(InvalidField(pick.Label) || InvalidField(pick.Medium) || string.IsNullOrWhiteSpace(pick.Motive) || pick.Motive.Length>1000)
                throw new CatalogError("请核对群内称呼、媒介和加入动机。");
            IntroductionFor(c.Intent,Guid.Empty,row.Intro);
            if(row.Environment!=null && !p.Places.Any(e=>e.Id==row.Environment))throw Changed();
            if(ReferenceEquals(row,c.Me))
            {
                if(pick.ShowArt && p.Me.Avatar==null)throw Changed();
                continue;
            }
            var source=p.People.SingleOrDefault(x=>x.Id==pick.Source)??throw Changed();
            if(source.Environment!=null && row.Environment!=source.Environment || pick.ShowArt && source.Avatar==null)throw Changed();
        }
        if(c.Cover!=null && c.Cover!=p.Cover && !p.Places.Any(e=>e.Cover==c.Cover && c.Members.Any(m=>m.Environment==e.Id)))
            throw Changed();
        return p;
    }

    static string Confirmation(CrossOpen cmd)=>CallPlan.Hash(cmd with {Proof=""});
    public string PreviewCross(CrossOpen cmd)=>Read(db=>{Validate(db,cmd);return Confirmation(cmd);});
    static string CrossDigest(CrossOpen cmd)=>CallPlan.Hash(cmd with {OperationId=Guid.Empty,Proof=""});
    public GroupResult CrossStatus(CrossOpen cmd)=>Read(db=>Result(Replay(db,cmd.OperationId,"open",CrossDigest(cmd),cmd.Intent)));

    public Guid OpenCross(CrossOpen cmd)=>Writes.Run(profile,db=>{
        if(cmd.Proof!=Confirmation(cmd))throw Changed();
        var digest=CrossDigest(cmd);
        if(Replay(db,cmd.OperationId,"open",digest,cmd.Intent) is {} prior)return prior.Result;
        Guid Remember(Guid id)
        {
            db.GroupOperations.Add(new(cmd.OperationId,"open",digest,id,id));
            return id;
        }
        if(db.GroupRooms.SingleOrDefault(r=>r.Intent==cmd.Intent) is {} known)
        {
            Check(db,known.Id,true);
            return known.Digest==digest?Remember(known.Id):throw Duplicate();
        }
        var plan=Validate(db,cmd);
        var selected=cmd.Members.Append(cmd.Me).Select(x=>x.Environment).ToHashSet();
        var places=plan.Places.Where(p=>p.Existing || selected.Contains(p.Id)).ToArray();
        Guid world,branch;
        if(cmd.Path=="new")
        {
            var result=Worlds.Execute(db,new(cmd.OperationId,"create",Name:cmd.Name,IsSpace:true,Sources:places.Select(e=>e.Revision).ToArray()));
            world=result.WorldId;
            branch=result.BranchId!.Value;
        }
        else
        {
            world=cmd.WorldId!.Value;
            branch=cmd.BranchId!.Value;
            var space=db.Worlds.Find(world)!;
            if(cmd.Path=="copy")branch=Worlds.IndependentLife(db,space,db.Branches.Find(branch)!,cmd.Name).Id;
            else foreach(var e in places.Where(x=>!x.Existing))
            {
                db.LifeEnvironments.Add(new(Guid.NewGuid(),branch,e.Revision,null));
                db.Entry(space).Property(w=>w.Revision).CurrentValue=Guid.NewGuid();
            }
        }
        db.SaveChanges();
        var environments=db.LifeEnvironments.Where(e=>e.BranchId==branch).ToArray();
        Guid? Map(Guid? id)=>id==null?null:environments.Single(e=>e.SourceRevisionId==places.Single(p=>p.Id==id).Revision).Id;
        var user=db.Instances.Single(i=>i.BranchId==branch && i.CardRevisionId==null);
        if(cmd.Path!="reuse")
            db.Entry(user).CurrentValues.SetValues(user with {Participation=cmd.Mode,EnvironmentId=Map(cmd.Me.Environment),
                Revision=Guid.NewGuid(),AuthorizationRevision=Guid.NewGuid()});
        var room=Guid.NewGuid();
        db.ConversationScopes.Add(new(room,branch,0));
        var intros=new List<GroupIntroduction>();
        void Add(Guid instance,CrossPick row,Guid? avatar)
        {
            var key=Guid.NewGuid();
            db.ConversationMembers.Add(new(key,room,branch,instance,row.Pick.Label.Trim()));
            db.GroupSeats.Add(new(key,row.Pick.Medium.Trim(),row.Pick.Motive,row.Pick.ShowArt?avatar:null,1));
            intros.Add(IntroductionFor(room,instance,row.Intro));
        }
        Add(user.Id,cmd.Me,plan.Me.Avatar);
        foreach(var row in cmd.Members)
        {
            var source=plan.People.Single(p=>p.Id==row.Pick.Source);
            Guid instance;
            if(source.Existing)
                instance=cmd.Path=="copy"?db.Instances.Single(i=>i.BranchId==branch && i.SourceInstanceId==source.Id).Id:source.Id;
            else
            {
                // 独立世界版本默认未分类、仅本地，不沿用原服务或披露。
                var card=People.ChangeCard(db,new(cmd.OperationId,People.Revision(db),"version",Id:source.Id,WorldId:world,Name:source.Name));
                db.SaveChanges();
                instance=People.ChangeCard(db,new(cmd.OperationId,People.Revision(db),"place",Id:card,
                    BranchId:branch,EnvironmentId:Map(row.Environment),Name:row.Intro.Period));
                db.SaveChanges();
            }
            Add(instance,row,source.Avatar);
        }
        if(cmd.Path!="reuse" || cmd.Members.Any(m=>!plan.People.Single(p=>p.Id==m.Pick.Source).Existing))People.Changed(db);
        db.SaveChanges();
        db.GroupRooms.Add(new(room,branch,user.Id,cmd.Intent,digest,cmd.Label.Trim(),cmd.Origin,cmd.Rules,cmd.Cover,DateTimeOffset.UtcNow));
        db.GroupInputs.Add(new(room,0,"",0,0,true));
        db.SaveChanges();
        db.GroupIntroductions.AddRange(intros);
        return Remember(room);
    });
}
