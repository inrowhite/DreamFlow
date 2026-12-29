using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;

static class ChatRaces
{
    static Guid Key()=>Guid.NewGuid();
    sealed class Gate
    {
        internal readonly TaskCompletionSource Arrived=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ManualResetEventSlim Resume=new();
        public Task Ready=>Arrived.Task.WaitAsync(TimeSpan.FromSeconds(12));
        public void Pause()
        {
            Arrived.TrySetResult();
            if(!Resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
        }
    }

    // 群成员、日程和获知仅为测试夹具。消息、任务、版本与事务全部走正式路径。
    internal static Guid Group(Store db,ChatThread pair,Guid third)
    {
        var id=Key();
        db.ConversationScopes.Add(new(id,pair.BranchId,0));
        foreach(var who in new[]{pair.UserId,pair.ActorId,third})
            db.ConversationMembers.Add(new(Key(),id,pair.BranchId,who,null));
        db.SaveChanges();
        db.ChatThreads.Add(pair with {Id=id,Kind="group"});
        db.ChatInputs.Add(new(id,pair.UserId,0,"",0,0,true));
        return id;
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"tp01"));
        Store.Initialize(p);
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        var gates=new ConcurrentDictionary<Guid,Gate>();
        int slot=0;
        var chat=new PrivateChat(engine){
            Fixtures=true,
            Checkpoint=(stage,id)=>{
                if(stage=="before-chat" && gates.TryGetValue(id,out var gate)) gate.Pause();
            },
            CheckEffects=(db,t)=>slot==0 || db.Settings.Find("fixture-slot-"+slot)==null,
            WriteEffects=(db,t)=>{
                if(slot==0)return;
                db.Settings.Add(new("fixture-slot-"+slot,t.Id.ToString()));
                db.Database.ExecuteSqlRaw("INSERT OR IGNORE INTO Settings(Id,Value) VALUES ('fixture-known-A','event-1')");
            }
        };
        var first=ChatChecks.Create(p,chat);
        var people=new People(p);
        var roster=people.Read();
        var actor=roster.Instances.Single(i=>i.CardRevisionId!=null);
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var other=chat.Open(new(Key(),roster.Revision,card.Id,"药商",WorldId:card.WorldId,
            BranchId:actor.BranchId,Independent:true));
        var worlds=new Worlds(p);
        var world=worlds.List().Single();
        var clone=worlds.Apply(new(Key(),"clone",world.Id,world.Revision,"独立人生",BranchId:actor.BranchId,
            PeopleRevision:world.PeopleRevision)).BranchId!.Value;
        var copy=people.Read().Instances.Single(i=>i.SourceInstanceId==actor.Id);
        var parallel=chat.Open(new(Key(),people.Read().Revision,card.Id,"药商",WorldId:card.WorldId,
            BranchId:clone,InstanceId:copy.Id));
        var rooms=Writes.Run(p,db=>{
            var pair=db.ChatThreads.Find(first)!;
            var third=db.ChatThreads.Find(other)!.ActorId;
            return new[]{first,Group(db,pair,third),Group(db,pair,third)};
        });
        check(chat.List().Length==3,"TP01 simulation groups excluded from private list");
        Guid Start(Guid room,string text)=>chat.Send(ChatChecks.Say(chat,room,text)).TurnId!.Value;
        ChatTurn Read(Guid id) {using var db=new Store(p.Database);return db.ChatTurns.Find(id)!;}
        async Task Complete(string key,Guid id)
        {
            wire[key].Resume.TrySetResult();
            await ChatChecks.Wait(engine,id);
        }
        async Task<Gate> Hold(string key,Guid id)
        {
            await wire[key].Ready;
            var gate=gates[id]=new();
            wire[key].Resume.TrySetResult();
            await gate.Ready;
            return gate;
        }
        foreach(var order in new[]{"012","021","102","120","201","210"})
        {
            slot++;
            var keys=rooms.Select((r,i)=>order+"-"+i).ToArray();
            var turns=rooms.Select((r,i)=>Start(r,keys[i])).ToArray();
            await Task.WhenAll(wire[keys[0]].Ready,wire[keys[1]].Ready);
            check(!wire[keys[2]].Started.Task.IsCompleted,"TP01 third request queued "+order);
            var hold=new Gate[3];
            for(int i=0;i<3;i++) hold[i]=await Hold(keys[i],turns[i]);
            foreach(var c in order)
            {
                int i=c-'0';
                hold[i].Resume.Set();
                await ChatChecks.Wait(engine,turns[i]);
            }
            using var db=new Store(p.Database);
            var winner=turns[order[0]-'0'];
            var calls=db.ModelCalls.Where(m=>turns.Contains(m.OperationId)).ToArray();
            check(db.Settings.Find("fixture-slot-"+slot)?.Value==winner.ToString() &&
                Read(winner).State=="applied" && turns.Count(t=>Read(t).State=="stale")==2 &&
                calls.Count(c=>c.ResultState=="applied")==1 && calls.Length==3 &&
                calls.All(c=>db.Charges(false).Find(c.ChargeId)!.State=="settled") &&
                db.ChatMessages.Count(m=>m.ResultId!=null)==slot,"TP01 unique schedule and one reply, all receipts billed "+order);
            chat.Finish(winner);
            check(db.Settings.Count(s=>s.Id=="fixture-known-A")==1 && chat.Page(Read(winner).ConversationId).Room.Last==
                Read(winner).Sequence+1,"TP01 repeated event and result idempotent "+order);
        }
        var conflict=Start(first,"conflict");
        await Complete("conflict",conflict);
        check(Read(conflict).State=="stale","TP01 already occupied slot rejected even on fresh baseline");
        slot=0;
        var occupied=Start(first,"occupy-a");
        var occupiedB=Start(other,"occupy-b");
        await Task.WhenAll(wire["occupy-a"].Ready,wire["occupy-b"].Ready);
        var queued=Start(parallel,"queue-stop");
        chat.Stop(new(parallel,queued));
        await ChatChecks.Wait(engine,queued);
        check(wire["queue-stop"].Count==0 && engine.Store.Read(Read(queued).TaskId!.Value).Charge.State=="released",
            "TP01 queued stop releases reservation without dispatch");
        await Complete("occupy-b",occupiedB);
        await Complete("occupy-a",occupied);
        check(Read(occupied).State=="applied" && Read(occupiedB).State=="applied","TP01 distinct peers share user, no cross cancellation");
        var changed=Start(first,"new-event");
        await wire["new-event"].Ready;
        Writes.Run(p,db=>{PrivateChat.Advance(db,actor.Id);return true;});
        await Complete("new-event",changed);
        check(Read(changed).State=="stale","TP01 event during stream invalidates only dependent task");
        var branchChange=Start(first,"generation");
        await wire["generation"].Ready;
        Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Branches SET Generation=Generation+1 WHERE Id={actor.BranchId}"));
        await Complete("generation",branchChange);
        check(Read(branchChange).State=="stale","TP01 branch generation gates delayed reply");
        var relation=Start(first,"relation");
        await wire["relation"].Ready;
        people.Apply(new(Key(),people.Read().Revision,"relation",Id:actor.Id,BranchId:actor.BranchId,Mode:"fact",
            OtherId:roster.Instances.Single(i=>i.CardRevisionId==null).Id,Text:"旧识"));
        await Complete("relation",relation);
        check(Read(relation).State=="stale","TP01 changed relationship invalidates waiting turn");
        var ctrl=Start(first,"control");
        await wire["control"].Ready;
        foreach(string control in new[]{"user","agent"})
            Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control={control} WHERE Id={actor.Id}"));
        await Complete("control",ctrl);
        check(Read(ctrl).State=="stale","TP01 control handed back cannot revive old result");

