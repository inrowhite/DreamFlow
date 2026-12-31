using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record ChatTarget(Guid MessageId,int Version,long History,long Last);
public record ChatRevision(Guid OperationId,Guid ConversationId,ChatTarget Target,Guid? Candidate=null,string? Confirmation=null);
public record ChatImpact(string? Confirmation,int Inputs,int Replies,bool Invalidates,bool Committed=false);
public record ChatEdition(int Version,string Text,bool Current);
public record ChatRecord(Guid? Trigger,ChatEdition[] Editions,string? Problem);

public sealed partial class PrivateChat
{
    static ChatRegeneration? Regeneration(Store db,ChatTurn t) =>
        t.Attempt==0 || !db.HasRevisions ? null : db.ChatRegenerations.Find(t.Id);

    static ChatMessage TargetMessage(Store db,ChatThread room,ChatTarget target)
    {
        if(room.History!=target.History || db.ConversationScopes.Find(room.Id)!.LastSequence!=target.Last ||
            db.ChatMessages.Find(target.MessageId) is not {Disabled:false} m || m.ConversationId!=room.Id ||
            !db.CurrentVersions.Any(v=>v.MessageId==m.Id && v.Number==target.Version))throw Changed();
        return m;
    }

    // 首版指向初次采用的结果。后续版本按明确替换记录追溯，不能借首版账目证明新版。
    static ChatTurn? Origin(Store db,ChatMessage m,int version)
    {
        if(m.ResultId==null)return version==1?db.ChatTurns.SingleOrDefault(t=>t.MessageId==m.Id && t.Attempt==0):null;
        var id=version==1?db.ModelCalls.SingleOrDefault(c=>c.ResultId==m.ResultId)?.OperationId:
            db.ChatChanges.SingleOrDefault(c=>c.MessageId==m.Id && c.Previous==version-1)?.TurnId;
        if(id==null || db.ChatTurns.Find(id) is not {State:"applied",TaskId:Guid task} turn ||
            turn.Sequence+1!=m.Sequence || turn.Mode!=m.Mode || turn.ConversationId!=m.ConversationId ||
            db.ModelCalls.Find(task) is not {ResultState:"applied"} call || call.OperationId!=turn.Id ||
            CallStore.NeedsReview(db,task))return null;
        try
        {
            if(turn.Mode=="online")return PriorScope(db,turn)==null?null:turn;
            var row=db.Charges(false).Find(call.ChargeId);
            if(row==null || !CallStore.Matches(call,row,false) ||
                row.Details.Origin?.Owner!=new CallOwner(CallPurpose.LocalChat,"actor",Guid.Empty,
                    turn.Dependencies,turn.ConversationId,ObjectRevision:turn.Id))return null;
            return turn;
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return null;}
    }

    static ChatMessage Trigger(Store db,ChatThread room,ChatTarget target,string mode,ChatAccess? access=null)
    {
        var reply=TargetMessage(db,room,target);
        if(reply.SenderId!=room.ActorId || reply.Mode!=mode || Origin(db,reply,target.Version) is not {} turn ||
            db.ChatMessages.Find(turn.MessageId) is not {Disabled:false,ResultId:null} input ||
            input.SenderId!=room.UserId || input.Mode!=mode || input.ConversationId!=room.Id ||
            Origin(db,input,1) is not {} original)
            throw new CatalogError("原提问已停用或来源无法核实，不能重新生成。");
        if(mode=="online" && (access==null || !CanReuse(db,turn,access) || !CanReuse(db,original,access)))
            throw new CatalogError("原提问或回复已不在当前外发许可内。请另发新消息。");
        return input;
    }

    public ChatRecord Record(Guid id,Guid message)
    {
        using var db=new Store(profile.Database);
        using var tx=db.ReadSnapshot();
        var room=Room(db,id);
        if(db.ChatMessages.Find(message) is not {} m || m.ConversationId!=room.Id ||
            db.Instances.Find(room.UserId)?.Control!="user")throw Changed();
        var editions=db.ChatVersions.Where(v=>v.MessageId==message).OrderByDescending(v=>v.Number)
            .Select(v=>new ChatEdition(v.Number,v.Text,!m.Disabled &&
                !db.ChatChanges.Any(c=>c.MessageId==message && c.Previous==v.Number))).ToArray();
        var current=editions.SingleOrDefault(v=>v.Current);
        var trigger=current==null || m.ResultId==null?null:Origin(db,m,current.Version)?.MessageId;
        var problem=current==null?"消息已停用。":m.StoryTime!=null?"主动发言没有原提问，不能重新生成。":m.ResultId!=null &&
            (trigger==null || db.ChatMessages.Find(trigger) is not {Disabled:false})?"原提问已停用或来源无法核实。":null;
        return new(trigger,editions,problem);
    }

    internal static void Invalidate(Store db,ChatTurn turn)
    {
        db.Entry(turn).Property(t=>t.State).CurrentValue="stale";
        if(turn.TaskId is Guid task && db.ModelCalls.Find(task) is {ResultState:"candidate"} call)
            db.Entry(call).Property(c=>c.ResultState).CurrentValue="stale";
    }

