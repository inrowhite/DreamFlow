using DreamFlow.Core;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

static class ChatContextChecks
{
    internal static Guid Key()=>Guid.NewGuid();
    internal static Target Provider(Profile p,string name="merchant")
    {
        var t=ExecutorChecks.Provider(p,name);
        Writes.Run(p,db=>db.Entry(db.Providers.Find(t.Provider)!).Property(x=>x.Credential).CurrentValue=Key());
        return t;
    }
    internal sealed class Wire : HttpMessageHandler
    {
        internal int Count;
        internal string? Address,Body;
        internal Func<CancellationToken,Task<HttpResponseMessage>>? Response {get;set;}
        internal const string Sse="""
            data: {"choices":[{"delta":{"content":"三钱。"},"finish_reason":"stop"}]}
            data: {"choices":[],"usage":{"prompt_tokens":36,"completion_tokens":6,"prompt_tokens_details":{"cached_tokens":10}}}
            data: [DONE]
            """;
        internal const string Json="""
            {"choices":[{"message":{"content":"三钱。"},"finish_reason":"stop"}],"usage":{"prompt_tokens":36,"completion_tokens":6}}
            """;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.Method!=HttpMethod.Post || request.Headers.Authorization?.Parameter!="fixture-key")throw new InvalidOperationException();
            Interlocked.Increment(ref Count);
            Address=request.RequestUri!.AbsoluteUri;
            Body=await request.Content!.ReadAsStringAsync(token);
            if(Response!=null)return await Response(token);
            return new(System.Net.HttpStatusCode.OK){Content=new StringContent(JsonDocument.Parse(Body).RootElement.GetProperty("stream").GetBoolean()?Sse:Json)};
        }
    }
    internal static void Allow(PrivateChat chat,ChatChoice choice,bool history=true)
    {
        var v=chat.Options(choice);
        chat.Authorize(new(choice,v.Snapshot,v.Available.Select(m=>m.Key).ToArray(),"初识",true,history));
    }
    internal static void Reject(Action action,Action<bool,string> check,string label)
    {
        try{action();throw new Exception(label);}
        catch(CatalogError){check(true,label);}
    }
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"context"));
        Store.Initialize(p);
        var wire=new Wire();
        var source=new OnlineCompletions(p,(_,_)=>"fixture-key",wire);
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,source);
        var chat=new PrivateChat(demo,online:live);
        var a=Provider(p);
        var b=Provider(p,"other");
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room);
        var people=new People(p);
        var roster=people.Read();
        var subject=roster.Instances.Single(i=>i.CardRevisionId!=null);
        var user=roster.Instances.Single(i=>i.CardRevisionId==null);
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var revision=roster.Receivers.Single(r=>r.Id==a.Provider).Revision;
        FragmentInput Part(string s,string text,string vis)=>new(null,s,text,vis,a.Provider,revision);
        void Update(string publicName,bool apply)
        {
            people.Apply(new(Key(),people.Read().Revision,"edit",card.Id,Name:"MANAGEMENT-871",Archive:new("core",[
                Part("basic",publicName,"public"),Part("speech","问及师承惜字如金，谨慎回避。","public"),
                Part("history","魔教圣女 SECRET-872 追查护法。曾在西境生活。","private"),
                Part("history","护法已经背叛 AUTHOR-873","author"),
                new(null,"basic","LOCAL-874","public"),new(null,"basic","MIX-875","mixed"),
                new(null,"basic","UNKNOWN-876")],true,true)));
            if(apply)people.Apply(new(Key(),people.Read().Revision,"apply",card.Id,
                OtherId:people.Read().Revisions.First(r=>r.CardId==card.Id).Id,Selected:[subject.Id]));
        }
        Update("自称往来各地的药商",true);
        var agents=new Agents(p);
        var actor=agents.Read().Items.Single(i=>i.Id=="actor");
        void AgentChange(Agent item,string action="save")=>agents.Edit(new(agents.Read().Revision,action,item));
        AgentChange(actor with {DefaultTarget=b},"global");
        void Expect(Target target,string reason)=>check(chat.Options(choice) is {} v && v.Target==target && v.Source==reason,reason);
        Expect(b,"全局默认");
        AgentChange(actor with {DefaultTarget=a});
        Expect(a,"Agent 默认");
        void Set(string level,Target t)=>chat.SetModel(new(choice,chat.Options(choice).Snapshot,level,t));
        Set("世界职责",b);Expect(b,"世界职责");
        Set("会话默认",a);Expect(a,"会话默认");
        Set("人物实例",b);Expect(b,"人物实例");
        choice=new(room,a);Expect(a,"本次指定");
        check(chat.Options(new(room,new(Key(),"absent"))).Problem!=null,"unavailable explicit target cannot fall through");
        var cmd=ChatChecks.Say(chat,room,"SIM-877");
        await ChatChecks.Wait(demo,chat.Send(cmd).TurnId!.Value);
        var query=new ChatQuery(choice,"你是哪一派的？我猜是皇族。",0);
        Reject(()=>chat.Preview(query),check,"service grant required even for public data");
        Allow(chat,choice);
        var view=chat.Preview(query);
        PreparedChat Review(Guid id)
        {
            using var db=new Store(p.Database);
            return chat.Review(db,id);
        }
        var plan=Review(view.Id).Plan;
        await foreach(var _ in source.Read(plan.Request,default)){}
        var payload=JsonSerializer.Deserialize<JsonElement>(wire.Body!);
        var messages=payload.GetProperty("messages");
        var rule=messages[0].GetProperty("content").GetString()!;
        check(wire.Count==1 && wire.Address=="https://merchant.invalid/v1/chat/completions" && wire.Address==view.Address &&
            JsonElement.DeepEquals(payload,view.Payload) && payload.GetProperty("temperature").GetDecimal()==0.7m &&
            payload.GetProperty("model").GetString()=="model" && payload.GetProperty("max_tokens").GetInt32()==512 &&
            payload.GetProperty("stream").GetBoolean() && payload.GetProperty("stream_options").GetProperty("include_usage").GetBoolean() &&
            messages.GetArrayLength()==2 && messages[0].GetProperty("role").GetString()=="system" &&
            messages[1].GetProperty("role").GetString()=="user" && messages[1].GetProperty("content").GetString()==query.Text,
            "actual final POST address, roles, order, raw input, payload and stream options");
        string[] forbidden=["魔教圣女","追查护法","西境","背叛","MANAGEMENT-871","SECRET-872","AUTHOR-873","LOCAL-874",
            "MIX-875","UNKNOWN-876","沈清霜","林远","fixture-key"];
        var visible=string.Join(" ",rule,chat.List().Single().Label,JsonSerializer.Serialize(new {view,page=chat.Page(room),
            options=chat.Options(choice),billing=live.Ledger.Report()}));
        check(forbidden.All(x=>!visible.Contains(x)) && !wire.Body!.Contains("SIM-877") &&
            rule.Contains("自称往来各地的药商") && rule.Contains("谨慎回避") && !rule.Contains("皇族") &&
            view.Sequences.Length==0,"secret merchant, mutual speech, author, guesses and simulation isolation");
        check(people.Read().Fragments.Any(f=>f.Text.Contains("SECRET-872")),"secret remains in local archive");
        var proto=roster.Cards.Single(c=>c.WorldId==null);
        people.Apply(new(Key(),people.Read().Revision,"edit",proto.Id,Name:"原型已改",Text:"改动"));
        Update("自称旅人",false);
        check(Review(view.Id).Plan.Digest==plan.Digest,"prototype and unapplied revision do not change fixed edition");
        var second=new Worlds(p).Apply(new(Key(),"create",Name:"第二世界"));
        var another=chat.Open(new(Key(),people.Read().Revision,proto.Id,"药商",WorldId:second.WorldId));
        var other=new ChatChoice(another,a);
        Allow(chat,other);
        check(!chat.Preview(new(other,"别处",0)).Payload.ToString().Contains("SECRET-872") &&
            chat.Options(other).Available.Length==0 && chat.Page(another).Items.Length==0,"same name across worlds stays separate");
        var independent=chat.Open(new(Key(),people.Read().Revision,card.Id,"药商",WorldId:card.WorldId,
            BranchId:subject.BranchId,Independent:true));
        var separate=new ChatChoice(independent,a);
        check(chat.Page(independent).Room.ActorId!=subject.Id && chat.Page(independent).Items.Length==0 &&
            chat.Options(separate).Grant==null,"independent life cannot inherit history or approval");
        var fragment=people.Read().Fragments.Single(f=>f.RevisionId==people.Read().Instances.Single(i=>i.Id==subject.Id).CardRevisionId &&
            f.Visibility=="private");
        void Tell(string text)=>people.Apply(new(Key(),people.Read().Revision,"disclose",subject.Id,
            BranchId:subject.BranchId,OtherId:user.Id,Text:text,FragmentId:fragment.Id,Mode:"confirm"));
        Tell("曾在西境生活。");
        Reject(()=>Review(view.Id),check,"disclosure invalidates old approval");
        Allow(chat,choice);
        var shared=chat.Preview(query);
        check(shared.Materials.Any(s=>s.Contains("西境")) && shared.Materials.All(s=>!s.Contains("SECRET")) &&
            !chat.Options(other).Available.Any(s=>s.Text.Contains("西境")) &&
            !chat.Options(separate).Available.Any(s=>s.Text.Contains("西境")),"only disclosed excerpt for actual viewer");
        Tell("");
        Reject(()=>Review(shared.Id),check,"revocation invalidates old request");
        Allow(chat,choice);
        var original=chat.Preview(query);
        chat.Revoke(room);Allow(chat,choice);
        Reject(()=>Review(original.Id),check,"grant ABA invalidates approval");
        var before=chat.Preview(query);
        var next=people.Read().Revisions.First(r=>r.CardId==card.Id);
        people.Apply(new(Key(),people.Read().Revision,"apply",card.Id,OtherId:next.Id,Selected:[subject.Id]));
        Reject(()=>Review(before.Id),check,"applying new edition forces fresh review");
        Allow(chat,choice);
        check(chat.Preview(query).Materials.Any(s=>s.Contains("旅人")),"new effective edition");
        Reject(()=>chat.Preview(query with {Choice=new(room,b)}),check,"new receiver not covered");
        Reject(()=>chat.Preview(query with {Text=new string('长',7900)}),check,"no silent truncation");
        var history=new ChatHistoryLine[]{new(5,true,"1"),new(4,false,"2"),new(3,true,"3"),new(2,true,"4"),new(1,false,"5")};
        check(PrivateChat.Fit(history,51).Select(h=>h.Sequence).SequenceEqual([5L]) &&
            PrivateChat.Fit(history,68).Select(h=>h.Sequence).SequenceEqual([2L,3L,4L,5L]),"whole newest rounds including adjacent inputs");
        var valid=chat.Preview(query);
        AgentChange(actor with {Context=600});
        Reject(()=>Review(valid.Id),check,"actor settings change");
        Reject(()=>chat.Preview(query),check,"smaller actor context and reserved output enforced");
        AgentChange(actor);
        var beforeInput=chat.Preview(query);
        chat.Preview(query with {Text="新输入"});
        Reject(()=>Review(beforeInput.Id),check,"editing text supersedes previous preview");
        var beforeMessage=chat.Preview(query);
        await ChatChecks.Wait(demo,chat.Send(ChatChecks.Say(chat,room,"SIM-878")).TurnId!.Value);
        Reject(()=>Review(beforeMessage.Id),check,"new conversation sequence invalidates preview");
        var beforeUser=chat.Preview(query);
        people.Apply(new(Key(),people.Read().Revision,"identity",user.Id,BranchId:user.BranchId,
            EnvironmentId:user.EnvironmentId,Mode:"local",Name:"行商",Text:"USERNOTE-879"));
        Reject(()=>Review(beforeUser.Id),check,"user instance changed");
        Allow(chat,choice);
        var ready=chat.Preview(query);
        check(ready.Materials.Any(s=>s.Contains("行商")) && !string.Join("",ready.Materials).Contains("USERNOTE-879"),
            "current user alias only, no private identity notes");
        Writes.Run(p,db=>db.Entry(db.Providers.Find(a.Provider)!).Property(row=>row.Revision).CurrentValue=Key());
        Reject(()=>Review(ready.Id),check,"provider revision invalidates approval");
        check(chat.Options(choice).Available.Length==0,"provider revision invalidates fragment grants");

        revision=people.Read().Receivers.Single(r=>r.Id==a.Provider).Revision;
        Update("自称药商",true);
        fragment=people.Read().Fragments.Single(f=>f.RevisionId==people.Read().Instances.Single(i=>i.Id==subject.Id).CardRevisionId &&
            f.Visibility=="private");
        Tell("曾在西境生活。");
        Allow(chat,choice);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,2,10,1,0));
        var notices=0;
        var actual=new PrivateChat(demo,()=>{Interlocked.Increment(ref notices);return Task.CompletedTask;},live);
        var command=OnlineChatChecks.Draft(actual,choice,"这药怎么卖？").Send;
        await ChatChecks.Wait(live,actual.Send(command).TurnId!.Value);
        string DecodePost()=>string.Join(" ",JsonSerializer.Deserialize<JsonElement>(wire.Body!).GetProperty("messages")
            .EnumerateArray().Select(m=>m.GetProperty("content").GetString()));
        check(notices>0 && DecodePost().Contains("西境") && !DecodePost().Contains("SECRET-872") &&
            !DecodePost().Contains("AUTHOR-873"),"actual online send receives exact disclosure, content-free notification");
        Tell("");
        Allow(actual,choice);
        var again=OnlineChatChecks.Draft(actual,choice,"刚才说了什么？");
        await ChatChecks.Wait(live,actual.Send(again.Send).TurnId!.Value);
        live.Ledger.Recover();
        var resumed=new PrivateChat(demo,online:live);
        resumed.Recover();
        var safe=JsonSerializer.Serialize(new {list=resumed.List(),page=resumed.Page(room),fees=live.Ledger.Report()},
            new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        check(again.View.Sequences.Length==0 && !DecodePost().Contains("西境") && !DecodePost().Contains("三钱") &&
            forbidden.All(x=>!safe.Contains(x) && !DecodePost().Contains(x)) &&
            !DecodePost().Contains("SIM-") && !DecodePost().Contains("USERNOTE"),
            "revoked material and derived history excluded on wire and recovered participant projections");
    }
}
