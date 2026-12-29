using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

static class GroupHistoryChecks
{
    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        await GroupReplyChecks.HistoryRaces(parent,check);
        await GroupOnlineChecks.History(parent,check);
        await GroupReplyChecks.History(parent,check);
    }
}

static partial class GroupOnlineChecks
{
    internal static async Task History(Profile parent,Action<bool,string> check)
    {
        using var s=new Scene(parent,"history",check);
        var g=s.Groups;
        var a=s.A;
        ChatTarget TargetOf(Guid message)
        {
            var page=g.Page(a);
            return new(message,page.Items.Single(m=>m.Id==message).Version,page.Room.History,page.Room.Last);
        }
        ChatRevision Confirm(ChatRevision edit)=>edit with {Confirmation=g.Impact(edit).Confirmation};
        s.Say(a,"DEMO-HIDDEN");
        var preview=g.PreviewRequest(new(a,Agents.Demo));
        var demo=new GroupRespond(Guid.NewGuid(),a,preview.InputId,preview.Proof,preview.ConfirmCost);
        g.Respond(demo);
        await g.Completion(demo.OperationId).WaitAsync(Limit);
        var local=g.Page(a).Items.Last();
        check(local.Channel=="demo" && s.Wire.Count==0,"A30 local edition before online history");
        s.Refuse(()=>g.PreviewRequest(new(a,s.Primary,TargetOf(local.Id))),"A30 local answer has no online permission");

        var input=s.Say(a,"ORIGINAL-ONLINE");
        s.Wire.Response=p=>Batch(p,3,"ORIGINAL-LINE-");
        await s.Execute(s.Ask(a,true),"A30 three lines");
        var middle=g.Page(a).Items[^2];
        var other=g.Page(a).Items[^1];
        s.Say(a,"AFTER-TARGET");
        var before=g.Page(a);
        var target=TargetOf(middle.Id);
        GroupPreview Rewrite()=>g.PreviewRequest(new(a,s.Primary,TargetOf(middle.Id),History:true));
        s.Refuse(()=>g.PreviewRequest(new(a,s.Other,target)),"A30 different receiver blocked");
        s.Refuse(()=>g.PreviewRequest(new(a,Agents.Demo,target)),"A30 online cannot switch to demo");
        var proposal=Rewrite();
        s.Refuse(()=>g.Respond(Command(proposal) with {Approve=false}),"A30 rewrite needs fresh approval");
        s.Wire.Response=_=>Json(new[]{new GroupLine(1,other.SenderId,"WRONG-SPEAKER")});
        await s.Execute(proposal,"A30 wrong speaker",inspect:packet=>{
            var sent=Json(packet.Body);
            check(proposal.InputId==input && Speakers(packet.Body).SequenceEqual([middle.SenderId]) &&
                sent.Contains("ORIGINAL-ONLINE") && !sent.Contains("AFTER-TARGET") && !sent.Contains("EAST-PUBLIC") &&
                !sent.Contains("ORIGINAL-LINE-"),"A30 original question and public group facts only, no new material");
        });
        check(s.Last(a).State=="invalid" && g.Candidate(a)==null && g.Page(a).Items.SequenceEqual(before.Items),
            "A30 exact actor required even when both were original speakers");
        s.Wire.Missing=true;
        s.Wire.Response=p=>Batch(p,1,"DISCARDED-");
        var discarded=Rewrite();
        await s.Execute(discarded,"A30 unknown candidate usage",pending:true);
        var pending=g.Candidate(a)!;
        check(pending.Text=="DISCARDED-1" && g.Discard(new(a,pending.RoundId)) && g.Candidate(a)==null &&
            s.Live.Ledger.Current().Today.Held==discarded.Estimate && g.Page(a).Items.SequenceEqual(before.Items),
            "A30 discard cannot settle missing usage or change active history");
        s.Wire.Missing=false;
        s.Wire.Response=p=>Batch(p,1,"REPLACEMENT-");
        await s.Execute(Rewrite(),"A30 accepted candidate");
        var pick=g.Candidate(a)!;
        var edit=Confirm(new(Guid.NewGuid(),a,pick.Target,pick.RoundId));
        var charges=s.Read(db=>db.Charges(true).OrderBy(c=>c.Id).ToArray());
        check(g.Revise(edit).Committed && g.Revise(edit).Committed && g.RevisionStatus(edit).State=="committed" &&
            g.Page(a).Room.Unread==before.Room.Unread && g.Page(a).Items[^3]==(middle with {Text=pick.Text,Version=2}) &&
            g.Page(a).Items[^2]==other && g.Record(a,middle.Id).Editions is [{Current:true},{Current:false}] &&
            s.Read(db=>db.Charges(true).OrderBy(c=>c.Id).ToArray().SequenceEqual(charges)) && s.Wire.Count==4,
            "A30 adoption and duplicate receipt preserve original suffix, unread and exact charges");
        s.Wire.Response=p=>Batch(p,1,"AFTER-REPLY-");
        await s.Execute(s.Ask(a,true),"A30 post-edit history",inspect:packet=>{
            var sent=Json(packet.Body);
            check(sent.Contains(pick.Text) && sent.Contains("AFTER-TARGET") &&
                !new[]{middle.Text,other.Text,pending.Text,"WRONG-SPEAKER"}.Any(sent.Contains),
                "A30 actual transport has adopted edition only, excludes stale dependencies and alternatives");
        });
        var stale=Rewrite();
        g.Revoke(a);
        s.Refuse(()=>g.Respond(Command(stale)),"A30 revocation invalidates second edition preview");
        s.Refuse(()=>Rewrite(),"A30 local history view does not reinstate online permission");
        var remove=Confirm(new(Guid.NewGuid(),a,TargetOf(input)));
        check(g.Revise(remove).Committed && g.Record(a,middle.Id).Problem!=null && s.Wire.Count==5 &&
            s.Live.Ledger.Current().Today.Held==discarded.Estimate,"A30 disable online trigger leaves pending hold unchanged");
        var trace=new List<object>();
        s.Save(trace,"A30 online message history");
        if(Environment.GetEnvironmentVariable("DREAMFLOW_GROUP_HISTORY_TRACE") is string path)
        {
            using var file=File.Open(path,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(file,trace,new JsonSerializerOptions(GroupProtocol.Wire){WriteIndented=true});
        }
    }
}

// 复用已有群测试的隔离样本、结构化传输和报价路径，所有台词都经过真实的模拟执行器。
static partial class GroupReplyChecks
{
    internal static async Task History(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"group-history"));
        Store.Initialize(p);
        var wire=new Wire();
        using var engine=new ModelCallExecutor(p,wire);
        Action<string,Guid>? barrier=null;
        using var g=new GroupChat(p,engine){Interval=TimeSpan.Zero,Checkpoint=(step,id)=>barrier?.Invoke(step,id)};
        var s=Seed(p,g,engine);
        var a=s.A;
        T Read<T>(Func<Store,T> read){using var db=new Store(p.Database);return read(db);}
        void Reject(Action fn,string label)
        {
            var calls=wire.Requests.Count;
            try{fn();throw new Exception("unexpected acceptance "+label);}
            catch(CatalogError e){check(calls==wire.Requests.Count && !e.Message.Contains("HIDDEN"),"history "+label);}
        }
        void Guard(string sql,string label)
        {
            using var db=new Store(p.Database);
            try{db.Database.ExecuteSqlRaw(sql);throw new Exception("unexpected SQL change "+label);}
            catch(SqliteException e) when(e.SqliteErrorCode is 1 or 19)
            {
                check(e.SqliteErrorCode==19 || e.Message.Contains("verify_group_change"),"history guard "+label);
            }
        }
        GroupPage Page()=>g.Page(a);
        ChatTarget TargetOf(Guid message)
        {
            var page=Page();
            return new(message,page.Items.Single(m=>m.Id==message).Version,page.Room.History,page.Room.Last);
        }
        ChatRevision Confirm(ChatRevision edit)=>edit with {Confirmation=g.Impact(edit).Confirmation};
        GroupRespond Prepare(ChatTarget target)
        {
            var view=g.PreviewRequest(new(a,Agents.Demo,target));
            return new(Key(),a,view.InputId,view.Proof,view.ConfirmCost);
        }
        async Task Execute(GroupRespond cmd)
        {
            var count=wire.Requests.Count;
            var reply=g.Respond(cmd);
            await g.Completion(cmd.OperationId).WaitAsync(Limit);
            check(reply.Id==cmd.OperationId && g.ResponseStatus(cmd)==reply && g.Respond(cmd)==reply &&
                wire.Requests.Count==count+1 && Read(db=>db.ModelCalls.Count()==count+1 &&
                db.Charges(false).Count(c=>c.State=="settled")==count+1 && !db.Charges(true).Any()),
                "history one call and settlement, replay only reconciles");
        }

