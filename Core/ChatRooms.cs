using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

// 选人使用作者界面，聊天端只接收确认过的称呼和允许展示的形象。
public record OpenChat(Guid OperationId,Guid Revision,Guid CardId,string Label,bool ShowArt=false,
    Guid? WorldId=null,Guid? BranchId=null,Guid? InstanceId=null,Guid? EnvironmentId=null,bool Independent=false);
public record ChatDisplay(bool Pinned=false,bool Muted=false,bool Left=false,bool Immersive=false);
public record ChatDisplayEdit(Guid ConversationId,ChatDisplay Display);
public record ChatRead(Guid ConversationId,long Sequence);
public record ChatCard(Guid Id,string Label,string Me,string World,string Branch,int Edition,Guid? Avatar,
    Guid? Portrait,Guid? MyAvatar,string? Recent,DateTimeOffset? Time,long Last,long History,bool Archived,Guid ActorId,string RecentMode="demo",ChatDisplay? Display=null,int Unread=0,long VisibleLast=0,bool OwnArchived=false,string? ArchiveReason=null);
public record ChatLineView(Guid Id,long Sequence,bool Mine,string Label,string Text,Guid? Avatar,DateTimeOffset Time,string Mode,int Version=1)
{
    public bool Life {get;init;}
}
public record ChatPage(ChatCard Room,ChatLineView[] Items,ChatInput Input,ChatProgress? Progress,bool More,ChatInput OnlineInput,ChatUsage? Usage);
public record ChatEdit(Guid OperationId,Guid ConversationId,long Revision,string Text,int Caret,string Mode="demo");
public record ChatPosition(Guid ConversationId,long Anchor,bool AlignEnd);

public sealed partial class PrivateChat
{
    readonly ModelCallExecutor engine;
    readonly Profile profile;
    readonly Func<Task>? notify;
    readonly ModelCallExecutor? live;
    public PrivateChat(ModelCallExecutor simulation,Func<Task>? notify=null,ModelCallExecutor? online=null)
    {
        if(simulation.Online) throw new CatalogError("当前仅支持本地模拟。");
        if(online!=null && (!online.Online || online.Profile!=simulation.Profile)) throw new CatalogError("在线执行器与当前资料库不符。");
        live=online;
        engine=simulation;
        profile=engine.Profile;
        this.notify=notify;
    }

    static CatalogError Changed() => new("会话或人物状态已更新，请保留输入并重新核对。");
    static Guid? Replay(Store db,Guid op,string digest)
    {
        if(op==Guid.Empty) throw Changed();
        if(db.ChatOperations.Find(op) is not {} prior) return null;
        if(prior.Digest!=digest) throw Changed();
        return prior.Target;
    }

