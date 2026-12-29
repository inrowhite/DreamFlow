using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace DreamFlow.Core;

public record TrialKey(Guid Card,Guid Revision,bool Online);
public record CharacterTrialInput(TrialKey Key,long Version,string Text);
public record TrialQuery(CharacterTrialInput Input,Target Target,string[] Fragments,bool History,bool Stream);
public record TrialSend(TrialKey Key,Guid Preview,Guid? Cost=null);
public record TrialPart(string Text,string Reply,string State,string Notice,string? Charge,Guid Operation);
public record TrialPage(long Version,DateTimeOffset Expires,string Draft,TrialPart[] Parts,ChatModel[] Models,ChatMaterial[] Available,Guid? RolledBack);
public record CharacterTrialPreview(Guid Id,DateTimeOffset Expires,string Address,JsonElement Payload,Quote Quote);
internal record TrialContract(TrialQuery Query,ChatLine[] History,DateTimeOffset Expires,DateOnly Day,DateTimeOffset RetainUntil);

// 账本中仅保留用途、目标、摘要与计量。正文仅在 Temp 中，过期或文件损坏不能借流水恢复。
public sealed class CharacterTrials
{
    readonly ModelCallExecutor demo,online;
    readonly Profile profile;
    readonly Func<DateTimeOffset> clock;
    readonly object gate=new();
    record Entry(Guid Operation,string Text,string Scope);
    record Session(TrialKey Key,DateTimeOffset Created,long Version,string Draft,Entry[] Entries,Guid? RolledBack=null);
    record Prepared(CallPlan Plan,Guid? Cost);
    readonly Dictionary<TrialKey,Prepared> previews=[];

    public CharacterTrials(ModelCallExecutor demo,ModelCallExecutor online,Func<DateTimeOffset>? clock=null)
    {
        if(demo.Online || !online.Online || demo.Profile!=online.Profile)throw Changed();
        this.demo=demo;
        this.online=online;
        profile=demo.Profile;
        this.clock=clock??(()=>DateTimeOffset.Now);
    }

    static CatalogError Changed()=>new("临时试聊、资料或授权已变化，请重新打开并核对。");
    ModelCallExecutor Engine(TrialKey key)=>key.Online?online:demo;
    static string FileFor(Profile p,TrialKey k)=>Path.Combine(p.Root,"Temp",$"character-{k.Card:N}-{k.Revision:N}-{(k.Online?1:0)}.json");
    internal static bool Eligible(Store db,TrialKey key)=>db.CharacterCards.Find(key.Card) is {} card && !Archives.Own(db,"card",key.Card) &&
        (card.WorldId==null || db.Worlds.Find(card.WorldId)?.Archived==false) &&
        SameEdition(db,key);

    // 暂停试聊不等于结束临时会话。恢复前也必须保留尚在有效期内的输入和历史。
    static bool SameEdition(Store db,TrialKey key)=>
        db.CardRevisions.Where(r=>r.CardId==key.Card).OrderByDescending(r=>r.Number).FirstOrDefault()?.Id==key.Revision;

    // 完全退出时给每个索引单独留空目录作为删除意图。索引删除前绝不移除标记。
    static string Closed(string path)=>path+".closed";
    static bool PendingDelete(string path)
    {
        try {File.GetAttributes(Closed(path));return true;}
        catch(FileNotFoundException){return false;}
    }
    static bool FileProblem(Exception e)=>e is IOException or UnauthorizedAccessException;
    static CatalogError Busy()=>new("这份临时试聊暂时无法读写，请解除文件占用后重试。其他会话仍可使用。");

    static Session? ReadFile(Profile p,string path,DateTimeOffset now)
    {
        try
        {
            var session=JsonSerializer.Deserialize<Session>(File.ReadAllBytes(path));
            if(session is {Key:not null,Draft:not null,Entries:not null} && FileFor(p,session.Key)==path &&
                session.Created<=now && now-session.Created<TimeSpan.FromHours(24) &&
                session.Entries.All(e=>e is {Text:not null,Scope.Length:64}))return session;
        }
        catch(JsonException){ }
        return null;
    }

