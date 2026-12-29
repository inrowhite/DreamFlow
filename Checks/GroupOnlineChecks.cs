using DreamFlow.Core;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static ChatContextChecks;

// 从最终 HTTP 消息取证。只有合成库、.invalid 地址和内存处理器，无套接字后备路径。
static partial class GroupOnlineChecks
{
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(20);
    static string Json<T>(T x)=>JsonSerializer.Serialize(x,GroupProtocol.Wire);
    static Guid[] Speakers(JsonElement payload)
    {
        using var roster=JsonDocument.Parse(payload.GetProperty("messages")[1].GetProperty("content").GetString()!);
        return roster.RootElement.GetProperty("speakers").EnumerateArray().Select(id=>id.GetGuid()).ToArray();
    }
    internal static string Batch(JsonElement payload,int count,string text="在此")
    {
        var actors=Speakers(payload);
        return Json(Enumerable.Range(0,count).Select(i=>new GroupLine(i+1,actors[i%actors.Length],text+(i+1))));
    }

    internal sealed record Packet(string Address,JsonElement Body);
    internal sealed class Transport:HttpMessageHandler
    {
        public readonly ConcurrentQueue<Packet> Requests=new();
        public int Count=>Requests.Count;
        public Func<JsonElement,string> Response=p=>Batch(p,2);
        public Func<CancellationToken,Task>? Barrier;
        public bool Missing,Timeout;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.Method!=HttpMethod.Post || request.Headers.Authorization?.Parameter!="fixture-key" ||
                request.RequestUri is not {Scheme:"https"} uri || !uri.Host.EndsWith(".invalid",StringComparison.Ordinal))
                throw new InvalidOperationException();
            var body=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsByteArrayAsync(token));
            Requests.Enqueue(new(uri.AbsoluteUri,body));
            if(Barrier!=null)await Barrier(token);
            if(Timeout)throw new OperationCanceledException();
            var text=Response(body);
            var meter=Missing?null:new {prompt_tokens=70,completion_tokens=12,prompt_tokens_details=new{cached_tokens=10}};
            string packet;
            if(body.GetProperty("stream").GetBoolean())
            {
                packet="data: "+Json(new{choices=new[]{new {delta=new{content=text},finish_reason="stop"}}})+"\n";
                if(meter!=null)packet+="data: "+Json(new{choices=Array.Empty<object>(),usage=meter})+"\n";
                packet+="data: [DONE]\n";
            }
            else packet=Json(new{choices=new[]{new {message=new{content=text},finish_reason="stop"}},usage=meter});
            return new(){Content=new StringContent(packet)};
        }
    }

    internal sealed class Scene:IDisposable
    {
        public readonly Profile Profile;
        public readonly Transport Wire=new();
        public readonly ModelCallExecutor Demo,Live;
        public readonly GroupChat Groups;
        public readonly PrivateChat Chat;
        public readonly People People;
        public readonly Target Primary,Other;
        public readonly Guid A,B,Private,First,Second,User,Branch,Fragment,World;
        public Action<string,Guid>? Gate;
        public DateTimeOffset Now=new(2026,12,29,9,0,0,TimeSpan.FromHours(8));
        public Budget Budget;
        public readonly Action<bool,string> Check;
        public readonly List<object> Evidence=[];

        public Scene(Profile parent,string sample,Action<bool,string> check,bool secondModel=false)
        {
            Check=check;
            Profile=new(Path.Combine(parent.Root,"group-online-"+sample));
            Store.Initialize(Profile);
            Demo=new(Profile,new MockCompletions());
            Live=new(Profile,new OnlineCompletions(Profile,(_,_)=>"fixture-key",Wire),()=>Now);
            Groups=new(Profile,Demo,online:Live){Interval=TimeSpan.Zero,Checkpoint=(s,id)=>Gate?.Invoke(s,id)};
            Chat=new(Demo,online:Live){Checkpoint=(s,id)=>Gate?.Invoke(s,id)};
            People=new(Profile);
            Primary=Provider(Profile,"east");
            Other=Provider(Profile,"west");
            if(secondModel)Writes.Run(Profile,db=>{
                var row=db.Providers.Find(Primary.Provider)!;
                var spec=ModelCatalog.Decode(row);
                var extra=spec.Models.Single() with {ModelId="second"};
                db.Entry(row).CurrentValues.SetValues(row with {Revision=Key(),
                    Configuration=JsonSerializer.Serialize(spec with {Models=[..spec.Models,extra]})});
                return true;
            });
            Budget=Live.Ledger.Configure(new(Guid.Empty,"CNY",null,10,20,1,0));
            World=new Worlds(Profile).Apply(new(Key(),"create",Name:"九州仙途",Rules:"RULES-HIDDEN")).WorldId;
            var rev=People.Read().Receivers.Single(r=>r.Id==Primary.Provider).Revision;
            Guid Actor(string label)
            {
                var proto=People.Apply(new(Key(),People.Read().Revision,"prototype",Name:label,Text:"PROTO-HIDDEN"));
                var version=People.Apply(new(Key(),People.Read().Revision,"version",Id:proto,Name:label,WorldId:World,
                    Archive:new("normal",[
                        new(null,"basic","LOCAL-HIDDEN","public"),
                        new(null,"personality","EAST-PUBLIC","public",Primary.Provider,rev),
                        new(null,"history","DISCLOSED-PART/REST-HIDDEN","private",Primary.Provider,rev),
                        new(null,"speech","DEMO-HIDDEN","public",Guid.Empty,Guid.Empty),
                        new(null,"belief","AUTHOR-HIDDEN","author",Primary.Provider,rev)
                    ],true,true)));
                return Chat.Open(new(Key(),People.Read().Revision,version,label,WorldId:World));
            }
            Private=Actor("沈清霜");
            First=Chat.Page(Private).Room.ActorId;
            Second=Chat.Page(Actor("林远")).Room.ActorId;
            var subject=People.Read().Instances.Single(i=>i.Id==First);
            Branch=subject.BranchId;
            Fragment=People.Read().Fragments.Single(f=>f.RevisionId==subject.CardRevisionId && f.Visibility=="private").Id;
            var plan=Groups.Plan(World,Branch);
            User=plan.Me.Source!.Value;
            static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"纸鹤","MOTIVE-HIDDEN",false);
            Guid Open(string label)=>Groups.Open(new(Key(),Key(),World,Branch,plan.Stamp,label,
                "一同赶路","文字",null,Pick(plan.Me),plan.Candidates.Select(Pick).ToArray()));
            A=Open("听雨阁");
            B=Open("同游");
        }

        public void Dispose()
        {
            Groups.Dispose();
            Live.Dispose();
            Demo.Dispose();
            Wire.Dispose();
        }

        public void Tell(Guid who,string text)=>People.Apply(new(Key(),People.Read().Revision,"disclose",Id:First,
            OtherId:who,Mode:"confirm",FragmentId:Fragment,BranchId:Branch,Text:text));
        public T Read<T>(Func<Store,T> fn){using var db=new Store(Profile.Database);return fn(db);}
        public void Update(Func<ModelSpec,ModelSpec> edit)=>Writes.Run(Profile,db=>{
            var row=db.Providers.Find(Primary.Provider)!;
            var spec=ModelCatalog.Decode(row);
            db.Entry(row).CurrentValues.SetValues(row with {Revision=Key(),
                Configuration=JsonSerializer.Serialize(spec with {Models=[edit(spec.Models.Single())]})});
            return true;
        });
        public Guid Say(Guid room,string text)
        {
            var page=Groups.Page(room);
            var cmd=new GroupSend(Key(),room,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp);
            var id=Groups.Send(cmd);
            if(Groups.Status(cmd).Id!=id || Groups.Send(cmd)!=id)throw new InvalidOperationException();
            return id;
        }
        public GroupPreview Ask(Guid room,bool history=false,bool stream=false)=>
            Groups.PreviewRequest(new(room,Primary,History:history,Stream:stream));
        public Guid Confirm(GroupPreview v)=>Groups.ApproveCost(new(v.Id,v.Estimate,v.Quote.BudgetRevision));
        public GroupProgress Last(Guid room)=>Groups.Page(room).Room.Detail!.Round!;
        public void Refuse(Action fn,string label)
        {
            var count=Wire.Count;
            try {fn();throw new Exception("unexpected acceptance "+label);}
            catch(CatalogError e){Check(count==Wire.Count && !e.Message.Contains("HIDDEN"),label);}
        }
        public async Task Execute(GroupPreview view,string label,GroupRespond? request=null,bool pending=false,
            Action<Packet>? inspect=null)
        {
            var cmd=request??Command(view);
            var count=Wire.Count;
            var receipt=Groups.Respond(cmd);
            await Groups.Completion(cmd.OperationId).WaitAsync(Limit);
            Check(receipt.Id==cmd.OperationId && Groups.ResponseStatus(cmd)==receipt && Groups.Respond(cmd)==receipt &&
                Wire.Count==count+1,label+" one POST, replay only reconciles");
            var packet=Wire.Requests.Last();
            Check(packet.Address==view.Address && JsonElement.DeepEquals(packet.Body,view.Payload) &&
                !Json(packet.Body).Contains("HIDDEN") && view.Mode=="online" &&
                Speakers(packet.Body).SequenceEqual(view.Actors) && view.Quote.Request.Input>0 &&
                packet.Body.GetProperty("max_tokens").GetInt32()==view.Quote.Request.Output &&
                packet.Body.GetProperty("model").GetString()==view.Quote.Request.Model,
                label+" exact preview, endpoint, payload, allowed speakers and limits");
            inspect?.Invoke(packet);
            using var db=new Store(Profile.Database);
            var round=db.GroupRounds.Find(cmd.OperationId)!;
            var job=db.ModelCalls.Single(c=>c.Id==round.TaskId);
            var charge=db.Charges(true).Find(job.OnlineChargeId)!;
            var q=charge.Details.Quote;
            Check(job.SimulationChargeId==null && job.OperationId==round.Id && job.Stage=="finished" &&
                q.Estimate==view.Estimate && q.Price==view.Quote.Price &&
                q.ProviderRevision==view.Quote.ProviderRevision && q.BudgetRevision==view.Quote.BudgetRevision &&
                (pending?charge is {State:"pending",Tokens:null,Amount:null}:
                charge is {State:"settled",Tokens:{Input:70,Cached:10,Output:12}} && charge.Amount==q.Price.Cost(70,12,10)),
                label+" exact request, settlement and held amount");
            Record(cmd.OperationId,label,packet,view.Payload,view.Address,view.Source,view.Quote,view.Sequences,view.Actors);
        }
        public void Record(Guid operation,string label,Packet actual,JsonElement payload,string address,
            string source,Quote quote,long[] sequences,Guid[]? actors=null)
        {
            using var db=new Store(Profile.Database);
            var job=db.ModelCalls.Single(m=>m.OperationId==operation);
            var charge=db.Charges(true).Find(job.OnlineChargeId)!;
            var q=charge.Details.Quote;
            var group=db.GroupRounds.Find(operation);
            var turn=db.ChatTurns.Find(operation);
            Check(actual.Address==address && JsonElement.DeepEquals(actual.Body,payload) &&
                !Json(actual.Body).Contains("HIDDEN") && q==quote && (group?.TaskId??turn?.TaskId)==job.Id &&
                job.Stage=="finished" && charge.Details.Origin?.Approval=="explicit" &&
                charge.Details.Origin.OperationId==operation && charge.Details.Origin.TaskId==job.Id &&
                charge.Details.Origin.ResultId==job.ResultId && charge.Details.Origin.Owner.ObjectId==(group?.ConversationId??turn?.ConversationId),
                label+" captured POST, quote and origin bound to final task");
            Evidence.Add(new {label,round=operation,state=group?.State??turn?.State,total=group?.Total,
                preview=new {address,payload,source,actors,sequences,reminder=Budget.Reminder,confirmCost=q.NeedsConfirmation,q.Estimate},
                actual,charge=new{charge.Id,charge.State,charge.Amount,charge.Tokens,q.Price,q.Request},
                delivered=group!=null?db.GroupDeliveries.Count(d=>d.RoundId==operation):turn!.State=="applied"?1:0});
        }
        public void Save(List<object> trace,string name)
        {
            using var db=new Store(Profile.Database);
            var simulation=db.Charges(false).Count();
            var online=db.Charges(true).ToArray();
            var totals=Live.Ledger.Current().Today;
            Check(Evidence.Count==Wire.Count && online.Length==Wire.Count && online.All(c=>c.State is "pending" or "settled") &&
                totals.Held==online.Where(q=>q.State=="pending").Sum(q=>q.Details.Quote.Estimate) &&
                totals.Settled==online.Sum(q=>q.Amount??0),name+" separate ledgers and exact totals");
            trace.Add(new{name,transmissions=Wire.Count,simulation,online=online.Length,totals,comparisons=Evidence});
        }
    }

    internal static GroupRespond Command(GroupPreview v)=>new(Key(),v.ConversationId,v.InputId,v.Proof,v.ConfirmCost,Approve:true);

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var trace=new List<object>();
        await Costs(parent,check,trace);
        await Permissions(parent,check,trace);
        await Concurrent(parent,check,trace);
        await Cross(parent,check,trace);
        if(Environment.GetEnvironmentVariable("DREAMFLOW_GROUP_TRACE") is string path)
        {
            using var file=File.Open(path,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(file,trace,new JsonSerializerOptions(GroupProtocol.Wire){WriteIndented=true});
        }
    }
}
