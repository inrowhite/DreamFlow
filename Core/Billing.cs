using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record Budget(Guid Revision, string Currency, decimal? CnyPerUsd, decimal Daily, decimal Monthly,
    decimal Reminder, int BackgroundLimit, decimal TestLimit = 0)
{
    // 仅供模拟使用。真实服务必须另行授权。
    public static Budget Demo => new(Guid.Empty, "CNY", null, 2, 10, 0.10m, 0);
}

public record EstimateRequest(Guid Id, Guid Provider, string Model, int Input, int Output, bool Background,
    string? Test=null);
public record Price(string Kind, string Currency, decimal Input, decimal Output, decimal? Cache,
    string Accounting, decimal Rate)
{
    public decimal Cost(int input, int output, int? cached)
    {
        // 命中量未知时按较贵的一档估算，不假设一定有折扣。
        decimal price = cached.HasValue ? Input : Math.Max(Input, Cache ?? Input);
        decimal native = (input - (cached ?? 0)) * price + (cached ?? 0) * (Cache ?? Input) + output * Output;
        return native / 1_000_000m * Rate;
    }
}

public record Quote(EstimateRequest Request, Guid ProviderRevision, Guid BudgetRevision, string Service,
    Price Price, decimal Estimate, bool NeedsConfirmation);
public record Meter(int Input, int Output, int? Cached, bool Manual=false, int? Reasoning=null);
public record Attempt(Quote Quote, DateTimeOffset Started,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CallOrigin? Origin=null);
public record Charge(Guid Id, DateOnly Day, string Snapshot, string State, string Outcome,
    string? Usage = null, decimal? Amount = null, long? DurationMs = null)
{
    public Attempt Details => JsonSerializer.Deserialize<Attempt>(Snapshot) is
        {Quote:{Request:not null,Price:not null}} attempt ? attempt : throw new JsonException("流水缺少估价。");
    public Meter? Tokens => Usage == null ? null : JsonSerializer.Deserialize<Meter>(Usage);
}
public record Totals(decimal Settled, decimal Held, long Tokens, int Background, int Pending);
public record History(Charge[] Entries, Budget Budget, bool Incomplete, bool Online=false);
internal sealed class BudgetExceeded(string message,decimal estimate) : CatalogError(message)
{
    internal decimal Estimate {get;}=estimate;
}

public sealed class Billing(Profile profile, Func<DateTimeOffset>? clock = null, bool online=false)
{
    string Policy => online ? "online.budget" : "simulation.budget";
    string Review => online ? "online.review" : "simulation.review";
    DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.Now;
    internal DateTimeOffset Clock => Now;
    static DateOnly Day(DateTimeOffset time) => DateOnly.FromDateTime(time.DateTime);
    static DateOnly Start(DateOnly day) => new(day.Year, day.Month, 1);
    internal Budget Settings(Store db) => ReadSettings(db,online);
    internal static Budget ReadSettings(Store db,bool online) =>
        db.Settings.Find(online?"online.budget":"simulation.budget") is { } row
            ? JsonSerializer.Deserialize<Budget>(row.Value)! : online ? new(Guid.Empty,"CNY",null,0,0,0,0) : Budget.Demo;
    bool Incomplete(Store db) => db.Settings.Find(Review)?.Value == "true";
    internal void RequireReview(Store db) => Workspace.Write(db,Review,"true");

    // 计费按预留时的快照核对，不依赖当前供应商设置。来源字段异常时仅可读取计价部分，
    // 不能用这种降级读取建立任务关联、结算或补全来源。
    record Pricing(Quote Quote,DateTimeOffset Started);
    static Attempt ForBudget(Charge row)
    {
        try
        {
            Attempt attempt;
            try { attempt=row.Details; }
            catch (JsonException)
            {
                var data=JsonSerializer.Deserialize<Pricing>(row.Snapshot) ?? throw new JsonException();
                attempt=new(data.Quote,data.Started);
            }
            CheckPrice(row,attempt);
            return attempt.Origin is {Owner:null} ? attempt with {Origin=null} : attempt;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            throw new CatalogError("历史流水的估价或用量无法核对，已暂停新增预留。请核对本地流水。");
        }
    }

