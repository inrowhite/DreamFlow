using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace DreamFlow.Core;

public record ChatSend(Guid OperationId,Guid ConversationId,Guid MessageId,long Revision,string Text,
    Guid? Retry=null,decimal? Approved=null,Guid? Budget=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Mode=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Guid? Preview=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Guid? Cost=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ChatTarget? Rewrite=null);
public record ChatReceipt(Guid? TurnId,decimal? Estimate=null,Guid? Budget=null,string? Currency=null);
public record ChatStatus(string State,Guid? TurnId=null);
public record ChatProgress(Guid Id,Guid MessageId,string State,string Text,string Notice,string? Charge,bool CanRetry=true,string Mode="demo",Guid? Target=null);
public record ChatStop(Guid ConversationId,Guid TurnId);

public sealed partial class PrivateChat
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,byte> pacing=new();
    internal Action<string,Guid>? Checkpoint { get; init; }
    // 专项验证可在同一事务写入合成事件及日程。生产私聊没有日程调度。
    internal Func<Store,ChatTurn,bool>? CheckEffects { get; init; }
    internal Action<Store,ChatTurn>? WriteEffects { get; init; }
    internal bool Stream { get; init; }=true;

    internal static void Advance(Store db,Guid actorId)
    {
        if(db.ChatStates.Find(actorId) is { } state)
            db.Entry(state).Property(s=>s.Epoch).CurrentValue=state.Epoch+1;
        else db.ChatStates.Add(new(actorId,1));
    }

    static string Dependencies(Store db,ChatThread room,bool runtime=true)
    {
        var b=db.Branches.Find(room.BranchId)!;
        var w=db.Worlds.Find(b.WorldId)!;
        var actor=db.Instances.Find(room.ActorId)!;
        var user=db.Instances.Find(room.UserId)!;
        if(w.Archived || Archives.Own(db,"private",room.Id) || Archives.Paused(db,actor) || actor.Control!="agent" || user.Control!="user" ||
            LifeContact.Evaluate(db,b.Id,actor,user).Clock==null) return "";
        var members=db.ConversationMembers.Where(m=>m.ConversationId==room.Id).OrderBy(m=>m.Id)
            .Select(m=>new{m.Id,m.InstanceId}).ToArray();
        var relations=db.InitialRelations.Where(r=>r.FromId==actor.Id && r.ToId==user.Id ||
            r.FromId==user.Id && r.ToId==actor.Id).OrderBy(r=>r.Id).ToArray();
        return Archives.Bind(db,"private",room.Id,CallPlan.Hash(new {b.Id,b.Revision,b.Generation,w.Archived,room.ActorId,room.UserId,
            actor.CardRevisionId,actor.AuthorizationRevision,actor.EnvironmentId,actor.Alias,
            Identity=user.AuthorizationRevision,Me=Myself(db,user),user.Participation,
            UserEnvironment=user.EnvironmentId,Epoch=runtime?db.ChatStates.Find(actor.Id)?.Epoch??0:0,
            members,relations,room.Label}));
    }

    static bool Current(Store db,ChatThread room,ChatTurn turn) =>
        turn.ConversationId==room.Id && turn.Number==room.Turn && turn.State=="waiting" &&
        turn.History==room.History && db.ConversationScopes.Find(room.Id)!.LastSequence==(Regeneration(db,turn)?.Last??turn.Sequence) &&
        db.ChatMessages.Find(turn.MessageId) is {Disabled:false} m && m.SenderId==room.UserId &&
        m.ConversationId==room.Id && m.Mode==turn.Mode && turn.Dependencies.Length>0 && Fresh(db,room,turn);

    internal static bool Current(Store db,CallOwner owner) =>
        owner.ObjectId is Guid id && owner.ObjectRevision is Guid turnId &&
        db.ChatThreads.Find(id) is {} room && db.ChatTurns.Find(turnId) is {} turn &&
        turn.Dependencies==owner.Selection && Current(db,room,turn);

    static ChatLine[] Context(Store db,ChatThread room,string? pending,long? before=null)
    {
        var recent=Lines(db,room.Id,0,before,true).Take(pending==null?6:5).ToArray().Reverse();
        var lines=recent.Select(m=>new ChatLine(m.Mine?"user":"assistant",m.Text)).ToList();
        if(pending!=null) lines.Add(new("user",pending));
        return [new("system","本地模拟对话，仅扮演"+room.Label+"。"),..lines];
    }

    static Quote Estimate(Store db,Billing ledger,ChatLine[] lines,Guid id) =>
        Billing.Calculate(db,new(id,Guid.Empty,"demo",lines.Sum(s=>8+Agents.Tokens(s.Content)),256,false),ledger.Settings(db));

    static CallPlan Plan(Store db,ChatTurn turn,Billing ledger,Guid charge,bool stream)
    {
        var room=db.ChatThreads.Find(turn.ConversationId)!;
        if(!Current(db,room,turn)) throw Changed();
        var rewrite=Regeneration(db,turn);
        var lines=Context(db,room,null,rewrite==null?null:turn.Sequence+1);
        var quote=Estimate(db,ledger,lines,charge);
        var owner=new CallOwner(CallPurpose.LocalChat,"actor",Guid.Empty,turn.Dependencies,room.Id,ObjectRevision:turn.Id);
        var request=new CompletionRequest(Agents.Demo,Guid.Empty,"本机内存",lines,0,false,stream,false,
            quote.Request.Output,false,"actor",rewrite==null?"chat":"rewrite/"+turn.Attempt,quote.Request.Input);
        return new(turn.Id,owner,request,quote);
    }

    internal static void Verify(Store db,CallPlan plan,bool online,Billing? ledger)
    {
        if(online && ledger!=null && plan.Owner.Purpose==CallPurpose.OnlineChat && plan.Creation==null)
        {
            VerifyOnline(db,plan,ledger);
            return;
        }
        if(online || plan.Owner.Purpose!=CallPurpose.LocalChat || ledger==null || plan.Creation!=null || db.ChatTurns.Find(plan.OperationId) is not {} turn ||
            Plan(db,turn,ledger,plan.Quote.Request.Id,plan.Request.Stream).Digest!=plan.Digest) throw Changed();
    }

    static ChatMessage Append(Store db,ChatThread room,Guid id,string text,Guid? result,string mode,long? story=null)
    {
        var mine=result==null;
        var sender=db.Instances.Find(mine?room.UserId:room.ActorId)!;
        var appearance=Picture(db,room,mine);
        var scope=db.ConversationScopes.Find(room.Id)!;
        var next=scope.LastSequence+1;
        db.Entry(scope).Property(s=>s.LastSequence).CurrentValue=next;
        var message=new ChatMessage(id,room.Id,next,sender.Id,DateTimeOffset.UtcNow,result,StoryTime:story,Mode:mode);
        db.ChatMessages.Add(message);
        db.ChatVersions.Add(new(id,1,text,mine?Myself(db,sender):room.Label,sender.CardRevisionId,
            appearance?.Id,appearance?.Avatar??appearance?.Portrait));
        return message;
    }

    // 只核对原请求。没有回执时原请求可能仍在执行，不能据此推断尚未发送。
    public ChatStatus Status(ChatSend command)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        var op=db.ChatOperations.Find(command.OperationId);
        if(op==null)return new("unknown");
        if(op.Digest!=CallPlan.Hash(command))return new("rejected");
        var turn=db.ChatTurns.Find(op.Target);
        if(turn==null || turn.ConversationId!=command.ConversationId || turn.MessageId!=command.MessageId ||
            db.ChatThreads.Find(turn.ConversationId) is not {Kind:"private",Mode:"demo"})return new("unknown");
        return new("committed",turn.Id);
    }

    // 查询仍然未知时，只有显式放弃才能销毁未消费的在线预览。
    // 与输入提交共用写入锁。若原请求已经抢先提交，只报告该操作已生效。
    public ChatStatus Withdraw(ChatSend command)=>Writes.Run(profile,db=>{
        Room(db,command.ConversationId);
        if(command.Mode!="online" || command.Preview is not Guid id || command.OperationId==Guid.Empty)throw Changed();
        if(Replay(db,command.OperationId,CallPlan.Hash(command)) is Guid prior)return new ChatStatus("committed",prior);
        lock(previews)
        {
            if(previews.TryGetValue(id,out var item))
            {
                var query=item.Query;
                if(query.Choice.ConversationId!=command.ConversationId || query.Text!=command.Text ||
                    query.Revision!=command.Revision || query.Retry!=command.Retry || query.Rewrite!=command.Rewrite)throw Changed();
                previews.Remove(id);
            }
        }
        return new ChatStatus("withdrawn");
    });

    public ChatReceipt Send(ChatSend command)
    {
        var mode=command.Mode??"demo";
        if(mode is not ("demo" or "online") || (mode=="online")!=command.Preview.HasValue ||
            mode=="demo" && command.Cost!=null) throw Changed();
        Guid? cancel=null;
        var cancelMode="demo";
        CallPlan? request=null;
        var delay=TimeSpan.Zero;
        var receipt=Writes.Run(profile,db=>{
            var digest=CallPlan.Hash(command);
            if(Replay(db,command.OperationId,digest) is Guid prior) return new ChatReceipt(prior);
            var room=Room(db,command.ConversationId,true);
            if(command.MessageId==Guid.Empty) throw Changed();
            var old=db.ChatTurns.SingleOrDefault(t=>t.ConversationId==room.Id && t.Number==room.Turn);
            var input=mode=="online"?OnlineDraft(db,room):db.ChatInputs.Find(room.Id)!;
            var prepared=command.Preview is Guid key?Review(db,key):null;
            int attempt=0;
            ChatMessage? original=null;
            if(command.Rewrite is {} target)
            {
                if(command.Text!="" || command.Retry!=null || input.Revision!=command.Revision ||
                    old?.State=="waiting" && Progress(db,room)?.State is "waiting" or "candidate")throw Changed();
                var access=prepared==null?null:Resolve(db,room,prepared.Query.Choice).Access;
                original=Trigger(db,room,target,mode,access);
                if(original.Id!=command.MessageId)throw Changed();
                attempt=db.ChatTurns.Where(t=>t.MessageId==original.Id).Max(t=>t.Attempt)+1;
            }
            else if(command.Retry is Guid previous)
            {
                if(input.Revision!=command.Revision || old==null || Regeneration(db,old)!=null || old.Mode!=mode || old.Id!=previous || old.MessageId!=command.MessageId ||
                    old.State is not ("failed" or "stopped" or "stale") || command.Text!="" ||
                    old.TaskId is Guid job && CallStore.NeedsReview(db,job) ||
                    db.ChatMessages.Find(old.MessageId)!.Disabled || old.History!=room.History ||
                    db.ConversationScopes.Find(room.Id)!.LastSequence!=old.Sequence) throw Changed();
                attempt=old.Attempt+1;
            }
            else
            {
                if(string.IsNullOrWhiteSpace(command.Text) || command.Text.Length>8000) throw new CatalogError("请输入 1 至 8000 字。");
                if(db.ChatMessages.Find(command.MessageId) is {} saved)
                {
                    if(saved.Disabled || mode=="online" || saved.Mode!=mode || saved.ConversationId!=room.Id || saved.SenderId!=room.UserId ||
                        db.CurrentVersions.SingleOrDefault(v=>v.MessageId==saved.Id)?.Text!=command.Text) throw Changed();
                    var initial=db.ChatTurns.Single(t=>t.MessageId==saved.Id && t.Attempt==0);
                    db.ChatOperations.Add(new(command.OperationId,digest,initial.Id));
                    return new ChatReceipt(initial.Id);
                }
                if(input.Revision!=command.Revision) throw Changed();
            }
            var dependencies=prepared?.Plan.Owner.Selection??Dependencies(db,room);
            if(dependencies=="") throw Changed();
            var quote=prepared?.Plan.Quote??Estimate(db,engine.Ledger,Context(db,room,attempt==0?command.Text:null,original?.Sequence+1),Guid.NewGuid());
            if(prepared!=null)live!.Ledger.CheckOnline(db,quote);
            if(prepared!=null && (prepared.Query.Choice.ConversationId!=command.ConversationId ||
                prepared.Query.Text!=command.Text || prepared.Query.Revision!=command.Revision ||
                prepared.Query.Retry!=command.Retry || prepared.Query.Rewrite!=command.Rewrite || command.Approved!=null || command.Budget!=null))throw Changed();
            if(quote.NeedsConfirmation && (prepared!=null?command.Cost==null:
                command.Approved!=quote.Estimate || command.Budget!=quote.BudgetRevision))
                return new ChatReceipt(null,quote.Estimate,quote.BudgetRevision,quote.Price.Accounting);
            if(prepared!=null)Permit(db,room,prepared,command,digest);
            if(old?.State=="waiting")
            {
                cancel=old.TaskId;
                cancelMode=old.Mode;
                Invalidate(db,old);
            }
            var sequence=db.ConversationScopes.Find(room.Id)!.LastSequence;
            if(attempt==0)
            {
                sequence=Append(db,room,command.MessageId,command.Text,null,mode).Sequence;
                var cleared=input with {Revision=input.Revision+1,Text="",Caret=0,AlignEnd=true};
                if(prepared!=null)SaveOnline(db,cleared);
                else db.Entry(input).CurrentValues.SetValues(cleared);
            }
            var turn=new ChatTurn(prepared?.Plan.OperationId??Guid.NewGuid(),room.Id,room.Turn+1,command.MessageId,attempt,original?.Sequence??sequence,
                room.History,dependencies,"waiting",Mode:mode);
            db.Entry(room).Property(r=>r.Turn).CurrentValue=turn.Number;
            db.ChatTurns.Add(turn);
            if(prepared==null)db.ChatOperations.Add(new(command.OperationId,digest,turn.Id));
            db.SaveChanges();
            if(command.Rewrite is {} replacement)
            {
                db.ChatRegenerations.Add(new(turn.Id,replacement.MessageId,replacement.Version,sequence));
                db.SaveChanges();
            }
            request=prepared?.Plan??Plan(db,turn,engine.Ledger,quote.Request.Id,Stream);
            if(request.Quote!=quote) throw Changed();
            if(command.Rewrite==null)delay=LifeService.Pace(db,room.BranchId,room.Id,room.ActorId);
            return new ChatReceipt(turn.Id);
        });
        if(request==null) return receipt;
        if(command.Preview is Guid used)lock(previews)previews.Remove(used);
        if(cancel is Guid task)Executor(cancelMode).Stop(task);
        Signal();
        try
        {
            Checkpoint?.Invoke("input",request.OperationId);
            Executor(mode).Submit(request,mode=="online" || request.Quote.NeedsConfirmation,
                text=>!string.IsNullOrWhiteSpace(text) && text.Length<=8000,
                evt=>{
                    // 混合回复只显示等待状态，不让流式片段先于候选送达。停止后仍可查看已保存的草稿。
                    if(delay>TimeSpan.Zero && evt.Stage=="sent")pacing[request.OperationId]=0;
                    if(evt.Stage=="interrupted")pacing.TryRemove(request.OperationId,out _);
                    Checkpoint?.Invoke(evt.Stage,request.OperationId);
                },notify,
                (evt,stop)=>Deliver(request.OperationId,evt,delay,stop));
        }
        catch(Exception error) when(error is CatalogError or DbUpdateException or SqliteException or IOException or UnauthorizedAccessException)
        {
            // 输入事务已经提交。只有能确认任务未建立时才结束等待，不重新发送。
            try { Finish(request.OperationId); }
            finally { Signal(); }
            if(error is not CatalogError)throw;
        }
        return receipt;
    }

    async Task Deliver(Guid turn,CallEvent evt,TimeSpan delay,CancellationToken stop)
    {
        try
        {
            Checkpoint?.Invoke(evt.Stage,turn);
            if(delay>TimeSpan.Zero && evt.ResultState=="candidate")
            {
                Checkpoint?.Invoke("pacing-chat",turn);
                try {await Task.Delay(delay,stop);}
                catch(OperationCanceledException) when(stop.IsCancellationRequested){ }
            }
            // 插话、停止、接管、归档和撤权都会改变下方短事务内的资格。等待期间不持有数据库连接。
            Finish(turn);
        }
        finally {pacing.TryRemove(turn,out _);}
    }

    void Signal()
    {
        if(notify!=null) _=SendNotice();
        async Task SendNotice()
        {
            try { await notify!(); }
            catch(Exception) { /* 断线后按持久状态恢复。 */ }
        }
    }
    public bool Stop(ChatStop command)
    {
        var (changed,task,mode)=Writes.Run(profile,db=>{
            var room=Room(db,command.ConversationId);
            var turn=db.ChatTurns.Find(command.TurnId)??throw Changed();
            if(turn.ConversationId!=room.Id) throw Changed();
            if(turn.State!="waiting" || room.Turn!=turn.Number) return (false,(Guid?)null,turn.Mode);
            if(Regeneration(db,turn)!=null && turn.TaskId is Guid job && db.ModelCalls.Find(job) is {ResultState:"candidate"} call)
                db.Entry(call).Property(c=>c.ResultState).CurrentValue="stale";
            db.Entry(turn).Property(t=>t.State).CurrentValue="stopped";
            return (true,turn.TaskId,turn.Mode);
        });
        if(task.HasValue)Executor(mode).Stop(task.Value);
        if(changed) Signal();
        return changed;
    }

    // 读取临时正文在写事务外。正式提交和结果去重在同一事务内完成。
    internal void Finish(Guid id)
    {
        using var read=new Store(profile.Database);
        var snapshot=read.ChatTurns.Find(id)??throw Changed();
        if(snapshot.State=="applied")return;
        CallResult? result=null;
        if(snapshot.TaskId is Guid key)
        {
            bool flagged=CallStore.NeedsReview(read,key);
            if(!flagged)
            {
                try { result=Executor(snapshot.Mode).Store.Read(key); }
                catch(Exception e) when(CallStore.IsDataError(e)){ flagged=true; }
            }
            if(flagged)
            {
                if(snapshot.State!="waiting" && CallStore.NeedsReview(read,key))return;
                Writes.Run(profile,db=>{
                    var turn=db.ChatTurns.Find(id)!;
                    if(turn.TaskId!=key || turn.State=="applied")return false;
                    CallStore.FlagReview(db,key);
                    if(turn.State=="waiting")db.Entry(turn).Property(t=>t.State).CurrentValue="stale";
                    return true;
                });
                return;
            }
        }
        if(result!=null && result.Task.Stage!="finished") return;
        Checkpoint?.Invoke("before-chat",id);
        bool applied=Writes.Run(profile,db=>{
            var turn=db.ChatTurns.Find(id)!;
            if(turn.TaskId!=snapshot.TaskId || turn.State=="applied") return false;
            var room=db.ChatThreads.Find(turn.ConversationId)!;
            var call=turn.TaskId is Guid task?db.ModelCalls.Find(task):null;
            bool candidate=call?.ResultState=="candidate" && call.Receipt==result?.Task.Receipt &&
                call.OperationId==turn.Id && result?.Charge.Details.Origin?.Owner.Purpose==(turn.Mode=="online"?CallPurpose.OnlineChat:CallPurpose.LocalChat);
            if(candidate && result!.Body.State==BodyState.Unavailable)return false;
            var current=Current(db,room,turn);
            bool accept=candidate && result!.Body.State==BodyState.Available && current &&
                result.Task.ResultState=="candidate" && CheckEffects?.Invoke(db,turn)!=false;
            // 等待作者明确采纳。进程重启、费用结算和通知重放均不能替换原回复。
            if(accept && Regeneration(db,turn)!=null)return false;
            if(accept)
            {
                Append(db,room,Guid.NewGuid(),result!.Reply,call!.ResultId,turn.Mode);
                Advance(db,room.ActorId);
                WriteEffects?.Invoke(db,turn);
                Checkpoint?.Invoke("writing-chat",id);
                // 仍在同一事务内。先由数据库核对候选及当前轮次，随后再把两者置为已提交。
                db.SaveChanges();
            }
            if(candidate) db.Entry(call!).Property(c=>c.ResultState).CurrentValue=accept?"applied":"stale";
            if(turn.State=="waiting")
                db.Entry(turn).Property(t=>t.State).CurrentValue=accept?"applied":
                    !current || candidate || call?.ResultState=="stale"?"stale":"failed";
            return accept;
        },()=>Checkpoint?.Invoke("saved-chat",id));
        if(applied)
        {
            Checkpoint?.Invoke("committed-chat",id);
            CallJournal.Remove(CallJournal.FileName(profile,result!.Task.Id));
        }
    }
    public void Recover()
    {
        using var db=new Store(profile.Database);
        foreach(var id in db.ChatTurns.Where(t=>t.State=="waiting" ||
            db.ModelCalls.Any(c=>c.Id==t.TaskId && c.ResultState=="candidate")).Select(t=>t.Id).ToArray())
            Finish(id);
    }

    ChatProgress? Progress(Store db,ChatThread room)
    {
        var turn=db.ChatTurns.SingleOrDefault(t=>t.ConversationId==room.Id && t.Number==room.Turn);
        if(turn==null || turn.State=="applied") return null;
        ChatProgress Review()=>new(turn.Id,turn.MessageId,"stale","","该轮记录异常，请核对流水。已保留用户消息。",null,false,turn.Mode);
        if(turn.TaskId is Guid key && CallStore.NeedsReview(db,key))return Review();
        var rewrite=Regeneration(db,turn);
        bool latest=db.ConversationScopes.Find(room.Id)!.LastSequence==(rewrite?.Last??turn.Sequence);
        bool visible=latest && turn.History==room.History && Fresh(db,room,turn)
            && db.ChatMessages.Find(turn.MessageId) is {Disabled:false};
        var call=turn.TaskId is Guid task?db.ModelCalls.Find(task):null;
        var charge=call==null?null:db.Charges(turn.Mode=="online").Find(call.ChargeId);
        var state=visible?turn.State:"stale";
        if(call!=null && Executor(turn.Mode).InterruptedCall(call))
            return new(turn.Id,turn.MessageId,state,"",ModelCallExecutor.Interrupted,charge?.State,false,turn.Mode);
        if(visible && state=="waiting" && pacing.ContainsKey(turn.Id))
            return new(turn.Id,turn.MessageId,state,"","对方正在准备回复…",charge?.State,false,turn.Mode);
        var text="";
        if(visible && state!="stale" && call!=null)
        {
            CallBody body;
            try { body=Executor(turn.Mode).Store.Read(db,call.Id).Body; }
            catch(Exception e) when(CallStore.IsDataError(e)){return Review();}
            if(body.State==BodyState.Available && !(rewrite!=null && state=="stopped" && call.ResultState=="stale"))text=body.Text;
            if(rewrite!=null && call.Stage=="finished" && state=="waiting" && body.State!=BodyState.Unavailable)
                state=call.ResultState=="candidate" && body.State==BodyState.Available?"candidate":"stale";
            if(state=="waiting" && call.Stage=="finished" && body.State==BodyState.Unavailable)
                return new(turn.Id,turn.MessageId,state,"","回复暂时无法读取。解除文件占用后重启核对，请勿重复发送。",charge?.State,false,turn.Mode);
        }
        string notice=state switch {
            "candidate"=>"候选已生成，原回复仍有效。采纳不会再次计费。",
            "stopped" when rewrite!=null=>"已停止或放弃候选，原回复未变。",
            "stopped"=>"已停止，片段未发送。",
            "stale"=>"人物或会话状态已更新，本次回复未发送。",
            "failed" when rewrite!=null && call==null=>"未能开始重生成，请核对配置和预算。原回复未变。",
            "failed" when turn.Mode=="online" && call==null=>"消息已保存，在线任务未建立，请核对配置和预算后手动重试。",
            "failed" when turn.Mode=="online"=>OnlineNotice(call!,charge),
            "failed" when rewrite!=null=>"未收到完整候选，原回复未变。",
            "failed" when call==null=>"消息已保存，未能开始模拟。请核对模拟预算后重试。",
            "failed"=>"未收到完整回复，已保存你的消息。",
            _=>turn.Mode=="online"?"正在生成在线回复…":"正在生成模拟回复…"
        };
        return new(turn.Id,turn.MessageId,state,text,notice,charge?.State,latest && rewrite==null && turn.History==room.History,turn.Mode,rewrite?.MessageId);
    }
}
