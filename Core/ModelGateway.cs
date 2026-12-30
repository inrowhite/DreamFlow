using System.Text.Json;

namespace DreamFlow.Core;

public record TrialTurn(Guid Id, string AgentId, Guid AgentRevision, Target Target, Guid ProviderRevision,
    string Text, string Reply, string State, string Notice, DateTimeOffset Started, bool Json,
    Meter? Usage=null, string Outcome="成功", string? Test=null, bool? Stream=null, bool? Thinking=null, Guid? TaskId=null);
public record TrialView(TrialTurn? Turn, ChatLine[] History, string? BillingState, decimal? Amount, string? Currency, long Sequence);

public sealed class ModelGateway : IDisposable
{
    // 只读元数据，不能发起生成。明确授权后从后端短暂取出凭据，等待网络时不占写锁。
    public static async Task<string[]> Discover(Profile profile, Guid provider, Guid revision,
        HttpClient client, Func<Guid,string,string> readKey, CancellationToken token)
    {
        ProviderRow Current()
        {
            using var db=new Store(profile.Database);
            return db.Providers.Find(provider) is { } row && row.Revision==revision ? row :
                throw new CatalogError("配置已变化，请刷新后重新获取。");
        }
        var row=Current();
        var address=ModelCatalog.Decode(row).Address;
        if (ProviderDirectory.Match(address)==null || row.Credential is not Guid key)
            throw new CatalogError("请先设置内置供应商密钥。");
        var models=await ProviderDirectory.Discover(client,address,readKey(key,address),token);
        Current();
        return models;
    }

    readonly Profile profile;
    readonly ModelCallExecutor executor;
    readonly bool ownsExecutor;
    readonly Func<Task>? notify;
    readonly object sync=new();
    readonly List<ChatLine> history=[];
    readonly string path;
    bool online => executor.Online;
    Billing ledger => executor.Ledger;
    TrialPreview? preview;
    CallPlan? pending;
    TrialTurn? turn;
    Task work=Task.CompletedTask;
    long sequence;
    bool closed;
    bool legacyDeferred;
    const string LegacyNotice="旧版试聊片段暂时无法读取。请解除占用，完全退出并重启后核对草稿，勿重复发送。";

    internal ModelGateway(Profile profile,ICompletions source,Func<Task>? notify=null)
        : this(new ModelCallExecutor(profile,source),notify) { ownsExecutor=true; }

    public ModelGateway(ModelCallExecutor executor,Func<Task>? notify=null)
    {
        profile=executor.Profile;
        this.executor=executor;
        this.notify=notify;
        path=Path.Combine(profile.Root,"Temp",online?"online-trial.json":"trial.json");
        foreach (var file in new[]{path+".new",path+".invalid",path+".parts"})
            CallJournal.Remove(file,expiredOnly:true);
        try { Restore(); }
        catch (Exception e) when (CallStore.IsDataError(e))
        {
            // 任务恢复已独立核对流水。异常时保留本机恢复文件，不能套用其他任务的结果。
            turn=null;
        }
    }

    internal Action<TrialTurn>? Persisted { get; init; }

    void ForgetBody(TrialTurn? previous)
    {
        if (previous?.TaskId is Guid id) CallJournal.Remove(CallJournal.FileName(profile,id));
    }