    public Guid Open(OpenChat cmd) => Writes.Run(profile,db=>Open(db,cmd));
    internal static Guid Open(Store db,OpenChat cmd)
    {
        var digest=CallPlan.Hash(cmd with {OperationId=Guid.Empty});
        if(Replay(db,cmd.OperationId,digest) is Guid prior) return prior;
        Guid Remember(Guid id)
        {
            db.ChatOperations.Add(new(cmd.OperationId,digest,id));
            return id;
        }
        if(cmd.Revision!=People.Revision(db))
        {
            // 两个窗口对同一份创建清单的不同操作号。禁止再补建任何对象。
            var target=db.ChatOperations.FirstOrDefault(o=>o.Digest==digest)?.Target;
            if(target.HasValue && db.ChatThreads.Find(target.Value) is {Kind:"private"} known &&
                !db.Worlds.Find(db.Branches.Find(known.BranchId)!.WorldId)!.Archived)
                return Remember(known.Id);
            throw Changed();
        }
        var card=db.CharacterCards.Find(cmd.CardId)??throw Changed();
        Archives.RequireCard(db,card.Id);
        if(card.WorldId.HasValue && cmd.WorldId!=card.WorldId || cmd.Independent && cmd.InstanceId!=null ||
            cmd.WorldId==null && db.Worlds.Any(w=>!w.Archived && !w.IsSpace)) throw Changed();
        if(cmd.WorldId is Guid worldId && cmd.BranchId==null &&
            db.Branches.Count(b=>b.WorldId==worldId && b.Purpose=="life")>1) throw Changed();
        var targetWorld=Worlds.EnsureDefault(db,"life",cmd.WorldId,cmd.BranchId);
        // 在同一事务刷入新建环境、卡稿和外观。后续任一步失败全部回滚。
        db.SaveChanges();
        var branch=targetWorld.BranchId!.Value;
        if(card.WorldId==null)
        {
            if(db.CharacterCards.Any(c=>c.WorldId==targetWorld.WorldId && c.PrototypeId==card.Id))
                throw new CatalogError("该世界已有版本，请选择确切的世界人物。");
            var source=db.CardRevisions.Where(r=>r.CardId==card.Id).OrderByDescending(r=>r.Number).First();
            var id=People.ChangeCard(db,new(cmd.OperationId,cmd.Revision,"version",Id:card.Id,
                WorldId:targetWorld.WorldId,Name:source.Name));
            db.SaveChanges();
            card=db.CharacterCards.Find(id)!;
            People.Changed(db);
        }
        var user=db.Instances.Single(i=>i.BranchId==branch && i.CardRevisionId==null);
        var matches=db.Instances.Where(i=>i.BranchId==branch && db.CardRevisions.Any(r=>
            r.Id==i.CardRevisionId && r.CardId==card.Id)).ToArray();
        Guid actor;
        if(cmd.InstanceId is Guid selected)
            actor=matches.SingleOrDefault(i=>i.Id==selected)?.Id??throw Changed();
        else if(!cmd.Independent && matches.Length>0)
            actor=matches.Length==1?matches[0].Id:throw new CatalogError("请选择要沿用的具体分支身份。");
        else
        {
            var environments=db.LifeEnvironments.Where(e=>e.BranchId==branch).Select(e=>e.Id).ToArray();
            var environment=cmd.EnvironmentId??(environments.Length==1?environments[0]:throw Changed());
            actor=People.ChangeCard(db,new(cmd.OperationId,cmd.Revision,"place",Id:card.Id,
                BranchId:branch,EnvironmentId:environment));
            People.Changed(db);
            db.SaveChanges();
        }
        var chosen=db.Instances.Find(actor)!;
        if(cmd.EnvironmentId is Guid selectedEnvironment && selectedEnvironment!=chosen.EnvironmentId ||
            LifeContact.Evaluate(db,branch,chosen,user).Clock==null)throw Changed();
        if(db.ChatThreads.SingleOrDefault(t=>t.Kind=="private" && t.BranchId==branch &&
            t.UserId==user.Id && t.ActorId==actor) is {} existing) return Remember(existing.Id);
        if(string.IsNullOrWhiteSpace(cmd.Label) || cmd.Label.Length>80 || cmd.Label.Any(char.IsControl))
            throw new CatalogError("请确认对方在私聊中可见的称呼，最多 80 字。");
        var room=Guid.NewGuid();
        db.ConversationScopes.Add(new(room,branch,0));
        db.ConversationMembers.AddRange(new ConversationMember(Guid.NewGuid(),room,branch,user.Id,null),
            new ConversationMember(Guid.NewGuid(),room,branch,actor,cmd.Label.Trim()));
        db.SaveChanges();
        db.ChatThreads.Add(new(room,branch,user.Id,actor,cmd.Label.Trim(),cmd.ShowArt));
        db.ChatInputs.Add(new(room,user.Id,0,"",0,0,true));
        return Remember(room);
    }

    internal bool Fixtures { get; init; }
    ChatThread Room(Store db,Guid id,bool writing=false)
    {
        var room=db.ChatThreads.Find(id)??throw Changed();
        if(room.Kind!="private" && !Fixtures || room.Mode!="demo")throw Changed();
        if(writing && Archives.Reason(db,"private",id,db.Worlds.Find(db.Branches.Find(room.BranchId)!.WorldId)!,
            [db.Instances.Find(room.ActorId)!]) is string reason)throw new CatalogError(reason+"，请先恢复。");
        return room;
    }
    public void Require(Guid id,bool writing=false)
    {
        using var db=new Store(profile.Database);
        using var tx=db.ReadSnapshot();
        Room(db,id,writing);
    }
    static string Myself(Store db,CharacterInstance user) => user.Alias ??
        (db.Settings.Find("user.profile") is {} row?JsonSerializer.Deserialize<UserProfile>(row.Value)!.Nickname:"我");
    static Visual? Picture(Store db,ChatThread room,bool mine)
    {
        if(!mine) return !room.ShowArt?null:db.Visuals.Where(v=>v.InstanceId==room.ActorId && v.Kind=="look")
            .OrderByDescending(v=>v.Number).FirstOrDefault();
        var own=db.Visuals.Where(v=>v.InstanceId==room.UserId && v.Kind=="avatar").OrderByDescending(v=>v.Number).FirstOrDefault();
        return own is {Inherit:false}?own:db.Visuals.Where(v=>v.InstanceId==null && v.Kind=="avatar")
            .OrderByDescending(v=>v.Number).FirstOrDefault();
    }
    static string DisplayKey(Guid id)=>$"chat.display.{id:N}";
    static string ReadKey(Guid id)=>$"chat.read.{id:N}";
    static long Seen(Store db,Guid id)=>long.TryParse(db.Settings.Find(ReadKey(id))?.Value,out var n)?n:0;
    public bool MarkRead(ChatRead read)=>Writes.Run(profile,db=>{
        var room=Room(db,read.ConversationId,true);
        if(read.Sequence<0 || read.Sequence>db.ConversationScopes.Find(room.Id)!.LastSequence)throw Changed();
        if(read.Sequence>Seen(db,room.Id))Workspace.Write(db,ReadKey(room.Id),read.Sequence.ToString());
        return true;
    });

