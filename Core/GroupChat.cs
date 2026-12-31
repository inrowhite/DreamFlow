using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupSend(Guid OperationId,Guid ConversationId,Guid MessageId,long Revision,string Text,string Stamp,string Mode="group");
public record GroupPerson(Guid Id,string Label,string Medium,Guid? Avatar,bool Mine,Guid? PrivateId,long Joined,
    string? Residence=null,string? Period=null,string? Understanding=null);
public record GroupDetail(string Origin,string Rules,GroupPerson[] Members,string Stamp,string Model,GroupProgress? Round,bool CanReply,string? Limits,GroupRoutes Routes,Guid? Retry);
public record GroupSummary(Guid Id,string Label,string Me,string World,string Branch,Guid? Avatar,
    string? Recent,DateTimeOffset Time,long Last,bool Archived,GroupDetail? Detail,long History,int Unread,bool Cross,bool Immersive,ChatDisplay Display,long VisibleLast,long EditRevision,string RecentMode,bool OwnArchived=false,string? ArchiveReason=null)
{
    public bool Group=>true;
}
public record ConversationList(ChatCard[] Items,GroupSummary[] Groups,Guid? Last,bool Enter);
public record GroupMessage(Guid Id,long Sequence,bool Mine,string Label,string Text,Guid? Avatar,DateTimeOffset Time,
    string Mode,int Version,Guid SenderId,string? Origin=null,string Channel="self",Target? OriginalTarget=null)
{
    public bool Life {get;init;}
}
public record GroupPage(GroupSummary Room,GroupMessage[] Items,ChatInput Input,bool More);

public sealed partial class GroupChat
{
    sealed record Access(GroupRoom Room,World World,Branch Branch,CharacterInstance[] Instances,GroupPerson[] Members,long Last,GroupRevision Version,GroupEntry[] Entries,string Fence,long Edits)
    {
        public GroupPerson Me=>Members.Single(m=>m.Mine);
        public string Stamp=>CallPlan.Hash(new {Basis,Last,Edits});
        // 跨界空间的目录修订也随新增副本变化。只绑定实际设定、生活分支及成员依赖。
        public string Basis=>CallPlan.Hash(new {Room.Id,Revision=World.IsSpace?World.Id:World.Revision,
            branch=Branch.Revision,Branch.Generation,Version.Number,Fence,
            members=Instances.Select(i=>new{i.Id,i.Control,i.CardRevisionId,i.EnvironmentId,i.Revision,i.AuthorizationRevision})});
    }

    internal static (string Label,string Stamp,CharacterInstance[] Members) ArchiveVersion(Store db,Guid id)
    {
        var a=Check(db,id);
        return (a.Version.Label,a.Stamp,a.Instances);
    }
    static Access Check(Store db,Guid id,bool writing=false)
    {
        var room=db.GroupRooms.Find(id)??throw Changed();
        var branch=db.Branches.Find(room.BranchId)??throw Changed();
        var world=db.Worlds.Find(branch.WorldId)??throw Changed();
        if(branch.Purpose!="life" || writing && world.Archived)throw Changed();
        var revision=db.GroupRevisions.Where(r=>r.ConversationId==id).OrderByDescending(r=>r.Number).FirstOrDefault()??throw Changed();
        var rows=(from e in db.GroupEntries join i in db.Instances on e.InstanceId equals i.Id
                  where e.RevisionId==revision.Id orderby i.Id select new {i,e}).ToArray();
        var user=rows.SingleOrDefault(x=>x.i.Id==room.UserId)?.i;
        if(user is not {Control:"user",CardRevisionId:null} ||
            rows.Length<3 || rows.Any(x=>x.e.Joined<1 || !LifeContact.Valid(db,world,branch,x.i) ||
                !world.IsSpace && x.i.EnvironmentId!=user.EnvironmentId || x.i.Id!=user.Id && x.i.CardRevisionId==null))
            throw Changed();
        if(writing && Archives.Reason(db,"group",id,world,rows.Select(x=>x.i)) is string reason)
            throw new CatalogError(reason+"，请先恢复。");
        var links=db.ChatThreads.Where(t=>t.BranchId==branch.Id && t.Kind=="private" && t.UserId==room.UserId && t.Mode=="demo")
            .Select(t=>new{t.ActorId,t.Id}).ToArray();
        var members=rows.Select(x=>{
            var intro=world.IsSpace?db.GroupIntroductions.Find(revision.Id,x.i.Id)??throw Changed():null;
            return new GroupPerson(x.i.Id,x.e.Label,x.e.Medium,x.e.Avatar,x.i.Id==room.UserId,
                links.FirstOrDefault(t=>t.ActorId==x.i.Id)?.Id,x.e.Joined,world.IsSpace?Residence(db,x.i):null,
                intro?.Period,intro?.Understanding);
        }).OrderByDescending(m=>m.Mine).ToArray();
        var ids=rows.Select(x=>x.i.Id).ToArray();
        var fence=CallPlan.Hash(new {
            revoke=db.Settings.Find(RevokeKey(id))?.Value,
            control=db.Settings.Find("group.fence."+id.ToString("N"))?.Value,
            disclosure=db.Disclosures.Where(d=>ids.Contains(d.SubjectId) && ids.Contains(d.ViewerId)).Max(d=>(long?)d.Id)
        });
        if(world.IsSpace)fence=CallPlan.Hash(new {fence,settings=Title(db,world.Id).Id,environment=members.Select(m=>new{m.Id,m.Residence,m.Period,m.Understanding})});
        fence=Archives.Bind(db,"group",id,fence);
        return new(room,world,branch,rows.Select(x=>x.i).ToArray(),members,db.ConversationScopes.Find(id)!.LastSequence,
            revision,rows.Select(x=>x.e).ToArray(),fence,EditCount(db,id));
    }