    Session Load(Store db,TrialKey key)
    {
        if(!Eligible(db,key))throw Changed();
        var now=clock();
        var path=FileFor(profile,key);
        try
        {
            if(PendingDelete(path))
            {
                File.Delete(path);
                Directory.Delete(Closed(path));
                retryCleanup=true;
            }
            try
            {
                var session=ReadFile(profile,path,now);
                if(session!=null)return session;
                previews.Remove(key);
                retryCleanup=true;
                File.Delete(path);
            }
            catch(FileNotFoundException){ /* 仅明确不存在时按空白会话处理。 */ }
        }
        catch(Exception e) when(FileProblem(e)){throw Busy();}
        if(retryCleanup)Sweep(now);
        return new(key,now,0,"",[]);
    }

    void Save(Session s)
    {
        var path=FileFor(profile,s.Key);
        try
        {
            File.WriteAllBytes(path+".new",JsonSerializer.SerializeToUtf8Bytes(s));
            File.Move(path+".new",path,true);
        }
        catch(Exception e) when(FileProblem(e)){throw Busy();}
        previews.Remove(s.Key);
    }

    bool retryCleanup=true;
    void Sweep(DateTimeOffset now)=>retryCleanup=Clean(profile,false,now);

    public void Expire()
    {
        lock(gate)
        {
            var now=clock();
            foreach(var key in previews.Where(x=>x.Value.Plan.Trial!.Expires<=now).Select(x=>x.Key).ToArray())
                previews.Remove(key);
            if(retryCleanup || Directory.EnumerateFiles(Path.Combine(profile.Root,"Temp"),"character-*.json*").Any())
                Sweep(now);
        }
    }

    // 启动在恢复任务前运行，完全退出在执行器停止后运行。关窗口到托盘不触发。
    public static void Cleanup(Profile p,bool exit,DateTimeOffset? at=null)=>Clean(p,exit,at??DateTimeOffset.Now);

    static bool Clean(Profile p,bool exit,DateTimeOffset now)
    {
        using var db=new Store(p.Database);
        var retained=new HashSet<Guid>();
        var unreadable=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool retry=false;
        // 目录枚举及数据库访问失败仍向上报告。只隔离单个临时文件的读写。
        foreach(var path in Directory.EnumerateFiles(Path.Combine(p.Root,"Temp"),"character-*.json*"))
        {
            bool index=path.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
            Session? session=null;
            try
            {
                if(index && exit)Directory.CreateDirectory(Closed(path));
                if(index && !exit && !PendingDelete(path))session=ReadFile(p,path,now);
            }
            catch(Exception e) when(FileProblem(e))
            {
                if(index && !exit)unreadable.Add(path);
                retry=true;
                continue;
            }
            if(session!=null && SameEdition(db,session.Key))
            {
                foreach(var entry in session.Entries)retained.Add(entry.Operation);
                continue;
            }
            try
            {
                File.Delete(path);
                if(index && PendingDelete(path))Directory.Delete(Closed(path));
            }
            catch(Exception e) when(FileProblem(e)){retry=true;}
        }
        var stale=new List<Guid>();
        var bodies=new List<Guid>();
        foreach(var live in new[]{false,true})
        {
            var entries=from c in db.ModelCalls join b in db.Charges(live) on (live?c.OnlineChargeId:c.SimulationChargeId) equals b.Id
                where b.Snapshot.Contains("CharacterTrial") select new {c,b};
            foreach(var item in entries)
            {
                try
                {
                    if(retained.Contains(item.c.OperationId) ||
                        item.b.Details.Origin?.Owner is not {Purpose:CallPurpose.CharacterTrial,ObjectId:Guid card,ObjectRevision:Guid revision} ||
                        !CallStore.Matches(item.c,item.b,live))continue;
                    // 未读到索引时，该卡、修订和模式下的引用未知，不能清分片或将候选作废。
                    if(unreadable.Contains(FileFor(p,new(card,revision,live))))continue;
                    bodies.Add(item.c.Id);
                    if(item.c.ResultState=="candidate")stale.Add(item.c.Id);
                }
                catch(JsonException){ /* 损坏的来源由通用恢复逐笔隔离。 */ }
            }
        }
        // 先关闭两本账的查询游标，再等分片读者退出。文件锁释放后才能写回失效状态。
        foreach(var id in bodies)
        {
            try {CallJournal.Delete(CallJournal.FileName(p,id));}
            catch(Exception e) when(FileProblem(e)){retry=true;}
        }
        if(stale.Count>0)Writes.Run(p,store=>store.ModelCalls.Where(c=>stale.Contains(c.Id) && c.ResultState=="candidate")
            .ExecuteUpdate(update=>update.SetProperty(c=>c.ResultState,"stale")));
        return retry;
    }

