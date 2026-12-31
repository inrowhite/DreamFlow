using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace DreamFlow.Core;

// 所有阶段转换均由数据库当前值决定。正文读写、信号及网络不在这些事务内。
internal sealed class CallStore(Profile profile,Billing ledger,bool online)
{
    static string ReviewKey(Guid task) => $"model.review.{task:N}";
    internal static bool NeedsReview(Store db,Guid task) => db.Settings.Find(ReviewKey(task))!=null;
    internal static void FlagReview(Store db,Guid task) => Workspace.Write(db,ReviewKey(task),"核对任务、收件和流水。");
    internal static bool IsDataError(Exception error) => error is InvalidDataException or JsonException or CatalogError;

    ModelCall Load(Store db,Guid task) => db.ModelCalls.Find(task) is {} row && row.OnlineChargeId.HasValue==online
        ? row : throw new CatalogError("模型任务不存在。");

    static ModelCall Update(Store db,ModelCall row,ModelCall next)
    {
        db.Entry(row).CurrentValues.SetValues(next);
        return next;
    }

    internal static bool Matches(ModelCall row,Charge charge,bool online)
    {
        var details=charge.Details;
        return details.Origin is {Owner:{} owner} origin && Enum.IsDefined(owner.Purpose) &&
            (row.OnlineChargeId.HasValue!=row.SimulationChargeId.HasValue) && row.OnlineChargeId.HasValue==online &&
            row.ChargeId==charge.Id && details.Quote.Request.Id==charge.Id &&
            origin.TaskId==row.Id && origin.OperationId==row.OperationId &&
            origin.AttemptId==row.AttemptId && origin.ResultId==row.ResultId;
    }

    Charge ChargeFor(Store db,ModelCall row)
    {
        var charge=db.Charges(online).Find(row.ChargeId);
        if (charge==null || NeedsReview(db,row.Id) || !Matches(row,charge,online))
            throw new InvalidDataException("任务和流水不匹配。");
        var attempt=charge.Details;
        Billing.CheckPrice(charge,attempt);
        var owner=attempt.Origin!.Owner;
        // 双向核对，防止流水误指向其他会话，或将私聊来源改成其他用途绕开检查。
        // 兼容升级前的 11、12 版来源。已迁移的库若缺表仍须报告数据库故障。
        var turn=owner.Purpose is CallPurpose.LocalChat or CallPurpose.OnlineChat || db.Database.GetAppliedMigrations().Contains("20261224000013_PrivateChat")
            ? db.ChatTurns.SingleOrDefault(t=>t.TaskId==row.Id) : null;
        if (turn==null ? owner.Purpose is CallPurpose.LocalChat or CallPurpose.OnlineChat :
            online ? !PrivateChat.OnlineOrigin(db,row,turn,attempt) :
            turn.Mode!="demo" || row.OperationId!=turn.Id || owner!=new CallOwner(CallPurpose.LocalChat,"actor",Guid.Empty,
                turn.Dependencies,turn.ConversationId,ObjectRevision:turn.Id))
            throw new InvalidDataException("会话、轮次与任务来源不匹配。");
        var group=owner.Purpose is CallPurpose.LocalGroup or CallPurpose.OnlineGroup ||
            db.Database.GetAppliedMigrations().Contains("20261229000018_GroupReplies")
            ? db.GroupRounds.SingleOrDefault(t=>t.TaskId==row.Id) : null;
        if(group==null ? owner.Purpose is CallPurpose.LocalGroup or CallPurpose.OnlineGroup :
            !GroupChat.OriginMatches(db,group,row,attempt))
            throw new InvalidDataException("群回复和任务来源不匹配。");
        if(owner.Purpose==CallPurpose.Life || db.Database.GetAppliedMigrations().Contains(LifeSchema.Id))
        {
            var job=db.Set<LifeJob>().SingleOrDefault(j=>j.TaskId==row.Id);
            if(job==null ? owner.Purpose==CallPurpose.Life : !LifeService.OriginMatches(job,row,attempt))
                throw new InvalidDataException("生活任务与流水来源不匹配。");
        }
        return charge;
    }

    static void CheckMeter(Charge charge,CallReceipt? receipt)
    {
        if (receipt==null) return;
        if (charge.State=="settled" && (charge.Tokens is {Manual:true}
                ? receipt.Usage!=null : charge.Tokens!=receipt.Usage) ||
            charge.State=="pending" && receipt.Usage!=null)
            throw new InvalidDataException("收件与流水用量不匹配。");
    }