    public bool Display(ChatDisplayEdit edit)=>Writes.Run(profile,db=>{
        var room=Room(db,edit.ConversationId,true);
        if(edit.Display==null)throw Changed();
        if((Setting<ChatDisplay>(db,DisplayKey(room.Id))?.Muted??false)!=edit.Display.Muted)
            LifeChat.Invalidate(db,room.Id);
        Workspace.Write(db,DisplayKey(room.Id),JsonSerializer.Serialize(edit.Display));
        return true;
    });

    public ChatLineView[] Retired(Guid id,long? before)
    {
        using var db=new Store(profile.Database);
        using var tx=db.ReadSnapshot();
        var room=Room(db,id);
        if(db.Instances.Find(room.UserId)?.Control!="user")throw Changed();
        return (from m in db.ChatMessages join c in db.ChatChanges on m.Id equals c.MessageId
            join v in db.ChatVersions on new{m.Id,Number=c.Previous} equals new{Id=v.MessageId,v.Number}
            where m.ConversationId==id && m.Disabled && c.TurnId==null && (before==null || m.Sequence<before)
            orderby m.Sequence descending
            select new ChatLineView(m.Id,m.Sequence,m.SenderId==room.UserId,v.Label,v.Text,v.Avatar,
                m.Created,m.Mode,v.Number){Life=m.StoryTime!=null}).Take(20).ToArray();
    }

    static ChatCard Describe(Store db,ChatThread room)
    {
        var branch=db.Branches.Find(room.BranchId)!;
        var world=db.Worlds.Find(branch.WorldId)!;
        var name=db.WorldRevisions.Where(w=>w.WorldId==world.Id).OrderByDescending(w=>w.Number).First().Name;
        var me=Myself(db,db.Instances.Find(room.UserId)!);
        var actor=db.Instances.Find(room.ActorId)!;
        var reason=Archives.Reason(db,"private",room.Id,world,[actor]);
        var picture=Picture(db,room,false);
        var latest=Lines(db,room.Id,0,null).FirstOrDefault();
        var read=Seen(db,room.Id);
        var unread=db.ChatMessages.Count(m=>m.ConversationId==room.Id && m.SenderId==room.ActorId && !m.Disabled && m.Sequence>read);
        var recent=latest?.Text;
        if(recent?.Length>72) recent=recent[..72]+"…";
        return new(room.Id,room.Label,me,name,branch.Name,db.CardRevisions.Find(actor.CardRevisionId)!.Number,
            picture?.Avatar??picture?.Portrait,picture?.Portrait??picture?.Avatar,Picture(db,room,true)?.Avatar,
            recent,latest?.Time,db.ConversationScopes.Find(room.Id)!.LastSequence,room.History,reason!=null,room.ActorId,latest?.Mode??"demo",
            Setting<ChatDisplay>(db,DisplayKey(room.Id))??new(),unread,latest?.Sequence??0,Archives.Own(db,"private",room.Id),reason);
    }
    static IQueryable<ChatLineView> Lines(Store db,Guid id,long after,long? before,bool demoOnly=false)
    {
        var rows=from m in db.ChatMessages.AsNoTracking()
        join t in db.ChatThreads on m.ConversationId equals t.Id
        join v in db.CurrentVersions on m.Id equals v.MessageId
        where t.Id==id && !m.Disabled && (!demoOnly || m.StoryTime==null)
            && (m.Mode=="demo" || !demoOnly && m.Mode=="online") && m.Sequence>after && (before==null || m.Sequence<before)
        select new {m,t.UserId,v};
        var ordered=after>0?rows.OrderBy(x=>x.m.Sequence):rows.OrderByDescending(x=>x.m.Sequence);
        return ordered.Select(x=>new ChatLineView(x.m.Id,x.m.Sequence,x.m.SenderId==x.UserId,
            x.v.Label,x.v.Text,x.v.Avatar,x.m.Created,x.m.Mode,x.v.Number){Life=x.m.StoryTime!=null});
    }