    static string DisplayKey(Guid id)=>$"group.display.{id:N}";
    static ChatDisplay Preferences(Store db,Guid id)=>db.Settings.Find(DisplayKey(id)) is {} item?
        JsonSerializer.Deserialize<ChatDisplay>(item.Value)!:new(Left:true,Immersive:db.Settings.Find("group.immersive."+id)?.Value=="1");

    public bool Display(ChatDisplayEdit edit)=>Writes.Run(profile,db=>{
        Check(db,edit.ConversationId,true);
        if(edit.Display==null)throw Changed();
        if(Preferences(db,edit.ConversationId).Muted!=edit.Display.Muted)LifeChat.Invalidate(db,edit.ConversationId);
        Workspace.Write(db,DisplayKey(edit.ConversationId),JsonSerializer.Serialize(edit.Display));
        Workspace.Write(db,"group.immersive."+edit.ConversationId,edit.Display.Immersive?"1":"0");
        return true;
    });

    public bool Display(Guid id,bool immersive)=>Writes.Run(profile,db=>{
        Check(db,id,true);
        Workspace.Write(db,DisplayKey(id),JsonSerializer.Serialize(Preferences(db,id) with {Immersive=immersive}));
        Workspace.Write(db,"group.immersive."+id,immersive?"1":"0");
        return true;
    });

    public Guid OpenPrivate(MemberChat cmd)=>Writes.Run(profile,db=>{
        var a=Check(db,cmd.ConversationId,true);
        if(a.Stamp!=cmd.Stamp ||
            a.Instances.SingleOrDefault(i=>i.Id==cmd.InstanceId) is not {CardRevisionId:Guid key} actor)throw Changed();
        return PrivateChat.Open(db,new(cmd.OperationId,People.Revision(db),db.CardRevisions.Find(key)!.CardId,
            cmd.Label,false,a.World.Id,a.Branch.Id,actor.Id,actor.EnvironmentId));
    });

    public void Require(Guid id,bool writing=false)=>Read(db=>Check(db,id,writing));
    public VisibleText[] ProfileFor(Guid id,Guid member)=>Read(db=>{
        var a=Check(db,id);
        if(!a.Members.Any(m=>m.Id==member && !m.Mine))throw Changed();
        return CharacterProfiles.Select(db,new(People.Revision(db),a.World.Id,a.Branch.Id,member,[a.Room.UserId]))
            .Select(f=>f.Content).ToArray();
    });

    static IQueryable<GroupMessage> Lines(Store db,Access a,long? before=null,long after=0,long joined=1)
    {
        var id=a.Room.Id;
        var rows=from m in db.GroupPosts.AsNoTracking()
            join v in ActiveVersions(db) on m.Id equals v.MessageId
            where m.ConversationId==id && m.Sequence>=joined && m.Sequence>after && (before==null || m.Sequence<before)
            select new {m,v};
        var ordered=after>0?rows.OrderBy(x=>x.m.Sequence):rows.OrderByDescending(x=>x.m.Sequence);
        return ordered.Select(x=>new GroupMessage(x.m.Id,x.m.Sequence,x.m.SenderId==a.Room.UserId,
            x.v.Label,x.v.Text,x.v.Avatar,x.m.Created,"group",x.v.Number,x.m.SenderId,null,"self",null));
    }