    internal (ModelCall Row,bool Created) Reserve(CallPlan plan,bool confirmed) => Writes.Run(profile,db=>
    {
        // 相同操作重放只返回原任务。先判断重放，再判断可能已经变化的配置。
        if (db.Settings.Find(Billing.Unpaired(plan.OperationId))!=null)
            throw new CatalogError("该操作的历史流水与任务未能配对，请核对后再处理。");
        if (db.ModelCalls.SingleOrDefault(c=>c.OperationId==plan.OperationId) is {} prior)
        {
            if (prior.Digest!=plan.Digest || prior.OnlineChargeId.HasValue!=online)
                throw new CatalogError("该操作已用于不同请求，请重新核对。");
            return (prior,false);
        }
        if (online && !confirmed && plan.Authority==null) throw new CatalogError("请先确认本次在线发送。");
        if(plan.Authority!=null && (confirmed || plan.Owner.Purpose!=CallPurpose.Life ||
            !plan.Authority.Covers(db,ledger,plan.Quote)))throw new CatalogError("请核对后台授权。");
        plan.Verify(db,online,ledger);
        var origin=new CallOrigin(plan.OperationId,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),plan.Owner,
            plan.Authority!=null?"life-budget":online?"explicit":plan.Quote.Request.Background?"simulation-budget":confirmed?"simulation-confirmed":"simulation");
        var charge=ledger.Reserve(db,plan.Quote,confirmed,origin,plan.Authority);
        var row=new ModelCall(origin.TaskId,origin.OperationId,origin.AttemptId,origin.ResultId,
            online?charge.Id:null,online?null:charge.Id,plan.Digest,charge.Details.Started);
        db.ModelCalls.Add(row);
        if(plan.Owner.Purpose==CallPurpose.Life)
        {
            var job=db.Set<LifeJob>().Find(plan.OperationId)??throw new CatalogError("生活任务不存在。");
            if(job.TaskId!=null)throw new CatalogError("已经受理此任务。");
            db.Entry(job).Property(j=>j.TaskId).CurrentValue=row.Id;
        }
        if(plan.Owner.Purpose is CallPurpose.LocalChat or CallPurpose.OnlineChat)
        {
            var turn=db.ChatTurns.Find(plan.OperationId)!;
            if(turn.TaskId.HasValue) throw new CatalogError("该轮回复已受理。");
            db.Entry(turn).Property(t=>t.TaskId).CurrentValue=row.Id;
        }
        if(plan.Owner.Purpose is CallPurpose.LocalGroup or CallPurpose.OnlineGroup)
        {
            var round=db.GroupRounds.Find(plan.OperationId)??throw new CatalogError("群回应已失效。");
            if(round.TaskId.HasValue)throw new CatalogError("本条消息已发起回应。");
            db.Entry(round).Property(t=>t.TaskId).CurrentValue=row.Id;
        }
        if(plan.Creation is {} creation)
            db.CreationJobs.Add(new(row.Id,creation.Input.Id,JsonSerializer.Serialize(creation),CreationStudio.Original(db,creation)));
        return (row,true);
    });

    internal ReceiptJournal Dispatch(Guid task,CallPlan plan,CancellationToken token) => Writes.Run(profile,db=>
    {
        var row=Load(db,task);
        if (row.Stage!="reserved" || row.Digest!=plan.Digest) throw new CatalogError("不能重复发送。");
        var charge=ChargeFor(db,row);
        plan.Verify(db,online,ledger);
        ledger.Recheck(db,charge);
        token.ThrowIfCancellationRequested();
        ledger.Dispatch(db,row.ChargeId);
        var sent=Update(db,row,row with {Stage="sent",Sent=DateTimeOffset.UtcNow});
        return new ReceiptJournal(db,profile,sent,charge,dispatch:true);
    });

    internal ModelCall Record(Guid task,CallReceipt receipt,ReceiptJournal? journal=null) => Writes.Run(profile,db=>
    {
        var row=Load(db,task);
        var data=JsonSerializer.Serialize(receipt);
        if (row.Stage=="reserved")
        {
            ChargeFor(db,row);
            ledger.Release(db,row.ChargeId);
            return Update(db,row,row with {Stage="finished",ResultState="draft",Receipt=data,Ended=DateTimeOffset.UtcNow});
        }
        if (row.Stage=="sent")
        {
            var charge=ChargeFor(db,row);
            if(charge.State!="sent")throw new InvalidDataException("外发流水状态不匹配。");
            journal?.Verify(new(db,profile,row,charge));
            return Update(db,row,row with {Stage="received",Receipt=data});
        }
        if (row.Receipt!=data) throw new CatalogError("收件已完成，不能替换结果。");
        return row;
    });

    internal ModelCall Account(Guid task) => Writes.Run(profile,db=>
    {
        var row=Load(db,task);
        if (row.Stage!="received") return row;
        var receipt=Decode(row)!;
        var charge=ChargeFor(db,row);
        CheckMeter(charge,receipt);
        if (charge.State!="settled") ledger.Finish(db,row.ChargeId,receipt.Outcome,receipt.Usage);
        return Update(db,row,row with {Stage="accounted"});
    });

    // 缺失用量时保存 null。残缺的用量对象不能反序列化成免费请求。
    static readonly JsonSerializerOptions ReceiptOptions=new() {RespectRequiredConstructorParameters=true};
    static CallReceipt? Decode(ModelCall row) => row.Receipt==null ? null :
        JsonSerializer.Deserialize<CallReceipt>(row.Receipt,ReceiptOptions) ?? throw new JsonException();

    // 事务抛出异常后必须另开连接读取实际阶段。只补尚未完成的本地事务。
    internal ModelCall ReadBack(Guid task,CallReceipt receipt)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        var row=Load(db,task);
        var charge=ChargeFor(db,row);
        var saved=Decode(row);
        if(saved!=null && saved!=receipt)throw new InvalidDataException("收件已经变化。");
        CheckMeter(charge,saved);
        return row;
    }

    static bool Current(Store db,Charge charge) =>
        CallPlan.Current(db,charge.Details.Origin!.Owner,charge.Details.Quote) &&
        CreationStudio.Current(db,charge.Details.Origin);

    internal ModelCall Complete(Guid task,CallReceipt receipt,BodyState body=BodyState.Available) => Writes.Run(profile,db=>
    {
        var row=Load(db,task);
        if (row.Stage!="accounted") return row;
        if (Decode(row)!=receipt) throw new CatalogError("收件已变化，请核对流水。");
        var charge=ChargeFor(db,row);
        CheckMeter(charge,receipt);
        string state=receipt.Outcome!="成功" || body is not (BodyState.Available or BodyState.Unavailable) ? "draft" :
            Current(db,charge) ? "candidate" : "stale";
        return Update(db,row,row with {Stage="finished",ResultState=state,Ended=DateTimeOffset.UtcNow});
    });

    // 业务回调只做本地条件更新。再检查草稿等业务特有修订，提交与结果去重在同一事务。
    internal bool Apply(Guid resultId,Func<Store,CallOwner,bool> eligible,Action<Store,CallOwner,string> write)
    {
        ModelCall snapshot;
        using (var db=new Store(profile.Database))
            snapshot=db.ModelCalls.Single(c=>c.ResultId==resultId);
        if (snapshot.ResultState!="candidate") return false;
        var body=Inspect(snapshot,out _);
        if (body.State==BodyState.Unavailable) return false;
        bool applied=Writes.Run(profile,db=>
        {
            var row=Load(db,snapshot.Id);
            if (row.ResultState!="candidate" || row.Receipt!=snapshot.Receipt) return false;
            var charge=ChargeFor(db,row);
            var owner=charge.Details.Origin!.Owner;
            if (owner.Purpose is not (CallPurpose.SampleDraft or CallPurpose.SampleReview))
                throw new CatalogError("试运行不能写入业务资料。");
            bool valid=body.State==BodyState.Available && Current(db,charge) && eligible(db,owner);
            if (valid) write(db,owner,body.Text);
            Update(db,row,row with {ResultState=valid?"applied":"stale"});
            return valid;
        });
        if (applied) CallJournal.Remove(CallJournal.FileName(profile,snapshot.Id));
        return applied;
    }

    CallBody Inspect(ModelCall row,out CallReceipt? receipt)
    {
        // 已完成任务的收件异常也应逐笔隔离，不覆盖原收件或费用。
        try { receipt=Decode(row); }
        catch (JsonException) when (row.Stage=="finished")
        {
            receipt=null;
            return new(BodyState.Corrupt);
        }
        if (row.ResultState=="candidate" && receipt?.Outcome!="成功") return new(BodyState.Corrupt);
        return CallJournal.Read(CallJournal.FileName(profile,row.Id),row.Id,receipt);
    }

    internal CallResult Read(Guid task)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        return Read(db,task);
    }

    internal CallResult Read(Store db,Guid task)
    {
        var row=Load(db,task);
        var body=Inspect(row,out var receipt);
        // 查询不写库。临时占用只改变本次展示，恢复读取后仍能采纳。
        if (row.ResultState=="candidate" && body.State!=BodyState.Available)
            row=row with {ResultState=body.State==BodyState.Unavailable?"draft":"stale"};
        var charge=ChargeFor(db,row);
        CheckMeter(charge,receipt);
        return new(row,charge,receipt,body);
    }

    void CheckCandidate(ModelCall snapshot,Charge charge)
    {
        var body=Inspect(snapshot,out var receipt);
        CheckMeter(charge,receipt);
        if (body.State is BodyState.Available or BodyState.Unavailable) return;
        Writes.Run(profile,db=>
        {
            var row=Load(db,snapshot.Id);
            return row.ResultState=="candidate" && row.Receipt==snapshot.Receipt
                ? Update(db,row,row with {ResultState="stale"}) : row;
        });
    }

    // 仅在持有资料库独占租约、尚未开放服务的启动阶段调用。没有任何发送入口。
    internal void Recover()
    {
        CallJournal.Clean(profile);
        using var db=new Store(profile.Database);
        var pending=ReceiptJournal.Pending(profile);
        var tasks=db.ModelCalls.AsNoTracking().Where(c=>(c.Stage!="finished" || c.ResultState=="candidate" || pending.Contains(c.Id)) &&
            (c.OnlineChargeId!=null)==online).ToArray();
        foreach (var row in tasks)
        {
            if (NeedsReview(db,row.Id)) continue;
            try
            {
                // 在补收件、释放预留及结算之前核对来源，避免更改错误流水或覆盖异常证据。
                var charge=ChargeFor(db,row);
                if (row.Stage=="reserved" && charge.State!="reserved" ||
                    row.Stage=="sent" && charge.State!="sent" ||
                    row.Stage=="received" && charge.State is not ("sent" or "settled" or "pending") ||
                    row.Stage is "finished" or "accounted" && charge.State is not ("settled" or "pending"))
                    throw new InvalidDataException("任务阶段和流水状态不匹配。");
                var journal=new ReceiptJournal(db,profile,row,charge);
                ReceiptJournal.Evidence? evidence;
                try {evidence=journal.Read();}
                catch(Exception e) when(ReceiptJournal.StorageError(e))
                {
                    // 已发布的计量可能只是被占用。保留 sent 和原预留，不能先写成未知。
                    if(row.Stage=="sent")continue;
                    evidence=null;
                }
                if(evidence!=null && row.Stage!="sent")
                {
                    if(Decode(row) is not {} stored || !evidence.Matches(stored))
                        throw new InvalidDataException("收件证据冲突。");
                    // ChargeFor 已核对来源、报价与实付。手动结算只补流水，不改写原先
                    // 根据暂定凭据恢复的无用量收件。仅接受能从原证据完整重建的这一份。
                    if(charge.Tokens is {Manual:true} manual &&
                        !(online && evidence.Unconfirmed() && stored==evidence.Receipt() &&
                          row is {Stage:"accounted"} or {Stage:"finished",ResultState:"draft"} &&
                          charge.State=="settled" && charge.Outcome==stored.Outcome &&
                          charge.DurationMs>=0 && manual.Reasoning==null))
                        throw new InvalidDataException("手动核对与收件证据冲突。");
                }
                if (row.Stage=="finished")
                {
                    if(row.ResultState=="candidate")CheckCandidate(row,charge);
                    if(evidence!=null)
                    {
                        CheckMeter(charge,Decode(row));
                        journal.Retire(Decode(row)!);
                    }
                    continue;
                }
                var receipt=Decode(row);
                if (row.Stage is "reserved" or "sent")
                {
                    if(evidence!=null)receipt=evidence.Receipt();
                    else
                    {
                        var prefix=Inspect(row,out _);
                        // 已发且没有收件依据时，暂不可读的空占位不能成为永久摘要。
                        // 保留原预留和发送检查点，下次启动再核对这一笔。
                        if(row.Stage=="sent" && prefix.State==BodyState.Unavailable)continue;
                        receipt=new("结果不明",row.Stage=="reserved"?"未外发，已释放预留。":"中断后结果不明，未自动重发。",
                            null,null,CallJournal.Hash(prefix.Text));
                    }
                    Record(row.Id,receipt,evidence==null?null:journal);
                }
                if (receipt==null) throw new InvalidDataException("任务收件缺失。");
                Account(row.Id);
                var body=CallJournal.Read(CallJournal.FileName(profile,row.Id),row.Id,receipt);
                Complete(row.Id,receipt,body.State);
                if(evidence!=null)journal.Retire(receipt);
            }
            catch (Exception e) when (IsDataError(e))
            {
                Writes.Run(profile,store=>
                {
                    FlagReview(store,row.Id);
                    ledger.RequireReview(store);
                    return true;
                });
            }
        }
    }
}
