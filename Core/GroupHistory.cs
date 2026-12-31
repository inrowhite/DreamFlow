using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace DreamFlow.Core;

public record GroupRemoved(Guid MessageId,long Sequence,string Label);
public record GroupAlternative(Guid RoundId,ChatTarget Target,string Text);

public sealed partial class GroupChat
{
    static IQueryable<GroupActive> ActiveVersions(Store db)=>db.Set<GroupActive>();
    static long EditCount(Store db,Guid room)=>db.Set<GroupMessageChange>().LongCount(c=>c.ConversationId==room);
    static bool EditedOperation(Store db,Guid op)=>db.Set<GroupMessageChange>().Find(op)!=null;
    static Guid? SourceRound(Store db,Guid message,int version)=>version==1
        ? db.GroupDeliveries.Find(message)?.RoundId
        : db.Set<GroupMessageChange>().SingleOrDefault(c=>c.MessageId==message && c.Previous==version-1)?.RoundId;

    // 群内请求号严格递增。第 18、19 版只存在首版，来源号按 0 计。
    // 已送达的下游台词仍可阅读，但它可能引用了被改写或停用的原话。
    static bool DerivedStale(Store db,Guid message,int version)
    {
        if(db.GroupPosts.Find(message) is not {} post || SourceRound(db,message,version) is not Guid source ||
            db.GroupRounds.Find(source) is not {} round || round.ConversationId!=post.ConversationId ||
            !ActiveVersions(db).Any(v=>v.MessageId==round.InputId))return true;
        var number=db.Set<GroupRequest>().Find(source)?.Number??0;
        return (from c in db.Set<GroupMessageChange>() join p in db.GroupPosts on c.MessageId equals p.Id
            where c.ConversationId==post.ConversationId && c.RequestNumber>=number && p.Sequence<post.Sequence
            select c).Any();
    }

    static CatalogError OldVersion()=>new("群消息或成员已更新，请刷新后重新核对。");
    static GroupPost ActivePost(Store db,Access a,ChatTarget target)
    {
        if(target==null || target.Last!=a.Last || target.History!=a.Version.Number+a.Edits ||
            db.GroupPosts.Find(target.MessageId) is not {} post || post.ConversationId!=a.Room.Id ||
            !ActiveVersions(db).Any(v=>v.MessageId==post.Id && v.Number==target.Version))throw OldVersion();
        return post;
    }

    // 已送达前缀可能来自后来停止的批次。核对原始收件和送达条目，不要求整批都已送完。
    static bool ReceiptMatches(Store db,GroupRound t,Guid? result)
    {
        if(t.TaskId is not Guid key || CallStore.NeedsReview(db,key) ||
            db.ModelCalls.Find(key) is not {Stage:"finished"} job || job.OperationId!=t.Id ||
            result!=null && job.ResultId!=result)return false;
        var live=job.OnlineChargeId.HasValue;
        try
        {
            if(job.Receipt==null || JsonSerializer.Deserialize<CallReceipt>(job.Receipt)?.Outcome!="成功" ||
                db.Charges(live).Find(job.ChargeId) is not {State:"settled" or "pending"} charge ||
                !CallStore.Matches(job,charge,live) || !OriginMatches(db,t,job,charge.Details))return false;
            Billing.CheckPrice(charge,charge.Details);
            return true;
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return false;}
    }

    static GroupPost RewriteInput(Store db,Access a,ChatTarget target)
    {
        var post=ActivePost(db,a,target);
        if(post.SenderId==a.Room.UserId || db.GroupDeliveries.Find(post.Id) is not {} item ||
            item.SpeakerId!=post.SenderId || item.OperationId!=post.OperationId ||
            db.GroupRounds.Find(item.RoundId) is not {} original || original.ConversationId!=a.Room.Id ||
            post.Sequence!=original.Start+item.Ordinal || !ReceiptMatches(db,original,item.ResultId) ||
            db.GroupPosts.Find(original.InputId) is not {} input || input.SenderId!=a.Room.UserId ||
            input.ConversationId!=a.Room.Id || input.Sequence!=original.Start ||
            !ActiveVersions(db).Any(v=>v.MessageId==input.Id && v.Number==1))
            throw new CatalogError("原提问已停用或无法核实发言来源，不能重新生成。");
        if(original.RevisionId!=a.Version.Id || a.Entries.Any(e=>e.Joined>input.Sequence) ||
            !a.Instances.Any(i=>i.Id==post.SenderId && i.Control=="agent") ||
            !a.Entries.Any(e=>e.InstanceId==post.SenderId && !e.Solo))
            throw new CatalogError("群资料、成员或人物控制权已变化，不能替原发言人重新生成。");
        if(target.Version>1 && (SourceRound(db,post.Id,target.Version) is not Guid source ||
            db.GroupRounds.Find(source) is not {State:"done"} adopted || adopted.InputId!=input.Id ||
            adopted.ConversationId!=a.Room.Id || adopted.RevisionId!=original.RevisionId || !ReceiptMatches(db,adopted,null)))
            throw new CatalogError("当前版本来源无法核实，不能重新生成。");
        return input;
    }