    public ChatCard[] List()
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        return List(db);
    }
    internal static ChatCard[] List(Store db)=>db.ChatThreads.Where(t=>t.Kind=="private" && t.Mode=="demo").ToArray()
        .Select(t=>Describe(db,t)).OrderByDescending(c=>c.Display!.Pinned).ThenByDescending(c=>c.Time).ThenBy(c=>c.Label).ToArray();
    public ChatPage Page(Guid id,long? before=null,long after=0,int size=40)
    {
        // 分片不在 WAL 内。若读取期间其他连接提交（如撤权、停用或采纳），
        // 丢弃旧视图重取一次。持续变动时只展示快照内的历史，不拼入外部正文。
        for(int attempt=0;;attempt++)
        {
            using var db=new Store(profile.Database);
            db.Database.OpenConnection();
            using var version=db.Database.GetDbConnection().CreateCommand();
            version.CommandText="PRAGMA data_version";
            var start=version.ExecuteScalar();
            ChatPage page;
            using(db.ReadSnapshot())
            {
                var room=Room(db,id);
                size=Math.Clamp(size,1,100);
                var lines=Lines(db,id,after,before).Take(size+1).ToArray();
                var items=lines.Take(size).ToArray();
                if(after==0) Array.Reverse(items);
                page=new(Describe(db,room),items,db.ChatInputs.Find(id)!,
                    Progress(db,room),lines.Length>size,OnlineDraft(db,room),LatestUsage(db,room));
            }
            if(page.Progress is not {Text.Length:>0} progress || Equals(start,version.ExecuteScalar()))return page;
            if(attempt==1)return page with {Progress=progress with {Text="",State="waiting",CanRetry=false,Notice="正在核对最新回复…"}};
        }
    }
    public ChatInput Edit(ChatEdit edit) => Writes.Run(profile,db=>{
        var room=Room(db,edit.ConversationId,true);
        if(edit.Mode is not ("demo" or "online")) throw Changed();
        var row=edit.Mode=="online"?OnlineDraft(db,room):db.ChatInputs.Find(room.Id)!;
        var digest=CallPlan.Hash(edit);
        if(Replay(db,edit.OperationId,digest)!=null) return row;
        if(row.Revision!=edit.Revision || edit.Text is null or {Length:>8000} || edit.Caret<0 || edit.Caret>edit.Text.Length)
            throw new CatalogError("输入草稿有更新或超过 8000 字，请保留输入并核对。");
        var next=row with {Revision=row.Revision+1,Text=edit.Text,Caret=edit.Caret};
        if(edit.Mode=="online") SaveOnline(db,next);
        else db.Entry(row).CurrentValues.SetValues(next);
        db.ChatOperations.Add(new(edit.OperationId,digest,row.ConversationId));
        return next;
    });
    public bool Position(ChatPosition position) => Writes.Run(profile,db=>{
        var room=Room(db,position.ConversationId,true);
        if(position.Anchor<0 || position.Anchor>db.ConversationScopes.Find(room.Id)!.LastSequence) throw Changed();
        var input=db.ChatInputs.Find(room.Id)!;
        db.Entry(input).CurrentValues.SetValues(input with {Anchor=position.Anchor,AlignEnd=position.AlignEnd});
        Workspace.Write(db,"chat.last",room.Id.ToString());
        return true;
    });
    public bool EnterSends()
    {
        using var db=new Store(profile.Database);
        return db.Settings.Find("chat.enter")?.Value=="1";
    }
    public bool SetEnter(bool value)=>Writes.Run(profile,db=>{
        Workspace.Write(db,"chat.enter",value?"1":"0");
        return value;
    });
    public Guid? Last()
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        return Guid.TryParse(db.Settings.Find("chat.last")?.Value,out var id) &&
            db.ChatThreads.Find(id) is {Kind:"private"} room && !Describe(db,room).Archived?id:null;
    }
}