    void Persist(TrialTurn value)
    {
        using (var file=new FileStream(path+".new",FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(file,value);
            file.Flush(true);
        }
        File.Move(path+".new",path,true);
        if(value.State is "received" or "draft")
        {
            try { CallJournal.Delete(path+".parts"); }
            catch(IOException) { /* 完整副本已落盘，启动时按期限清理。 */ }
            catch(UnauthorizedAccessException) { }
        }
        turn=value;
        sequence++;
        Persisted?.Invoke(value);
    }

    void Restore()
    {
        if (!File.Exists(path)) return;
        try
        {
            turn=JsonSerializer.Deserialize<TrialTurn>(File.ReadAllBytes(path));
            if (turn is not { Target:not null, Text:not null, Reply:not null, Notice:not null } ||
                turn.State is not ("reserved" or "running" or "received" or "completed" or "draft"))
                throw new JsonException();
        }
        catch (JsonException) { turn=null; File.Move(path,path+".invalid",true); return; }
        if (turn==null || DateTimeOffset.UtcNow-turn.Started>=TimeSpan.FromHours(24))
        { File.Delete(path); turn=null; return; }
        using var db=new Store(profile.Database);
        if (turn.TaskId is Guid key && CallStore.NeedsReview(db,key)) { turn=null; return; }
        var charge=db.Charges(online).Find(turn.Id);
        if (charge==null || charge.Details.Quote.Request.Model!=turn.Target.Model ||
            charge.Details.Quote.Request.Provider!=turn.Target.Provider ||
            charge.Details.Quote.ProviderRevision!=turn.ProviderRevision)
        { File.Delete(path); turn=null; return; }
        if (turn.TaskId is Guid task)
        {
            var origin=charge.Details.Origin;
            if (origin?.TaskId!=task || origin.Owner==null || origin.Owner.AgentId!=turn.AgentId || origin.Owner.AgentRevision!=turn.AgentRevision ||
                origin.Owner.Purpose is not (CallPurpose.Trial or CallPurpose.Compatibility)) { turn=null; return; }
            // 第一批旧候选曾把尚未取得收件的视图写成这一种草稿。
            // 只允许按同一任务的独立成功证据纠正，其他终态草稿保持原样。
            bool priorUnknown=turn is {State:"draft",Outcome:"结果不明",Usage:null,Notice:"结果无效或配置已变化，仅保留草稿。"};
            if (priorUnknown || turn.State is "reserved" or "running" or "received")
            {
                var result=executor.Store.Read(db,task);
                if(result.Charge.Id!=turn.Id || turn.Test!=charge.Details.Quote.Request.Test ||
                    (turn.Test==null)!=(origin.Owner.Purpose==CallPurpose.Trial))
                {turn=null;return;}
                if(result.Task.Stage!="finished")
                {
                    // 不写回这个临时视图。解除占用后启动恢复仍读取原入口和起始时间。
                    turn=turn with {State="draft",Reply="",Usage=null,Outcome="结果不明",
                        Notice="收件暂时无法核对，请解除占用并完全退出后重启核对，勿重复发送。"};
                    return;
                }
                var receipt=result.Receipt;
                bool complete=result.Task.ResultState=="candidate" && result.Body.State==BodyState.Available &&
                    receipt?.Outcome=="成功" && Valid(turn with {Reply=result.Reply}) &&
                    Matches(db,turn) && CallPlan.Current(db,origin.Owner,charge.Details.Quote);
                if(priorUnknown)
                {
                    if(complete && (turn.Reply.Length>0 && turn.Reply!=result.Reply ||
                        receipt?.Usage==null || charge.State!="settled" || charge.Tokens!=receipt.Usage))return;
                    if(!complete && result.Body.State!=BodyState.Unavailable)return;
                }
                var restored=Project(turn,result.Reply,receipt,complete);
                if (result.Body.State==BodyState.Unavailable)
                {
                    // 暂时不可读时保留原恢复入口，下次启动可重试读取。
                    turn=restored with {Notice="正文副本暂时无法读取，请稍后重启应用重试，无需重新生成。"};
                    return;
                }
                if (receipt?.Outcome=="成功" && result.Body.State!=BodyState.Available)
                    restored=restored with {Notice=result.Body.Notice};
                Persist(restored);
            }
            return;
        }
        if (charge.Details.Origin!=null) { turn=null; return; }
        if (turn.State=="received") CommitLegacy();
        else if (turn.State is "reserved" or "running")
        {
            var reply=turn.Reply;
            if (turn.State=="running" && reply.Length==0)
            {
                var body=CallJournal.Read(path+".parts",turn.Id);
                if (body.State==BodyState.Unavailable)
                {
                    // 旧流水没有任务索引。只投影提示，保留磁盘上的 running、起始时间及分片。
                    legacyDeferred=true;
                    turn=turn with {State="draft",Usage=null,Outcome="结果不明",Notice=LegacyNotice};
                    return;
                }
                reply=body.Text;
            }
            Persist(turn with {State="draft",Reply=reply,
                Notice=charge.State=="released"?"未外发，已释放预留。":"中断后结果不明，未自动重发。"});
        }
    }

    static bool Valid(TrialTurn item)
    {
        if (string.IsNullOrWhiteSpace(item.Reply)) return false;
        if (!item.Json) return item.Test==null || item.Reply.Trim()=="OK";
        try
        {
            var json=JsonSerializer.Deserialize<JsonElement>(item.Reply);
            return json.ValueKind==JsonValueKind.Object && json.TryGetProperty("text",out var text) &&
                text.ValueKind==JsonValueKind.String && !string.IsNullOrWhiteSpace(text.GetString()) &&
                (item.Test==null || text.GetString()=="OK");
        }
        catch (JsonException) { return false; }
    }

    bool Matches(Store db, TrialTurn item) =>
        Agents.Load(db).Revision==item.AgentRevision &&
        (item.Target==Agents.Demo || db.Providers.Find(item.Target.Provider)?.Revision==item.ProviderRevision);

    void CommitLegacy()
    {
        if (turn is not { State:"received" } item) return;
        lock (Writes.Gate)
        {
            using var db=new Store(profile.Database);
            var charge=db.Charges(online).Find(item.Id)!;
            if (charge.State is "sent" or "pending") ledger.Finish(item.Id,item.Outcome,item.Usage);
            var ok=item.Outcome=="成功" && Valid(item) && Matches(db,item);
            Persist(item with { State=ok?"completed":"draft", Notice=ok?(online?"在线请求已完成。":"已完成模拟。"):
                item.Notice.Length>0?item.Notice:"结果无效或配置已变化，仅保留草稿。" });
        }
    }

    public TrialView Read()
    {
        lock (sync)
        {
            if (turn==null) return new(null,[],null,null,null,sequence);
            using var db=new Store(profile.Database);
            var charge=db.Charges(online).Find(turn.Id);
            return new(turn,[..history],charge?.State,charge?.Amount,charge?.Details.Quote.Price.Accounting,sequence);
        }
    }

    void Idle(bool clearing=false)
    {
        if (closed || turn?.State is "running" or "reserved" or "received") throw new CatalogError("试运行仍在进行，请先停止或等待完成。");
        if (legacyDeferred && !clearing) throw new CatalogError(LegacyNotice);
    }

    TrialPreview Build(TrialInput input, Guid id)
    {
        if ((turn?.Id ?? Guid.Empty)!=input.Previous) throw new CatalogError("试聊已更新，请刷新。");
        using var db=new Store(profile.Database);
        var book=Agents.Load(db);
        var agent=book.Items.SingleOrDefault(a=>a.Id==input.AgentId);
        var target=input.Target ?? agent?.DefaultTarget ?? book.DefaultTarget ?? Agents.Demo;
        var lines=new List<ChatLine>();
        if (turn!=null && turn.Test==null && turn.AgentId==input.AgentId && turn.Target==target && Matches(db,turn) && agent?.UseHistory==true)
        {
            lines.AddRange(history);
            if (turn.State=="completed") lines.AddRange([new("user",turn.Text),new("assistant",turn.Reply)]);
        }
        var plan=Agents.Build(db,input,id,[..lines],ledger,online);
        executor.ValidateConnection(plan.Transport());
        return plan;
    }

    public TrialPreview Preview(TrialInput input)
    {
        lock (sync)
        {
            Idle();
            var plan=Build(input,Guid.NewGuid());
            var owner=new CallOwner(plan.Quote.Request.Test==null?CallPurpose.Trial:CallPurpose.Compatibility,
                input.AgentId,input.Revision,plan.Reason);
            pending=new(Guid.NewGuid(),owner,plan.Transport(),plan.Quote);
            preview=plan;
            return plan;
        }
    }

    TrialTurn Project(TrialTurn item,string reply,CallReceipt? receipt,bool complete) =>
        item with {Reply=reply,State=complete?"completed":"draft",Usage=receipt?.Usage,Outcome=receipt?.Outcome??"结果不明",
            Notice=complete?(online?"在线请求已完成。":"已完成模拟。"):
                receipt?.Notice is {Length:>0} note?note:"结果无效或配置已变化，仅保留草稿。"};

    public void Start(Guid id,bool confirmed)
    {
        lock (sync)
        {
            Idle();
            if (preview==null || pending==null || preview.Quote.Request.Id!=id)
                throw new CatalogError("预览已失效，请重新预览。");
            var plan=Build(preview.Input,id);
            if (plan.Quote!=preview.Quote || !plan.Messages.SequenceEqual(preview.Messages))
                throw new CatalogError("模型、费用或资料已变化，请重新预览。");
            var first=new TrialTurn(id,plan.Input.AgentId,plan.Input.Revision,plan.Target,plan.Quote.ProviderRevision,
                plan.Input.Text,"","reserved","",DateTimeOffset.UtcNow,plan.Json,Test:plan.Quote.Request.Test,
                Stream:plan.Input.Stream,Thinking:online && plan.Quote.Request.Test==null &&
                    OnlineCompletions.ThinkingMode(plan.Address,plan.Target.Model)!="default"?plan.Input.Thinking:null);
            void Observe(CallEvent update)
            {
                lock (sync)
                {
                    if (update.Stage=="reserved")
                    {
                        var previous=turn;
                        Persist(first with { TaskId=update.TaskId });
                        ForgetBody(previous);
                        return;
                    }
                    if (turn?.TaskId!=update.TaskId || update.Stage=="accounted") return;
                    if (update.Stage=="interrupted")
                    {
                        // 不替换磁盘上的恢复入口，启动时继续核对持久阶段。
                        turn=Project(turn,update.Reply,update.Receipt,false);
                        sequence++;
                        return;
                    }
                    if (update.Stage=="finished")
                    {
                        var final=Project(turn,update.Reply,update.Receipt,update.ResultState=="candidate");
                        try { Persist(final); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            turn=final with {Notice="试聊副本保存失败，请先复制回复并核对流水。"};
                            sequence++;
                        }
                        return;
                    }
                    // 正文增量及收件由执行器独立持久化。试聊只负责当前轮的显示。
                    // 结算期间仍允许前端补查，避免漏掉最终通知后停在中间状态。
                    turn=turn with {State="running",Reply=update.Reply,Usage=update.Receipt?.Usage};
                    sequence++;
                    Persisted?.Invoke(update.Stage=="received"?turn with {State="received"}:turn);
                }
            }
            work=executor.Submit(pending,confirmed,text=>Valid(first with {Reply=text}),Observe,notify).Finished;
            pending=null;
            preview=null;
            history.Clear();
            if (plan.Messages.Length>2) history.AddRange(plan.Messages[1..^1]);
        }
    }

    public void Stop(Guid id)
    {
        lock (sync) if (turn?.Id==id && turn.TaskId is Guid task) executor.Stop(task);
    }

    // 先核对旧分片已解锁，清空过程中只共享删除权。删除索引失败时仍保留分片。
    FileStream? HoldLegacyForClear()
    {
        try { return File.Open(path+".parts",FileMode.Open,FileAccess.Read,FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new CatalogError("旧版试聊片段暂时无法清空，请解除占用后再试。"); }
    }

    public void Clear(Guid id)
    {
        lock (sync)
        {
            Idle(clearing:true);
            if ((turn?.Id ?? Guid.Empty)!=id) throw new CatalogError("试聊已变化，请刷新。");
            using var held=legacyDeferred?HoldLegacyForClear():null;
            ForgetBody(turn);
            File.Delete(path);
            File.Delete(path+".new");
            File.Delete(path+".invalid");
            CallJournal.Delete(path+".parts");
            legacyDeferred=false;
            history.Clear();
            turn=null;
            preview=null;
            pending=null;
            sequence++;
        }
    }

    public Task WaitAsync() { lock (sync) return work; }

    public void Dispose()
    {
        lock (sync) closed=true;
        if (ownsExecutor) executor.Dispose();
        if (turn?.State=="completed")
        {
            CallJournal.Remove(path);
            ForgetBody(turn);
        }
    }
}