    static ChatMaterial[] Materials(Store db,TrialKey key,Target? target)
    {
        var receiver=key.Online && target!=null?db.Providers.Find(target.Provider):null;
        if(key.Online && receiver==null)return [];
        return db.ProfileFragments.Where(f=>f.RevisionId==key.Revision && f.Visibility=="public" && f.Text!="")
            .OrderBy(f=>f.Position).AsEnumerable()
            .Where(f=>!key.Online || !f.LocalOnly && f.ProviderId==receiver!.Id && f.ProviderRevision==receiver.Revision)
            .Select(f=>new ChatMaterial(CallPlan.Hash(f),PrivateChat.Sections[f.Section],f.Text)).ToArray();
    }

    TrialPart Part(Store db,TrialKey key,Entry entry)
    {
        var call=db.ModelCalls.SingleOrDefault(c=>c.OperationId==entry.Operation);
        TrialPart Missing()=>new(entry.Text,"","failed","未能核实这轮结果，请核对流水。不会自动重发。",null,entry.Operation);
        if(call==null || CallStore.NeedsReview(db,call.Id))return Missing();
        try
        {
            var result=Engine(key).Store.Read(db,call.Id);
            if(result.Charge.Details.Origin?.Owner is not {Purpose:CallPurpose.CharacterTrial} owner ||
                owner.ObjectId!=key.Card || owner.ObjectRevision!=key.Revision ||
                owner.Selection!=CallPlan.Hash(new {entry.Scope,entry.Text,entry.Operation}))return Missing();
            var busy=result.Task.Stage!="finished";
            if(busy && Engine(key).InterruptedCall(call))
                return new(entry.Text,"","waiting",ModelCallExecutor.Interrupted,result.Charge.State,entry.Operation);
            var state=busy?"waiting":result.Task.ResultState=="candidate"?"complete":"failed";
            var notice=busy?"正在生成…":state=="complete"?"":result.Body.State!=BodyState.Available?
                result.Body.Notice:result.Receipt?.Notice??"结果不可用，请核对流水。";
            return new(entry.Text,result.Reply,state,notice,result.Charge.State,entry.Operation);
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return Missing();}
    }

    public TrialPage Page(TrialKey key,Target? target=null)
    {
        lock(gate)
        {
            using var db=new Store(profile.Database);
            using var snapshot=db.ReadSnapshot();
            var s=Load(db,key);
            var models=db.Providers.AsNoTracking().AsEnumerable().SelectMany(row=>{
                var spec=ModelCatalog.Decode(row);
                return spec.Models.Select(m=>new ChatModel(new(row.Id,m.ModelId),spec.Name));
            }).ToArray();
            var parts=s.Entries.Select(e=>Part(db,key,e)).ToArray();
            if(clock()>=s.Created.AddHours(24))throw Changed();
            return new(s.Version,s.Created.AddHours(24),s.Draft,parts,
                models,Materials(db,key,target),s.RolledBack);
        }
    }

