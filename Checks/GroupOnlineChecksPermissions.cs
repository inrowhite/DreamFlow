using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using static ChatContextChecks;

static partial class GroupOnlineChecks
{
    static async Task Permissions(Profile parent,Action<bool,string> check,List<object> trace)
    {
        using var s=new Scene(parent,"permissions",check,secondModel:true);
        var g=s.Groups;
        var a=s.A;
        var agents=new Agents(s.Profile);
        var actor=agents.Read().Items.Single(i=>i.Id=="actor");
        var choice=new ChatChoice(s.Private);
        void Model(string level,Target? target)=>s.Chat.SetModel(new(choice,s.Chat.Options(choice).Snapshot,level,target));
        void Edit(string mode,Target? target=null)=>g.Change(g.Options(a).Form with {
            OperationId=Key(),Model=mode,DefaultTarget=target});
        void Resolve(Target goal,string label)
        {
            var route=g.Options(a).Routes;
            check(route.Effective==goal && route.Problem==null && route.Source.Contains(label) &&
                g.Page(a).Room.Detail!.Routes.Effective==goal,"effective group target "+label);
        }
        agents.Edit(new(agents.Read().Revision,"global",actor with {DefaultTarget=s.Other}));
        Resolve(s.Other,"全局");
        agents.Edit(new(agents.Read().Revision,"save",actor with {DefaultTarget=s.Primary}));
        Resolve(s.Primary,"演员");
        Model("世界职责",s.Other);
        Resolve(s.Other,"世界");
        Edit("online",s.Primary);
        Resolve(s.Primary,"会话");
        s.Say(a,"LOCAL-INPUT-HIDDEN");
        var once=g.PreviewRequest(new(a,s.Other));
        check(once.Source.Contains("本次") && once.Quote.Request.Provider==s.Other.Provider,
            "per-request override before group default");
        s.Refuse(()=>g.PreviewRequest(new(a,new Target(Key(),"missing"))),"deleted explicit target never falls back");
        s.Refuse(()=>g.PreviewRequest(new(a,s.Other with {Model="missing"})),"missing explicit model never falls back");
        Edit("off");
        s.Refuse(()=>s.Ask(a),"off blocks explicit online response");
        s.Refuse(()=>g.PreviewRequest(new(a,Agents.Demo)),"off blocks local actor");
        s.Refuse(()=>g.Respond(Command(once)),"mode change invalidates existing preview");
        Edit("demo");
        var local=g.Preview(a);
        var sim=new GroupRespond(Key(),a,local.InputId,local.Proof,local.ConfirmCost);
        g.Respond(sim);
        await g.Completion(sim.OperationId).WaitAsync(Limit);
        check(s.Wire.Count==0 && s.Read(db=>db.Charges(false).Count()==1 && !db.Charges(true).Any()),
            "local mode no external request");
        Edit("online",s.Primary);
        s.People.Apply(new(Key(),s.People.Read().Revision,"instance",Id:s.First,BranchId:s.Branch,Text:"NOTES-HIDDEN"));
        s.Say(s.B,"OTHER-HIDDEN");
        await ChatChecks.Wait(s.Demo,s.Chat.Send(ChatChecks.Say(s.Chat,s.Private,"PRIVATE-HIDDEN")).TurnId!.Value);
        s.Say(a,"VISIBLE-NOW");
        g.Edit(new(Key(),a,g.Page(a).Input.Revision,"DRAFT-HIDDEN",5,"group"));
        s.Tell(s.User,"DISCLOSED-PART");
        var partly=s.Ask(a,true);
        check(!Json(partly).Contains("DISCLOSED") && !Json(partly).Contains("HIDDEN") && partly.Sequences.Length==0,
            "A23 missing one listener excludes partial disclosure, local posts and drafts");
        s.Tell(s.Second,"DISCLOSED");
        var current=s.Ask(a,true);
        check(Json(current).Contains("DISCLOSED") && !Json(current).Contains("DISCLOSED-PART") &&
            Json(current).Contains("EAST-PUBLIC"),"A23 intersect each listener's exact excerpt");
        s.Tell(s.User,"");
        s.Tell(s.User,"DISCLOSED-PART");
        s.Refuse(()=>g.Respond(Command(current)),"revoke then grant does not revive proof");
        var west=g.PreviewRequest(new(a,s.Other,History:true));
        check(!Json(west).Contains("EAST-PUBLIC") && !Json(west).Contains("DISCLOSED"),"different service no grants");
        Model("人物实例",s.Other);
        var shared=s.Ask(a);
        check(shared.Actors.SequenceEqual([s.Second]) && shared.Excluded.Length>0 && shared.Audience==3,
            "dedicated actor still listens but cannot be impersonated");
        s.Wire.Response=_=>Json(new[]{new GroupLine(1,s.First,"越权")});
        await s.Execute(shared,"A23 wrong dedicated speaker",inspect:p=>check(
            Json(p.Body).Contains("VISIBLE-NOW") && Json(p.Body).Contains("DISCLOSED") &&
            !Json(p.Body).Contains("DISCLOSED-PART") && Json(p.Body).Contains("EAST-PUBLIC"),
            "actual approved target sees only common granted excerpt"));
        check(s.Last(a) is {State:"invalid",Delivered:0},"whole illegal batch rejected");
        Model("人物实例",null);
        s.Wire.Response=p=>Batch(p,2,"PUBLIC-ANSWER");
        s.Say(a,"PUBLIC-QUESTION");
        await s.Execute(s.Ask(a),"A23 participants restored");
        s.Say(a,"NEW-QUESTION");
        var history=s.Ask(a,true);
        check(history.Sequences.Length==3 && Json(history).Contains("PUBLIC-QUESTION") &&
            Json(history).Contains("PUBLIC-ANSWER") && !Json(history).Contains("VISIBLE-NOW"),
            "opt in only current-scope approved history");
        var same=g.PreviewRequest(new(a,History:true));
        check(same.Source!=history.Source && same.Sequences.SequenceEqual(history.Sequences) &&
            JsonElement.DeepEquals(same.Payload,history.Payload),"explicit and inherited identical receiver share one scope");
        var alternate=g.PreviewRequest(new(a,s.Primary with {Model="second"},History:true));
        check(alternate.Sequences.Length==0 && !Json(alternate).Contains("PUBLIC-ANSWER"),
            "different model at same service does not inherit history");
        var minimal=s.Ask(a);
        check(minimal.Sequences.Length==0 && !Json(minimal).Contains("PUBLIC-ANSWER"),"history off by default");
        var other=g.PreviewRequest(new(a,s.Other,History:true));
        check(other.Sequences.Length==0 && !Json(other).Contains("PUBLIC-ANSWER"),"history bound to one receiver");
        Model("人物实例",s.Primary);
        var restricted=s.Ask(a,true);
        check(restricted.Sequences.Length==0 && !Json(restricted).Contains("PUBLIC-ANSWER") &&
            !restricted.Actors.Contains(s.First),"dedicated override on same model changes scope");
        Model("人物实例",null);
        var restored=s.Ask(a,true);
        check(restored.Sequences.Length==0 && !Json(restored).Contains("PUBLIC-ANSWER") &&
            restored.Actors.Contains(s.First),"clearing override never restores old scope");
        g.Revoke(a);
        s.Refuse(()=>g.Respond(Command(restored)),"revocation invalidates preview even for same visible text");
        var empty=s.Ask(a,true);
        check(empty.Sequences.Length==0 && !Json(empty).Contains("PUBLIC-ANSWER"),"A23 revocation clears prior scope");
        await s.Execute(empty,"A23 new scope after revocation");
        s.Say(a,"BEFORE-JOIN");
        var before=s.Ask(a,true);
        var third=s.People.Apply(new(Key(),s.People.Read().Revision,"prototype",Name:"白夜",Text:"UNCLASSIFIED-HIDDEN"));
        GroupChange Form()=>g.Options(a).Form with {OperationId=Key()};
        void Add(Guid source)=>g.Change(Form() with {Members=[..Form().Members,new(source,"白夜","纸鹤","MOTIVE-HIDDEN",false,true)]});
        Add(third);
        var member=g.Page(a).Room.Detail!.Members.Single(m=>m.Label=="白夜").Id;
        s.Refuse(()=>g.Respond(Command(before)),"member change invalidates approved message");
        s.Refuse(()=>s.Ask(a),"new listener did not see input");
        s.Say(a,"SIGNED-IN");
        var silent=s.Ask(a,true);
        check(!silent.Actors.Contains(member) && silent.Audience==4 && !Json(silent).Contains("DISCLOSED") &&
            !Json(silent).Contains("BEFORE-JOIN"),"silent listener still restricts context");
        g.Change(Form() with {Members=Form().Members.Where(x=>x.Source!=member).ToArray()});
        s.Say(a,"ABSENT-HIDDEN");
        Add(member);
        s.Say(a,"RETURNED");
        var returned=s.Ask(a,true);
        check(g.Readable(a,member).Single().Text=="RETURNED" && returned.Sequences.Length==0 &&
            !Json(returned).Contains("SIGNED-IN"),"rejoined listener has a new read interval");
        await s.Execute(returned,"A23 rejoin after private absence");
        var visible=Json(new {read=g.Readable(a,member),summary=g.List().Single(x=>x.Id==a),profile=g.ProfileFor(a,member)});
        check(!visible.Contains("HIDDEN") && !visible.Contains("SIGNED-IN") && !visible.Contains("OTHER-"),
            "member projection, unread summary and card contain no private context");
        s.Save(trace,"ordinary permissions");
    }

