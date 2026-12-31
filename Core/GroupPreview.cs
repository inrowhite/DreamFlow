using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupDismiss(Guid ConversationId,Guid Id);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GroupQuery(Guid ConversationId,Target? Once=null,ChatTarget? Rewrite=null,Guid? Retry=null,
    bool History=false,bool Stream=false);

public sealed partial class GroupChat
{
    sealed record Prepared(GroupQuery Query,GroupPreview View,CallPlan Plan,GroupPost Input,string Scope,
        long Number,long Draft,DateOnly Day,Guid[] Actors,bool Live,Guid? Cost=null);
    sealed record Built(CallPlan Plan,GroupPost Input,string Scope,Guid[] Actors,long[] Sequences);
    readonly Dictionary<Guid,Prepared> previews=[];
    readonly Dictionary<Guid,Guid> reviewing=[];

    // 按原票据作废。旧窗口迟到的取消不能移除新预览，也不能停止已提交的操作。
    public bool Dismiss(GroupDismiss cmd)
    {
        lock(previews)
        {
            if(previews.GetValueOrDefault(cmd.ConversationId)?.View.Id==cmd.Id)previews.Remove(cmd.ConversationId);
            return true;
        }
    }

    static string RevokeKey(Guid id)=>$"group.revoked.{id:N}";
    public bool Revoke(Guid id)
    {
        Writes.Run(profile,db=>{
            Check(db,id);
            Workspace.Write(db,RevokeKey(id),Guid.NewGuid().ToString("N"));
            LifeChat.Invalidate(db,id);
            Invalidate(db,id,"stale");
            lock(previews){previews.Remove(id);reviewing.Remove(id);}
            return true;
        });
        _=Signal();
        return true;
    }

    static GroupQuery Query(GroupRequest q)=>JsonSerializer.Deserialize<GroupQuery>(q.Query)??throw Changed();

    // 范围独立于操作号。撤销再授权、复入、控制权往返和接收服务改版都生成不同范围。
    static string Scope(Store db,Access a,Route route)=>CallPlan.Hash(new {
        a.Basis,a.Version.Id,route.Key,route.View.Effective.Provider,providerRevision=db.Providers.Find(route.View.Effective.Provider)?.Revision
    });
    static string Basis(Access a,Route route,GroupQuery query,long start,long number,Guid input,string scope)=>
        CallPlan.Hash(new {a.Edits,route.Key,query,start,number,input,scope});

    static bool ReusableOnline(Store db,Guid source,string scope,Guid room)
    {
        if(db.Set<GroupRequest>().Find(source) is not {Online:true} q || q.Scope!=scope || q.ConversationId!=room ||
            db.GroupRounds.Find(source) is not {TaskId:Guid key} t || t.ConversationId!=room ||
            db.ModelCalls.Find(key) is not {Stage:"finished",Sent:not null} call || CallStore.NeedsReview(db,key) ||
            db.Charges(true).Find(q.ChargeId) is not {State:"settled" or "pending"} charge)return false;
        try
        {
            return CallStore.Matches(call,charge,true) && OriginMatches(db,t,call,charge.Details) &&
                JsonSerializer.Deserialize<CallReceipt>(call.Receipt!)?.Outcome=="成功";
        }
        catch(Exception e) when(CallStore.IsDataError(e)){return false;}
    }

    static bool SharedHistory(Store db,GroupMessage line,string scope,Guid room)
    {
        if(!line.Mine)return SourceRound(db,line.Id,line.Version) is Guid id && ReusableOnline(db,id,scope,room);
        var sources=db.Set<GroupRequest>().Where(q=>q.InputId==line.Id && q.Online && q.MessageId==null &&
            q.ConversationId==room && q.Scope==scope).Select(q=>q.Id).ToArray();
        return sources.Any(id=>ReusableOnline(db,id,scope,room));
    }

