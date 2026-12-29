using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record ChatCost(Guid Preview,decimal Estimate,Guid Budget);
public record ChatUsage(string Model,string Service,string State,decimal Estimate,decimal? Amount,string Currency,Meter? Tokens);
internal enum ChatEstimate { Preview3=1, Utf8=2 }
internal record ChatProof(ChatChoice Choice,long Revision,Guid? Retry,bool Stream,DateTimeOffset Expires,DateOnly Day,
    string Quote,string Operation,string Send,string? Cost,ChatEstimate Estimate=ChatEstimate.Preview3,ChatTarget? Rewrite=null);

public sealed partial class PrivateChat
{
    static string DraftKey(Guid id)=>$"chat.online.input.{id:N}";
    internal static ChatInput OnlineDraft(Store db,ChatThread room)=>
        Setting<ChatInput>(db,DraftKey(room.Id))??new(room.Id,room.UserId,0,"",0,0,true,"online");
    internal static void SaveOnline(Store db,ChatInput input)=>Workspace.Write(db,DraftKey(input.ConversationId),JsonSerializer.Serialize(input));

    ModelCallExecutor Executor(string mode)=>mode=="demo"?engine:live??throw Changed();

    public Guid ApproveCost(ChatCost approval)
    {
        using var db=new Store(profile.Database);
        using var tx=db.ReadSnapshot();
        var prepared=Review(db,approval.Preview);
        var q=prepared.Plan.Quote;
        if(!q.NeedsConfirmation || q.Estimate!=approval.Estimate || q.BudgetRevision!=approval.Budget)throw Changed();
        lock(previews)
        {
            if(previews.GetValueOrDefault(approval.Preview)!=prepared)throw Changed();
            var cost=Guid.NewGuid();
            previews[approval.Preview]=prepared with {Cost=cost};
            return cost;
        }
    }

    static readonly JsonSerializerOptions ProofOptions=new(){RespectRequiredConstructorParameters=true};
    static ChatProof Evidence(ChatPermit permit)=>JsonSerializer.Deserialize<ChatProof>(permit.Proof,ProofOptions)
        is {Choice:not null,Estimate:ChatEstimate.Preview3 or ChatEstimate.Utf8} proof ? proof : throw new InvalidDataException();

    static bool Bound(Store db,ChatPermit p,ChatTurn t)
    {
        var room=db.ChatThreads.Find(t.ConversationId);
        return t.Mode=="online" && room is {Kind:"private"} && room.BranchId==p.BranchId &&
            room.ActorId==p.ActorId && room.UserId==p.UserId && p.TurnId==t.Id && p.ConversationId==room.Id &&
            t.MessageId==p.MessageId && p.Selection==t.Dependencies &&
            db.ChatOperations.Find(p.OperationId) is {} op && op.Target==t.Id && op.Digest==Evidence(p).Operation &&
            db.ChatMessages.Find(t.MessageId) is {Mode:"online",ResultId:null} m &&
            m.ConversationId==room.Id && m.SenderId==room.UserId && m.Sequence==t.Sequence;
    }

    internal static bool OnlineOrigin(Store db,ModelCall call,ChatTurn turn,Attempt attempt)
    {
        if(db.ChatPermits.Find(turn.Id) is not {} p || !Bound(db,p,turn))return false;
        var proof=Evidence(p);
        return call.OnlineChargeId==p.ChargeId && call.Digest==p.Digest && call.OperationId==turn.Id &&
            attempt.Origin is {Approval:"explicit"} origin &&
            origin.Owner==new CallOwner(CallPurpose.OnlineChat,"actor",Guid.Empty,p.Selection,p.ConversationId,ObjectRevision:turn.Id) &&
            p.Provider==attempt.Quote.Request.Provider && p.Revision==attempt.Quote.ProviderRevision &&
            proof.Quote==CallPlan.Hash(attempt.Quote) && proof.Send is {Length:64} &&
            (!attempt.Quote.NeedsConfirmation || proof.Cost is {Length:64});
    }

    static string? PriorScope(Store db,ChatTurn turn)
    {
        try {return VerifiedScope(db,turn);}
        catch(Exception e) when(CallStore.IsDataError(e)){return null;}
    }

    static string? VerifiedScope(Store db,ChatTurn turn)
    {
        if(db.ChatPermits.Find(turn.Id) is not {} permit || !Bound(db,permit,turn))return null;
        if(turn.TaskId is Guid task)
        {
            var call=db.ModelCalls.Find(task);
            if(call==null || CallStore.NeedsReview(db,task) || db.Charges(true).Find(permit.ChargeId) is not {} row ||
                !CallStore.Matches(call,row,true) || !OnlineOrigin(db,call,turn,row.Details))return null;
        }
        return permit.Scope;
    }