        var form=g.Options(a).Form;
        g.Change(form with {OperationId=Key(),Members=form.Members.Select(m=>m.Source==s.User?m:m with {Label="同名"}).ToArray()});
        Say(g,s.B,"OTHER-HIDDEN");
        var input=Say(g,a,"ORIGINAL-QUESTION");
        wire.Output=_=>Json(new GroupLine[]{new(1,s.First,"FIRST-LINE"),new(2,s.Second,"ORIGINAL-MIDDLE"),
            new(3,s.First,"LATER-ECHO-HIDDEN")});
        var initial=Ask(g,a);
        await Execute(initial);
        var first=Page().Items[1];
        var middle=Page().Items[2];
        var last=Page().Items[3];
        var future=Say(g,a,"FUTURE-HIDDEN");
        var target=TargetOf(middle.Id);
        var baseline=Page();
        var record=g.Record(a,middle.Id);
        check(first.Label==middle.Label && first.SenderId!=middle.SenderId && record.Trigger==input &&
            record.Editions is [{Version:1,Current:true,Text:"ORIGINAL-MIDDLE"}] && record.Problem==null,
            "history exact actor behind duplicate labels, same batch middle");
        Reject(()=>g.Record(s.B,middle.Id),"other room record");
        Reject(()=>g.Record(s.Private,middle.Id),"private record");
        Reject(()=>Prepare(TargetOf(input)),"user cannot be regenerated");
        Reject(()=>Prepare(target with {Version=2}),"not the current edition");
        Reject(()=>g.PreviewRequest(new(s.B,Agents.Demo,target)),"other group target");
        Reject(()=>g.Impact(new(Key(),s.B,target)),"other group impact");
        Reject(()=>g.Revise(new(Key(),s.B,target)),"other group delete");
        Reject(()=>g.Revise(new(initial.OperationId,a,target)),"response id reused for edit");
        check(wire.Requests.Count==1 && baseline.Room.Unread==3,"history all refusals are free");