    ChatImpact Inspect(Store db,ChatRevision edit,out ChatTurn? candidate,out ChatTurn? pending)
    {
        var room=Room(db,edit.ConversationId,true);
        var m=TargetMessage(db,room,edit.Target);
        var dependencies=Dependencies(db,room);
        var life=m.StoryTime!=null && edit.Candidate==null && edit.Target.Version==1 && LifeChat.Available(db) &&
            db.Set<LifeDelivery>().Any(d=>d.PrivateId==m.Id && d.ResultId==m.ResultId && d.RoomId==room.Id &&
                d.ActorId==m.SenderId && d.StoryTicks==m.StoryTime && d.Sequence==m.Sequence);
        if(dependencies=="" || !life && Origin(db,m,edit.Target.Version)==null)throw Changed();
        pending=db.ChatTurns.SingleOrDefault(t=>t.ConversationId==room.Id && t.Number==room.Turn && t.State=="waiting");
        candidate=null;
        if(edit.Candidate is Guid id)
        {
            if(pending==null || id!=pending.Id || !Current(db,room,pending) ||
                Regeneration(db,pending)?.MessageId!=m.Id || pending.TaskId is not Guid task ||
                CallStore.NeedsReview(db,task) || db.ModelCalls.Find(task) is not {ResultState:"candidate"})throw Changed();
            candidate=pending;
        }
        var later=db.ChatMessages.Where(x=>x.ConversationId==room.Id && !x.Disabled && x.Sequence>m.Sequence);
        int inputs=later.Count(x=>x.ResultId==null),replies=later.Count(x=>x.ResultId!=null);
        bool invalidates=pending!=candidate;
        var token=inputs+replies==0 && !invalidates && Archives.Epoch(db,"private",room.Id)==null ? null : CallPlan.Hash(new {
            edit.OperationId,edit.ConversationId,edit.Target,edit.Candidate,dependencies,room.Turn,
            Pending=pending?.Id,inputs,replies,Access=db.Settings.Find(AccessKey(room.Id))?.Value});
        return new(token,inputs,replies,invalidates);
    }

    public ChatImpact Impact(ChatRevision edit)
    {
        using var db=new Store(profile.Database);
        using var tx=db.ReadSnapshot();
        return Inspect(db,edit,out _,out _);
    }

    public ChatStatus RevisionStatus(ChatRevision edit)
    {
        using var db=new Store(profile.Database);
        var op=db.ChatOperations.Find(edit.OperationId);
        return new(op==null?"unknown":op.Target==edit.Target.MessageId && op.Digest==CallPlan.Hash(edit)?"committed":"rejected");
    }

    public ChatImpact Revise(ChatRevision edit)
    {
        if(RevisionStatus(edit).State=="committed")return new(null,0,0,false,true);
        CallResult? result=null;
        if(edit.Candidate is Guid id)
        {
            using var read=new Store(profile.Database);
            if(read.ChatTurns.Find(id) is not {TaskId:Guid key} turn || turn.ConversationId!=edit.ConversationId)throw Changed();
            try {result=Executor(turn.Mode).Store.Read(key);}
            catch(Exception e) when(CallStore.IsDataError(e)){throw Changed();}
            if(result.Body.State!=BodyState.Available || result.Task.ResultState!="candidate")
            {
                if(RevisionStatus(edit).State=="committed")return new(null,0,0,false,true);
                throw new CatalogError("候选已失效、过期或暂时无法读取。原消息和费用不变。");
            }
        }
        ChatTurn? cancel=null;
        var receipt=Writes.Run(profile,db=>{
            var digest=CallPlan.Hash(edit);
            if(Replay(db,edit.OperationId,digest)!=null)return new ChatImpact(null,0,0,false,true);
            var impact=Inspect(db,edit,out var candidate,out var pending);
            if(impact.Confirmation!=edit.Confirmation)throw new CatalogError("影响范围已变化，请重新核对。");
            var room=Room(db,edit.ConversationId);
            var target=edit.Target;
            var op=edit.OperationId;
            db.ChatOperations.Add(new(op,digest,target.MessageId));
            db.SaveChanges();
            var connection=(SqliteConnection)db.Database.GetDbConnection();
            connection.CreateFunction<string,string,int,string?,bool>("verify_chat_change",(o,m,v,t)=>
                Guid.Parse(o)==op && Guid.Parse(m)==target.MessageId && v==target.Version &&
                (t==null?null:(Guid?)Guid.Parse(t))==edit.Candidate);
            connection.CreateFunction("chat_body",()=>result?.Reply);
            connection.CreateFunction("chat_body_hash",()=>result?.Receipt?.BodyHash);
            if(candidate!=null && (result==null || candidate.TaskId!=result.Task.Id ||
                db.ModelCalls.Find(result.Task.Id)!=result.Task))throw Changed();
            db.ChatChanges.Add(new(op,target.MessageId,target.Version,target.History,edit.Candidate));
            db.SaveChanges();
            if(candidate!=null)
            {
                db.Entry(candidate).Property(t=>t.State).CurrentValue="applied";
                db.Entry(db.ModelCalls.Find(candidate.TaskId)!).Property(c=>c.ResultState).CurrentValue="applied";
            }
            else if(pending!=null)
            {
                cancel=pending;
                Invalidate(db,pending);
            }
            Advance(db,room.ActorId);
            Checkpoint?.Invoke("revising",op);
            return impact with {Committed=true};
        },()=>Checkpoint?.Invoke("revised",edit.OperationId));
        if(cancel?.TaskId is Guid task)Executor(cancel.Mode).Stop(task);
        if(result!=null)CallJournal.Remove(CallJournal.FileName(profile,result.Task.Id));
        Signal();
        return receipt;
    }
}