    internal static void CheckPrice(Charge row,Attempt attempt)
    {
        try
        {
            if (attempt.Quote is not {Request:{} request,Price:{} price} quote || request.Id!=row.Id ||
                request.Input<1 || request.Output<1 || price.Rate<=0 || price.Input<0 || price.Output<0 || price.Cache<0 ||
                price.Cost(request.Input,request.Output,null)!=quote.Estimate)
                throw new InvalidDataException("无法核对预留估价。");
            if (row.State=="settled")
            {
                if (row.Tokens is not {} meter || !Valid(meter) ||
                    row.Amount!=price.Cost(meter.Input,meter.Output,meter.Cached))
                    throw new InvalidDataException("流水金额和用量不匹配。");
            }
            else if (row.Usage!=null || row.Amount!=null) throw new InvalidDataException("流水状态和用量不匹配。");
        }
        catch (OverflowException e) { throw new InvalidDataException("流水数值超出范围。",e); }
    }

    public Budget Configure(Budget value) => Writes.Run(profile, db =>
    {
        var old = Settings(db);
        if (old.Revision != value.Revision) throw new CatalogError("预算已更新，请刷新。");
        if (value.Currency is not ("CNY" or "USD") || value.CnyPerUsd is <= 0 or > 10000
            || value.CnyPerUsd is > 0 and < 0.0001m || value.BackgroundLimit is < 0 or > 1000000 ||
            new[] { value.Daily, value.Monthly, value.Reminder, value.TestLimit }.Any(n => n < 0 || n > 100000000))
            throw new CatalogError("请检查预算、后台次数和汇率。");
        var start = Start(Day(Now));
        if (old.Currency != value.Currency && db.Charges(online).Any(c => c.Day >= start ||
                (c.State != "settled" && c.State != "released")))
            throw new CatalogError("本月已有流水或仍有未结算项，请在新月份结清后再更换记账币种。");
        var next = value with { Revision = Guid.NewGuid() };
        Workspace.Write(db, Policy, JsonSerializer.Serialize(next));
        return next;
    });

    internal static readonly ModelSpec Sample = new("demo",128000,8192,0,true,true,true,"priced","CNY",10,50,2,"");

    internal static Quote Calculate(Store db, EstimateRequest request, Budget budget)
    {
        if (request.Id == Guid.Empty) throw new CatalogError("缺少请求标识。");
        string service = "本地示例";
        Guid revision = Guid.Empty;
        ModelSpec model;
        if (request.Provider == Guid.Empty && request.Model == "demo")
            model = Sample;
        else
        {
            var row = db.Providers.Find(request.Provider) ?? throw new CatalogError("供应商已删除。");
            var spec = ModelCatalog.Decode(row);
            service = spec.Name;
            revision = row.Revision;
            model = spec.Models.SingleOrDefault(m => m.ModelId == request.Model)
                ?? throw new CatalogError("模型已变化，请刷新。");
        }
        if (request.Input < 1 || request.Output < 1 || request.Output > model.Output ||
            request.Input > model.Context - request.Output) throw new CatalogError("请核对输入、上下文和输出上限。");
        if (model.Pricing == "unknown") throw new CatalogError("价格未知，请先配置单价、保守上限或明确零价。");
        if (model.Pricing is not ("free" or "priced" or "ceiling") ||
            (model.Pricing != "free" && (model.InputPrice == null || model.OutputPrice == null)))
            throw new CatalogError("价格配置不完整，请重新配置。");
        bool free = model.Pricing == "free";
        decimal rate = model.Currency == budget.Currency || free ? 1 :
            budget.CnyPerUsd is not decimal fx ? throw new CatalogError("缺少手动汇率，无法预留。") :
            model.Currency == "USD" ? fx : 1m / fx;
        var price = new Price(model.Pricing, model.Currency, model.InputPrice ?? 0,
            model.OutputPrice ?? 0, model.CachePrice, budget.Currency, rate);
        decimal estimate = price.Cost(request.Input, request.Output, null);
        return new(request, revision, budget.Revision, service, price, estimate,
            !request.Background && estimate > budget.Reminder);
    }

    public Quote Preview(EstimateRequest request)
    {
        using var db = new Store(profile.Database);
        return Calculate(db, request, Settings(db));
    }