        var one=new GroupLine(1,s.Second,"REWRITE-ONLY");
        foreach(var invalid in new[]{"[]","[{}]",Json(new[]{one with {Actor=s.First}}),Json(new[]{one,one with {Item=2}})})
        {
            wire.Output=_=>invalid;
            await Execute(Prepare(target));
            check(g.Candidate(a)==null && Page().Items.SequenceEqual(baseline.Items) &&
                Read(db=>db.GroupDeliveries.Count()==3 && !db.Set<GroupMessageChange>().Any()),
                "history empty, malformed, other actor or excess line cannot replace or append");
        }
        wire.Output=_=>Json(new[]{one});
        var discard=Prepare(target);
        await Execute(discard);
        var request=JsonSerializer.Deserialize<CompletionRequest>(wire.Requests.Last(),GroupProtocol.Wire)!;
        var sent=Json(request.Messages);
        using(var facts=JsonDocument.Parse(request.Messages[1].Content))
        {
            var speakers=facts.RootElement.GetProperty("speakers").EnumerateArray().Select(i=>i.GetGuid());
            check(speakers.SequenceEqual([s.Second]) && sent.Contains("ORIGINAL-QUESTION") &&
                !sent.Contains("ORIGINAL-MIDDLE") && !sent.Contains("HIDDEN") && !sent.Contains("MOTIVE"),
                "history actual rewrite uses original input and actor, excludes original answer, later and other material");
        }
        var candidate=g.Candidate(a);
        check(candidate==new GroupAlternative(discard.OperationId,target,one.Text) && g.Candidate(s.B)==null &&
            Page().Items.SequenceEqual(baseline.Items) && g.Record(a,middle.Id).Editions.Length==1,
            "history original active while candidate is separate");
        Reject(()=>g.Discard(new(s.B,discard.OperationId)),"cannot discard in another group");
        Reject(()=>g.Revise(new(Key(),a,TargetOf(first.Id),discard.OperationId)),"cannot adopt for another line");
        check(g.Discard(new(a,discard.OperationId)) && g.Discard(new(a,discard.OperationId)) && g.Candidate(a)==null &&
            Read(db=>db.GroupRounds.Find(discard.OperationId)!.State=="stopped" && db.Charges(false).Count()==6),
            "history discard replay, settled fee retained");
        Reject(()=>g.Impact(new(Key(),a,target,discard.OperationId)),"discarded candidate stays discarded");
        check(!Json(g.Preview(a).Messages).Contains(one.Text),"history discarded alternative not in next request");

