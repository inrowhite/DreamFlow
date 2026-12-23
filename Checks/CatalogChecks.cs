using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.Json;

static class CatalogChecks
{
    sealed class Vault : ICredentials
    {
        public Dictionary<Guid,string> Entries = new();
        public bool Available(Guid id, string address) => Entries.GetValueOrDefault(id) == address;
        public void Remove(Guid id) => Entries.Remove(id);
    }

    public static void Run(Profile profile, Action<bool,string> check)
    {
        void Reject(Action action, string name)
        {
            try { action(); throw new InvalidOperationException(name); }
            catch (CatalogError) { check(true, name); }
        }
        using (var old = new Store(profile.Database))
            old.GetService<IMigrator>().Migrate("20261222000002_WorkspaceRevision");
        try { Store.Initialize(profile, stage => { if (stage == "switch") throw new OperationCanceledException(); }); }
        catch (OperationCanceledException) { }
        using (var old = new Store(profile.Database))
            check(old.Database.GetAppliedMigrations().Count()==2 && old.Messages.Count()==7, "alpha.1.1 upgrade rollback");
        Store.Initialize(profile);
        var vault = new Vault();
        var catalog = new ModelCatalog(profile, vault);
        check(catalog.List().Length==0, "alpha.1.1 empty catalog");
        var model = new ModelSpec("demo",8192,512,0.7m,true,true,false,"priced","CNY",2,5,null,"");
        var spec = new ProviderSpec("模拟","https://example.com/v1/",[model, model with { ModelId="other" }]);
        Guid Add(ProviderSpec s) => catalog.Save(new(Guid.Empty,Guid.Empty,s));
        Reject(()=>Add(spec with { Address="https://example.com/v1?token=test" }), "reject query");
        Reject(()=>Add(spec with { Address="https://test@example.com/v1" }), "reject userinfo");
        Reject(()=>Add(spec with { Models=[model,model] }), "duplicate model");
        Reject(()=>Add(spec with { Models=[model with { Output=8192 }] }), "output limit");
        Reject(()=>Add(spec with { Models=[model with { Pricing="free" }] }), "ambiguous pricing");
        var id = Add(spec);
        var first = catalog.List().Single();
        check(first.Spec.Models.Length==2 && !first.Configured, "multiple models");
        check(SimulatedProbe.Run(catalog.Models(id, first.Revision), default).GetAwaiter().GetResult()
            .StartsWith("2 个模型"), "in-memory completions");
        Reject(()=>SimulatedProbe.Run([], default).GetAwaiter().GetResult(), "empty simulation");
        Reject(()=>Add(spec), "duplicate provider");
        var key = Guid.NewGuid();
        vault.Entries[key]=first.Spec.Address;
        catalog.Bind(id,first.Revision,key);
        var bound=catalog.List().Single();
        check(bound.Configured && !JsonSerializer.Serialize(bound).Contains(key.ToString()), "credential reference private");
        Reject(()=>catalog.Save(new(id,first.Revision,spec)), "stale provider");
        Reject(()=>catalog.Delete(id,first.Revision), "stale deletion");

        Task<Guid>? write = null;
        using var started = new ManualResetEventSlim();
        var backup = Backup.Create(profile, stage =>
        {
            if (stage!="database") return;
            write = Task.Run(() => {
                started.Set();
                return Add(spec with { Name="第二家", Models=[] });
            });
            check(started.Wait(3000) && !write.Wait(100), "backup excludes concurrent write");
        });
        write!.GetAwaiter().GetResult();
        Backup.Verify(backup);
        var restored = new ModelCatalog(new Profile(backup),new Vault()).List().Single();
        check(!restored.Configured && restored.Id==id && catalog.List().Length==2, "consistent backup without credentials");
        catalog.Save(new(id,bound.Revision,spec with { Address="https://other.example/v1", Models=[model] }));
        var changed=catalog.List().Single(x=>x.Id==id);
        check(!changed.Configured && vault.Entries.Count==0 && changed.Spec.Models.Length==1, "address invalidates credential");
        catalog.Delete(id,changed.Revision);
        check(catalog.List().Length==1, "remove provider");
    }
}