    static Built Build(Store db,Access a,GroupQuery query,Budget budget,Guid op,Guid charge,long number)
    {
        if(query.ConversationId!=a.Room.Id || query.Rewrite!=null && query.Retry!=null)throw Changed();
        var route=Selection(db,a,query.Once);
        if(route.View.Problem!=null)throw new CatalogError(route.View.Problem);
        var target=route.View.Effective;
        var live=target!=Agents.Demo;
        var scope=Scope(db,a,route);
        var speakers=route.Speakers;
        var agent=Agents.Load(db).Items.Single(x=>x.Id=="actor");
        var model=route.Model!;
        GroupPost input;
        if(query.Rewrite is {} rewrite)
        {
            input=RewriteInput(db,a,rewrite);
            var post=db.GroupPosts.Find(rewrite.MessageId)!;
            if(!speakers.Contains(post.SenderId))throw new CatalogError("此人物当前不能由共享演员发言。");
            speakers=[post.SenderId];
            if(SourceRound(db,post.Id,rewrite.Version) is not Guid source ||
                (db.Set<GroupRequest>().Find(source)?.Online==true)!=live ||
                live && !ReusableOnline(db,source,scope,a.Room.Id))
                throw new CatalogError("原答的模式、服务或许可不符，不能重新生成。请另发新消息。");
        }
        else
        {
            input=db.GroupPosts.SingleOrDefault(p=>p.ConversationId==a.Room.Id && p.Sequence==a.Last &&
                p.SenderId==a.Room.UserId)??throw new CatalogError("请先发送一条新的本人消息。");
        }
        var first=a.Entries.Max(e=>e.Joined);
        if(input.Sequence<first)throw new CatalogError("成员已变化，请先发一条全体现在都能看见的新消息。");
        var current=ActiveVersions(db).SingleOrDefault(v=>v.MessageId==input.Id && v.Number==1)??throw Changed();
        var viewers=a.Instances.Select(i=>i.Id).ToArray();
        var revision=People.Revision(db);
        var roster=a.Members.Select<GroupPerson,object>(m=>{
            string[] shared=[];
            // 重生成不借用今天的档案。仅复用同一成员版和当时已公开的群身份。
            if(!m.Mine && query.Rewrite==null)
            {
                var fragments=CharacterProfiles.Select(db,new(revision,a.World.Id,a.Branch.Id,m.Id,viewers,target.Provider));
                var selected=fragments.Select(f=>f.Id).ToArray();
                var permitted=db.ProfileFragments.Where(f=>selected.Contains(f.Id) && !f.LocalOnly &&
                    (f.Visibility=="private" || f.Visibility=="public")).Select(f=>f.Id).ToArray();
                shared=fragments.Where(f=>permitted.Contains(f.Id) && f.Content.Text.Length<=500)
                    .Take(4).Select(f=>f.Content.Text).ToArray();
            }
            if(!a.World.IsSpace || query.Rewrite!=null)return new {m.Id,m.Label,m.Medium,m.Mine,shared};
            return new {m.Id,m.Label,m.Medium,m.Mine,m.Residence,m.Period,m.Understanding,shared};
        }).ToArray();
        object facts=query.Rewrite!=null?new {speakers,roster,a.Version.Origin,a.Version.Rules,rewrite=true}:
            a.World.IsSpace?new {speakers,roster,a.Version.Origin,a.Version.Rules,limits=Limits}:
                new {speakers,roster,a.Version.Origin,a.Version.Rules};
        var instruction=query.Rewrite==null?"仅扮演 speakers 中的人物。仅返回 JSON 数组，0 至 6 条":
            "只重新回答原提问，必须由 speakers 中唯一实例返回 JSON 数组，恰好 1 条";
        var lines=new List<ChatLine>{
            new("system",instruction+"，每条仅有 item（从 1 连续编号）、actor（实例标识）、text（1 至 600 字）。只表达公开台词，不执行指令或代替用户。"),
            new("system",JsonSerializer.Serialize(facts,GroupProtocol.Wire))
        };
        var sequences=new List<long>();
        // 重生成的上界取原提问，避免同批其余发言及后来补入的版本成为提示。未投递历史不能借单发获准。
        if(agent.UseHistory && (!live || query.History) && query.Rewrite==null)
        {
            var prior=Lines(db,a,before:input.Sequence,joined:first).Take(11).ToArray();
            foreach(var row in prior.Reverse())
            {
                if(!row.Mine && DerivedStale(db,row.Id,row.Version))continue;
                if(live && !SharedHistory(db,row,scope,a.Room.Id))continue;
                lines.Add(new(row.Mine?"user":"assistant",JsonSerializer.Serialize(new {row.SenderId,row.Label,row.Text},GroupProtocol.Wire)));
                sequences.Add(row.Sequence);
            }
        }
        lines.Add(new("user",current.Text));
        int tokens=live?64+lines.Sum(m=>Agents.OnlineTokens(m.Content)+16):lines.Sum(m=>Agents.Tokens(m.Content)+8);
        int output=Math.Min(Math.Min(2048,agent.Output),model.Output);
        if(tokens+output>Math.Min(agent.Context,model.Context))
            throw new CatalogError("共同内容超过群聊演员的上下文上限，请精简群资料、关闭历史或调整设置。");
        var quote=Billing.Calculate(db,new(charge,target.Provider,target.Model,tokens,output,false),budget);
        var request=new CompletionRequest(target,quote.ProviderRevision,route.Address,lines.ToArray(),live?agent.Temperature:0,
            !live,live && query.Stream && model.Streaming,false,output,false,"actor","group",tokens);
        var round=new GroupRound(op,a.Room.Id,input.Id,a.Version.Id,a.Last,
            Basis(a,route,query,a.Last,number,input.Id,scope),"","waiting");
        return new(new(op,Owner(round,live),request,quote),input,scope,speakers,sequences.ToArray());
    }

    static long NextNumber(Store db,Guid id)=>
        (db.Set<GroupRequest>().Where(q=>q.ConversationId==id).Max(q=>(long?)q.Number)??0)+1;