        people.Apply(new(Key(),people.Read().Revision,"edit",Id:card.Id,Name:"作者管理姓名",
            Archive:new("normal",[new(null,"basic","隐藏的真实身份","private")],true)));
        var privateRev=people.Read().Revisions.First(r=>r.CardId==card.Id);
        people.Apply(new(Key(),people.Read().Revision,"apply",Id:card.Id,OtherId:privateRev.Id,Selected:[actor.Id]));
        var secret=people.Read().Fragments.Single(f=>f.RevisionId==privateRev.Id);
        void Disclose(string text)=>people.Apply(new(Key(),people.Read().Revision,"disclose",Id:actor.Id,
            BranchId:actor.BranchId,FragmentId:secret.Id,OtherId:roster.Instances.Single(i=>i.CardRevisionId==null).Id,
            Text:text,Mode:"confirm"));
        Disclose(secret.Text);
        var late=Start(first,"late-secret");
        await wire["late-secret"].Ready;
        check(chat.Page(first).Progress?.Text=="late-secret-","TP01 authorized streaming partial visible");
        Disclose("");
        check(chat.Page(first).Progress is {State:"stale",Text:""} &&
            !chat.Page(first).Progress!.Notice.Contains("群"),"TP01 revoke hides streaming even before completion");
        Disclose(secret.Text);
        check(chat.Page(first).Progress is {State:"stale",Text:""},"TP01 restored disclosure cannot revive previous stream");
        await Complete("late-secret",late);
        check(Read(late).State=="stale","TP01 revoked late reply not committed");