        var accepted=Prepare(target);
        await Execute(accepted);
        var edit=new ChatRevision(Key(),a,target,accepted.OperationId);
        var impact=g.Impact(edit);
        check(impact is {Inputs:1,Replies:1,Invalidates:false,Confirmation:not null,Committed:false} &&
            !Json(impact).Contains("HIDDEN") && Page().Items.SequenceEqual(baseline.Items),"history safe impact, cancel no edits");
        Reject(()=>g.Revise(edit),"missing confirmation");
        Reject(()=>g.Revise(edit with {Confirmation="stale"}),"wrong confirmation");
        edit=edit with {Confirmation=impact.Confirmation};
        var task=Read(db=>db.GroupRounds.Find(accepted.OperationId)!.TaskId!.Value);
        using(var file=File.Open(CallJournal.FileName(p,task),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            Reject(()=>g.Candidate(a),"temporarily locked candidate not exposed");
            Reject(()=>g.Revise(edit),"locked candidate cannot be adopted");
        }
        barrier=(stage,id)=>{if(stage=="revising" && id==edit.OperationId)throw new OperationCanceledException();};
        try{g.Revise(edit);throw new Exception("unexpected commit");}
        catch(OperationCanceledException){ }
        finally{barrier=null;}
        check(g.RevisionStatus(edit).State=="unknown" && g.Candidate(a)?.RoundId==accepted.OperationId &&
            Page().Items.SequenceEqual(baseline.Items) && Read(db=>!db.Set<GroupMessageChange>().Any()),
            "history interrupted write rolls back body, status and candidate");
        engine.Ledger.Recover();
        using(var reopened=new GroupChat(p,engine))
        {
            reopened.Recover();
            check(reopened.Candidate(a)==new GroupAlternative(accepted.OperationId,target,one.Text) && wire.Requests.Count==7,
                "history valid candidate survives reopen without automatic call");
        }
        var both=await Task.WhenAll(Task.Run(()=>g.Revise(edit)),Task.Run(()=>g.Revise(edit)));
        var adopted=Page();
        check(both.All(r=>r.Committed) && g.RevisionStatus(edit).State=="committed" && g.Revise(edit).Committed &&
            g.Candidate(a)==null && g.RevisionStatus(edit with {Candidate=null}).State=="rejected" &&
            adopted.Room.Last==baseline.Room.Last && adopted.Room.History==baseline.Room.History+1 &&
            adopted.Room.Unread==baseline.Room.Unread && adopted.Items[2]==(middle with {Text=one.Text,Version=2}) &&
            adopted.Items.Where(m=>m.Id!=middle.Id).SequenceEqual(baseline.Items.Where(m=>m.Id!=middle.Id)),
            "history double adopt and lost ack yield one edit, no unread, new sequence or changed suffix");
        var versions=g.Record(a,middle.Id).Editions;
        check(versions is [{Version:2,Current:true,Text:"REWRITE-ONLY"},{Version:1,Current:false,Text:"ORIGINAL-MIDDLE"}] &&
            Read(db=>db.GroupVersions.Find(middle.Id,1)!.Text==middle.Text && db.Set<GroupMessageChange>().Count()==1 &&
                db.ModelCalls.Find(task)!.ResultState=="applied" && db.GroupRounds.Find(accepted.OperationId)!.State=="done" &&
                db.GroupDeliveries.Count()==3 && db.Charges(false).Count()==7),"history provenance and ledger after replacement");
        Reject(()=>g.Revise(edit with {OperationId=Key()}),"new op cannot reuse consumed version");
        Reject(()=>g.Change(g.Options(a).Form with {OperationId=edit.OperationId}),"edit id cannot become a settings change");
        Reject(()=>g.Discard(new(a,accepted.OperationId)),"adopted round cannot be discarded");
        Reject(()=>Prepare(target),"pre-adoption target stale");
        Guard("UPDATE GroupChanges SET Text='forged'","fixed edition");
        Guard("DELETE FROM GroupChanges","retained history");
        Guard("INSERT OR REPLACE INTO GroupChanges SELECT * FROM GroupChanges","external replacement blocked");
        var after=Json(g.Preview(a).Messages);
        check(!after.Contains(middle.Text) && !after.Contains(last.Text) && after.Contains(one.Text),
            "history next local prompt uses active edition and omits possibly derived later reply");

        wire.Output=_=>Json(new[]{one with {Text="THIRD-EDITION"}});
        var second=Prepare(TargetOf(middle.Id));
        await Execute(second);
        var oldImpact=Confirm(new(Key(),a,TargetOf(middle.Id),second.OperationId));
        var deleteLater=new ChatRevision(Key(),a,TargetOf(future));
        check(g.Impact(deleteLater) is {Invalidates:true,Confirmation:not null},"history deleting later input warns pending candidate");
        check(g.Revise(Confirm(deleteLater)).Committed && g.Candidate(a)==null &&
            Page().Room.VisibleLast==last.Sequence && !g.List().Single(r=>r.Id==a).Recent!.Contains("FUTURE"),
            "history last disabled user disappears from recent and visible cursor");
        Reject(()=>g.Revise(oldImpact),"later change requires fresh confirmation");
        var retry=Prepare(TargetOf(middle.Id));
        await Execute(retry);
        var fresh=Confirm(new(Key(),a,TargetOf(middle.Id),retry.OperationId));
        check(g.Revise(fresh).Committed && g.Record(a,middle.Id).Editions is
            [{Version:3,Current:true,Text:"THIRD-EDITION"},{Version:2,Current:false},{Version:1,Current:false}],
            "history fresh candidate replaces edition two only");
        var remove=Confirm(new(Key(),a,TargetOf(input)));
        check(g.Revise(remove).Committed && g.Revise(remove).Committed && Page().Items.Length==3 &&
            g.Record(a,middle.Id).Problem!=null && g.Record(a,input).Editions is [{Current:false}],
            "history disable original input, downstream posts retained");
        Reject(()=>Prepare(TargetOf(middle.Id)),"disabled trigger cannot generate");
        var drop=Confirm(new(Key(),a,TargetOf(middle.Id)));
        check(g.Revise(drop).Committed && g.Disabled(a).Select(x=>x.MessageId).SequenceEqual([future,middle.Id,input]) &&
            g.Record(a,middle.Id).Editions.All(e=>!e.Current) && !g.Readable(a,s.Second).Any(m=>m.Id==middle.Id) &&
            Page().Room.Unread==2 && Page().Items.SequenceEqual([first,last]) && Page().Room.Last==baseline.Room.Last,
            "history disabled actor removed from unread, page and member view, exact original versions retained");
        Say(g,a,"NEXT-QUESTION");
        var next=Json(g.Preview(a));
        check(next.Contains("NEXT-QUESTION") && !new[]{first.Text,middle.Text,last.Text,"THIRD-EDITION",one.Text,"ORIGINAL-QUESTION","FUTURE-HIDDEN"}.Any(next.Contains),
            "history no disabled input or dependent replies leak into next request");
        check(g.Page(s.B).Items.Single().Text=="OTHER-HIDDEN" && g.Disabled(s.B).Length==0 &&
            wire.Requests.Count==9 && Read(db=>db.ModelCalls.Count()==9 && db.Charges(false).Count()==9),
            "history other room unchanged, queries and edits free");
    }

