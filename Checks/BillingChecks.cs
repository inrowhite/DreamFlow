using DreamFlow.Core;

static class BillingChecks
{
    sealed class EmptyVault : ICredentials
    {
        public bool Available(Guid id, string address) => false;
        public void Remove(Guid id) => throw new InvalidOperationException();
    }

    public static void Run(Profile profile, Action<bool,string> check)
    {
        void Reject(Action action, string contains)
        {
            try { action(); throw new InvalidOperationException(contains); }
            catch (CatalogError e) when (e.Message.Contains(contains)) { check(true, contains); }
        }
        var now = new DateTimeOffset(2026, 12, 30, 23, 59, 59, TimeSpan.FromHours(8));
        var ledger = new Billing(profile, () => now);
        var catalog = new ModelCatalog(profile, new EmptyVault());
        var usd = new ModelSpec("usd",10000,5000,1,false,false,true,"priced","USD",10,20,1,"");
        var spec = new ProviderSpec("测试计价","https://billing.example/v1",[
            usd, usd with { ModelId="free", Pricing="free", InputPrice=null, OutputPrice=null, CachePrice=null },
            usd with { ModelId="unknown", Pricing="unknown", InputPrice=null, OutputPrice=null, CachePrice=null },
            usd with { ModelId="limit", Pricing="ceiling" }]);
        var provider = catalog.Save(new(Guid.Empty,Guid.Empty,spec));
        Quote Estimate(string model="demo", int input=5000, bool background=false) =>
            ledger.Preview(new(Guid.NewGuid(),model=="demo" ? Guid.Empty : provider,model,input,1000,background));
        Reject(()=>Estimate("unknown"),"价格未知");
        Reject(()=>Estimate("usd"),"缺少手动汇率");
        var free = Estimate("free");
        ledger.Reserve(free,false);
        ledger.Dispatch(free.Request.Id);
        var zero = ledger.Finish(free.Request.Id,"成功",new(1,2,0));
        check(zero.Amount==0 && ledger.Current().Today.Tokens==3,"explicit zero tracked");
        var config = ledger.Configure(Budget.Demo with { Daily=0.1m, Monthly=0.15m, BackgroundLimit=1, CnyPerUsd=7 });
        Reject(()=>ledger.Configure(Budget.Demo),"预算已更新");
        check(!Estimate(input:4999).NeedsConfirmation && !Estimate().NeedsConfirmation &&
            Estimate(input:5001).NeedsConfirmation,"threshold below equal above");
        Reject(()=>ledger.Reserve(Estimate(input:5001),false),"请先确认");
        Reject(()=>ledger.Reserve(Estimate(input:5001),true),"每日硬预算");
        var quotes = new[] { Estimate(),Estimate() };
        Parallel.ForEach(quotes, q =>
        {
            try { ledger.Reserve(q,false); }
            catch (CatalogError e) when (e.Message.Contains("每日硬预算")) { }
        });
        var winner = ledger.Capture().Entries.Single(c=>c.State=="reserved");
        check(ledger.Current().Today.Held==0.1m,"atomic last slot");
        Reject(()=>ledger.Reserve(winner.Details.Quote,false),"已记录");
        ledger.Dispatch(winner.Id);
        Reject(()=>ledger.Dispatch(winner.Id),"重复发出");
        Reject(()=>ledger.Release(winner.Id),"不能释放");
        var oldBackup = Backup.Create(profile);
        var pending = ledger.Finish(winner.Id,"超时",null);
        check(pending.Amount==null && ledger.Current().Today.Held==0.1m,"timeout retains hold");
        Reject(()=>ledger.Finish(winner.Id,"超时",new(1,1,2)),"用量无效");
        var meter = new Meter(5000,500,1000);
        var settled = ledger.Finish(winner.Id,"成功",meter);
        check(settled.Amount==0.067m && settled.Outcome=="超时" && ledger.Current().Today.Held==0,"cached settlement");
        check(ledger.Finish(winner.Id,"成功",meter)==settled,"settle once");
        Reject(()=>ledger.Finish(winner.Id,"成功",new(2,2,0)),"请求状态");
        now = now.AddSeconds(2);
        check(ledger.Current().Today.Settled==0 && ledger.Current().Month.Settled==0.067m,"local midnight");
        Reject(()=>ledger.Reserve(Estimate(),true),"每月硬预算");
        var stale = Estimate("usd");
        config = ledger.Configure(config with { Daily=2, Monthly=10 });
        Reject(()=>ledger.Reserve(stale,true),"重新预览");
        var background = Estimate("limit",background:true);
        check(!background.NeedsConfirmation && background.Estimate==0.49m,"ceiling and FX");
        ledger.Reserve(background,false);
        ledger.Release(background.Request.Id);
        check(ledger.Current().Today.Background==0,"unsent releases count");
        var paid = Estimate("usd",background:true);
        ledger.Reserve(paid,false);
        ledger.Dispatch(paid.Request.Id);
        ledger.Finish(paid.Request.Id,"已取消",null);
        Reject(()=>ledger.Reserve(Estimate("free",background:true),false),"后台调用已达上限");
        config = ledger.Configure(config with { CnyPerUsd=8 });
        check(ledger.Finish(paid.Request.Id,"成功",new(5000,1000,0)).Amount==0.49m,"FX snapshot after cancellation");
        var lost = Estimate();
        ledger.Reserve(lost,false);
        ledger.Dispatch(lost.Request.Id);
        var unsent = Estimate();
        ledger.Reserve(unsent,false);
        var restarted = new Billing(profile,()=>now);
        restarted.Recover();
        restarted.Recover();
        check(restarted.Current().Today.Held==0.1m && restarted.Current().Today.Pending==1,"recover without resend");
        var restored = new Profile(Path.Combine(profile.Root,"billing-restore"));
        Directory.CreateDirectory(Path.GetDirectoryName(restored.Database)!);
        File.Copy(new Profile(oldBackup).Database,restored.Database);
        Store.Initialize(restored);
        var target = new Billing(restored,()=>now);
        var local = ledger.Capture();
        target.Merge(local);
        target.Merge(local);
        check(target.Current()==ledger.Current() && target.Capture().Entries.Length==local.Entries.Length,
            "older backup merged without double count");
        now = now.AddDays(1);
        target.Merge(null);
        Reject(()=>target.Reserve(target.Preview(new(Guid.NewGuid(),Guid.Empty,"demo",5000,1000,true)),false),"历史用量");
        check(ledger.Current().Month==new Totals(0,0,0,0,0),"local new month");
        ledger.Finish(lost.Request.Id,"失败",new(5000,1000,null));
        check(ledger.Current().Month.Settled==0 && ledger.Capture().Entries.Single(c=>c.Id==lost.Request.Id).Amount==0.1m,
            "late settlement on original day");
        var beforeEdit = Estimate("usd");
        var saved = catalog.List().Single(p=>p.Id==provider);
        catalog.Save(new(provider,saved.Revision,spec with { Models=[usd with { InputPrice=15 }] }));
        Reject(()=>ledger.Reserve(beforeEdit,true),"配置或估价已变化");
        config = ledger.Configure(config with { Currency="USD", CnyPerUsd=8 });
        var missing = Estimate();
        check(missing.Estimate==0.0125m,"CNY to USD");
        ledger.Reserve(missing,false);
        ledger.Dispatch(missing.Request.Id);
        var failed = ledger.Finish(missing.Request.Id,"失败",null);
        check(failed.State=="pending" && failed.Tokens==null && failed.Amount==null,"failure missing usage");
        Reject(()=>ledger.Configure(config with { Currency="CNY" }),"更换记账币种");
        Task<Charge>? settlement = null;
        using var started = new ManualResetEventSlim();
        var copy = Backup.Create(profile, stage =>
        {
            if (stage!="database") return;
            settlement = Task.Run(() =>
            {
                started.Set();
                return ledger.Finish(failed.Id,"失败",new(5000,1000,0));
            });
            check(started.Wait(3000) && !settlement.Wait(100),"backup excludes concurrent settlement");
        });
        check(settlement!.GetAwaiter().GetResult().Amount==0.0125m,"settled after backup");
        Backup.Verify(copy);
        var snapshot = new Billing(new Profile(copy),()=>now).Current();
        check(snapshot.Today.Settled==0 && snapshot.Today.Held==0.0125m &&
            ledger.Current().Today.Settled==0.0125m && ledger.Current().Today.Held==0,"consistent pending snapshot");
        var result = Estimate();
        ledger.Reserve(result,false);
        ledger.Dispatch(result.Request.Id);
        var success = ledger.Finish(result.Request.Id,"成功",null);
        check(success.Outcome=="成功" && success.Amount==null && success.State=="pending","result independent of billing");
        ledger.Finish(result.Request.Id,"成功",new(8000,1000,null));
        check(ledger.Current().Today.Settled==0.02875m,"record actual above reservation");
    }
}