    public long Edit(CharacterTrialInput input)
    {
        lock(gate)
        {
            using var db=new Store(profile.Database);
            var s=Load(db,input.Key);
            if(input.Version!=s.Version || input.Text is null or {Length:>8000})throw Changed();
            Save(s with {Version=s.Version+1,Draft=input.Text});
            return s.Version+1;
        }
    }

    static string Scope(Store db,TrialQuery q)=>Archives.Bind(db,"card",q.Input.Key.Card,CallPlan.Hash(new {q.Input.Key,q.Target,q.Fragments,
        Revision=db.Providers.Find(q.Target.Provider)?.Revision}));

    static CallPlan Build(Store db,TrialContract contract,Billing billing,Guid operation,Guid charge)
    {
        var q=contract.Query;
        var key=q.Input.Key;
        if(!Eligible(db,key) || key.Online!=(q.Target.Provider!=Guid.Empty) || !key.Online && q.Target!=Agents.Demo ||
            string.IsNullOrWhiteSpace(q.Input.Text) || q.Input.Text.Length>8000 || q.Fragments==null ||
            billing.Clock>=contract.Expires || DateOnly.FromDateTime(billing.Clock.DateTime)!=contract.Day)throw Changed();
        var book=Agents.Load(db);
        var agent=book.Items.Single(a=>a.Id=="actor");
        var provider=key.Online?ModelCatalog.Decode(db.Providers.Find(q.Target.Provider)??throw Changed()):null;
        var model=provider==null?Billing.Sample:provider.Models.SingleOrDefault(m=>m.ModelId==q.Target.Model)??throw Changed();
        var selected=Materials(db,key,q.Target).Where(f=>q.Fragments.Contains(f.Key)).ToArray();
        if(selected.Length!=q.Fragments.Length)throw Changed();
        var rule="你在临时试聊中只扮演这位人物。只说自己的话，不代写对方，不编造隐情。"+
            string.Concat(selected.Select(f=>"\n"+f.Section+"："+f.Text));
        ChatLine[] lines=[new("system",rule),..contract.History,new("user",q.Input.Text)];
        int output=Math.Min(key.Online?agent.Output:256,model.Output);
        int tokens=64+lines.Sum(l=>16+(key.Online?Agents.OnlineTokens(l.Content):Agents.Tokens(l.Content)));
        if(tokens+output>Math.Min(agent.Context,model.Context))throw new CatalogError("试聊上下文超限，请减少资料或关闭历史。");
        var quote=Billing.Calculate(db,new(charge,q.Target.Provider,q.Target.Model,tokens,output,false),billing.Settings(db));
        var request=new CompletionRequest(q.Target,quote.ProviderRevision,provider?.Address??"本机内存",lines,agent.Temperature,
            false,q.Stream && model.Streaming,false,output,false,"actor","chat",tokens);
        var selection=CallPlan.Hash(new {Scope=Scope(db,q),q.Input.Text,Operation=operation});
        return new(operation,new(CallPurpose.CharacterTrial,"actor",book.Revision,selection,key.Card,ObjectRevision:key.Revision){ArchiveRevision=Archives.Epoch(db,"card",key.Card)},
            request,quote,trial:contract);
    }

    internal static void Verify(Store db,CallPlan plan,bool live,Billing? billing)
    {
        if(plan.Trial is not {} c || billing==null || live!=c.Query.Input.Key.Online || plan.Creation!=null ||
            Build(db,c,billing,plan.OperationId,plan.Quote.Request.Id).Digest!=plan.Digest)throw Changed();
    }

