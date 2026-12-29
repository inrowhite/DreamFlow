using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupChoice(Guid Source,string Label,string Medium,string Motive,bool ShowArt,bool Solo,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Introduction? Intro=null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupChange(Guid OperationId,Guid ConversationId,string Stamp,string Label,string Origin,string Rules,
    Guid? Cover,string Model,GroupChoice[] Members,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Target? DefaultTarget=null);
public record GroupRoutes(ChatModel[] Models,Target Effective,string Source,string Service,string? Problem,string[] Excluded,bool Off);
public record GroupOptions(GroupChange Form,GroupPlan Plan,long Next,string Effective,GroupRoutes Routes);

public sealed partial class GroupChat
{
    sealed record Route(string Title,Guid[] Speakers,string Key,GroupRoutes View,Target? Room,string Address,ModelSpec? Model);
    static string RoomKey(Guid version)=>$"group.target.{version:N}";

    static Route Selection(Store db,Access a,Target? once=null)
    {
        ChatSetting? Preference(string key)=>db.Settings.Find(key) is {} row?JsonSerializer.Deserialize<ChatSetting>(row.Value):null;
        var book=Agents.Load(db);
        var agent=book.Items.Single(x=>x.Id=="actor");
        var world=Preference($"chat.world.{a.World.Id:N}");
        var configured=Preference(RoomKey(a.Version.Id))?.Target;
        var room=a.Version.Model=="demo"?Agents.Demo:configured;
        var (source,target)=new (string,Target?)[]{
            ("本次指定",once),("会话指定",room),("继承世界演员",world?.Target),
            ("继承群聊演员",agent.DefaultTarget),("继承全局",book.DefaultTarget),("系统默认",Agents.Demo)
        }.First(p=>p.Item2!=null);
        var receiver=db.Providers.Find(target!.Provider);
        var service=receiver==null?null:ModelCatalog.Decode(receiver);
        var model=target==Agents.Demo?Billing.Sample:service?.Models.SingleOrDefault(m=>m.ModelId==target.Model);
        var models=db.Providers.AsNoTracking().AsEnumerable().SelectMany(row=>{
            var spec=ModelCatalog.Decode(row);
            return spec.Models.Select(m=>new ChatModel(new(row.Id,m.ModelId),spec.Name));
        }).ToArray();
        var candidates=a.Instances.Where(i=>i.Id!=a.Room.UserId).Select(i=>new {
            i.Id,i.Control,a.Entries.Single(e=>e.InstanceId==i.Id).Solo,Model=Preference($"chat.actor.{i.Id:N}")
        }).ToArray();
        // 实例专属演员与私人判断均不能由共享演员代答，即使目标字符串碰巧相同。
        var speakers=candidates.Where(i=>i.Control=="agent" && !i.Solo && i.Model?.Target==null).Select(i=>i.Id).ToArray();
        var excluded=candidates.Where(c=>!speakers.Contains(c.Id)).Select(c=>{
            var who=a.Members.Single(m=>m.Id==c.Id);
            var name=who.Label+(who.Period==null?"":" · "+who.Period);
            if(c.Model?.Target is {} custom)
                return $"{name} · 实例指定 {models.FirstOrDefault(m=>m.Target==custom)?.Service??(custom==Agents.Demo?"本地模拟":"不可用服务")} / {custom.Model}，只旁听";
            return name+(c.Solo?" · 需要独立判断，只旁听":" · 非自动控制，只旁听");
        }).ToArray();
        bool off=a.Version.Model=="off";
        string? problem=off?"本群已关闭回应":speakers.Length==0?"暂无可发言人物":
            model==null?"指定服务或模型已失效，请重新选择":target!=Agents.Demo && receiver?.Credential==null?"请先配置本机密钥":
            model.Pricing=="unknown"?"价格未知，请先配置价格":null;
        var name=target==Agents.Demo?"本地模拟":service?.Name??"服务不可用";
        var title=off?"本群已关闭回应":source+" · "+name+(target==Agents.Demo?"":" / "+target.Model)+
            (excluded.Length==0?"":" · 部分成员只旁听")+(problem==null?"":" · "+problem);
        return new(title,speakers,CallPlan.Hash(new {target,world,room,book.Revision,candidates,provider=receiver?.Revision}),
            new(models,target,source,name,problem,excluded,off),configured,service?.Address??"本机内存",model);
    }

    // 仅在本机作者打开设置时提供动机和图鉴候选。参与者、历史和模型使用独立投影。
    static GroupOptions Options(Store db,Access a)
    {
        GroupPlan plan;
        if(a.World.IsSpace)
        {
            var p=Cross(db,"reuse",a.World.Id,a.Branch.Id);
            plan=new(a.World.Id,a.Branch.Id,p.Space,p.Branch,Limits,p.Cover,p.Me,
                p.People.Where(s=>s.Existing).Select(s=>new GroupCandidate(s.Id,"existing",
                    s.Name,s.Edition,s.Avatar,p.Places.Single(x=>x.Id==s.Environment).Title)).ToArray(),p.Stamp);
        }
        else plan=Plan(db,a.World.Id,a.Branch.Id);
        var v=a.Version;
        var route=Selection(db,a);
        var stamp=CallPlan.Hash(new {a.Stamp,plan=plan.Stamp,route.Key});
        var choices=a.Members.Select(m=>{
            var e=a.Entries.Single(s=>s.InstanceId==m.Id);
            var info=a.World.IsSpace?db.GroupIntroductions.Find(v.Id,m.Id):null;
            return new GroupChoice(m.Id,m.Label,m.Medium,e.Motive,m.Avatar!=null,e.Solo,
                info==null?null:new(info.Period,info.Understanding,info.Stay,info.Attitude));
        }).ToArray();
        return new(new(Guid.Empty,a.Room.Id,stamp,v.Label,v.Origin,v.Rules,v.Cover,route.Room==null?v.Model:"online",choices,route.Room),
            plan,a.Last+1,route.Title,route.View);
    }

    public GroupOptions Options(Guid id)=>Read(db=>Options(db,Check(db,id,true)));

    static GroupResult Lookup(Store db,GroupChange cmd)
    {
        if(cmd.OperationId==Guid.Empty || EditedOperation(db,cmd.OperationId) || db.GroupOperations.Find(cmd.OperationId)!=null ||
            db.GroupRounds.Find(cmd.OperationId)!=null)throw Duplicate();
        if(db.GroupRevisions.Find(cmd.OperationId) is not {} v)return new("unknown");
        if(v.ConversationId!=cmd.ConversationId || v.Number==0 || v.Digest!=CallPlan.Hash(cmd))throw Duplicate();
        return new("committed",v.Id);
    }

    public GroupResult ChangeStatus(GroupChange cmd)=>Read(db=>{
        Check(db,cmd.ConversationId);
        return Lookup(db,cmd);
    });

    public GroupResult Change(GroupChange cmd)=>Writes.Run(profile,db=>{
        var a=Check(db,cmd.ConversationId,true);
        var prior=Lookup(db,cmd);
        if(prior.Id!=null)return prior;
        var options=Options(db,a);
        var plan=options.Plan;
        if(cmd.Stamp!=options.Form.Stamp || cmd.Model is not ("inherit" or "demo" or "off" or "online") ||
            (cmd.Model=="online" ? cmd.DefaultTarget==null || !options.Routes.Models.Any(m=>m.Target==cmd.DefaultTarget)
                : cmd.DefaultTarget!=null) ||
            cmd.Cover!=null && cmd.Cover!=plan.Cover && cmd.Cover!=a.Version.Cover)throw Changed();
        static bool Bad(string? s)=>string.IsNullOrWhiteSpace(s) || s.Length>80 || s.Any(char.IsControl);
        if(Bad(cmd.Label) || string.IsNullOrWhiteSpace(cmd.Origin) || cmd.Origin.Length>2000 || cmd.Rules is null or {Length:>1000})
            throw new CatalogError("请核对群名、缘起和交流限制。");
        if(cmd.Members is not {Length:>=3} || cmd.Members.Any(x=>x==null) ||
            !cmd.Members.Any(m=>m.Source==a.Room.UserId && !m.Solo) ||
            cmd.Members.DistinctBy(x=>x.Source).Count()!=cmd.Members.Length)
            throw new CatalogError("请保留我和至少两位不同的人物。");
        var number=a.Version.Number+1;
        var entries=new List<GroupEntry>();
        foreach(var pick in cmd.Members)
        {
            if(Bad(pick.Label) || Bad(pick.Medium) || string.IsNullOrWhiteSpace(pick.Motive) || pick.Motive.Length>1000)
                throw new CatalogError("请核对每个人的称呼、媒介和加入动机。");
            var old=a.Entries.SingleOrDefault(e=>e.InstanceId==pick.Source);
            var candidate=pick.Source==a.Room.UserId?plan.Me:plan.Candidates.SingleOrDefault(c=>c.Source==pick.Source);
            if(old==null && candidate==null)throw Changed();
            var id=old?.InstanceId??Place(db,candidate!,cmd.OperationId,a.World.Id,a.Branch.Id,a.Instances.Single(i=>i.Id==a.Room.UserId).EnvironmentId);
            var avatar=pick.ShowArt?(candidate?.Avatar??old?.Avatar):null;
            if(pick.ShowArt && avatar==null)throw Changed();
            entries.Add(new(cmd.OperationId,id,old?.Joined??options.Next,old?.Since??number,pick.Label.Trim(),
                pick.Medium.Trim(),pick.Motive,avatar,pick.Solo));
        }
        // 延迟外键保证成员和修订必须一起提交。修订插入后本版立即封闭。
        foreach(var e in entries)
            db.Database.ExecuteSqlInterpolated($"INSERT INTO GroupEntries VALUES({e.RevisionId},{e.InstanceId},{e.Joined},{e.Since},{e.Label},{e.Medium},{e.Motive},{e.Avatar},{e.Solo})");
        db.GroupRevisions.Add(new(cmd.OperationId,a.Room.Id,number,a.Last,CallPlan.Hash(cmd),cmd.Label.Trim(),
            cmd.Origin,cmd.Rules,cmd.Cover,cmd.Model=="online"?"inherit":cmd.Model,DateTimeOffset.UtcNow));
        // 第 18 版成员快照保持不可变。每个在线会话指定只属于这个新版本。
        if(cmd.DefaultTarget!=null)Workspace.Write(db,RoomKey(cmd.OperationId),
            JsonSerializer.Serialize(new ChatSetting(cmd.OperationId,cmd.DefaultTarget)));
        if(a.World.IsSpace)
        {
            db.SaveChanges();
            foreach(var pick in cmd.Members)
                db.GroupIntroductions.Add(IntroductionFor(cmd.OperationId,pick.Source,pick.Intro));
        }
        Invalidate(db,a.Room.Id,"stale");
        return new GroupResult("committed",cmd.OperationId);
    });

    // 历史知情取当时生效的成员版。当前读取另取最近一次加入的区间。
    internal bool Heard(Guid id,Guid member,long sequence)=>Read(db=>{
        var a=Check(db,id);
        if(sequence<1 || sequence>a.Last)return false;
        var revision=db.GroupRevisions.Where(v=>v.ConversationId==id && v.Boundary<sequence)
            .OrderByDescending(v=>v.Number).First();
        return db.GroupEntries.Find(revision.Id,member)!=null;
    });

    internal GroupMessage[] Readable(Guid id,Guid member)=>Read(db=>{
        var a=Check(db,id);
        var entry=a.Entries.SingleOrDefault(e=>e.InstanceId==member)??throw Changed();
        return Lines(db,a,joined:entry.Joined).Take(100).ToArray();
    });
}