    static Totals Sum(IEnumerable<Charge> records,bool reserveSlots=false)
    {
        decimal paid = 0, held = 0;
        long tokens = 0;
        int background = 0, pending = 0;
        foreach (var row in records)
        {
            if (row.State == "released") continue;
            var quote = ForBudget(row).Quote;
            // 预留占并发名额，只有实际发出后才显示为请求。
            if (quote.Request.Background && (reserveSlots || row.State!="reserved")) background++;
            if (row.Amount is decimal amount) paid += amount;
            else { held += quote.Estimate; pending++; }
            if (row.Tokens is Meter m) tokens += (long)m.Input + m.Output;
        }
        return new(paid, held, tokens, background, pending);
    }

    internal (Totals Today, Totals Month) Usage(Store db, DateOnly day,bool reserveSlots=false)
    {
        var start = Start(day);
        var end = start.AddMonths(1);
        var rows = db.Charges(online).AsNoTracking().Where(c => c.Day >= start && c.Day < end).ToArray();
        return (Sum(rows.Where(c => c.Day == day),reserveSlots), Sum(rows,reserveSlots));
    }

    static object Summary(Totals totals, decimal limit) => new
    {
        totals.Settled, totals.Held, totals.Tokens, totals.Background, totals.Pending,
        used = totals.Settled + totals.Held, remaining = limit - totals.Settled - totals.Held
    };

    public object Report()
    {
        lock (Writes.Gate)
        {
            using var db = new Store(profile.Database);
            var day = Day(Now);
            var budget = Settings(db);
            var (daily, monthly) = Usage(db, day);
            var today = Summary(daily, budget.Daily);
            var month = Summary(monthly, budget.Monthly);
            var entries = db.Charges(online).AsNoTracking().AsEnumerable()
                .Select(c => new { c.Id, c.Day, c.State, c.Outcome, Details=ForBudget(c), c.Tokens, c.Amount, c.DurationMs })
                .OrderByDescending(c => c.Details.Started).ToArray();
            return new { day, budget, today, month, entries, incomplete = Incomplete(db) };
        }
    }

    public (Totals Today, Totals Month) Current()
    {
        using var db = new Store(profile.Database);
        return Usage(db, Day(Now));
    }

    // 只接受服务端重新计算后仍与预览一致的请求。重复标识绝不再次取得外发权。
    public void Reserve(Quote preview, bool confirmed) => Writes.Run(profile,db=>Reserve(db,preview,confirmed,null));

    internal Charge Reserve(Store db, Quote preview, bool confirmed, CallOrigin? origin,LifeAuthority? authority=null)
    {
        var request = preview.Request;
        if (db.Charges(online).Find(request.Id) != null) throw new CatalogError("该请求已记录，请刷新查看流水。");
        var budget = Settings(db);
        var quote = Calculate(db, request, budget);
        if (quote != preview) throw new CatalogError("配置或估价已变化，请重新预览。");
        if (quote.NeedsConfirmation && !confirmed) throw new CatalogError("费用超过提醒阈值，请先确认。");
        var now = Now;
        var day = Day(now);
        EnsureCapacity(db,quote,budget,day,authority);
        return db.Charges(online).Add(new(request.Id,day,JsonSerializer.Serialize(new Attempt(quote,now,origin)),
            "reserved","准备中")).Entity;
    }

    internal void CheckOnline(Store db,Quote quote,LifeAuthority? authority=null)=>EnsureCapacity(db,quote,Settings(db),Day(Now),authority);

    void EnsureCapacity(Store db,Quote quote,Budget budget,DateOnly day,LifeAuthority? authority)
    {
        var request=quote.Request;
        var (today, month) = Usage(db, day,reserveSlots:true);
        if(authority!=null && !authority.Covers(db,this,quote))throw new CatalogError("后台授权已失效。");
        if (online && (request.Provider==Guid.Empty || request.Background && authority==null))
            throw new CatalogError("在线模式仅支持手动选择真实模型。");
        if (online && request.Test!=null)
        {
            var used=TestUsage(db,request.Provider,budget.Currency);
            if (budget.TestLimit<=0 || used.Settled+used.Held+quote.Estimate>budget.TestLimit)
                throw new CatalogError("TP-03 供应商测试额度不足，请先核对已用与预留。");
        }
        if (request.Background && (Incomplete(db) || authority!=null && db.Charges(online).Any(c=>c.State=="pending")))
            throw new CatalogError("历史用量待核对，后台已暂停。");
        if (request.Background && today.Background >= budget.BackgroundLimit)
            throw new CatalogError("今日后台调用已达上限，仍可手动试算。");
        bool Exceeds(Totals totals, decimal limit) => totals.Settled + totals.Held >= limit ||
            totals.Settled + totals.Held + quote.Estimate > limit;
        if (Exceeds(today, budget.Daily)) throw new BudgetExceeded("每日硬预算不足，已阻止新增调用。",quote.Estimate);
        if (Exceeds(month, budget.Monthly)) throw new BudgetExceeded("每月硬预算不足，已阻止新增调用。",quote.Estimate);
    }