    public ChatRecord Record(Guid id,Guid message)=>Read(db=>{
        var a=Check(db,id);
        if(db.GroupPosts.Find(message) is not {} post || post.ConversationId!=id ||
            db.GroupVersions.Find(message,1) is not {} first)throw OldVersion();
        var active=ActiveVersions(db).SingleOrDefault(v=>v.MessageId==message);
        var editions=db.Set<GroupMessageChange>().Where(c=>c.MessageId==message && c.RoundId!=null)
            .OrderByDescending(c=>c.Previous).AsEnumerable()
            .Select(c=>new ChatEdition(c.Previous+1,c.Text!,c.Previous+1==active?.Number))
            .Append(new(1,first.Text,active?.Number==1)).ToArray();
        Guid? trigger=null;
        string? problem=active==null?"消息已停用。":null;
        if(active!=null && post.SenderId!=a.Room.UserId)
        {
            if(LifeChat.Available(db) && db.Set<LifeDelivery>().Find(message) is {Group:true})
                problem="主动发言没有原提问，不能重新生成。";
            else
            {
                try {trigger=RewriteInput(db,a,new(message,active.Number,a.Version.Number+a.Edits,a.Last)).Id;}
                catch(CatalogError error){problem=error.Message;}
            }
        }
        return new ChatRecord(trigger,editions,problem);
    });

    public GroupRemoved[] Disabled(Guid id)=>Read(db=>{
        Check(db,id);
        return (from c in db.Set<GroupMessageChange>() join p in db.GroupPosts on c.MessageId equals p.Id
            join v in db.GroupVersions on p.Id equals v.MessageId
            where c.ConversationId==id && c.RoundId==null orderby p.Sequence descending
            select new GroupRemoved(p.Id,p.Sequence,v.Label)).ToArray();
    });

    static CatalogError LostCandidate()=>new("候选已失效，原消息和费用不变。请核对本群的最新状态。");
    static GroupRound PendingEdit(Store db,Access a,Guid round,ChatTarget target)
    {
        if(db.GroupRounds.Find(round) is not {State:"candidate",TaskId:Guid task,Total:1} t ||
            t.ConversationId!=a.Room.Id || db.Set<GroupRequest>().Find(round) is not {} q ||
            q.MessageId!=target.MessageId || q.Version!=target.Version || q.InputId!=t.InputId ||
            q.ConversationId!=a.Room.Id || q.InputId!=RewriteInput(db,a,target).Id ||
            db.ModelCalls.Find(task) is not {ResultState:"candidate"} || !ReceiptMatches(db,t,null) ||
            !Current(db,Owner(t,q.Online)))throw LostCandidate();
        return t;
    }

    sealed record PendingBody(GroupAlternative Item,ModelCall Task);

    PendingBody? ReadAlternative(Store db,Access a)
    {
        var t=db.GroupRounds.SingleOrDefault(t=>t.ConversationId==a.Room.Id && t.State=="candidate");
        if(t?.TaskId is not Guid task || db.Set<GroupRequest>().Find(t.Id) is not {MessageId:Guid message} q)return null;
        var target=new ChatTarget(message,q.Version,a.Version.Number+a.Edits,a.Last);
        CallResult result;
        try
        {
            PendingEdit(db,a,t.Id,target);
            Checkpoint?.Invoke("reading-candidate",t.Id);
            result=Executor(q.Online).Store.Read(db,task);
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return null;}
        if(result.Body.State==BodyState.Unavailable)throw new CatalogError(result.Body.Notice);
        var speaker=db.GroupPosts.Find(message)!.SenderId;
        if(result.Task.ResultState!="candidate" || result.Body.State!=BodyState.Available ||
            GroupProtocol.Parse(result.Reply,[speaker]) is not [var line])return null;
        return new(new(t.Id,target,line.Text),result.Task);
    }

    public GroupAlternative? Candidate(Guid id)
    {
        var body=Read(db=>ReadAlternative(db,Check(db,id,true)));
        if(body==null)return null;
        // 正文不在 WAL 内。分片读取期间可能已撤权、停用或采纳，返回之前换快照复核。
        return Read(db=>{
            var a=Check(db,id,true);
            try
            {
                var t=PendingEdit(db,a,body.Item.RoundId,body.Item.Target);
                return t.TaskId==body.Task.Id && db.ModelCalls.Find(body.Task.Id)==body.Task?body.Item:null;
            }
            catch(CatalogError){return null;}
        });
    }

    public bool Discard(GroupStop cmd)
    {
        var task=Writes.Run<Guid?>(profile,db=>{
            Check(db,cmd.ConversationId,true);
            var t=db.GroupRounds.Find(cmd.RoundId);
            if(t?.ConversationId!=cmd.ConversationId || t.TaskId==null ||
                db.Set<GroupRequest>().Find(t.Id)?.MessageId==null ||
                t.State is not ("candidate" or "stopped" or "stale"))throw LostCandidate();
            // 停止或失效也可能发生在收件前，不能删除仍在追加的临时正文。
            if(t.State!="candidate")return null;
            Finish(db,t,"stopped");
            return t.TaskId.Value;
        });
        if(task!=null)CallJournal.Remove(CallJournal.FileName(profile,task.Value));
        _=Signal();
        return true;
    }