    static GroupMessage Channel(Store db,GroupMessage line)
    {
        if(line.Mine)return line;
        var origin=SourceRound(db,line.Id,line.Version);
        if(origin==null && LifeChat.Available(db) && db.Set<LifeDelivery>().Find(line.Id) is {Group:true} life)
        {
            // 主动台词没有原提问，不能成为群历史外发或重生成的凭据。
            return line with {Life=true,Channel=life.Online?"online":"demo",OriginalTarget=life.Online?null:Agents.Demo};
        }
        if(origin is Guid id && db.Set<GroupRequest>().Find(id) is {Online:true} r)
        {
            var quote=db.Charges(true).Find(r.ChargeId)?.Details.Quote.Request;
            return line with {Channel="online",OriginalTarget=quote==null?null:new(quote.Provider,quote.Model)};
        }
        return line with {Channel="demo",OriginalTarget=Agents.Demo};
    }

    static GroupSummary Describe(Store db,Access a,bool detail)
    {
        var r=a.Room;
        var world=db.WorldRevisions.Where(v=>v.WorldId==a.World.Id).OrderByDescending(v=>v.Number).First().Name;
        var last=Lines(db,a).FirstOrDefault();
        var recent=last==null?null:last.Label+" · "+last.Text;
        if(recent?.Length>72)recent=recent[..72]+"…";
        var v=a.Version;
        var seen=long.TryParse(db.Settings.Find(ReadKey(r.Id))?.Value,out var saved)?saved:0;
        var unread=(from m in db.GroupPosts join active in ActiveVersions(db) on m.Id equals active.MessageId
            where m.ConversationId==r.Id && m.Sequence>seen && m.SenderId!=r.UserId select m).Count();
        var reason=Archives.Reason(db,"group",r.Id,a.World,a.Instances);
        var display=Preferences(db,r.Id);
        var route=detail?Selection(db,a):null;
        var round=detail?Progress(db,a):null;
        var answered=detail && last?.Mine==true?ResponseTo(db,last.Id):null;
        var retry=answered!=null && Retryable(db,answered,a.Last)?answered.Id:(Guid?)null;
        return new(r.Id,v.Label,a.Me.Label,world,a.Branch.Name,v.Cover,recent,last?.Time??r.Created,a.Last,reason!=null,
            detail?new(v.Origin,v.Rules,a.Members,a.Stamp,route!.Title,round,
                last?.Mine==true && last.Sequence==a.Last && (answered==null || retry!=null) &&
                reason==null && !route.View.Off && round?.State is not ("waiting" or "sending" or "candidate"),
                a.World.IsSpace?Limits:null,route.View,retry):null,v.Number+a.Edits,unread,
            a.World.IsSpace,display.Immersive,display,last?.Sequence??0,a.Edits,last==null?"self":Channel(db,last).Channel,
            Archives.Own(db,"group",r.Id),reason);
    }

    // 私聊和群聊共用列表时在同一份 WAL 快照内读取，最后浏览目标必须仍可见。
    public ConversationList Conversations()=>Read(db=>{
        var items=PrivateChat.List(db);
        var groups=List(db);
        Guid? last=Guid.TryParse(db.Settings.Find("chat.last")?.Value,out var id) &&
            (items.Any(p=>p.Id==id && !p.Archived) || groups.Any(g=>g.Id==id && !g.Archived))?id:null;
        return new ConversationList(items,groups,last,db.Settings.Find("chat.enter")?.Value=="1");
    });

    static string ReadKey(Guid id)=>"group.read."+id.ToString("N");
    public bool MarkRead(ChatRead cmd)=>Writes.Run(profile,db=>{
        var a=Check(db,cmd.ConversationId,true);
        if(cmd.Sequence<0 || cmd.Sequence>a.Last)throw Changed();
        var key=ReadKey(cmd.ConversationId);
        if(!long.TryParse(db.Settings.Find(key)?.Value,out var prior) || prior<cmd.Sequence)
            Workspace.Write(db,key,cmd.Sequence.ToString());
        return true;
    });

    public GroupSummary[] List()=>Read(List);
    static GroupSummary[] List(Store db)
    {
        var result=new List<GroupSummary>();
        foreach(var id in db.GroupRooms.Select(r=>r.Id).ToArray())
        {
            try { result.Add(Describe(db,Check(db,id),false)); }
            catch(CatalogError) { /* 失去参与身份的群不显示摘要。 */ }
        }
        return result.OrderByDescending(r=>r.Display.Pinned).ThenByDescending(r=>r.Time).ToArray();
    }