    internal static async Task HistoryRaces(Profile parent,Action<bool,string> check)
    {
        foreach(var scenario in new[]{"ack","prefix","late","interject","revoke","control","rejoin","race","corrupt"})
        {
            var p=new Profile(Path.Combine(parent.Root,"group-history-"+scenario));
            Store.Initialize(p);
            var wire=new Wire{Output=Three};
            using var engine=new ModelCallExecutor(p,wire);
            using var gate=new ManualResetEventSlim();
            var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var halt=Guid.Empty;
            int timedOut=0,pauses=0;
            string stage=scenario switch {"ack"=>"reading-candidate","prefix"=>"committed-1",_=>"finished"};
            using var g=new GroupChat(p,engine){Interval=TimeSpan.Zero,Checkpoint=(step,id)=>{
                if(id!=halt || step!=stage || Interlocked.Increment(ref pauses)!=1)return;
                reached.TrySetResult();
                if(!gate.Wait(Limit))Interlocked.Exchange(ref timedOut,1);
            }};
            var s=Seed(p,g,engine);
            var a=s.A;
            GroupChange Form()=>g.Options(a).Form with {OperationId=Key()};
            if(scenario=="rejoin")
            {
                var people=new People(p);
                var third=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"第三人"));
                g.Change(Form() with {Members=[..Form().Members,new(third,"旁听","纸鹤","等信",false,true)]});
            }
            ChatTarget TargetOf(Guid id)
            {
                var page=g.Page(a);
                return new(id,page.Items.Single(m=>m.Id==id).Version,page.Room.History,page.Room.Last);
            }
            ChatRevision Confirm(ChatRevision edit)=>edit with {Confirmation=g.Impact(edit).Confirmation};
            bool Commit(ChatRevision edit)
            {
                try{return g.Revise(edit).Committed;}
                catch(CatalogError){return false;}
            }
            async Task Barrier(GroupRespond cmd,Action change)
            {
                halt=cmd.OperationId;
                g.Respond(cmd);
                try{await reached.Task.WaitAsync(Limit);change();}
                finally{gate.Set();}
                await g.Completion(halt).WaitAsync(Limit);
                check(timedOut==0,"history reached controlled barrier "+scenario);
            }
            var input=Say(g,a,"请按序回答");
            var original=Ask(g,a);
            if(scenario=="prefix")
            {
                await Barrier(original,()=>{
                    var del=new ChatRevision(Key(),a,TargetOf(input));
                    check(g.Impact(del) is {Replies:1,Invalidates:true} && Commit(Confirm(del)),
                        "history edit after first commit invalidates suffix");
                });
                g.Recover();
                using var db=new Store(p.Database);
                check(g.Page(a).Items is [{Text:"第一句"}] && db.GroupDeliveries.Count()==1 &&
                    db.GroupRounds.Single().State=="stale" && db.Charges(false).Single().State=="settled" &&
                    wire.Requests.Count==1,"history no stale suffix after recovery");
                continue;
            }
            g.Respond(original);
            await g.Completion(original.OperationId).WaitAsync(Limit);
            var item=g.Page(a).Items[2];
            var target=TargetOf(item.Id);
            wire.Output=_=>Json(new[]{new GroupLine(1,item.SenderId,"CANDIDATE-HIDDEN")});
            GroupRespond AskAgain()
            {
                var preview=g.PreviewRequest(new(a,Agents.Demo,TargetOf(item.Id)));
                return new(Key(),a,input,preview.Proof,preview.ConfirmCost);
            }
            var request=AskAgain();
            var round=request.OperationId;
            if(scenario=="late")
            {
                await Barrier(request,()=>{
                    var del=new ChatRevision(Key(),a,target);
                    check(g.Impact(del) is {Replies:1,Invalidates:true} && Commit(Confirm(del)),
                        "history delete during regeneration");
                });
                check(g.Disabled(a).Single().MessageId==item.Id,"history late callback cannot revive target");
            }
            else
            {
                g.Respond(request);
                await g.Completion(round).WaitAsync(Limit);
                var edit=Confirm(new(Key(),a,target,round));
                check(g.Candidate(a)?.RoundId==round,"history candidate before "+scenario);
                if(scenario=="ack")
                {
                    // 第二个请求仍在读取旧快照。让另一笔先提交，模拟清理器占用正文路径。
                    halt=round;
                    var old=Task.Run(()=>g.Revise(edit));
                    try
                    {
                        await reached.Task.WaitAsync(Limit);
                        var winner=g.Revise(edit);
                        using var db=new Store(p.Database);
                        var task=db.GroupRounds.Find(round)!.TaskId!.Value;
                        using var held=JournalAccess.Write(CallJournal.FileName(p,task));
                        gate.Set();
                        var replay=old.WaitAsync(Limit).GetAwaiter().GetResult();
                        check(timedOut==0 && replay.Committed && winner.Committed && db.Set<GroupMessageChange>().Count()==1 &&
                            g.RevisionStatus(edit).State=="committed","history old snapshot sees busy cleanup, rechecks committed ack");
                    }
                    finally{gate.Set();}
                }
                if(scenario=="interject")Say(g,a,"暂停");
                if(scenario=="revoke")g.Revoke(a);
                if(scenario=="control")
                {
                    foreach(var control in new[]{"user","agent"})
                        Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control={control} WHERE Id={item.SenderId}"));
                }
                if(scenario=="rejoin")
                {
                    var member=Form().Members.Single(m=>m.Source==item.SenderId);
                    g.Change(Form() with {Members=Form().Members.Where(m=>m.Source!=member.Source).ToArray()});
                    g.Change(Form() with {Members=[..Form().Members,member]});
                    try{AskAgain();throw new Exception("member revision accepted");}
                    catch(CatalogError){check(g.Record(a,item.Id).Problem!=null,"history rejoin cannot act as original member");}
                }
                if(scenario=="corrupt")
                {
                    using var db=new Store(p.Database);
                    var task=db.GroupRounds.Find(round)!.TaskId!.Value;
                    File.AppendAllText(CallJournal.FileName(p,task),"x");
                }
                if(scenario=="race")
                {
                    var del=Confirm(new(Key(),a,target));
                    var results=await Task.WhenAll(Task.Run(()=>Commit(edit)),Task.Run(()=>Commit(del)));
                    check(results.Count(x=>x)==1 && new[]{edit,del}.Count(e=>g.RevisionStatus(e).State=="committed")==1 &&
                        g.Page(a).Room.History==target.History+1,"history concurrent deletion and adoption consume one version");
                }
                else if(scenario!="ack")check(!Commit(edit) && g.Record(a,item.Id).Editions is [{Version:1,Current:true}],
                    "history stale candidate rejected after "+scenario);
            }
            engine.Ledger.Recover();
            g.Recover();
            using var final=new Store(p.Database);
            check(g.Candidate(a)==null && (scenario is "race" or "ack" || !Json(g.Page(a)).Contains("CANDIDATE-HIDDEN")) &&
                wire.Requests.Count==2 && final.Charges(false).Count(c=>c.State=="settled")==2 &&
                final.GroupDeliveries.Count()==3 && final.ModelCalls.Count()==2,
                "history recovery cannot revive discarded alternatives or duplicate bills "+scenario);
        }
    }
}