    static ChatImpact InspectChange(Store db,ChatRevision edit,out GroupRound? candidate)
    {
        var a=Check(db,edit.ConversationId,true);
        var post=ActivePost(db,a,edit.Target);
        candidate=edit.Candidate is Guid id?PendingEdit(db,a,id,edit.Target):null;
        var later=from p in db.GroupPosts join v in ActiveVersions(db) on p.Id equals v.MessageId
            where p.ConversationId==a.Room.Id && p.Sequence>post.Sequence select p;
        int inputs=later.Count(p=>p.SenderId==a.Room.UserId),replies=later.Count(p=>p.SenderId!=a.Room.UserId);
        var pending=db.GroupRounds.Where(t=>t.ConversationId==a.Room.Id &&
            (t.State=="waiting" || t.State=="sending" || t.State=="candidate")).OrderBy(t=>t.Id).ToArray();
        bool invalidates=pending.Any(t=>t.Id!=edit.Candidate);
        var token=inputs+replies==0 && !invalidates && Archives.Epoch(db,"group",a.Room.Id)==null?null:CallPlan.Hash(new {
            edit.OperationId,edit.ConversationId,edit.Target,edit.Candidate,a.Stamp,inputs,replies,pending});
        return new(token,inputs,replies,invalidates);
    }

    public ChatImpact Impact(ChatRevision edit)=>Read(db=>InspectChange(db,edit,out _));

    static ChatStatus EditStatus(Store db,ChatRevision edit)
    {
        Check(db,edit.ConversationId);
        if(edit.OperationId==Guid.Empty || edit.Target==null || db.GroupOperations.Find(edit.OperationId)!=null ||
            db.GroupRounds.Find(edit.OperationId)!=null || db.GroupRevisions.Find(edit.OperationId)!=null ||
            db.ModelCalls.Any(m=>m.OperationId==edit.OperationId))return new("rejected");
        var c=db.Set<GroupMessageChange>().Find(edit.OperationId);
        return new(c==null?"unknown":c.ConversationId==edit.ConversationId && c.Digest==CallPlan.Hash(edit)?"committed":"rejected");
    }

    public ChatStatus RevisionStatus(ChatRevision edit)=>Read(db=>EditStatus(db,edit));

    public ChatImpact Revise(ChatRevision edit)
    {
        // 临时正文只在锁外读取。写入时核对同一份收件、任务及其全部发言依赖。
        PendingBody? body=null;
        Guid? consumed=null;
        if(edit.Candidate!=null && RevisionStatus(edit).State=="unknown")
        {
            try {body=Read(db=>ReadAlternative(db,Check(db,edit.ConversationId,true)));}
            catch(CatalogError)
            {
                // 同一操作可能已在另一窗口提交并正在清理正文。只承认匹配的持久回执。
                if(RevisionStatus(edit).State=="committed")return new(null,0,0,false,true);
                throw;
            }
        }
        var result=Writes.Run(profile,db=>{
            switch(EditStatus(db,edit).State)
            {
                case "committed":return new ChatImpact(null,0,0,false,true);
                case "rejected":throw Duplicate();
            }
            var impact=InspectChange(db,edit,out var candidate);
            if(impact.Confirmation!=edit.Confirmation)throw new CatalogError("影响范围已变化，请重新核对。");
            if(candidate!=null && (body==null || body.Item.RoundId!=candidate.Id || body.Item.Target!=edit.Target ||
                candidate.TaskId!=body.Task.Id || db.ModelCalls.Find(body.Task.Id)!=body.Task))throw LostCandidate();
            var target=edit.Target;
            var number=db.Set<GroupRequest>().Where(q=>q.ConversationId==edit.ConversationId).Max(q=>(long?)q.Number)??0;
            var change=new GroupMessageChange(edit.OperationId,edit.ConversationId,target.MessageId,target.Version,
                target.History,number,edit.Candidate,body?.Item.Text,CallPlan.Hash(edit));
            var connection=(SqliteConnection)db.Database.GetDbConnection();
            connection.CreateFunction<string,string,int,string?,string?,string,bool>("verify_group_change",(op,m,v,r,text,digest)=>
                Guid.Parse(op)==change.OperationId && Guid.Parse(m)==change.MessageId && v==change.Previous &&
                (r==null?null:(Guid?)Guid.Parse(r))==change.RoundId && text==change.Text && digest==change.Digest);
            db.Set<GroupMessageChange>().Add(change);
            db.SaveChanges();
            if(candidate!=null)
            {
                Finish(db,candidate,"done");
                db.SaveChanges();
                consumed=candidate.TaskId;
            }
            Invalidate(db,edit.ConversationId,"stale");
            Checkpoint?.Invoke("revising",edit.OperationId);
            return impact with {Committed=true};
        });
        if(consumed!=null)CallJournal.Remove(CallJournal.FileName(profile,consumed.Value));
        _=Signal();
        return result;
    }
}
