using DreamFlow.Core;
using System.Text.Json;
using static ChatContextChecks;

// 同一合成库从设置页一路走到示例。沿用在线群的内存 HTTP 处理器，只接受 .invalid 地址。
internal sealed partial class ModelAudit : IDisposable
{
    sealed class Vault : DreamFlow.Core.ICredentials
    {
        public bool Available(Guid id,string address)=>true;
        public void Remove(Guid id) { }
    }

    readonly Profile profile;
    readonly Action<bool,string> check;
    readonly ModelCallExecutor demo,live;
    readonly Agents agents;
    readonly GroupOnlineChecks.Transport wire=new();
    readonly List<object> evidence=[];
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(20);

    ModelAudit(Profile parent,Action<bool,string> check)
    {
        this.check=(ok,label)=>check(ok,"alpha6 models "+label);
        profile=new(Path.Combine(parent.Root,"model-audit"));
        Store.Initialize(profile);
        agents=new(profile);
        var now=DateTimeOffset.Now;
        demo=new(profile,new MockCompletions(),()=>now);
        live=new(profile,new OnlineCompletions(profile,(_,_)=>"fixture-key",wire),()=>now);
        live.Ledger.Configure(new(Guid.Empty,"CNY",7,5,10,1,0,1));
    }

    public void Dispose()
    {
        live.Dispose();
        demo.Dispose();
        wire.Dispose();
    }

    static string Json<T>(T value)=>JsonSerializer.Serialize(value,GroupProtocol.Wire);
    T Read<T>(Func<Store,T> get){using var db=new Store(profile.Database);return get(db);}
    ModelCall[] Tasks()=>Read(db=>db.ModelCalls.OrderBy(c=>c.Id).ToArray());
    string Accounts()=>Read(db=>Json(new {
        local=db.Charges(false).OrderBy(c=>c.Id).ToArray(),
        online=db.Charges(true).OrderBy(c=>c.Id).ToArray()
    }));
    void Deny(Action action,string label)
    {
        int before=wire.Count;
        Reject(action,(ok,name)=>check(ok && wire.Count==before,name),label);
    }

    void Compare(CallPurpose purpose,string address,JsonElement payload,Quote preview,bool pending=false)
    {
        var packet=wire.Requests.Last();
        var charge=Read(db=>db.Charges(true).Find(preview.Request.Id)!);
        var origin=charge.Details.Origin!;
        var call=Read(db=>db.ModelCalls.Find(origin.TaskId)!);
        check(wire.Count==evidence.Count+1 && packet.Address==address && JsonElement.DeepEquals(packet.Body,payload) &&
            packet.Body.GetProperty("model").GetString()==preview.Request.Model &&
            packet.Body.GetProperty("max_tokens").GetInt32()==preview.Request.Output &&
            !Json(packet.Body).Contains("fixture-key") && charge.Details.Quote==preview &&
            origin is {Approval:"explicit"} && origin.Owner.Purpose==purpose && call.OperationId==origin.OperationId &&
            call.Stage=="finished" && call.SimulationChargeId==null && call.OnlineChargeId==charge.Id,
            purpose+" exactly one POST, matching address, model, entire payload, approval and quote");
        check(pending ? charge is {State:"pending",Amount:null,Tokens:null} && preview.Estimate>0 :
            charge is {State:"settled",Tokens:{Input:70,Output:12,Cached:10}} &&
            charge.Amount==preview.Price.Cost(70,12,10),purpose+" "+charge.State+" exact metering");
        evidence.Add(new {origin,preview,address,payload,actual=packet,charge.Id,charge.State,charge.Amount,charge.Tokens});
    }

