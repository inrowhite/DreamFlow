using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

internal record Execution(Guid TaskId,Guid ResultId,Guid ChargeId,Task Finished);

// 每本账由宿主持有一个执行器。业务层提供预览和输出契约，不参与外发、预留和结算。
public sealed class ModelCallExecutor : IDisposable
{
    readonly Profile profile;
    readonly ICompletions source;
    readonly SemaphoreSlim slots=new(2,2);
    readonly object sync=new();
    readonly Dictionary<Guid,(Execution Handle,CancellationTokenSource Stop)> active=[];
    bool closed;
    internal Billing Ledger { get; }
    internal CallStore Store { get; }
    internal bool Online => source is OnlineCompletions;
    internal bool IsIsolated=>source is not OnlineCompletions remote || remote.IsIsolated;
    internal bool IsLocalSimulation=>source is MockCompletions;
    internal Profile Profile => profile;
    internal void ValidateConnection(CompletionRequest request)
    {
        if (source is OnlineCompletions live) live.Validate(request);
    }

    public ModelCallExecutor(Profile profile,ICompletions source,Func<DateTimeOffset>? clock=null)
    {
        this.profile=profile;
        this.source=source;
        Ledger=new(profile,clock,Online);
        Store=new(profile,Ledger,Online);
    }

    internal Execution Submit(CallPlan preview,bool confirmed,Func<string,bool> valid,
        Action<CallEvent>? observe=null,Func<Task>? notify=null,Func<CallEvent,CancellationToken,Task>? finished=null)
    {
        var plan=preview.Freeze();
        lock (sync)
        {
            if (closed) throw new CatalogError("程序正在退出。");
            var (row,created)=Store.Reserve(plan,confirmed);
            if (!created) return active.TryGetValue(row.Id,out var job) ? job.Handle :
                new(row.Id,row.ResultId,row.ChargeId,Task.CompletedTask);
            try { observe?.Invoke(new(row.Id,"reserved","")); }
            catch
            {
                Store.Record(row.Id,new("失败","无法保存本机输入，未外发。",null,null,CallJournal.Hash("")));
                throw;
            }
            var stop=new CancellationTokenSource();
            var work=Task.Run(async ()=>
            {
                try { await Generate(row.Id,plan,stop.Token,valid,observe,notify,finished); }
                finally
                {
                    lock (sync) active.Remove(row.Id);
                    stop.Dispose();
                }
            });
            var handle=new Execution(row.Id,row.ResultId,row.ChargeId,work);
            active.Add(row.Id,(handle,stop));
            return handle;
        }
    }

    // 任务从 active 移除前，生成、业务回调和通知均已退出。
    internal Task Completion(Guid id)
    {
        lock(sync) return active.TryGetValue(id,out var job)?job.Handle.Finished:Task.CompletedTask;
    }

    internal const string Interrupted="本机收件或结算中断，用量可能未保存。请检查磁盘、解除文件占用，完全退出后重启核对草稿和流水，勿重复发送。";

    // 查询可能位于写事务内。Submit 先取 sync 再进写事务，此处绝不反向等待。
    internal bool InterruptedCall(ModelCall row)
    {
        if(row.Stage=="finished" || !Monitor.TryEnter(sync))return false;
        try {return !active.ContainsKey(row.Id);}
        finally {Monitor.Exit(sync);}
    }

    internal void Stop(Guid id)
    {
        lock (sync) if (active.TryGetValue(id,out var job)) job.Stop.Cancel();
    }

    static (string Outcome,string Notice) Failure(Exception error,CancellationToken stop) => error switch
    {
        OperationCanceledException when stop.IsCancellationRequested => ("已取消","已停止，已保留输入和片段。"),
        OperationCanceledException => ("超时","等待超时，结果不明，未自动重发。"),
        CatalogError e => ("失败",e.Message),
        HttpRequestException e => ("结果不明",$"HTTP 请求中断（{e.HttpRequestError}），未重发，请核对用量。"),
        HttpIOException e => ("结果不明",$"HTTP 响应中断（{e.HttpRequestError}），未重发，请核对用量。"),
        EndOfStreamException => ("结果不明","流式响应提前结束，未重发，请核对用量。"),
        InvalidDataException or JsonException or KeyNotFoundException or IndexOutOfRangeException =>
            ("结果不明","响应格式异常或不完整，未重发，请核对用量。"),
        IOException => ("结果不明","读写中断，未重发，请核对网络、磁盘和用量。"),
        _ => ("结果不明","生成中断，未自动重发，请核对用量。")
    };