    // 排队期间可能跨日、预算被调整或另一任务实际用量超出估价。此处已包含本次预留。
    internal void Recheck(Store db, Charge row)
    {
        var budget=Settings(db);
        var quote=row.Details.Quote;
        if (row.Day!=Day(Now) || quote.BudgetRevision!=budget.Revision)
            throw new CatalogError("计费日或预算已变化，请重新预览。");
        var (today,month)=Usage(db,row.Day,reserveSlots:true);
        if (today.Settled+today.Held>budget.Daily || month.Settled+month.Held>budget.Monthly ||
            quote.Request.Background && (Incomplete(db) || today.Background>budget.BackgroundLimit ||
                row.Details.Origin?.Approval=="life-budget" && db.Charges(online).Any(c=>c.State=="pending")))
            throw new CatalogError("剩余额度已变化，请重新预览。");
        if (online && quote.Request.Test!=null)
        {
            var used=TestUsage(db,quote.Request.Provider,budget.Currency);
            if (used.Settled+used.Held>budget.TestLimit) throw new CatalogError("TP-03 额度已变化。");
        }
    }

    static Totals TestUsage(Store db,Guid provider,string currency) =>
        Sum(db.Charges(true).AsNoTracking().AsEnumerable().Where(c=> {
            var quote=ForBudget(c).Quote;
            return quote.Request.Test!=null && quote.Request.Provider==provider && quote.Price.Accounting==currency;
        }));

    Charge Change(Store db,Guid id, Func<Charge,Charge> update)
    {
        var row = db.Charges(online).Find(id) ?? throw new CatalogError("请求不存在。");
        var next = update(row);
        db.Charges(online).Entry(row).CurrentValues.SetValues(next);
        return next;
    }

    // 费用演练与旧版试聊不能绕过执行器改变新任务的流水状态。
    Charge Standalone(Guid id,Func<Store,Charge> change) => Writes.Run(profile,db=>
    {
        if (db.Charges(online).Find(id)?.Details.Origin!=null)
            throw new CatalogError("模型任务需按原执行阶段处理。");
        return change(db);
    });

    public Charge Dispatch(Guid id) => Standalone(id,db=>Dispatch(db,id));
    internal Charge Dispatch(Store db,Guid id) => Change(db,id, row => row.State == "reserved"
        ? row with { State = "sent", Outcome = "处理中" } : throw new CatalogError("不能重复发出请求。"));

    public Charge Release(Guid id) => Standalone(id,db=>Release(db,id));
    internal Charge Release(Store db,Guid id) => Change(db,id, row => row.State == "reserved"
        ? row with { State = "released", Outcome = "发送前取消" } : throw new CatalogError("已外发，不能释放预留。"));

    public Charge Reconcile(Guid id, Meter usage) => Writes.Run(profile, db =>
    {
        if (db.Charges(online).Find(id) is not {State:"pending"} row) throw new CatalogError("仅可核对未结算项。");
        // 被隔离的来源可能连 TaskId 也已损坏，以任务表的真实外键查核对标记。
        var linked=db.ModelCalls.SingleOrDefault(c=>online?c.OnlineChargeId==id:c.SimulationChargeId==id);
        if (linked!=null && CallStore.NeedsReview(db,linked.Id))
            throw new CatalogError("任务与流水尚未配对，请先核对来源。");
        return Finish(db,id,"结果不明",usage with { Manual=true, Reasoning=null });
    });

    public Charge Finish(Guid id,string outcome,Meter? usage) => Standalone(id,db=>Finish(db,id,outcome,usage));

    internal static bool Valid(Meter usage) => usage.Input is >=0 and <=100000000 && usage.Output is >=0 and <=100000000 &&
        !(usage.Cached<0 || usage.Cached>usage.Input);