    static async Task Concurrent(Profile parent,Action<bool,string> check,List<object> trace)
    {
        using var s=new Scene(parent,"concurrent",check);
        var g=s.Groups;
        var chat=s.Chat;
        var choice=new ChatChoice(s.Private,s.Primary);
        Allow(chat,choice,false);
        s.Wire.Response=p=>Json(p).Contains("PRIVATE-ONLY")?"PERSONAL-REPLY":
            Batch(p,1,Json(p).Contains("ROOM-A")?"ANSWER-A":"ANSWER-B");
        foreach(var order in new[]{"012","021","102","120","201","210","takeover"})
        {
            s.Say(s.A,"ROOM-A");
            s.Say(s.B,"ROOM-B");
            var av=s.Ask(s.A);
            var bv=s.Ask(s.B);
            var a=Command(av);
            var b=Command(bv);
            var priv=OnlineChatChecks.Draft(chat,choice,"PRIVATE-ONLY",false);
            using var ready=new CountdownEvent(3);
            var gates=Enumerable.Range(0,3).Select(_=>new ManualResetEventSlim()).ToArray();
            var timedOut=0;
            s.Gate=(stage,id)=>{
                if(stage!="finished")return;
                int index=id==a.OperationId?0:id==b.OperationId?1:2;
                ready.Signal();
                if(!gates[index].Wait(Limit))Interlocked.Exchange(ref timedOut,1);
            };
            var start=s.Wire.Count;
            var conflict=order=="takeover";
            g.Respond(a);
            g.Respond(b);
            var turn=chat.Send(priv.Send).TurnId!.Value;
            try
            {
                if(!ready.Wait(Limit))throw new TimeoutException("three online settlements before delivery");
                if(conflict)
                    Writes.Run(s.Profile,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={s.First}"));
                foreach(var step in conflict?"210":order)
                {
                    int index=step-'0';
                    gates[index].Set();
                    if(index==2)await ChatChecks.Wait(s.Live,turn);
                    else await g.Completion(index==0?a.OperationId:b.OperationId).WaitAsync(Limit);
                }
            }
            finally
            {
                foreach(var gate in gates)gate.Set();
                s.Gate=null;
            }
            foreach(var gate in gates)gate.Dispose();
            var packets=s.Wire.Requests.Skip(start).ToArray();
            check(timedOut==0 && packets.Length==3 &&
                new[]{av.Payload,bv.Payload,priv.View.Payload}.All(v=>packets.Count(p=>JsonElement.DeepEquals(p.Body,v))==1) &&
                packets.All(p=>new[]{"ROOM-A","ROOM-B","PRIVATE-ONLY"}.Count(Json(p.Body).Contains)==1 && !Json(p.Body).Contains("HIDDEN")),
                "A29 exactly three independent previews and HTTP requests "+order);
            Packet Match(JsonElement body)=>packets.Single(p=>JsonElement.DeepEquals(p.Body,body));
            s.Record(a.OperationId,order+" A",Match(av.Payload),av.Payload,av.Address,av.Source,av.Quote,av.Sequences,av.Actors);
            s.Record(b.OperationId,order+" B",Match(bv.Payload),bv.Payload,bv.Address,bv.Source,bv.Quote,bv.Sequences,bv.Actors);
            var pv=priv.View;
            s.Record(turn,order+" private",Match(pv.Payload),pv.Payload,pv.Address,pv.Source,pv.Quote,pv.Sequences);
            check(s.Read(db=>db.ModelCalls.Count()==start+3 && db.Charges(true).Count(q=>q.State=="settled")==start+3 &&
                db.ChatTurns.Find(turn)!.State==(conflict?"stale":"applied") &&
                db.GroupDeliveries.Count()==(start/3+(conflict?0:1))*2) &&
                new[]{s.A,s.B}.All(id=>conflict?s.Last(id) is {State:"stale",Delivered:0}:
                    s.Last(id) is {State:"done",Delivered:1} && g.Page(id).Items.Last().Text==(id==s.A?"ANSWER-A1":"ANSWER-B1")),
                "A29 no duplicate posts, takeover invalidates all, charges survive "+order);
        }
        s.Save(trace,"six delivery orders and takeover");
    }
}