    internal static async Task Run(Profile profile,Action<bool,string> check)
    {
        using var audit=new ModelAudit(profile,check);
        var target=await audit.Settings();
        await audit.Example(target);
        if(Environment.GetEnvironmentVariable("DREAMFLOW_MODEL_AUDIT_TRACE") is {Length:>0} path)
        {
            using var file=File.Open(path,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(file,audit.evidence,new JsonSerializerOptions(GroupProtocol.Wire){WriteIndented=true});
        }
    }

    async Task<Target> Settings()
    {
        using var local=new ModelGateway(demo);
        using var online=new ModelGateway(live);
        var book=agents.Read();
        var author=book.Items.Single(a=>a.Id=="author");
        void Set(string action,Agent a)=>book=agents.Edit(new(book.Revision,action,a));
        TrialInput Input(string agent,Target? target=null)=>new(book.Revision,agent,target,"留一道伏笔","檐下水痕","ok",false,Guid.Empty);
        string[] ids=["world","character","plan","author","scene","editor","actor","director","memory"];
        check(book.Items.Select(a=>a.Id).Order().SequenceEqual(ids.Order()),"all nine preset roles");
        foreach(var preset in book.Items)
        {
            var view=local.Preview(Input(preset.Id));
            check(view.Target==Agents.Demo && view.Messages is [{Role:"system"},{Role:"user"}] &&
                view.Messages[0].Content.Contains(preset.Role) && !view.Messages[0].Content.Contains("{{"),
                preset.Id+" isolated preset expansion");
        }
        var global=Provider(profile,"audit");
        var catalog=new ModelCatalog(profile,new Vault());
        var paid=new ModelSpec("draft",8192,512,1,true,true,true,"priced","USD",3,8,1,"");
        var free=paid with {ModelId="free",Pricing="free",InputPrice=null,OutputPrice=null,CachePrice=null};
        var spec=new ProviderSpec("副本服务","https://writer.invalid/v1",[
            paid,free,free with {ModelId="unknown",Pricing="unknown"},paid with {ModelId="small",Context=513}]);
        var id=catalog.Save(new(Guid.Empty,Guid.Empty,spec));
        Guid Revision()=>catalog.List().Single(p=>p.Id==id).Revision;
        catalog.Bind(id,Revision(),Key());
        var chosen=new Target(id,paid.ModelId);
        Set("global",author with {DefaultTarget=global});
        Set("create",author with {Name="主笔副本"});
        var copy=book.Items.Last() with {Role="伏笔校对",DefaultTarget=chosen,Temperature=0.2m,
            Template="{{world}} / {{characters}} / {{user_identity}} / {{selected_text}}"};
        Set("save",copy);
        var input=Input(copy.Id);
        Deny(()=>local.Preview(input),"simulation cannot borrow online exchange rate");
        demo.Ledger.Configure(Budget.Demo with {CnyPerUsd=7});
        var expanded=local.Preview(input);
        var rule=expanded.Messages[0].Content;
        check(copy.Id!=author.Id && expanded.Target==chosen && expanded.Reason=="Agent 默认" &&
            expanded.Temperature==0.2m && new[]{"伏笔校对","九州仙途","白夜","试运行者","檐下水痕"}.All(rule.Contains) &&
            !rule.Contains("{{") && !expanded.Messages[1].Content.Contains(input.Extra),
            "A13 author copy four variables, no duplicate insertion");
        Deny(()=>local.Preview(input with {Extra=""}),"required selected text missing");
        Deny(()=>online.Preview(input),"online trial cannot infer authorization from Agent default");
        Deny(()=>online.Preview(input with {Target=new(id,"unknown")}),"unknown price");
        Deny(()=>online.Preview(input with {Target=new(id,"small")}),"context including output reservation");
        var once=local.Preview(input with {Target=Agents.Demo});
        check(once.Target==Agents.Demo && once.Reason=="本次指定","explicit simulation over Agent target");
        local.Start(once.Quote.Request.Id,true);
        await local.WaitAsync().WaitAsync(Limit);
        check(local.Read() is {Turn.State:"completed",BillingState:"settled"} && wire.Count==0,
            "copy local trial only in simulation ledger");
        local.Clear(once.Quote.Request.Id);

        async Task Send(TrialPreview plan,CallPurpose purpose,bool missing)
        {
            var q=plan.Quote;
            Deny(()=>online.Start(q.Request.Id,false),purpose+" explicit consent required");
            wire.Missing=missing;
            wire.Response=_=>"OK";
            online.Start(q.Request.Id,true);
            await online.WaitAsync().WaitAsync(Limit);
            var payload=JsonSerializer.SerializeToElement(OnlineCompletions.Payload(plan.Transport()),JsonSerializerOptions.Web);
            Compare(purpose,plan.Address+"/chat/completions",payload,q,missing);
            var sent=wire.Requests.Last().Body.GetProperty("messages").Deserialize<ChatLine[]>(JsonSerializerOptions.Web)!;
            check(sent.SequenceEqual(plan.Messages) && online.Read().Turn is {State:"completed",Reply:"OK"},
                purpose+" preview and sent roles and text agree");
            online.Clear(q.Request.Id);
            wire.Missing=false;
        }
        var probe=online.Preview(input with {Scenario="plain",Target=new(id,"free")});
        check(probe.Messages is [{Content:"Reply with only the word OK."}] && probe.Quote.Estimate==0,
            "fixed compatibility input, explicit zero price");
        await Send(probe,CallPurpose.Compatibility,false);
        var trial=online.Preview(input with {Target=chosen});
        check(trial.Quote.Price is {Currency:"USD",Accounting:"CNY",Rate:7} &&
            trial.Quote.Estimate==(trial.Quote.Request.Input*3m+512*8m)*7m/1_000_000m,
            "A27 exact USD reservation in CNY");
        await Send(trial,CallPurpose.Trial,true);
        var old=online.Preview(input with {Target=chosen});
        catalog.Save(new(id,Revision(),spec with {Models=[paid with {OutputPrice=9}]}));
        Deny(()=>online.Start(old.Quote.Request.Id,true),"changed price invalidates approval");
        old=online.Preview(input with {Target=chosen});
        catalog.Save(new(id,Revision(),spec with {Models=[free]}));
        Deny(()=>online.Start(old.Quote.Request.Id,true),"referenced model removed");
        Deny(()=>local.Preview(input),"removed Agent target cannot fall through to global");
        catalog.Delete(id,Revision());
        Deny(()=>local.Preview(input),"deleted provider cannot silently switch target");
        Set("save",copy with {DefaultTarget=null});
        var inherited=local.Preview(Input(copy.Id));
        check(inherited.Target==global && inherited.Reason=="全局默认","restored inheritance");
        Set("save",author with {Role="改稿",DefaultTarget=Agents.Demo});
        Deny(()=>local.Start(inherited.Quote.Request.Id,true),"old approval after Agent edit");
        Set("reset",author);
        Set("delete",copy);
        check(agents.Read().Items.Single(a=>a.Id=="author")==author && agents.Read().DefaultTarget==global &&
            Read(db=>!db.Worlds.Any() && !db.ChatMessages.Any() && !db.GroupPosts.Any() && !db.Messages.Any()) &&
            wire.Count==2 && live.Ledger.Current().Today.Held==trial.Quote.Estimate,
            "A13 reset, delete copy, no formal history, pending amount survives provider deletion");
        // Clear 已移除三份试聊正文。首次恢复应只把这些任务从 candidate 转为 stale。
        var cleared=Tasks();
        var charges=Accounts();
        demo.Ledger.Recover();
        live.Ledger.Recover();
        check(cleared.Length==3 && cleared.All(c=>c.ResultState=="candidate") &&
            Tasks().SequenceEqual(cleared.Select(c=>c with {ResultState="stale"})) && Accounts()==charges && wire.Count==2,
            "A31 cleared trial bodies only invalidate candidates, both ledgers unchanged");
        return global;
    }
}