    internal Charge Finish(Store db,Guid id, string outcome, Meter? usage) => Change(db,id, row =>
    {
        if (row.State == "settled" && usage == row.Tokens) return row;
        if (row.State is not ("sent" or "pending") || outcome is not ("成功" or "失败" or "超时" or "已取消" or "结果不明"))
            throw new CatalogError("请求状态已变化，请刷新核对。");
        var attempt = row.Details;
        var duration = row.DurationMs ?? Math.Max(0, (long)(Now - attempt.Started).TotalMilliseconds);
        var result = row with { Outcome = row.State == "pending" && row.Outcome!="结果不明" ? row.Outcome : outcome, DurationMs = duration };
        if (usage == null) return result with { State = "pending" };
        if (!Valid(usage)) throw new CatalogError("用量无效，请核对缓存和输入。");
        return result with { State = "settled", Usage = JsonSerializer.Serialize(usage),
            Amount = attempt.Quote.Price.Cost(usage.Input, usage.Output, usage.Cached) };
    });

    // OperationId 在两本账之间也唯一。仅为无法配对的来源保留阻止重放的键，不伪造任务或批准。
    internal static string Unpaired(Guid operation) => $"model.unpaired.{operation:N}";

    bool FlagUnpaired(Store db,Charge charge)
    {
        if (charge.Details.Origin is not {} origin) return false;
        var task=db.ModelCalls.Find(origin.TaskId);
        if (task!=null && CallStore.Matches(task,charge,online)) return false;
        Workspace.Write(db,Unpaired(origin.OperationId),"true");
        return true;
    }

    public void Recover()
    {
        new CallStore(profile,this,online).Recover();
        Writes.Run(profile, db =>
        {
            // 兼容早期合并后只有流水的副本。缺失任务时保留已用额度，不能把新式预留当旧式未发送。
            var charges=db.Charges(online);
            var detached=online
                ? charges.Where(c=>!db.ModelCalls.Any(t=>t.OnlineChargeId==c.Id))
                : charges.Where(c=>!db.ModelCalls.Any(t=>t.SimulationChargeId==c.Id));
            bool review=false;
            foreach (var row in detached.Where(c=>c.Snapshot.Contains("\"Origin\"") ||
                c.State=="sent" || c.State=="reserved").ToArray())
            {
                bool orphan;
                try { orphan=FlagUnpaired(db,row); }
                catch (JsonException)
                {
                    // 来源损坏时不能判断是否外发，原流水、预留和已结算值都保留。
                    Workspace.Write(db,$"{Review}.{row.Id:N}","核对未关联流水。");
                    review=true;
                    continue;
                }
                if (orphan) review=true;
                if (row.State is not ("sent" or "reserved")) continue;
                charges.Entry(row).CurrentValues.SetValues(!orphan && row.State == "reserved"
                    ? row with { State = "released", Outcome = "未发出" }
                    : row with { State = "pending", Outcome = "结果不明" });
            }
            if (review) Workspace.Write(db,Review,"true");
            return true;
        });
    }

    public History Capture()
    {
        lock (Writes.Gate)
        {
            using var db = new Store(profile.Database);
            return new(db.Charges(online).AsNoTracking().ToArray(), Settings(db), Incomplete(db),online);
        }
    }

    // 恢复候选库时传入切换前的本机流水。缺失历史或冲突时暂停后台，待人工核对。
    public void Merge(History? local) => Writes.Run(profile, db =>
    {
        if (local!=null && local.Online!=online) throw new CatalogError("在线与模拟流水不能合并。");
        var review = local == null || local.Incomplete || Incomplete(db);
        if (local != null)
        {
            Workspace.Write(db, Policy, JsonSerializer.Serialize(local.Budget));
            foreach (var item in local.Entries)
            {
                if (FlagUnpaired(db,item)) review=true;
                var older = db.Charges(online).Find(item.Id);
                if (older == null) { db.Charges(online).Add(item); continue; }
                if (older.Snapshot != item.Snapshot || older.Day != item.Day ||
                    (older.State == "settled" && item.State == "settled" &&
                        (older.Amount != item.Amount || older.Tokens != item.Tokens)) ||
                    (older.State == "released" && item.State is not ("reserved" or "released")) ||
                    (item.State == "released" && older.State is not ("reserved" or "released")))
                { review = true; continue; }
                if (older.State != "settled" && (item.State == "settled" || older.State == "reserved" ||
                    (item.State == "pending" && older.State == "sent")))
                    db.Charges(online).Entry(older).CurrentValues.SetValues(item);
            }
        }
        Workspace.Write(db, Review, review ? "true" : "false");
        return true;
    });
}