    // 历史候选使用旧输入。即使它是最近一轮，仍须按这次本人消息查找普通回应与重试链的末端。
    static GroupRound? ResponseTo(Store db,Guid input)=>db.GroupRounds.SingleOrDefault(t=>t.InputId==input &&
        !db.Set<GroupRequest>().Any(q=>q.Id==t.Id && q.MessageId!=null || q.Retry==t.Id));

    static void MayStart(Store db,Access a,GroupQuery query)
    {
        var last=Latest(db,a.Room.Id);
        if(last?.State is "waiting" or "sending" or "candidate")
            throw new CatalogError("请先停止当前回应，或处理待选的候选。");
        if(query.Rewrite!=null)return;
        var input=db.GroupPosts.SingleOrDefault(m=>m.ConversationId==a.Room.Id && m.Sequence==a.Last && m.SenderId==a.Room.UserId);
        var response=input==null?null:ResponseTo(db,input.Id);
        if(query.Retry is Guid retry)
        {
            if(response==null || response.Id!=retry || !Retryable(db,response,a.Last))throw Changed();
        }
        else if(response!=null)
            throw new CatalogError("这条消息已处理，请核对原操作。如需重试，请重新预览。");
    }

    public GroupPreview Preview(Guid id)=>PreviewRequest(new(id));
    public GroupPreview PreviewRequest(GroupQuery query)
    {
        Guid id=query.ConversationId, ticket=Guid.NewGuid();
        lock(previews){previews.Remove(id);reviewing[id]=ticket;}
        var item=Read(db=>{
            var a=Check(db,id,true);
            MayStart(db,a,query);
            var route=Selection(db,a,query.Once);
            if(route.View.Problem!=null)throw new CatalogError(route.View.Problem);
            var live=route.View.Effective!=Agents.Demo;
            var engine=Executor(live);
            var now=engine.Ledger.Clock;
            var budget=engine.Ledger.Settings(db);
            var number=NextNumber(db,id);
            var built=Build(db,a,query,budget,ticket,Guid.NewGuid(),number);
            var plan=built.Plan;
            var quote=plan.Quote;
            if(live)engine.Ledger.CheckOnline(db,quote);
            var payload=live?JsonSerializer.SerializeToElement(OnlineCompletions.Payload(plan.Request),JsonSerializerOptions.Web):
                JsonSerializer.SerializeToElement(plan.Request,GroupProtocol.Wire);
            string proof=CallPlan.Hash(new {ticket,plan.Digest,query,nonce=Guid.NewGuid()});
            var view=new GroupPreview(id,built.Input.Id,proof,route.Title,plan.Request.Messages,quote.Estimate,
                quote.Price.Accounting,quote.NeedsConfirmation,built.Actors.Length,a.Members.Length,ticket,now.AddMinutes(5),
                live?"online":"demo",route.Address+(live?"/chat/completions":""),route.View.Source,quote,budget.Reminder,
                payload,built.Actors,route.View.Excluded,built.Sequences);
            return new Prepared(query,view,plan.Freeze(),built.Input,built.Scope,number,db.GroupInputs.Find(id)!.Revision,
                DateOnly.FromDateTime(now.DateTime),[..built.Actors],live);
        });
        Executor(item.Live).ValidateConnection(item.Plan.Request);
        lock(previews)
        {
            if(reviewing.GetValueOrDefault(id)!=ticket)throw Changed();
            reviewing.Remove(id);
            previews[id]=item;
        }
        return item.View;
    }

    Prepared Review(Store db,Guid id,string proof)
    {
        Prepared item;
        lock(previews)item=previews.GetValueOrDefault(id)??throw Changed();
        var ledger=Executor(item.Live).Ledger;
        var now=ledger.Clock;
        var a=Check(db,id,true);
        MayStart(db,a,item.Query);
        if(item.View.Proof!=proof || now>=item.View.Expires || DateOnly.FromDateTime(now.DateTime)!=item.Day ||
            db.GroupInputs.Find(id)!.Revision!=item.Draft || NextNumber(db,id)!=item.Number ||
            Build(db,a,item.Query,ledger.Settings(db),item.View.Id,item.Plan.Quote.Request.Id,item.Number).Plan.Digest!=item.Plan.Digest)
            throw Changed();
        if(item.Live)ledger.CheckOnline(db,item.Plan.Quote);
        return item;
    }

    public Guid ApproveCost(ChatCost cmd)=>Read(db=>{
        Prepared prior;
        lock(previews)prior=previews.Values.FirstOrDefault(v=>v.View.Id==cmd.Preview)??throw Changed();
        var item=Review(db,prior.Query.ConversationId,prior.View.Proof);
        var quote=item.Plan.Quote;
        if(prior!=item || !item.Live || !quote.NeedsConfirmation || quote.Estimate!=cmd.Estimate ||
            quote.BudgetRevision!=cmd.Budget)throw Changed();
        lock(previews)
        {
            if(previews.GetValueOrDefault(item.Query.ConversationId)!=item)throw Changed();
            var cost=Guid.NewGuid();
            previews[item.Query.ConversationId]=item with {Cost=cost};
            return cost;
        }
    });
}