    static ChatInput Input(Access a,GroupInput d)=>new(d.ConversationId,a.Room.UserId,d.Revision,d.Text,d.Caret,d.Anchor,d.AlignEnd,"group");
    public GroupPage Page(Guid id,long? before=null,long after=0,int size=40)=>Read(db=>{
        var a=Check(db,id);
        size=Math.Clamp(size,1,100);
        var rows=Lines(db,a,before,after).Take(size+1).ToArray();
        var items=rows.Take(size).Select(x=>Channel(db,x)).ToArray();
        if(after==0)Array.Reverse(items);
        if(a.World.IsSpace && items.Length>0)
        {
            // 只加载本页实际跨越的成员版本。历史标识不能被复入后的时期或称呼覆盖。
            var first=items.Min(m=>m.Sequence);
            var last=items.Max(m=>m.Sequence);
            var history=db.GroupRevisions.Where(v=>v.ConversationId==id && v.Boundary<last);
            var start=history.Where(v=>v.Boundary<first).Max(v=>v.Number);
            var versions=history.Where(v=>v.Number>=start).OrderByDescending(v=>v.Number)
                .Select(v=>new{v.Id,v.Boundary}).ToArray();
            var keys=versions.Select(v=>v.Id).ToArray();
            var intros=db.GroupIntroductions.Where(i=>keys.Contains(i.RevisionId)).ToDictionary(i=>(i.RevisionId,i.InstanceId));
            items=items.Select(m=>{
                var v=versions.First(x=>x.Boundary<m.Sequence);
                var intro=intros[(v.Id,m.SenderId)];
                // 本人身份可以切换。旧消息仅携带当时的时期，不能套用今天的环境。
                if(m.Mine)return m with {Origin=intro.Period};
                var who=db.Instances.Find(m.SenderId)!;
                var source=Residence(db,who);
                var samePeriod=intros.Values.Any(x=>x.RevisionId==v.Id && x.InstanceId!=m.SenderId && x.Period==intro.Period);
                var suffix=samePeriod?" · "+m.SenderId.ToString("N")[..6]:"";
                return m with {Origin=(intro.Period==m.Label?"":intro.Period+" · ")+source+suffix};
            }).ToArray();
        }
        return new GroupPage(Describe(db,a,true),items,Input(a,db.GroupInputs.Find(id)!),rows.Length>size);
    });

    public ChatInput Edit(ChatEdit cmd)=>Writes.Run(profile,db=>{
        var a=Check(db,cmd.ConversationId,true);
        var d=db.GroupInputs.Find(a.Room.Id)!;
        var digest=CallPlan.Hash(cmd);
        if(Replay(db,cmd.OperationId,"input",digest)!=null)return Input(a,d);
        if(cmd.Mode!="group" || d.Revision!=cmd.Revision || cmd.Text is null or {Length:>8000} ||
            cmd.Caret<0 || cmd.Caret>cmd.Text.Length)throw Changed();
        var next=d with {Revision=d.Revision+1,Text=cmd.Text,Caret=cmd.Caret};
        db.Entry(d).CurrentValues.SetValues(next);
        db.GroupOperations.Add(new(cmd.OperationId,"input",digest,a.Room.Id,a.Room.Id));
        return Input(a,next);
    });

    public bool Position(ChatPosition cmd)=>Writes.Run(profile,db=>{
        var a=Check(db,cmd.ConversationId,true);
        if(cmd.Anchor<0 || cmd.Anchor>a.Last)throw Changed();
        var d=db.GroupInputs.Find(a.Room.Id)!;
        db.Entry(d).CurrentValues.SetValues(d with {Anchor=cmd.Anchor,AlignEnd=cmd.AlignEnd});
        Workspace.Write(db,"chat.last",a.Room.Id.ToString());
        return true;
    });

    public GroupResult Status(GroupSend cmd)=>Read(db=>Result(Replay(db,cmd.OperationId,"send",CallPlan.Hash(cmd))));
    public Guid Send(GroupSend cmd)=>Writes.Run(profile,db=>{
        var digest=CallPlan.Hash(cmd);
        if(Replay(db,cmd.OperationId,"send",digest) is {} prior)return prior.Result;
        var a=Check(db,cmd.ConversationId,true);
        var d=db.GroupInputs.Find(a.Room.Id)!;
        if(string.IsNullOrWhiteSpace(cmd.Text) || cmd.Text.Length>8000)throw new CatalogError("请输入 1 至 8000 字。");
        if(cmd.Mode!="group" || cmd.MessageId==Guid.Empty || cmd.Stamp!=a.Stamp ||
            d.Revision!=cmd.Revision || db.GroupPosts.Any(m=>m.Id==cmd.MessageId))throw Changed();
        Invalidate(db,a.Room.Id,"stale");
        db.GroupOperations.Add(new(cmd.OperationId,"send",digest,a.Room.Id,cmd.MessageId));
        db.GroupPosts.Add(new(cmd.MessageId,a.Room.Id,a.Last+1,a.Room.UserId,cmd.OperationId,DateTimeOffset.UtcNow));
        db.GroupVersions.Add(new(cmd.MessageId,1,cmd.Text,a.Me.Label,a.Me.Avatar));
        db.Entry(d).CurrentValues.SetValues(d with {Revision=d.Revision+1,Text="",Caret=0,AlignEnd=true});
        return cmd.MessageId;
    });
}