        var before=Start(first,"before");
        await wire["before"].Ready;
        var next=Start(first,"after");
        await Complete("after",next);
        await ChatChecks.Wait(engine,before);
        check(Read(before).State=="stale" && Read(next).State=="applied","TP01 lost first response then interruption");
        var stop=Start(first,"stop");
        var stopping=await Hold("stop",stop);
        (long seq,int messages,int replies,string state,string result) Outcome(Guid id)
        {
            using var db=new Store(p.Database);
            var t=db.ChatTurns.Find(id)!;
            var c=db.ModelCalls.Find(t.TaskId)!;
            return (db.ConversationScopes.Find(first)!.LastSequence,db.ChatMessages.Count(m=>m.ConversationId==first),
                db.ChatMessages.Count(m=>m.ResultId==c.ResultId),t.State,c.ResultState);
        }
        var original=Outcome(stop);
        bool stopped=chat.Stop(new(first,stop));
        stopping.Resume.Set();
        await ChatChecks.Wait(engine,stop);
        var afterStop=Outcome(stop);
        check(stopped && original is {state:"waiting",result:"candidate",replies:0} &&
            afterStop==(original.seq,original.messages,0,"stopped","stale"),
            "TP01 stop wins without commit, observed "+afterStop);
        var commit=Start(first,"commit");
        var baseline=Outcome(commit);
        await Complete("commit",commit);
        check(!chat.Stop(new(first,commit)) && Outcome(commit)==(baseline.seq+1,baseline.messages+1,1,"applied","applied"),
            "TP01 commit wins before stop, one result and one sequence increment");
        var obsolete=Start(first,"history");
        var waiting=await Hold("history",obsolete);
        var history=chat.Page(first).Room;
        var deletion=new ChatRevision(Key(),first,new(Read(obsolete).MessageId,1,history.History,history.Last));
        chat.Revise(deletion with {Confirmation=chat.Impact(deletion).Confirmation});
        waiting.Resume.Set();
        await ChatChecks.Wait(engine,obsolete);
        check(Read(obsolete).State=="stale" && chat.Page(first).Room.History==1 &&
            !chat.Page(first).Items.Any(m=>m.Id==Read(obsolete).MessageId),"TP01 history revision rejects pending result after confirmed deletion");

        var independent=Start(parallel,"parallel");
        var sibling=Start(other,"unrelated");
        await Task.WhenAll(wire["parallel"].Ready,wire["unrelated"].Ready);
        Writes.Run(p,db=>{PrivateChat.Advance(db,actor.Id);return true;});
        await Complete("unrelated",sibling);
        await Complete("parallel",independent);
        check(Read(sibling).State=="applied" && Read(independent).State=="applied","TP01 unrelated peer and independent branch survive event");

        var irrelevant=Start(first,"cosmetic");
        await wire["cosmetic"].Ready;
        people.Apply(new(Key(),people.Read().Revision,"edit",Id:card.Id,Name:"未应用的新版"));
        people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"无关人物"));
        people.Apply(new(Key(),people.Read().Revision,"profile",Name:"我",Picture:new(null)));
        people.Apply(new(Key(),people.Read().Revision,"look",Id:actor.Id,BranchId:actor.BranchId,
            Outfit:new("春衣","",null,null,[])));
        var agents=new Agents(p);
        var book=agents.Read();
        agents.Edit(new(book.Revision,"create",book.Items.First() with {Name="其他职责"}));
        await Complete("cosmetic",irrelevant);
        check(Read(irrelevant).State=="applied","TP01 unpinned edition, look and unrelated Agent changes tolerated");
        var pinned=Start(first,"pinned");
        await wire["pinned"].Ready;
        var newest=people.Read().Revisions.First(r=>r.CardId==card.Id);
        people.Apply(new(Key(),people.Read().Revision,"apply",Id:card.Id,OtherId:newest.Id,Selected:[actor.Id]));
        await Complete("pinned",pinned);
        check(Read(pinned).State=="stale","TP01 applying a new pinned card invalidates previous turn");
        var parallelFirst=Start(first,"first-person");
        var parallelPeer=Start(other,"peer");
        var parallelCopy=Start(parallel,"copy");
        await Complete("first-person",parallelFirst);
        await Complete("peer",parallelPeer);
        await Complete("copy",parallelCopy);
        check(new[]{parallelFirst,parallelPeer,parallelCopy}.All(t=>Read(t).State=="applied"),
            "TP01 three independent lives all commit despite one shared user");
        foreach(var mode in new[]{"missing","failed","timeout"})
        {
            var id=Start(first,mode);
            await Complete(mode,id);
            var t=Read(id);
            var result=engine.Store.Read(t.TaskId!.Value);
            check(result.Charge.State=="pending" && result.Charge.Amount==null &&
                t.State==(mode=="missing"?"applied":"failed"),"TP01 unknown usage preserved "+mode);
        }
        var retryPage=chat.Page(first);
        var retry=retryPage.Progress!;
        var resend=new ChatSend(Key(),first,retry.MessageId,retryPage.Input.Revision,"",retry.Id);
        var rejected=false;
        try { chat.Send(resend with {Revision=0}); }
        catch(CatalogError) { rejected=true; }
        check(rejected && wire["timeout"].Count==1 && chat.Page(first).Progress?.Id==retry.Id,
            "TP01 stale retry revision refused before dispatch");
        var manual=chat.Send(resend);
        await ChatChecks.Wait(engine,manual.TurnId!.Value);
        check(chat.Send(resend)==manual && wire["timeout"].Count==2 &&
            chat.Page(first).Items.Count(m=>m.Id==retry.MessageId)==1,"TP01 manual retry only once, input not duplicated");
    }
}