    public CharacterTrialPreview Preview(TrialQuery query)
    {
        lock(gate)
        {
            var key=query.Input.Key;
            previews.Remove(key);
            using var db=new Store(profile.Database);
            using var snapshot=db.ReadSnapshot();
            var s=Load(db,key);
            if(s.Version!=query.Input.Version || query.Input.Text!=s.Draft)throw Changed();
            var history=new List<ChatLine>();
            var scope=Scope(db,query);
            var recent=s.Entries.TakeLast(6);
            foreach(var entry in recent)
            {
                var part=Part(db,key,entry);
                if(part.State=="waiting")throw new CatalogError("请等待本轮结束，或先停止。");
                if(!query.History || entry.Scope!=scope || part.State!="complete"){history.Clear();continue;}
                history.Add(new("user",entry.Text));
                history.Add(new("assistant",part.Reply));
            }
            var engine=Engine(key);
            var now=clock();
            var expires=now.AddMinutes(5)<s.Created.AddHours(24)?now.AddMinutes(5):s.Created.AddHours(24);
            var contract=new TrialContract(query,history.ToArray(),expires,DateOnly.FromDateTime(now.DateTime),s.Created.AddHours(24));
            var plan=Build(db,contract,engine.Ledger,Guid.NewGuid(),Guid.NewGuid());
            engine.ValidateConnection(plan.Request);
            previews[key]=new(plan,null);
            var payload=key.Online?JsonSerializer.SerializeToElement(OnlineCompletions.Payload(plan.Request),JsonSerializerOptions.Web):
                JsonSerializer.SerializeToElement(plan.Request.Messages,JsonSerializerOptions.Web);
            return new(plan.OperationId,expires,plan.Request.Address+(key.Online?"/chat/completions":""),payload,plan.Quote);
        }
    }

    public Guid Approve(TrialKey key,ChatCost cost)
    {
        lock(gate)
        {
            if(!previews.TryGetValue(key,out var entry) || entry.Plan.OperationId!=cost.Preview ||
                entry.Plan.Quote is not {NeedsConfirmation:true} q || q.Estimate!=cost.Estimate ||
                q.BudgetRevision!=cost.Budget || clock()>=entry.Plan.Trial!.Expires)throw Changed();
            using var db=new Store(profile.Database);
            using var tx=db.ReadSnapshot();
            Verify(db,entry.Plan,key.Online,Engine(key).Ledger);
            var token=Guid.NewGuid();
            previews[key]=entry with {Cost=token};
            return token;
        }
    }

    public bool Send(TrialSend command)
    {
        lock(gate)
        {
            var key=command.Key;
            using var db=new Store(profile.Database);
            var s=Load(db,key);
            if(s.Entries.Any(e=>e.Operation==command.Preview))return true;
            if(!previews.TryGetValue(key,out var entry) || entry.Plan.OperationId!=command.Preview ||
                entry.Plan.Quote.NeedsConfirmation!=command.Cost.HasValue || command.Cost!=entry.Cost ||
                entry.Plan.Trial!.Query.Input.Version!=s.Version)throw Changed();
            var plan=entry.Plan;
            var engine=Engine(key);
            try
            {
                Verify(db,plan,key.Online,engine.Ledger);
                if(key.Online)engine.Ledger.CheckOnline(db,plan.Quote);
                Save(s with {Version=s.Version+1,Draft="",RolledBack=null,
                    Entries=[..s.Entries,new(command.Preview,s.Draft,Scope(db,plan.Trial!.Query))]});
                engine.Submit(plan,true,t=>!string.IsNullOrWhiteSpace(t) && t.Length<=8000);
            }
            catch
            {
                // 确认没有预留才退回原稿。已落库的任务保留原操作，供客户端只读核对。
                if(!db.ModelCalls.Any(c=>c.OperationId==command.Preview) &&
                    !db.Charges(key.Online).Any(c=>c.Id==plan.Quote.Request.Id))
                    Save(s with {RolledBack=command.Preview});
                throw;
            }
            return true;
        }
    }

    public bool Stop(TrialSend command)
    {
        lock(gate)
        {
            using var db=new Store(profile.Database);
            var s=Load(db,command.Key);
            if(s.Entries.LastOrDefault()?.Operation!=command.Preview)throw Changed();
            var call=db.ModelCalls.SingleOrDefault(c=>c.OperationId==command.Preview);
            if(call==null || call.Stage=="finished")return false;
            Engine(command.Key).Stop(call.Id);
            return true;
        }
    }
}
