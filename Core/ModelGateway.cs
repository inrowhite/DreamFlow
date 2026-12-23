using System.Text.Json;

namespace DreamFlow.Core;

public record TrialTurn(Guid Id, string AgentId, Guid AgentRevision, Target Target, Guid ProviderRevision,
    string Text, string Reply, string State, string Notice, DateTimeOffset Started, bool Json,
    Meter? Usage=null, string Outcome="成功", string? Test=null);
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
    readonly Billing ledger;
    readonly ICompletions source;
    readonly bool online;
    readonly Func<Task> notify;
    readonly object sync=new();
    readonly List<ChatLine> history=[];
    readonly string path;
    TrialPreview? preview;
    TrialTurn? turn;
    CancellationTokenSource? stopping;
    Task work=Task.CompletedTask;
    long sequence;
    bool closed;

    public ModelGateway(Profile profile, ICompletions source, Func<Task>? notify=null)
    {
        this.profile=profile;
        this.source=source;
        this.notify=notify ?? (()=>Task.CompletedTask);
        online=source is OnlineCompletions;
        ledger=new(profile,online:online);
        path=Path.Combine(profile.Root,"Temp",online?"online-trial.json":"trial.json");
        Restore();
    }

    // 单个隔离试聊。只保留最近一次恢复副本，旧轮次仅在本机内存中存在。
    void Persist(TrialTurn value)
    {
        using (var file=new FileStream(path+".new",FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(file,value);
            file.Flush(true);
        }
        File.Move(path+".new",path,true);
        turn=value;
        sequence++;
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
        if (turn==null || DateTimeOffset.UtcNow-turn.Started>TimeSpan.FromHours(24))
        { File.Delete(path); turn=null; return; }
        using var db=new Store(profile.Database);
        var charge=db.Charges(online).Find(turn.Id);
        if (charge==null || charge.Details.Quote.Request.Model!=turn.Target.Model ||
            charge.Details.Quote.Request.Provider!=turn.Target.Provider ||
            charge.Details.Quote.ProviderRevision!=turn.ProviderRevision)
        { File.Delete(path); turn=null; return; }
        if (turn.State=="received") Commit();
        else if (turn.State is "reserved" or "running")
            Persist(turn with { State="draft", Notice=charge.State=="released"?"未外发，已释放预留。":"中断后结果不明，未自动重发。" });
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

    void Commit()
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

    void Idle()
    {
        if (closed || stopping!=null) throw new CatalogError("试运行仍在进行，请先停止或等待完成。");
        if (turn?.State=="received") Commit();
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
        if (source is OnlineCompletions live) live.Validate(plan);
        return plan;
    }

    public TrialPreview Preview(TrialInput input)
    {
        lock (sync)
        {
            Idle();
            return preview=Build(input,Guid.NewGuid());
        }
    }

    public void Start(Guid id,bool confirmed)
    {
        lock (sync)
        lock (Writes.Gate)
        {
            Idle();
            if (preview==null || preview.Quote.Request.Id!=id) throw new CatalogError("预览已失效，请重新预览。");
            var plan=Build(preview.Input,id);
            if (online && !confirmed) throw new CatalogError("请先确认本次在线发送。");
            if (plan.Quote!=preview.Quote || !plan.Messages.SequenceEqual(preview.Messages))
                throw new CatalogError("模型、费用或资料已变化，请重新预览。");
            ledger.Reserve(plan.Quote,confirmed);
            preview=null;
            try
            {
                Persist(new(id,plan.Input.AgentId,plan.Input.Revision,plan.Target,plan.Quote.ProviderRevision,
                    plan.Input.Text,"","reserved","",DateTimeOffset.UtcNow,plan.Json,Test:plan.Quote.Request.Test));
            }
            catch { ledger.Release(id); throw; }
            history.Clear();
            if (plan.Messages.Length>2) history.AddRange(plan.Messages[1..^1]);
            stopping=new();
            work=Task.Run(()=>Generate(plan,stopping.Token));
        }
    }

    async Task Signal()
    {
        try { await notify().WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (Exception) { /* 重连按任务标识与序号补取，不重发。 */ }
    }

    async Task Generate(TrialPreview plan,CancellationToken stop)
    {
        var id=plan.Quote.Request.Id;
        bool sent=false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(plan.Input.Scenario=="timeout"?2:45));
        try
        {
            lock (sync)
            lock (Writes.Gate)
            {
                stop.ThrowIfCancellationRequested();
                using var db=new Store(profile.Database);
                if (!Matches(db,turn!) || ledger.Settings(db).Revision!=plan.Quote.BudgetRevision)
                    throw new CatalogError("目标或预算已变化，请重新预览。");
                if (source is OnlineCompletions live) live.Validate(plan);
                ledger.Dispatch(id);
                sent=true;
                Persist(turn! with { State="running" });
            }
            await Signal();
            await foreach (var part in source.Read(plan,limit.Token).WithCancellation(limit.Token))
            {
                lock (sync)
                {
                    limit.Token.ThrowIfCancellationRequested();
                    var next=turn! with { Reply=turn!.Reply+part.Text };
                    if (part.Done)
                    {
                        bool valid=!part.Incomplete && Valid(next) && (online || Agents.Tokens(next.Reply)<=plan.Quote.Request.Output);
                        Persist(next with { State="received", Usage=part.Usage, Outcome=valid?"成功":"失败",
                            Notice=valid?"":part.Truncated?$"服务因长度限制停止（本次最多输出 {plan.Quote.Request.Output} Token）。请核对思考模式或调整输出上限，已保留草稿。":
                                string.IsNullOrWhiteSpace(next.Reply)?"服务未返回可见正文，已保留草稿。":"输出未完成或格式不符，已保留草稿。" });
                        Commit();
                        return;
                    }
                    Persist(next);
                }
                await Signal();
            }
            throw new IOException();
        }
        catch (Exception error)
        {
            lock (sync)
            {
                if (turn?.State!="received")
                {
                    var (outcome,notice)=error switch
                    {
                        OperationCanceledException when stop.IsCancellationRequested => ("已取消","已停止，已保留输入和片段。"),
                        OperationCanceledException => ("超时","等待超时，结果不明，未自动重发。"),
                        CatalogError e => ("失败",e.Message),
                        _ => ("结果不明","生成中断，未自动重发，请核对用量。")
                    };
                    if (sent) ledger.Finish(id,outcome,null); else ledger.Release(id);
                    Persist(turn! with { State="draft", Outcome=outcome, Notice=notice });
                }
            }
        }
        finally
        {
            lock (sync) { stopping?.Dispose(); stopping=null; }
            await Signal();
        }
    }

    public void Stop(Guid id)
    {
        lock (sync) { if (turn?.Id==id) stopping?.Cancel(); }
    }

    public void Clear(Guid id)
    {
        lock (sync)
        {
            Idle();
            if ((turn?.Id ?? Guid.Empty)!=id) throw new CatalogError("试聊已变化，请刷新。");
            File.Delete(path);
            history.Clear();
            turn=null;
            preview=null;
            sequence++;
        }
    }

    public Task WaitAsync() { lock (sync) return work; }

    public void Dispose()
    {
        lock (sync) { closed=true; stopping?.Cancel(); }
        try { work.GetAwaiter().GetResult(); }
        catch (Exception) { /* 启动时核对持久阶段。 */ }
        if (turn?.State=="completed")
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 重启时检查过期时间。 */ }
        }
    }
}
