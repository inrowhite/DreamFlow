using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

static class RecoveryViews
{
    const string Prefix="尚未完成的回信";
    static Guid Key()=>Guid.NewGuid();

    // 执行器在请求下一帧前已刷盘并发出 streaming。父进程收到信号才结束这个专用进程。
    sealed class Interrupted(Profile p):ICompletions
    {
        public bool Armed;
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            File.AppendAllText(Path.Combine(p.Root,"calls"),"1");
            if(!Armed)
            {
                await foreach(var part in new MockCompletions().Read(request,token))yield return part;
                yield break;
            }
            yield return new(Prefix,null,false);
            Console.WriteLine("checkpoint");
            Console.Out.Flush();
            await Task.Delay(Timeout.Infinite,token);
        }
    }

    static ModelCallExecutor Offline(Profile p)=>new(p,new OnlineCompletions(p,(_,_)=>"fixture-key",new ChatContextChecks.Wire()));

    internal static async Task Child(Profile p,string kind)
    {
        Store.Initialize(p);
        var wire=new Interrupted(p);
        using var engine=new ModelCallExecutor(p,wire);
        using var online=Offline(p);
        switch(kind)
        {
            case "group":
            case "group-rewrite":
            {
                var examples=new Examples(p);
                var room=examples.Execute(new(Key(),"import",null,examples.Preview().Revision)).GroupId!.Value;
                using var g=new GroupChat(p,engine){Interval=TimeSpan.Zero};
                var page=g.Page(room);
                g.Send(new(Key(),room,Key(),page.Input.Revision,"谢谢",page.Room.Detail!.Stamp));
                async Task Respond(ChatTarget? target)
                {
                    var v=g.PreviewRequest(new(room,Agents.Demo,target));
                    var cmd=new GroupRespond(Key(),room,v.InputId,v.Proof,v.ConfirmCost);
                    g.Respond(cmd);
                    await g.Completion(cmd.OperationId);
                }
                ChatTarget? edit=null;
                if(kind=="group-rewrite")
                {
                    await Respond(null);
                    var saved=g.Page(room);
                    edit=new(saved.Items.Last().Id,1,saved.Room.History,saved.Room.Last);
                }
                wire.Armed=true;
                await Respond(edit);
                break;
            }
            case "private-rewrite":
            {
                var chat=new PrivateChat(engine);
                var room=ChatChecks.Create(p,chat);
                var first=ChatChecks.Say(chat,room,"你好");
                await ChatChecks.Wait(engine,chat.Send(first).TurnId!.Value);
                var page=chat.Page(room);
                wire.Armed=true;
                var turn=chat.Send(new(Key(),room,first.MessageId,page.Input.Revision,"",
                    Rewrite:new(page.Items.Last().Id,1,page.Room.History,page.Room.Last)));
                using var db=new Store(p.Database);
                await engine.Completion(db.ChatTurns.Find(turn.TurnId)!.TaskId!.Value);
                break;
            }
            case "character":
            {
                var people=new People(p);
                var card=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"守渡人"));
                var key=new TrialKey(card,people.Read().Revisions.Single().Id,false);
                var service=new CharacterTrials(engine,online);
                var version=service.Edit(new(key,0,"临时输入"));
                var preview=service.Preview(new(new(key,version,"临时输入"),Agents.Demo,[],false,true));
                var q=preview.Quote;
                Guid? cost=q.NeedsConfirmation?service.Approve(key,new(preview.Id,q.Estimate,q.BudgetRevision)):null;
                wire.Armed=true;
                service.Send(new(key,preview.Id,cost));
                using var db=new Store(p.Database);
                await engine.Completion(db.ModelCalls.Single().Id);
                break;
            }
            case "creation":
            {
                var studio=new CreationStudio(engine,online);
                var draft=studio.Write(CreationChecks.New());
                var preview=studio.Preview(CreationChecks.Input(draft) with {Stream=true});
                wire.Armed=true;
                await studio.Start(new(preview.Id,true,true)).Finished;
                break;
            }
        }
        throw new Exception("missing projection checkpoint "+kind);
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        foreach(var kind in new[]{"group","group-rewrite","private-rewrite","character","creation","agent"})
        {
            var p=new Profile(Path.Combine(parent.Root,kind));
            bool agent=kind=="agent";
            await CrashChecks.LaunchChild(p.Root,agent?"partial":"body-"+kind);
            using var initial=new Store(p.Database);
            var call=initial.ModelCalls.Single(c=>c.Stage=="sent");
            var charge=initial.Charges(agent).Find(call.ChargeId)!;
            var file=CallJournal.FileName(p,call.Id);
            var text=agent?"O":Prefix;
            var index=Path.Combine(p.Root,"Temp","online-trial.json");
            var oldIndex=agent?File.ReadAllBytes(index):null;
            var raw=File.ReadAllBytes(file);
            var baseline=initial.CreationDrafts.SingleOrDefault();
            var before=initial.ModelCalls.Count();
            var owner=charge.Details.Origin!.Owner;
            var expected=kind.EndsWith("-rewrite",StringComparison.Ordinal)?2:1;
            var attempts=Path.Combine(p.Root,"calls");
            check(before==expected && File.ReadAllText(attempts)==new string('1',expected) &&
                charge.State=="sent" && call.Receipt==null && CallJournal.Read(file,call.Id).Text==text &&
                !File.Exists(ReceiptJournal.FileName(p,call.Id)) && !File.Exists(ReceiptJournal.FileName(p,call.Id)+".seal"),
                $"projection {kind} flushed prefix before receipt");
            Console.WriteLine($"projection {kind} task={call.Id} result={call.ResultId} charge={charge.Id} op={call.OperationId} quote={charge.Details.Quote.Estimate} body={CallJournal.Hash(text)} bytes={Convert.ToHexString(SHA256.HashData(raw))}");
            CallResult? terminal=null;
            DateTimeOffset? expires=null;
            foreach(var step in new[]{"locked","released","cold1","cold2"})
            {
                bool locked=step=="locked";
                using var hold=locked?File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None):null;
                await CrashChecks.LaunchChild(p.Root,"recover");
                using var local=new ModelCallExecutor(p,new MockCompletions());
                using var live=Offline(p);
                using var db=new Store(p.Database);
                var engine=agent?live:local;
                var state=engine.Store.Read(call.Id);
                if(!locked)terminal??=state;
                var label=$"projection {kind} {step}";
                check((locked?state.Task==call && state.Charge==charge && state.Body.State==BodyState.Unavailable:
                    state==terminal && state.Task is {Stage:"finished",ResultState:"draft"} &&
                    state.Receipt?.BodyHash==CallJournal.Hash(text) && state.Reply==text &&
                    state.Charge.State=="pending" && raw.SequenceEqual(File.ReadAllBytes(file))) &&
                    state.Task.ResultId==call.ResultId && state.Charge.Snapshot==charge.Snapshot &&
                    state.Charge is {Usage:null,Amount:null} && !CallStore.NeedsReview(db,call.Id) &&
                    db.ModelCalls.Count()==before && db.Charges(agent).Count()==before && !db.Charges(!agent).Any(),
                    label+" original identity, ledger and body");
                switch(kind)
                {
                    case "group":
                    case "group-rewrite":
                        using(var group=new GroupChat(p,local))
                        {
                            var id=db.GroupRooms.Single().Id;
                            var page=group.Page(id);
                            check(page.Room.Detail!.Round is {State:"interrupted",Delivered:0} round &&
                                round.Id==call.OperationId && round.Charge==state.Charge.State && (!locked || !round.Retryable) &&
                                page.Items.Length==expected && page.Items.All(m=>m.Version==1) &&
                                db.GroupDeliveries.Count()==expected-1 && group.Candidate(id)==null && !db.Set<GroupMessageChange>().Any(),
                                label+" no suffix delivery or automatic adoption");
                        }
                        break;
                    case "private-rewrite":
                        var chat=new PrivateChat(local);
                        var history=chat.Page(db.ChatThreads.Single().Id);
                        check(history.Items is [_,{Version:1}] && !db.ChatChanges.Any() &&
                            history.Progress is {CanRetry:false} progress &&
                            (locked?progress.Notice==ModelCallExecutor.Interrupted:progress.State=="failed" && progress.Text==text),
                            label+" original reply intact, no candidate");
                        break;
                    case "character":
                        var trial=new CharacterTrials(local,live);
                        var key=new TrialKey(owner.ObjectId!.Value,owner.ObjectRevision!.Value,false);
                        var view=trial.Page(key);
                        expires??=view.Expires;
                        check(view.Expires==expires && view.Parts is [{Text:"临时输入"} part] &&
                            (locked?part.State=="waiting" && part.Notice==ModelCallExecutor.Interrupted:
                                part.State=="failed" && part.Reply==text) && !db.ChatMessages.Any(),
                            label+" isolated draft and fixed trial deadline");
                        break;
                    case "creation":
                        var studio=new CreationStudio(local,live);
                        var item=studio.Results(baseline!.Id).Single();
                        check(item.Stage==state.Task.Stage && item.Items.Length==0 && item.Accepted.Length==0 &&
                            (!locked || item.Notice==ModelCallExecutor.Interrupted) && db.CreationDrafts.Single()==baseline &&
                            !db.CharacterCards.Any(),label+" unchanged manuscript, no invented suggestion");
                        break;
                    case "agent":
                        using(var gateway=new ModelGateway(live))
                        {
                            var v=gateway.Read();
                            check(v.Turn is {State:"draft"} t && t.TaskId==call.Id && t.Id==charge.Id &&
                                (locked?t.Notice.Contains("重启") && File.ReadAllBytes(index).SequenceEqual(oldIndex!):t.Reply==text) &&
                                v.BillingState==state.Charge.State,label+" persistent trial index and visible prefix");
                        }
                        break;
                }
                using var after=new Store(p.Database);
                check(after.ModelCalls.Find(call.Id)==state.Task && after.Charges(agent).Find(charge.Id)==state.Charge &&
                    File.ReadAllText(attempts)==new string('1',expected),label+" no query write or automatic resend");
            }
        }
    }
}
