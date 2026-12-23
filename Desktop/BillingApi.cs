using DreamFlow.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DreamFlow;

static class BillingApi
{
    public record Simulation(Guid Id, bool Confirmed, string Scenario);
    public record Reconcile(Guid Id, Meter Usage);

    public static void Map(WebApplication app, Profile profile)
    {
        var ledger = new Billing(profile);
        var live = new Billing(profile,online:true);
        app.MapGet("/api/online/billing", live.Report);
        app.MapPost("/api/online/billing/settings", (Budget value) => live.Configure(value));
        app.MapPost("/api/online/billing/reconcile", (Reconcile update) =>
        {
            if (update.Usage == null) throw new CatalogError("请填写核对后的用量。");
            live.Reconcile(update.Id,update.Usage);
            return live.Report();
        });
        var previews = new Dictionary<Guid, Quote>();
        app.MapGet("/api/billing", ledger.Report);
        app.MapPost("/api/billing/settings", (Budget budget) => ledger.Configure(budget));
        app.MapPost("/api/billing/preview", (EstimateRequest request) =>
        {
            var quote = ledger.Preview(request with { Id = Guid.NewGuid() });
            lock (previews)
            {
                if (previews.Count >= 64) previews.Remove(previews.Keys.First());
                previews.Add(quote.Request.Id, quote);
            }
            return quote;
        });
        app.MapPost("/api/billing/simulate", (Simulation action) =>
        {
            if (action.Scenario is not ("success" or "timeout" or "missing" or "cancel" or "failed" or "stop"))
                throw new CatalogError("模拟场景无效。");
            Quote quote;
            lock (previews)
            {
                if (!previews.Remove(action.Id, out var saved)) throw new CatalogError("预览已过期，请刷新记录并重新估价。");
                quote = saved;
            }
            ledger.Reserve(quote, action.Confirmed);
            if (action.Scenario == "cancel") ledger.Release(action.Id);
            else
            {
                ledger.Dispatch(action.Id);
                var r = quote.Request;
                var outcome = action.Scenario switch
                {
                    "timeout" => "超时", "failed" => "失败", "stop" => "已取消", _ => "成功"
                };
                Meter? tokens = action.Scenario is "timeout" or "missing" or "stop" ? null :
                    new(r.Input, Math.Max(1, r.Output / 2), r.Input / 4);
                ledger.Finish(action.Id, outcome, tokens);
            }
            return ledger.Report();
        });
        app.MapPost("/api/billing/reconcile", (Reconcile update) =>
        {
            if (update.Usage == null) throw new CatalogError("请填写核对后的用量。");
            ledger.Finish(update.Id, "结果不明", update.Usage);
            return ledger.Report();
        });
    }
}
