using DreamFlow.Core;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

static partial class GroupReplyChecks
{
    static Guid Key()=>Guid.NewGuid();
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(15);
    static string Json<T>(T x)=>JsonSerializer.Serialize(x,GroupProtocol.Wire);

    sealed class Wire:ICompletions
    {
        public readonly ConcurrentQueue<byte[]> Requests=new();
        public Func<CompletionRequest,string>? Output;
        public Action? Transport;
        public bool Missing;
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            Requests.Enqueue(JsonSerializer.SerializeToUtf8Bytes(request,GroupProtocol.Wire));
            Transport?.Invoke();
            if(request.Scenario!="group" || Output==null)
            {
                await foreach(var part in new MockCompletions().Read(request,token))yield return part;
                yield break;
            }
            var text=Output(request);
            var packet=Json(new {choices=new[]{new {message=new {content=text},finish_reason="stop"}},
                usage=Missing?null:new {prompt_tokens=request.Input,completion_tokens=Agents.Tokens(text)}});
            using var reader=new StringReader(packet);
            await foreach(var part in CompletionReader.Parse(reader,false,token))yield return part;
        }
    }

    sealed record Setup(Guid A,Guid B,Guid Private,Guid First,Guid Second,Guid User,Guid Branch,Guid Fragment);
    static Setup Seed(Profile p,GroupChat groups,ModelCallExecutor executor)
    {
        var people=new People(p);
        var chat=new PrivateChat(executor);
        var world=new Worlds(p).Apply(new(Key(),"create",Name:"九州仙途")).WorldId;
        Guid Card(string name)
        {
            var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name));
            return people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,Name:name,WorldId:world,
                Archive:new("normal",[
                    new(null,"basic","PUBLIC-LOCAL","public"),
                    new(null,"history","GRANTED-COMMON/HIDDEN-SUFFIX","private",Guid.Empty,Guid.Empty),
                    new(null,"life","NOT-CLASSIFIED"),new(null,"belief","AUTHOR-ONLY","author",Guid.Empty,Guid.Empty),
                    new(null,"speech","VISIBLE-DEMO","public",Guid.Empty,Guid.Empty)
                ],true,true)));
        }
        var firstCard=Card("沈清霜");
        var first=chat.Open(new(Key(),people.Read().Revision,firstCard,"沈",WorldId:world));
        var who=chat.Page(first).Room.ActorId;
        var secondCard=Card("林远");
        var second=chat.Open(new(Key(),people.Read().Revision,secondCard,"林",WorldId:world));
        var other=chat.Page(second).Room.ActorId;
        var actor=people.Read().Instances.Single(i=>i.Id==who);
        var plan=groups.Plan(world,actor.BranchId);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"玉佩","MOTIVE-SENTINEL",false);
        Guid Open(string label)=>groups.Open(new(Key(),Key(),world,plan.BranchId,plan.Stamp,label,"商议","文字",null,
            Pick(plan.Me),plan.Candidates.Select(Pick).ToArray()));
        var a=Open("听雨阁");
        var b=Open("同游");
        var fragment=people.Read().Fragments.Single(f=>f.RevisionId==actor.CardRevisionId && f.Visibility=="private");
        return new(a,b,first,who,other,plan.Me.Source!.Value,actor.BranchId,fragment.Id);
    }

    static Guid Say(GroupChat groups,Guid id,string text)
    {
        var page=groups.Page(id);
        return groups.Send(new(Key(),id,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp));
    }
    static GroupRespond Ask(GroupChat g,Guid a)
    {
        var preview=g.Preview(a);
        return new(Key(),a,preview.InputId,preview.Proof,preview.ConfirmCost);
    }
    static string Three(CompletionRequest r)
    {
        using var doc=JsonDocument.Parse(r.Messages[1].Content);
        var actors=doc.RootElement.GetProperty("speakers");
        return Json(new GroupLine[]{new(1,actors[0].GetGuid(),"第一句"),new(2,actors[1].GetGuid(),"第二句"),
            new(3,actors[1].GetGuid(),"第三句")});
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        void Reject(Action fn,string label)
        {
            try{fn();throw new Exception("unexpected acceptance "+label);}
            catch(CatalogError e){check(!e.Message.Contains("SENTINEL"),label);}
            catch(SqliteException e) when(e.SqliteErrorCode==19){check(true,label);}
        }
        var p=new Profile(Path.Combine(parent.Root,"reply-checks"));
        Store.Initialize(p);
        var wire=new Wire();
        using var engine=new ModelCallExecutor(p,wire);
        Action<string,Guid>? barrier=null;
        int notifications=0;
        using var g=new GroupChat(p,engine,()=>{Interlocked.Increment(ref notifications);return Task.CompletedTask;})
            {Interval=TimeSpan.Zero,Checkpoint=(key,id)=>barrier?.Invoke(key,id)};
        var s=Seed(p,g,engine);
        var a=s.A;
        var people=new People(p);
        var chat=new PrivateChat(engine);
        void Disclose(Guid target,string text)=>people.Apply(new(Key(),people.Read().Revision,"disclose",Id:s.First,
            OtherId:target,Mode:"confirm",FragmentId:s.Fragment,BranchId:s.Branch,Text:text));
        GroupChange Settings()=>g.Options(a).Form with {OperationId=Key()};
        GroupProgress Latest()=>g.Page(a).Room.Detail!.Round!;
        (int Posts,int Calls,int Paid,int Lines) Counts()
        {
            using var db=new Store(p.Database);
            return (db.GroupPosts.Count(m=>m.ConversationId==a),db.ModelCalls.Count(),db.Charges(false).Count(),db.GroupDeliveries.Count());
        }
        async Task Execute(GroupRespond cmd)
        {
            var before=wire.Requests.Count;
            var receipt=g.Respond(cmd);
            await g.Completion(cmd.OperationId).WaitAsync(Limit);
            check(receipt==g.ResponseStatus(cmd) && g.Respond(cmd)==receipt && wire.Requests.Count==before+1,"request once, replay reads original receipt");
        }
        await ChatChecks.Wait(engine,chat.Send(ChatChecks.Say(chat,s.Private,"PRIVATE-SENTINEL")).TurnId!.Value);
        people.Apply(new(Key(),people.Read().Revision,"instance",Id:s.First,BranchId:s.Branch,Text:"NOTES-SENTINEL"));
        Say(g,s.B,"OTHER-SENTINEL");
        Say(g,a,"PREJOIN-SENTINEL");
        Disclose(s.User,"GRANTED-COMMON");
        check(!Json(g.Preview(a)).Contains("GRANTED-COMMON"),"one missing hearer excludes private fact");
        Disclose(s.Second,"GRANTED-COMMON");
        var permitted=g.Preview(a);
        check(Json(permitted).Contains("GRANTED-COMMON") && !Json(permitted).Contains("HIDDEN-SUFFIX"),"actual disclosed intersection only");
        var expired=Ask(g,a);
        Disclose(s.User,"");
        Disclose(s.User,"GRANTED-COMMON");
        Reject(()=>g.Respond(expired),"revocation and regrant never revive preview");
        var before=Counts();
        var captured=Ask(g,a);
        Say(g,a,"PREJOIN-SENTINEL");
        Reject(()=>g.Respond(captured with {InputId=g.Page(a).Items.Last().Id}),"same text cannot reuse proof from a previous input");
        before=Counts();
        Reject(()=>g.Respond(expired with {ConversationId=s.Private}),"group response rejects private id");
        Reject(()=>g.Options(s.Private),"private settings rejected");
        Reject(()=>g.Preview(s.Private),"private preview rejected");
        Reject(()=>g.Change(Settings() with {Members=Settings().Members[..2]}),"minimum membership");
        Reject(()=>g.Change(Settings() with {Members=Settings().Members[1..]}),"cannot remove user");
        Reject(()=>g.Change(Settings() with {Members=[..Settings().Members,new(Key(),"异界","玉佩","未知",false,false)]}),"unrelated actor denied");
        check(Counts()==before && g.Page(a).Room.History==0,"all refusals side effect free");
        var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"白夜"));
        GroupChoice New(Guid id)=>new(id,"白夜","传音","MOTIVE-SENTINEL",false,true);
        var first=Settings();
        var add=first with {Members=[..first.Members,New(proto)],Model="demo",Label="听雨阁新名"};
        var results=await Task.WhenAll(Task.Run(()=>g.Change(add)),Task.Run(()=>g.Change(add)));
        check(results[0]==results[1] && g.ChangeStatus(add)==results[0] && g.Page(a).Room.History==1,
            "two confirmations, dropped change acknowledgement, one revision");
        Reject(()=>g.Change(add with {Label="other"}),"edit id conflict");
        Reject(()=>g.Change(first with {OperationId=Key()}),"second window stale edit");
        var white=g.Page(a).Room.Detail!.Members.Single(m=>m.Label=="白夜").Id;
        Reject(()=>g.Preview(a),"no old input to new listener");
        Say(g,a,"DURING-SENTINEL");
        check(g.Readable(a,white).Single().Text=="DURING-SENTINEL" && g.Heard(a,white,3) && !g.Heard(a,white,2),
            "joined starts at next sequence");
        var view=g.Preview(a);
        check(view.Speakers==2 && view.Audience==4 && !Json(view).Contains("GRANTED-COMMON"),"silent listener limits common knowledge");
        void Remove(Guid id)
        {
            var setup=Settings();
            g.Change(setup with {Members=setup.Members.Where(m=>m.Source!=id).ToArray()});
        }
        Remove(white);
        Reject(()=>g.Readable(a,white),"departed reader excluded");
        Reject(()=>g.ProfileFor(a,white),"departed member hidden");
        Say(g,a,"ABSENT-SENTINEL");
        var rejoin=Settings();
        g.Change(rejoin with {Members=[..rejoin.Members,New(white)]});
        Say(g,a,"CURRENT-COMMON");
        check(g.Heard(a,white,3) && !g.Heard(a,white,4) && g.Heard(a,white,5) &&
            g.Readable(a,white).Single().Text=="CURRENT-COMMON","heard once differs from current access");
        Disclose(white,"GRANTED-COMMON");
        var preview=g.Preview(a);
        wire.Output=Three;
        var cmd=Ask(g,a);
        before=Counts();
        await Execute(cmd);
        var json=System.Text.Encoding.UTF8.GetString(wire.Requests.Last());
        var actual=JsonSerializer.Deserialize<CompletionRequest>(json,GroupProtocol.Wire)!;
        var blocked=new[]{"NOTES-SENTINEL","PRIVATE-SENTINEL","OTHER-SENTINEL","PREJOIN-SENTINEL","DURING-SENTINEL",
            "ABSENT-SENTINEL","MOTIVE-SENTINEL","NOT-CLASSIFIED","PUBLIC-LOCAL","HIDDEN-SUFFIX","AUTHOR-ONLY"};
        check(actual.Messages.SequenceEqual(preview.Messages) && actual.Target==Agents.Demo && !blocked.Any(json.Contains) &&
            json.Contains("CURRENT-COMMON") && json.Contains("VISIBLE-DEMO") && json.Contains("GRANTED-COMMON"),
            "wire bytes match preview, approved positives and eleven negative markers");
        using(var payload=JsonDocument.Parse(actual.Messages[1].Content))
        {
            var facts=payload.RootElement;
            check(facts.EnumerateObject().Select(x=>x.Name).SequenceEqual(["speakers","roster","origin","rules"]) &&
                facts.GetProperty("roster").EnumerateArray().All(m=>m.EnumerateObject().Select(x=>x.Name)
                    .SequenceEqual(["id","label","medium","mine","shared"])),"ordinary wire retains exact v18 fields and order");
        }
        var visible=Json(new {g.Page(a).Room,list=g.List().Single(x=>x.Id==a),member=g.ProfileFor(a,white)});
        check(!blocked.Any(visible.Contains) && notifications>0,"summary, card, notification projection");
        check(Latest() is {State:"done",Delivered:3,Total:3,Charge:"settled"} &&
            Counts()==(before.Posts+3,before.Calls+1,before.Paid+1,before.Lines+3),"one charge three ordered deliveries including consecutive speaker");
        Reject(()=>g.Respond(cmd with {Proof="old"}),"response id conflict");
        Reject(()=>g.Change(Settings() with {OperationId=cmd.OperationId}),"response id cannot become an edit");
        Reject(()=>g.Respond(cmd with {OperationId=add.OperationId}),"edit id cannot become a response");
        Reject(()=>g.Respond(cmd with {OperationId=Key()}),"second request for one user input denied");
        using(var db=new Store(p.Database))
        {
            var t=db.GroupRounds.Single();
            var task=db.ModelCalls.Find(t.TaskId)!;
            var charge=db.Charges(false).Find(task.ChargeId)!;
            var deliveries=db.GroupDeliveries.OrderBy(x=>x.Ordinal).ToArray();
            check(charge.Details.Origin!.AttemptId==task.AttemptId && task.ResultState=="applied" &&
                deliveries.All(d=>d.ResultId==task.ResultId && db.GroupPosts.Find(d.Id)!.Sequence==d.Ordinal+5) &&
                deliveries[1].SpeakerId==deliveries[2].SpeakerId && deliveries.Select(d=>d.OperationId).Distinct().Count()==3,
                "input to attempt to result to delivery provenance");
            Reject(()=>db.Database.ExecuteSqlRaw("UPDATE GroupEntries SET Joined=1"),"sealed interval");
            Reject(()=>db.Database.ExecuteSqlRaw("DELETE FROM GroupDeliveries"),"cannot erase delivery");
            Reject(()=>db.Database.ExecuteSqlRaw("INSERT INTO GroupDeliveries SELECT * FROM GroupDeliveries LIMIT 1"),"duplicate delivery denied");
        }
        check(g.Page(a).Room.Unread==3 && g.MarkRead(new(a,8)) && g.Page(a).Room.Unread==0,"read cursor independent");
        var oldLines=g.Page(a).Items;
        var rename=Settings();
        g.Change(rename with {Members=rename.Members.Select(x=>x.Source==s.User?x:x with {Label="重名"}).ToArray()});
        check(oldLines.SequenceEqual(g.Page(a).Items) && g.Page(s.B).Room.Detail!.Members.Length==3,"old aliases and second group retained");
        foreach(var count in new[]{0,1})
        {
            Say(g,a,"人数"+count);
            wire.Output=r=>Json(JsonSerializer.Deserialize<GroupLine[]>(Three(r),GroupProtocol.Wire)!.Take(count));
            before=Counts();
            await Execute(Ask(g,a));
            check(Latest().State==(count==0?"empty":"done") && Latest().Delivered==count && Counts().Posts==before.Posts+count,
                "valid response count "+count);
        }
        var allowed=new[]{s.First,s.Second};
        var valid=new GroupLine(1,s.First,"合法");
        foreach(var invalid in new[]{"{}","null","[{}]","[{\"item\":\"1\"}]","[","[]x",Json(new[]{valid,valid}),
            Json(new[]{valid with {Item=7}}),Json(new[]{valid with {Actor=Key()}}),Json(new[]{valid with {Actor=white}}),
            Json(new[]{valid with {Text="  "}}),Json(new[]{valid with {Text=new string('a',601)}}),
            Json(Enumerable.Range(1,7).Select(i=>valid with {Item=i})),Json(new[]{new {item=1,actor=s.First,text="合法",action="schedule"}}),
            Json(new[]{new {item=1,actor=s.First,text=42}})})
            check(GroupProtocol.Parse(invalid,allowed)==null,"whole batch rejects malformed or excessive output");
        Say(g,a,"保留这条");
        wire.Output=r=>Json(new[]{valid,new GroupLine(2,s.User,"假冒本人")});
        before=Counts();
        await Execute(Ask(g,a));
        check(Counts()==(before.Posts,before.Calls+1,before.Paid+1,before.Lines) && Latest() is {State:"invalid",Charge:"settled"} &&
            g.Page(a).Items.Last().Text=="保留这条","invalid tail rejects prefix and retains reliable metering");
        wire.Output=Three;
        wire.Missing=true;
        Say(g,a,"费用未知");
        await Execute(Ask(g,a));
        check(Latest() is {Charge:"pending",Amount:null},"missing usage stays pending");
        wire.Missing=false;
        foreach(var scenario in new[]{"interrupt","stop","revoke","control","edit","remove"})
        {
            Say(g,a,"议题"+scenario);
            cmd=Ask(g,a);
            before=Counts();
            using var release=new ManualResetEventSlim();
            var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            barrier=(stage,id)=>{
                if(stage=="committed-1" && id==cmd.OperationId)
                {
                    reached.SetResult();
                    release.Wait(Limit);
                }
            };
            g.Respond(cmd);
            await reached.Task.WaitAsync(Limit);
            try
            {
                check(Latest() is {State:"sending",Delivered:1,Charge:"settled"},"first durable before "+scenario);
                if(scenario=="interrupt")Say(g,a,"改走北门");
                if(scenario=="stop")g.Stop(new(a,cmd.OperationId));
                if(scenario=="revoke"){Disclose(s.User,"");Disclose(s.User,"GRANTED-COMMON");}
                if(scenario=="control")
                {
                    Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={s.First}"));
                    check(g.Page(a).Room.Last==before.Posts+1,"control change keeps history");
                    Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='agent' WHERE Id={s.First}"));
                }
                if(scenario=="edit")g.Change(Settings() with {Rules="新的规则"});
                if(scenario=="remove")
                {
                    using var db=new Store(p.Database);
                    var firstSpeaker=db.GroupDeliveries.Single(d=>d.RoundId==cmd.OperationId).SpeakerId;
                    Remove(firstSpeaker==s.First?s.Second:s.First);
                }
            }
            finally{release.Set();}
            await g.Completion(cmd.OperationId).WaitAsync(Limit);
            barrier=null;
            using var restart=new GroupChat(p);
            restart.Recover();
            check(restart.Page(a).Room.Detail!.Round is {Delivered:1,State:"stopped" or "stale",Charge:"settled"} &&
                Counts()==(before.Posts+(scenario=="interrupt"?2:1),before.Calls+1,before.Paid+1,before.Lines+1),
                "no late prefix or second charge after "+scenario);
        }
        engine.Ledger.Configure(Budget.Demo with {Reminder=0});
        Say(g,a,"费用确认");
        var pending=Ask(g,a);
        Reject(()=>g.Respond(pending with {ConfirmCost=false}),"requires budget reminder confirmation");
        before=Counts();
        wire.Output=_=>"[]";
        await Execute(pending);
        check(Counts()==(before.Posts,before.Calls+1,before.Paid+1,before.Lines),"one confirmed cost for empty batch");
        var changed=Settings();
        g.Change(changed with {Model="off"});
        Say(g,a,"单独发送");
        Reject(()=>g.Preview(a),"explicit off cannot fall back");
        g.Change(Settings() with {Model="inherit"});
        var world=people.Read().Instances.Single(i=>i.Id==s.First).WorldId;
        Writes.Run(p,db=>{Workspace.Write(db,$"chat.world.{world:N}",JsonSerializer.Serialize(new ChatSetting(Key(),new(Key(),"absent"))));return true;});
        Reject(()=>g.Preview(a),"unavailable inherited service blocked");
        g.Change(Settings() with {Model="demo"});
        var sole=g.Page(a).Room.Detail!.Members.Single(m=>!m.Mine && m.Id!=white).Id;
        Writes.Run(p,db=>{Workspace.Write(db,$"chat.actor.{sole:N}",JsonSerializer.Serialize(new ChatSetting(Key(),new(Key(),"other"))));return true;});
        Reject(()=>g.Preview(a),"assigned and private members cannot be shared speakers");
        check(g.Page(s.B).Items.Length==1 && chat.Page(s.Private).Items.Length==2,"original private and second group intact");
        await Orders(parent,check);
    }

    static async Task Orders(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"group-orders"));
        Store.Initialize(p);
        var wire=new Wire();
        using var engine=new ModelCallExecutor(p,wire);
        Action<string,Guid>? point=null;
        using var groups=new GroupChat(p,engine){Checkpoint=(s,id)=>point?.Invoke(s,id),Interval=TimeSpan.Zero};
        var chat=new PrivateChat(engine){Checkpoint=(s,id)=>point?.Invoke(s,id),Stream=false};
        var fixture=Seed(p,groups,engine);
        foreach(var order in new[]{"012","021","102","120","201","210","conflict"})
        {
            Say(groups,fixture.A,"谢谢 A");
            Say(groups,fixture.B,"谢谢 B");
            var a=Ask(groups,fixture.A);
            var b=Ask(groups,fixture.B);
            var gates=Enumerable.Range(0,3).Select(_=>new ManualResetEventSlim()).ToArray();
            var ready=new CountdownEvent(3);
            point=(stage,id)=>{
                if(stage!="finished")return;
                int index=id==a.OperationId?0:id==b.OperationId?1:2;
                ready.Signal();
                gates[index].Wait(Limit);
            };
            var requests=wire.Requests.Count;
            groups.Respond(a);
            groups.Respond(b);
            var turn=chat.Send(ChatChecks.Say(chat,fixture.Private,"谢谢 P")).TurnId!.Value;
            if(!ready.Wait(Limit))throw new TimeoutException("three settled results");
            var conflict=order=="conflict";
            if(conflict)
                Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={fixture.First}"));
            foreach(var name in conflict?"021":order)
            {
                int index=name-'0';
                gates[index].Set();
                if(index==2)await ChatChecks.Wait(engine,turn);
                else await groups.Completion(index==0?a.OperationId:b.OperationId).WaitAsync(Limit);
            }
            using var db=new Store(p.Database);
            check(wire.Requests.Count==requests+3 && db.ModelCalls.Count()==requests+3 &&
                db.Charges(false).Count(q=>q.State=="settled")==requests+3 && !db.Charges(true).Any() &&
                db.GroupDeliveries.Count()==(requests/3+(conflict?0:1))*2 &&
                (conflict?db.ChatTurns.Find(turn)!.State=="stale":db.ChatTurns.Find(turn)!.State=="applied") &&
                new[]{fixture.A,fixture.B}.All(id=>conflict
                    ?groups.Page(id).Room.Detail!.Round is {State:"stale",Delivered:0}
                    :groups.Page(id).Room.Detail!.Round is {State:"done",Delivered:1}),
                conflict?"takeover blocks all three old results, preserves three settlements":"three independent returns "+order);
            foreach(var gate in gates)gate.Dispose();
            ready.Dispose();
        }
    }

    public static async Task Child(Profile p,string checkpoint)
    {
        static void Pause()
        {
            Console.WriteLine("checkpoint");
            Thread.Sleep(Timeout.Infinite);
        }
        var wire=new Wire{Output=Three,Transport=()=>{
            File.AppendAllText(Path.Combine(p.Root,"group-wire"),"1");
            if(checkpoint=="wire")Pause();
        }};
        using var engine=new ModelCallExecutor(p,wire);
        using var group=new GroupChat(p,engine){Interval=TimeSpan.Zero,Checkpoint=(step,_)=>{
            if(checkpoint==step)Pause();
        }};
        var s=Seed(p,group,engine);
        Say(group,s.A,"中断前用户原文");
        var cmd=Ask(group,s.A);
        group.Respond(cmd);
        await group.Completion(cmd.OperationId);
        throw new Exception("missing group checkpoint");
    }

    public static async Task Crash(Profile root,Action<bool,string> check)
    {
        foreach(var stage in new[]{"reserved","sent","wire","received","committed-1","committed-3"})
        {
            var p=new Profile(Path.Combine(root.Root,"group-crash-"+stage));
            await CrashChecks.LaunchChild(p.Root,"group-"+stage);
            var n=stage=="committed-3"?3:stage=="committed-1"?1:0;
            var paid=stage is "reserved"?"released":stage is "sent" or "wire"?"pending":"settled";
            for(int run=1;run<=2;run++)
            {
                await CrashChecks.LaunchChild(p.Root,"recover");
                using var db=new Store(p.Database);
                var round=db.GroupRounds.Single();
                var task=db.ModelCalls.Single();
                var charge=db.Charges(false).Single();
                var path=Path.Combine(p.Root,"group-wire");
                check((File.Exists(path)?File.ReadAllText(path):"")==(stage is "reserved" or "sent"?"":"1") &&
                    task.Id==round.TaskId && task.Stage=="finished" && task.Sent.HasValue==(stage!="reserved") &&
                    charge.State==paid && charge.Id==task.ChargeId && charge.Amount.HasValue==(paid=="settled") &&
                    db.GroupPosts.Count()==n+1 && db.GroupVersions.Count()==n+1 && db.GroupDeliveries.Count()==n &&
                    db.GroupVersions.Any(x=>x.Text=="中断前用户原文") && round.State==(n==3?"done":"interrupted") &&
                    db.ConversationScopes.Find(round.ConversationId)!.LastSequence==n+1,
                    $"group recovery {stage} restart {run} deliveries={n} charge={paid}");
            }
        }
    }
}