    // 仅外发前核对时限与计费日。完整收件后重建同一请求核验内容，恢复不再取得外发权。
    static bool Fresh(Store db,ChatThread room,ChatTurn turn,Billing? dispatch=null,CallPlan? plan=null)
    {
        if(turn.Mode=="demo")return turn.Dependencies==Dependencies(db,room);
        try
        {
            if(db.ChatPermits.Find(turn.Id) is not {} p || !Bound(db,p,turn))return false;
            var proof=Evidence(p);
            if(dispatch!=null && (proof.Estimate!=ChatEstimate.Utf8 || dispatch.Clock>=proof.Expires || DateOnly.FromDateTime(dispatch.Clock.DateTime)!=proof.Day))
                return false;
            // 原输入不可改写。这里只读取当时确切的第一版，不借恢复读取当前替换结果。
            var text=proof.Retry==null && proof.Rewrite==null?db.ChatVersions.Find(turn.MessageId,1)?.Text:null;
            var query=new ChatQuery(proof.Choice,text??"",proof.Revision,proof.Retry,proof.Stream,proof.Rewrite);
            var rebuilt=Prepare(db,room,query,Billing.ReadSettings(db,true),turn.Id,p.ChargeId,
                turn.Sequence,turn.Number-1,proof.Expires,proof.Estimate);
            // 旧程序集的多行字面量可能来自 LF 检出。仅本地核验原摘要，绝不据此重新外发。
            if(dispatch==null && rebuilt.Plan.Digest!=p.Digest && proof.Rewrite==null)
                rebuilt=Prepare(db,room,query,Billing.ReadSettings(db,true),turn.Id,p.ChargeId,
                    turn.Sequence,turn.Number-1,proof.Expires,proof.Estimate,true);
            var quote=rebuilt.Plan.Quote;
            return rebuilt.Plan.Digest==p.Digest && (plan==null || plan.Digest==p.Digest && plan.Quote==quote) &&
                rebuilt.Scope==p.Scope && proof.Quote==CallPlan.Hash(quote) && proof.Send is {Length:64} &&
                (!quote.NeedsConfirmation || proof.Cost is {Length:64});
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return false;}
    }

    static void VerifyOnline(Store db,CallPlan plan,Billing ledger)
    {
        if(db.ChatTurns.Find(plan.OperationId) is not {Mode:"online"} t ||
            db.ChatThreads.Find(t.ConversationId) is not {} room || !Current(db,room,t) ||
            !Fresh(db,room,t,ledger,plan))throw Changed();
    }

    ChatPermit Permit(Store db,ChatThread room,PreparedChat item,ChatSend command,string digest)
    {
        var query=item.Query;
        var quote=item.Plan.Quote;
        if(command.Preview!=item.View.Id || (quote.NeedsConfirmation ?
                item.Cost==null || command.Cost!=item.Cost : command.Cost!=null))throw Changed();
        var stamp=new ChatProof(query.Choice,query.Revision,query.Retry,query.Stream,item.View.Expires,item.Day,
            CallPlan.Hash(quote),digest,CallPlan.Hash(new {command.Preview,item.Plan.Digest,command.OperationId}),
            command.Cost==null?null:CallPlan.Hash(new {command.Cost,item.Plan.Digest,quote}),ChatEstimate.Utf8,query.Rewrite);
        var result=new ChatPermit(item.Plan.OperationId,command.OperationId,room.Id,room.BranchId,room.UserId,room.ActorId,
            command.MessageId,quote.Request.Id,quote.Request.Provider,quote.ProviderRevision,item.Plan.Owner.Selection,
            item.Scope,item.Plan.Digest,JsonSerializer.Serialize(stamp));
        db.ChatOperations.Add(new(command.OperationId,digest,result.TurnId));
        db.ChatPermits.Add(result);
        db.SaveChanges();
        return result;
    }

    static string OnlineNotice(ModelCall call,Charge? charge)
    {
        if(charge is {State:"settled",Tokens.Manual:true})
            return "本轮在线回复未完成，费用已手动核对。未自动重发。";
        if(call.Receipt!=null)
        {
            try
            {
                var receipt=JsonSerializer.Deserialize<CallReceipt>(call.Receipt);
                if(receipt?.Notice is {Length:>0})return receipt.Notice;
            }
            catch(JsonException){ }
        }
        return "未收到完整回复，已保留输入，请核对在线用量。";
    }

    static ChatUsage? LatestUsage(Store db,ChatThread room)
    {
        var t=db.ChatTurns.Where(t=>t.ConversationId==room.Id && t.Mode=="online" && t.TaskId!=null)
            .OrderByDescending(t=>t.Number).FirstOrDefault();
        if(t?.TaskId is not Guid key || CallStore.NeedsReview(db,key))return null;
        try
        {
            var call=db.ModelCalls.Find(key)!;
            var entry=db.Charges(true).Find(call.ChargeId);
            if(entry==null || !CallStore.Matches(call,entry,true) || !OnlineOrigin(db,call,t,entry.Details))return null;
            var quote=entry.Details.Quote;
            return new(quote.Request.Model,quote.Service,entry.State,quote.Estimate,entry.Amount,quote.Price.Accounting,entry.Tokens);
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return null;}
    }
}
