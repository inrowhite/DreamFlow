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
public record Attempt(Quote Quote, DateTimeOffset Started);
public record Charge(Guid Id, DateOnly Day, string Snapshot, string State, string Outcome,
    string? Usage = null, decimal? Amount = null, long? DurationMs = null)
{
    public Attempt Details => JsonSerializer.Deserialize<Attempt>(Snapshot)!;
    public Meter? Tokens => Usage == null ? null : JsonSerializer.Deserialize<Meter>(Usage);
}
public record Totals(decimal Settled, decimal Held, long Tokens, int Background, int Pending);
public record History(Charge[] Entries, Budget Budget, bool Incomplete, bool Online=false);

public sealed class Billing(Profile profile, Func<DateTimeOffset>? clock = null, bool online=false)
{
    string Policy => online ? "online.budget" : "simulation.budget";
    string Review => online ? "online.review" : "simulation.review";
    DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.Now;
    static DateOnly Day(DateTimeOffset time) => DateOnly.FromDateTime(time.DateTime);
    static DateOnly Start(DateOnly day) => new(day.Year, day.Month, 1);
    internal Budget Settings(Store db) => db.Settings.Find(Policy) is { } row
        ? JsonSerializer.Deserialize<Budget>(row.Value)! : online ? new(Guid.Empty,"CNY",null,0,0,0,0) : Budget.Demo;
    bool Incomplete(Store db) => db.Settings.Find(Review)?.Value == "true";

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

    static Totals Sum(IEnumerable<Charge> records)
    {
        decimal paid = 0, held = 0;
        long tokens = 0;
        int background = 0, pending = 0;
        foreach (var row in records)
        {
            if (row.State == "released") continue;
            var quote = row.Details.Quote;
            if (quote.Request.Background) background++;
            if (row.Amount is decimal amount) paid += amount;
            else { held += quote.Estimate; pending++; }
            if (row.Tokens is Meter m) tokens += (long)m.Input + m.Output;
        }
        return new(paid, held, tokens, background, pending);
    }

    (Totals Today, Totals Month) Usage(Store db, DateOnly day)
    {
        var start = Start(day);
        var end = start.AddMonths(1);
        var rows = db.Charges(online).AsNoTracking().Where(c => c.Day >= start && c.Day < end).ToArray();
        return (Sum(rows.Where(c => c.Day == day)), Sum(rows));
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
            var entries = db.Charges(online).AsNoTracking().AsEnumerable().OrderByDescending(c => c.Details.Started)
                .Select(c => new { c.Id, c.Day, c.State, c.Outcome, c.Tokens, c.Amount, c.DurationMs, c.Details }).ToArray();
            return new { day, budget, today, month, entries, incomplete = Incomplete(db) };
        }
    }

    public (Totals Today, Totals Month) Current()
    {
        using var db = new Store(profile.Database);
        return Usage(db, Day(Now));
    }

    // 只接受服务端重新计算后仍与预览一致的请求。重复标识绝不再次取得外发权。
    public void Reserve(Quote preview, bool confirmed) => Writes.Run(profile, db =>
    {
        var request = preview.Request;
        if (db.Charges(online).Find(request.Id) != null) throw new CatalogError("该请求已记录，请刷新查看流水。");
        var budget = Settings(db);
        var quote = Calculate(db, request, budget);
        if (quote != preview) throw new CatalogError("配置或估价已变化，请重新预览。");
        if (quote.NeedsConfirmation && !confirmed) throw new CatalogError("费用超过提醒阈值，请先确认。");
        var now = Now;
        var day = Day(now);
        var (today, month) = Usage(db, day);
        if (online && (request.Provider==Guid.Empty || request.Background))
            throw new CatalogError("在线模式仅支持手动选择真实模型。");
        if (online && request.Test!=null)
        {
            var used=Sum(db.Charges(true).AsNoTracking().AsEnumerable().Where(c=>
                c.Details.Quote.Request.Test!=null && c.Details.Quote.Request.Provider==request.Provider &&
                c.Details.Quote.Price.Accounting==budget.Currency));
            if (budget.TestLimit<=0 || used.Settled+used.Held+quote.Estimate>budget.TestLimit)
                throw new CatalogError("TP-03 供应商测试额度不足，请先核对已用与预留。");
        }
        if (request.Background && Incomplete(db)) throw new CatalogError("历史用量待核对，后台已暂停。");
        if (request.Background && today.Background >= budget.BackgroundLimit)
            throw new CatalogError("今日后台调用已达上限，仍可手动试算。");
        bool Exceeds(Totals totals, decimal limit) => totals.Settled + totals.Held >= limit ||
            totals.Settled + totals.Held + quote.Estimate > limit;
        if (Exceeds(today, budget.Daily)) throw new CatalogError("每日硬预算不足，已阻止新增调用。");
        if (Exceeds(month, budget.Monthly)) throw new CatalogError("每月硬预算不足，已阻止新增调用。");
        db.Charges(online).Add(new(request.Id, day, JsonSerializer.Serialize(new Attempt(quote, now)), "reserved", "准备中"));
        return true;
    });

    Charge Change(Guid id, Func<Charge,Charge> update) => Writes.Run(profile, db =>
    {
        var row = db.Charges(online).Find(id) ?? throw new CatalogError("请求不存在。");
        var next = update(row);
        db.Charges(online).Entry(row).CurrentValues.SetValues(next);
        return next;
    });

    public Charge Dispatch(Guid id) => Change(id, row => row.State == "reserved"
        ? row with { State = "sent", Outcome = "处理中" } : throw new CatalogError("不能重复发出请求。"));

    public Charge Release(Guid id) => Change(id, row => row.State == "reserved"
        ? row with { State = "released", Outcome = "发送前取消" } : throw new CatalogError("已外发，不能释放预留。"));

    public Charge Reconcile(Guid id, Meter usage)
    {
        lock (Writes.Gate)
        {
            using var db=new Store(profile.Database);
            if (db.Charges(online).Find(id)?.State!="pending") throw new CatalogError("仅可核对未结算项。");
            return Finish(id,"结果不明",usage with { Manual=true, Reasoning=null });
        }
    }

    public Charge Finish(Guid id, string outcome, Meter? usage) => Change(id, row =>
    {
        if (row.State == "settled" && usage == row.Tokens) return row;
        if (row.State is not ("sent" or "pending") || outcome is not ("成功" or "失败" or "超时" or "已取消" or "结果不明"))
            throw new CatalogError("请求状态已变化，请刷新核对。");
        var attempt = row.Details;
        var duration = row.DurationMs ?? Math.Max(0, (long)(Now - attempt.Started).TotalMilliseconds);
        var result = row with { Outcome = row.State == "pending" && row.Outcome!="结果不明" ? row.Outcome : outcome, DurationMs = duration };
        if (usage == null) return result with { State = "pending" };
        if (usage.Input is < 0 or > 100000000 || usage.Output is < 0 or > 100000000 ||
            usage.Cached < 0 || usage.Cached > usage.Input) throw new CatalogError("用量无效，请核对缓存和输入。");
        return result with { State = "settled", Usage = JsonSerializer.Serialize(usage),
            Amount = attempt.Quote.Price.Cost(usage.Input, usage.Output, usage.Cached) };
    });

    public void Recover() => Writes.Run(profile, db =>
    {
        foreach (var row in db.Charges(online).Where(c => c.State == "sent" || c.State == "reserved"))
            db.Charges(online).Entry(row).CurrentValues.SetValues(row.State == "reserved"
                ? row with { State = "released", Outcome = "未发出" }
                : row with { State = "pending", Outcome = "结果不明" });
        return true;
    });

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
