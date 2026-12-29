using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Text.Json;

static class GroupChecks
{
    static Guid Key()=>Guid.NewGuid();
    public static async Task Run(Profile root,Action<bool,string> check)
    {
        void Reject(Action action,string name)
        {
            try { action(); throw new Exception("accepted "+name); }
            catch(CatalogError){check(true,name);}
            catch(SqliteException ex) when(ex.SqliteErrorCode==19){check(true,name);}
        }
        var p=new Profile(Path.Combine(root.Root,"groups"));
        Store.Initialize(p);
        using var engine=new ModelCallExecutor(p,new MockCompletions());
        var chat=new PrivateChat(engine);
        var first=ChatChecks.Create(p,chat);
        var people=new People(p);
        var roster=people.Read();
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var actor=roster.Instances.Single(i=>i.CardRevisionId!=null);
        var other=chat.Open(new(Key(),roster.Revision,card.Id,"药商",WorldId:card.WorldId,
            BranchId:actor.BranchId,Independent:true));
        var fixture=Writes.Run(p,db=>ChatRaces.Group(db,db.ChatThreads.Find(first)!,db.ChatThreads.Find(other)!.ActorId));
        void PrivateBoundary(Guid id,string type)
        {
            var send=new ChatSend(Key(),id,Key(),0,"隔离");
            Reject(()=>chat.Page(id),type+" private page");
            Reject(()=>chat.Send(send),type+" private send");
            Reject(()=>chat.Send(send with {Mode="online",Preview=Key()}),type+" online");
            Reject(()=>chat.Preview(new(new(id),"隔离",0)),type+" preview");
            Reject(()=>chat.Revoke(id),type+" grant");
            Reject(()=>chat.Revise(new(Key(),id,new(Key(),1,0,0))),type+" rewrite");
            Reject(()=>chat.Edit(new(Key(),id,0,"",0)),type+" draft");
            Reject(()=>chat.Withdraw(send with {Mode="online",Preview=Key()}),type+" withdraw");
        }
        PrivateBoundary(fixture,"fixture");
        await ChatChecks.Wait(engine,chat.Send(ChatChecks.Say(chat,first,"PRIVATEONLY")).TurnId!.Value);
        chat.Edit(new(Key(),first,1,"PRIVATEINPUT",4));
        chat.Position(new(first,1,false));
        people.Apply(new(Key(),people.Read().Revision,"instance",Id:actor.Id,BranchId:actor.BranchId,Text:"NOTESONLY"));
        var original=chat.Page(first);
        string Counts()
        {
            using var db=new Store(p.Database);
            return JsonSerializer.Serialize(new {calls=db.ModelCalls.Count(),turns=db.ChatTurns.Count(),
                permits=db.ChatPermits.Count(),demo=db.Charges(false).Count(),online=db.Charges(true).Count()});
        }
        var counts=Counts();
        var groups=new GroupChat(p);
        var plan=groups.Plan(actor.WorldId,actor.BranchId);
        check(plan.Candidates.Length==2 && plan.Candidates.All(c=>c.Kind=="existing") &&
            plan.Candidates.Select(c=>c.Source).Distinct().Count()==2,"same name, same card, distinct fixed instances");
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,"同名","传音玉佩","MOTIVEONLY",true);
        static OpenGroup Open(GroupPlan plan)=>new(Key(),Key(),plan.WorldId,plan.BranchId,plan.Stamp,
            "听雨阁","明日行程","只传文字",plan.Cover,Pick(plan.Me) with {Label="掌柜"},plan.Candidates.Select(Pick).ToArray());
        var open=Open(plan);
        Reject(()=>groups.Open(open with {Me=open.Me with {Source=actor.Id}}),"actor cannot impersonate user");
        Reject(()=>groups.Open(open with {Members=[open.Members[0],open.Members[0]]}),"duplicate membership");
        Reject(()=>groups.Open(open with {BranchId=null}),"cannot infer existing life branch");
        Reject(()=>groups.Open(open with {WorldId=Key()}),"wrong world");
        Reject(()=>groups.Open(open with {Cover=Key()}),"foreign cover");
        Reject(()=>groups.Open(open with {Stamp="old"}),"stale preview");
        check(groups.List().Length==0 && groups.OpenStatus(open).State=="unknown","no residual rejected group");
        var ids=await Task.WhenAll(Enumerable.Range(0,4).Select(i=>Task.Run(()=>groups.Open(
            i%2==0?open:open with {OperationId=Key()}))));
        var a=groups.OpenStatus(open).Id!.Value;
        check(ids.All(id=>id==a) && groups.List().Length==1 && groups.Open(open)==a,"parallel operations and lost open response");
        Reject(()=>groups.Open(open with {Label="another"}),"receipt cannot change");
        Reject(()=>groups.Open(open with {OperationId=Key(),Label="another"}),"intent cannot change");
        var b=groups.Open(open with {OperationId=Key(),Intent=Key(),Label="乙群"});
        check(b!=a && groups.List().Length==2 && chat.List().Length==2,"explicit second group independent from private list");
        PrivateBoundary(a,"real group");
        Reject(()=>groups.Page(first),"group rejects private");
        Reject(()=>groups.Page(fixture),"group rejects legacy fixture");
        Reject(()=>groups.ProfileFor(a,Key()),"profile requires membership");
        var combined=groups.Conversations();
        check(combined.Last==first && combined.Items.Length==2 && combined.Groups.Length==2 &&
            groups.Sources().Single().Branches.Single().Id==actor.BranchId,"combined directory and source projection");
        var member=groups.Page(a).Room.Detail!.Members.Single(m=>m.Id==actor.Id);
        check(member.PrivateId==first && groups.ProfileFor(a,actor.Id).Length==0 &&
            groups.Page(b).Room.Detail!.Members.Contains(member),"two groups one private, same instance, secret omitted");
        GroupSend Say(Guid id,string text)
        {
            var page=groups.Page(id);
            return new(Key(),id,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp);
        }
        var send=Say(a,"AONLY  明天还在山门见吗？\n第二行 ");
        Reject(()=>groups.Send(send with {Text="  \n "}),"blank");
        Reject(()=>groups.Send(send with {ConversationId=b}),"foreign group stamp");
        Reject(()=>groups.Send(send with {ConversationId=first}),"private target");
        Reject(()=>groups.Send(send with {Mode="online"}),"no online mode");
        void Sql(string sql)=>Writes.Run(p,db=>db.Database.ExecuteSqlRaw(sql));
        Sql("CREATE TRIGGER FailVersion BEFORE INSERT ON GroupVersions BEGIN SELECT RAISE(ABORT,'test'); END");
        try { groups.Send(send);throw new Exception("expected rollback"); }
        catch(DbUpdateException error) when(error.InnerException is SqliteException {SqliteErrorCode:19}) {}
        Sql("DROP TRIGGER FailVersion");
        check(groups.Page(a).Room.Last==0 && groups.Status(send).State=="unknown","interruption before first version rolls back sequence and receipt");
        var writes=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>groups.Send(send))));
        check(writes.All(id=>id==send.MessageId) && new GroupChat(p).Status(send).Id==send.MessageId &&
            groups.Page(a).Items.Single() is {Mine:true,Sequence:1,Version:1,Label:"掌柜"} line && line.Text==send.Text,
            "one atomic post and original text after parallel clicks and lost reply");
        Reject(()=>groups.Send(send with {Text="changed"}),"different content same operation");
        Reject(()=>groups.Send(send with {OperationId=Key(),MessageId=Key()}),"stale second operation");
        groups.Edit(new(Key(),a,1,"DRAFTONLY",5,"group"));
        groups.Position(new(a,1,false));
        var visible=JsonSerializer.Serialize(new {page=groups.Page(b),summary=groups.List().Single(r=>r.Id==b),
            profile=groups.ProfileFor(b,actor.Id)});
        check(!new[]{"PRIVATEONLY","PRIVATEINPUT","NOTESONLY","MOTIVEONLY","AONLY","DRAFTONLY","隐秘身份","魔教圣女"}.Any(visible.Contains),
            "no private text, source names, notes, motives, A posts or drafts in B");
        for(int i=0;i<5;i++)groups.Send(Say(b,"乙"+i));
        check(groups.Page(b,size:2) is {More:true,Items:[{Sequence:4},{Sequence:5}]} &&
            groups.Page(b,before:4,size:2).Items[0].Sequence==2 && groups.Page(b,after:2,size:2).Items[1].Sequence==4,
            "seek pagination in both directions");
        Store.Initialize(p);
        check(new GroupChat(p).Page(a) is {Items.Length:1,Input:{Text:"DRAFTONLY",Anchor:1,AlignEnd:false}} &&
            chat.Page(first).Input==original.Input && chat.Page(first).Items.SequenceEqual(original.Items),"restart preserves private and group drafts and anchors");
        using(var db=new Store(p.Database))
        {
            check(db.Database.GetAppliedMigrations().Count()==21 && db.GroupPosts.Count()==6 && db.GroupVersions.Count()==6 &&
                db.GroupInputs.Count()==2 && db.GroupSeats.Count()==6,"schema 21 and exact group row counts");
            Reject(()=>db.Database.ExecuteSqlInterpolated($"UPDATE ConversationMembers SET Nickname='x' WHERE ConversationId={a}"),"member set frozen");
            Reject(()=>db.Database.ExecuteSqlInterpolated($"UPDATE ConversationScopes SET LastSequence=99 WHERE Id={a}"),"no cursor jump");
            Reject(()=>db.Database.ExecuteSqlInterpolated($"UPDATE GroupPosts SET SenderId={actor.Id} WHERE ConversationId={a}"),"no speaker rewrite");
        }
        var handedOff=Say(b,"无控制权");
        Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={actor.Id}"));
        Reject(()=>groups.Send(handedOff),"control change blocks old group stamp");
        check(groups.Page(b).Items.Length==5 && groups.List().Length==2,"actor takeover preserves user history");
        Reject(()=>Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='agent' WHERE Id={plan.Me.Source}")),"cannot forge local user control");
        Writes.Run(p,db=>{Workspace.Write(db,"chat.last",fixture.ToString());return true;});
        check(groups.Conversations().Last==null && !groups.List().Any(x=>x.Id==fixture),"unauthorized summary and last hidden");
        Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='agent' WHERE Id={actor.Id}"));
        var old=Say(b,"old");
        people.Apply(new(Key(),people.Read().Revision,"identity",Id:plan.Me.Source,BranchId:actor.BranchId,
            EnvironmentId:actor.EnvironmentId,Mode:"local",Name:"新身份"));
        Reject(()=>groups.Send(old),"changed identity");
        Reject(()=>groups.Open(Open(plan)),"expired creation snapshot after identity change");
        var worlds=new Worlds(p);
        var world=worlds.List().Single();
        var pending=Say(b,"archived");
        worlds.Apply(new(Key(),"archive",world.Id,world.Revision));
        Reject(()=>groups.Send(pending),"archive blocks send");
        Reject(()=>groups.Open(Open(plan)),"archive blocks creation");
        check(Counts()==counts,"group delta calls, tasks, permits, online and simulated charges all zero");
        var fresh=worlds.Apply(new(Key(),"create",Name:"九州仙途")).WorldId;
        var space=worlds.Apply(new(Key(),"create",Name:"异界",IsSpace:true)).WorldId;
        Reject(()=>groups.Plan(space,null),"no cross-world space");
        var creation=worlds.Apply(new(Key(),"branch",fresh,worlds.List().Single(w=>w.Id==fresh).Revision,"手稿",Purpose:"creation"));
        Reject(()=>groups.Plan(fresh,creation.BranchId),"no writing branch");
        people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"剑客"));
        var proposal=Open(groups.Plan(fresh,null));
        var before=people.Read();
        Reject(()=>groups.Open(proposal with {Members=[proposal.Members[0],Pick(plan.Candidates[1])]}),"late invalid member rolls back created objects");
        check(before.Revision==people.Read().Revision && before.Cards.Length==people.Read().Cards.Length &&
            before.Instances.Length==people.Read().Instances.Length && worlds.List().Single(w=>w.Id==fresh).Branches.Length==1,
            "cancel and failed first life leave no orphan worlds, identities or seats");
        var created=groups.Open(proposal);
        check(groups.Open(proposal)==created && groups.Page(created).Room.Detail!.Members.Length==3 &&
            people.Read().Instances.Count(i=>i.WorldId==fresh)==3,"first life branch, user and two actors committed once");
        Backup.Verify(Backup.Create(p));
        check(true,"verified full group backup, integrity and foreign keys");
    }
}