    async Task Generate(Guid id,CallPlan plan,CancellationToken stop,Func<string,bool> valid,
        Action<CallEvent>? observe,Func<Task>? notify,Func<CallEvent,CancellationToken,Task>? finished)
    {
        var request=plan.Request;
        var reply=new StringBuilder();
        int saved=0;
        bool writeFailed=false;
        long checkpoint=0;
        Meter? usage=null;
        ReceiptJournal? journal=null;
        string? providerId=null;
        bool acquired=false,done=false;
        string outcome,notice;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var timeout=TimeSpan.FromSeconds(request.Scenario=="timeout"?2:
            Online?Math.Clamp(request.Output/10,45,1800):45);

        async Task Signal()
        {
            if (notify==null) return;
            try { await notify().WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (Exception) { /* 通知失败不改变任务或费用。 */ }
        }

        void Publish(CallEvent value)
        {
            try { observe?.Invoke(value); }
            catch (Exception) { /* 已有独立恢复记录。业务观察者出错不能中止发送或结算。 */ }
        }

        // 人物试聊可能在临时记录清理后才收到首段或尾段。仍要接收用量，但不能重建正文。
        bool expired=false;
        bool TrialExpired()
        {
            if(expired)return true;
            if(plan.Trial is not {} trial || Ledger.Clock<trial.RetainUntil)return false;
            CallJournal.Remove(CallJournal.FileName(profile,id));
            return expired=true;
        }

        bool Save(string text)
        {
            if(TrialExpired())return true;
            try
            {
                CallJournal.Append(profile,id,text,saved);
                if(TrialExpired())return true;
                saved=text.Length;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                writeFailed=true;
                return false;
            }
        }

        try
        {
            await slots.WaitAsync(stop);
            acquired=true;
            ValidateConnection(request);
            journal=Store.Dispatch(id,plan,stop);
            Publish(new(id,"sent",""));
            if(plan.Authority!=null || Online && (plan.Owner.Purpose is CallPurpose.OnlineGroup or CallPurpose.OnlineChat or CallPurpose.CharacterTrial or CallPurpose.Life ||
                CreationStudio.IsCreation(plan.Owner.Purpose)))
            {
                // sent 是保守的恢复分界。排队或本机落盘期间若撤权，在进入传输前再拒绝一次。
                using var snapshot=new DreamFlow.Core.Store(profile.Database){ClockTime=profile.ClockTime};
                using var tx=snapshot.ReadSnapshot();
                plan.Verify(snapshot,Online,Ledger);
                Ledger.Recheck(snapshot,snapshot.Charges(Online).Find(plan.Quote.Request.Id)!);
                stop.ThrowIfCancellationRequested();
            }
            limit.CancelAfter(timeout);
            outcome="失败";
            notice="";
            await foreach (var part in source.Read(request,limit.Token).WithCancellation(limit.Token))
            {
                providerId??=part.ProviderRequestId;
                if(part.Usage is {} reported && ReceiptJournal.Reliable(reported) && usage!=reported)
                {
                    // 先保存可核对的计量。此时流可能尚未结束，只能证明上次确认的正文前缀。
                    usage=reported;
                    journal.Observe(reported,CallJournal.Hash(reply.ToString(0,saved)),saved,request.Stream);
                }
                limit.Token.ThrowIfCancellationRequested();
                if (Online && request.Stream) limit.CancelAfter(timeout);
                if (part.Text.Length>CallJournal.MaxChars-reply.Length)
                    throw new CatalogError("正文超过本机接收范围，请核对用量。");
                reply.Append(part.Text);
                if (part.Done)
                {
                    done=true;
                    var body=reply.ToString();
                    bool ok=!part.Incomplete && valid(body) && (Online || Agents.Tokens(body)<=request.Output);
                    outcome=ok?"成功":"失败";
                    notice=ok?"":part.Truncated?$"服务因长度限制停止（本次最多输出 {request.Output} Token）。请核对思考模式或调整输出上限，已保留草稿。":
                        string.IsNullOrWhiteSpace(body)?"服务未返回可见正文，已保留草稿。":"输出未完成或格式不符，已保留草稿。";
                    break;
                }
                long now=Environment.TickCount64;
                if (saved==reply.Length || Online && checkpoint!=0 && now-checkpoint<250) continue;
                checkpoint=now;
                var text=reply.ToString();
                if (!Save(text)) break;
                Publish(new(id,"streaming",text));
                await Signal();
            }
            if (!done && !writeFailed) throw new EndOfStreamException();
        }
        catch (Exception e) { (outcome,notice)=Failure(e,stop); }
        finally { if (acquired) slots.Release(); }

        // 先固定收件和用量，再独立结算。后续异常不能回到外发循环，也不能把完整收件降级成未知费用。
        var result=reply.ToString();
        // 追加失败可能已留下完整帧或半帧。不要重写，也不要把未经落盘确认的内容发给业务层。
        if (writeFailed || !Save(result))
        {
            result=result[..saved];
            outcome="失败";
            notice=saved==0?"正文未能写入临时文件，请核对流水。":"正文未能完整写入，已保留先前保存的草稿，请核对流水。";
        }
        if(TrialExpired())
        {
            result="";
            outcome="失败";
            notice="临时试聊已到期，未保留正文。请按流水核对费用。";
            saved=0;
        }
        // 群聊 SSE 可能修正累计用量。中途断流时仅留暂定凭据，不能以最后见到的值封账。
        if(plan.Owner.Purpose==CallPurpose.OnlineGroup && request.Stream && !done)usage=null;
        var receipt=new CallReceipt(outcome,notice,usage,providerId,CallJournal.Hash(result),writeFailed?saved:null)
            {FirstProof=journal?.FirstProof};
        int retries=0;
        async Task<ModelCall> Persist(Func<ModelCall> write,string stage)
        {
            while(true)
            {
                try {return write();}
                catch(Exception e) when(e is SqliteException or DbUpdateException or IOException)
                {
                    var actual=Store.ReadBack(id,receipt);
                    if(actual.Stage!=stage && actual.Receipt!=null)return actual;
                    // 全流程只补一次 BUSY/LOCKED，沿用每次 2 秒的提供程序上限。此时已退出 Writes.Gate。
                    if(actual.Stage!=stage || e.GetBaseException() is not SqliteException {SqliteErrorCode:5 or 6} || retries!=0)throw;
                    retries++;
                    await Task.Delay(100);
                }
            }
        }
        try
        {
            if(usage!=null)journal!.Save(usage,true,outcome,receipt.BodyHash,receipt.SavedChars);
            var row=await Persist(()=>Store.Record(id,receipt,journal),journal==null?"reserved":"sent");
            if (row.Stage=="received")
            {
                Publish(new(id,"received",result,receipt));
                row=await Persist(()=>Store.Account(id),"received");
            }
            if(row.Stage=="accounted")
            {
                Publish(new(id,"accounted",result,receipt));
                row=await Persist(()=>Store.Complete(id,receipt),"accounted");
            }
            if(usage!=null)
            {
                try { journal!.Retire(receipt); }
                catch(Exception e) when(e is InvalidDataException or JsonException)
                {
                    // 本机异常副本不否定已提交的数据库收件。保留原文件，启动按任务逐笔隔离。
                }
            }
            // 可选异步终态回调接替同步观察者处理 finished。此时模型槽已释放，收件和计量已结束。
            var completed=new CallEvent(id,"finished",result,receipt,row.ResultState);
            if(finished==null)Publish(completed);
            else
            {
                try {await finished(completed,stop);}
                catch(Exception){ /* 与同步观察者一致，保留已落库的收件，由恢复流程核对业务状态。 */ }
            }
        }
        catch (Exception e) when (e is SqliteException or DbUpdateException or IOException || CallStore.IsDataError(e))
        {
            Publish(new(id,"interrupted",result,receipt with {Notice=Interrupted}));
            throw;
        }
        finally { await Signal(); }
    }

    public void Dispose()
    {
        Task[] pending;
        lock (sync)
        {
            if (closed) return;
            closed=true;
            pending=active.Values.Select(j=>j.Handle.Finished).ToArray();
            foreach (var job in active.Values) job.Stop.Cancel();
        }
        try { Task.WhenAll(pending).GetAwaiter().GetResult(); }
        catch (Exception) { /* 下次启动只按持久阶段恢复。 */ }
        slots.Dispose();
    }
}
