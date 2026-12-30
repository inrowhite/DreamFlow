using DreamFlow.Core;
using System.Text.Json;
using static ChatContextChecks;

internal sealed partial class ModelAudit
{
    static ExampleCommand Command(ExamplePreview v,string action)=>new(Key(),action,v.BatchId,v.Revision);

    async Task InFlightTrial(Examples examples,ExamplePreview sample,CardText card,Target target)
    {
        var trial=new CharacterTrials(demo,live,()=>live.Ledger.Clock);
        var key=new TrialKey(card.CardId,card.Id,true);
        var page=trial.Page(key,target);
        var text="TRIAL-ONLY";
        var version=trial.Edit(new(key,page.Version,text));
        var query=new TrialQuery(new(key,version,text),target,[],false,true);
        var localKey=trial.Page(key with {Online=false}).Available.First().Key;
        Deny(()=>trial.Preview(query with {Fragments=[localKey]}),"cannot submit local trial fragment as online grant");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Response=_=>"TRIAL-REPLY";
        wire.Barrier=async token=>{
            entered.TrySetResult();
            await release.Task.WaitAsync(Limit,token);
        };
        var temp=trial.Preview(query);
        trial.Send(new(key,temp.Id));
        try
        {
            await entered.Task.WaitAsync(Limit);
            // 此时还没有任何正式消息或手稿，检查仅有在途请求时的移除保护。
            var impact=examples.Preview();
            check(!impact.CanRemove && impact.CanVisit && impact.Blockers.Any(reason=>reason.Contains("费用")) &&
                Read(db=>db.Charges(true).Find(temp.Quote.Request.Id)!.State=="sent" && !db.GroupPosts.Any()),
                "trial in transit protects pristine example before first post");
            Deny(()=>examples.Execute(Command(sample,"remove")),"pre-flight removal approval expired");
            Deny(()=>examples.Execute(Command(impact,"remove")),"cannot remove example under active trial");
        }
        finally {release.TrySetResult();wire.Barrier=null;}
        await live.Completion(Read(db=>db.ModelCalls.Single(m=>m.OperationId==temp.Id).Id)).WaitAsync(Limit);
        Compare(CallPurpose.CharacterTrial,temp.Address,temp.Payload,temp.Quote);
        check(page.Available.Length==0 && trial.Page(key,target).Parts is [{Reply:"TRIAL-REPLY"}] &&
            !Read(db=>db.ChatThreads.Any()),"temporary trial cannot create private conversation");
    }

    async Task Example(Target target)
    {
        var examples=new Examples(profile);
        var settings=agents.Read().Revision;
        string before=Accounts();
        var previous=Tasks();
        var original=examples.Execute(Command(examples.Preview(),"import"));
        var removed=examples.Execute(Command(original,"remove"));
        var sample=examples.Execute(Command(removed,"import"));
        var id=sample.GroupId!.Value;
        check(original.CanRemove && removed.BatchId==null && sample.BatchId!=original.BatchId &&
            sample.GroupId!=original.GroupId && sample.CanRemove && agents.Read().Revision==settings &&
            agents.Read().DefaultTarget==target && Accounts()==before && Tasks().SequenceEqual(previous) && wire.Count==2,
            "clean install, removal and second batch preserve online default, simulation, settled and pending charges");

        using var groups=new GroupChat(profile,demo,online:live){Interval=TimeSpan.Zero};
        var chat=new PrivateChat(demo,online:live);
        var detail=groups.Page(id).Room.Detail!;
        var shen=detail.Members.Single(m=>m.Label=="沈清霜");
        var user=detail.Members.Single(m=>m.Mine);
        var people=new People(profile);
        var roster=people.Read();
        var cast=roster.Instances.Where(i=>i.BranchId==sample.BranchId && i.CardRevisionId!=null).ToArray();
        var card=roster.Revisions.Single(r=>r.Id==cast.Single(i=>i.Id==shen.Id).CardRevisionId);
        var all=roster.Fragments.Where(f=>cast.Any(i=>i.CardRevisionId==f.RevisionId)).ToArray();
        var own=all.Where(f=>f.RevisionId==card.Id).OrderBy(f=>f.Position).ToArray();
        var secret=own.Single(f=>f.Visibility=="private");
        var visible=groups.ProfileFor(id,shen.Id);
        check(cast.Length==3 && all.All(f=>f.LocalOnly && f.ProviderId==null) &&
            own.Any(f=>f.Visibility=="author") && own.Any(f=>f.Visibility=="unclassified") &&
            visible.Length>0 && visible.Select(t=>t.Text).SequenceEqual(own.Where(f=>f.Visibility=="public").Select(f=>f.Text)),
            "A23 imported member shows local public text only");
        check(wire.Count==2 && Accounts()==before && Tasks().SequenceEqual(previous),"viewing example does not dispatch");
        await InFlightTrial(examples,sample,card,target);
        before=Accounts();
        previous=Tasks();
        void Say(string text)
        {
            var page=groups.Page(id);
            groups.Send(new(Key(),id,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp));
        }
        Say("明天去山门吗？LOCAL-ONLY");
        check(wire.Count==3 && Accounts()==before && Tasks().SequenceEqual(previous) && groups.Page(id).Items is [{Mine:true}],
            "send as self does not dispatch with online global target");
        Deny(()=>examples.Execute(Command(sample,"remove")),"old removal confirmation after self post");
        var local=groups.PreviewRequest(new(id,Agents.Demo));
        var request=new GroupRespond(Key(),id,local.InputId,local.Proof,local.ConfirmCost);
        groups.Respond(request);
        await groups.Completion(request.OperationId).WaitAsync(Limit);
        check(local.Mode=="demo" && groups.Page(id).Room.Detail!.Round is {State:"done",Delivered:3} &&
            wire.Count==3 && demo.Ledger.Capture().Entries.Length==2 && live.Ledger.Capture().Entries.Length==3,
            "explicit simulated response bypasses global online target");

        // 一对一披露不会转化为群内知情，也不能替代接收服务授权。
        Say("谁来送药？");
        var outdated=groups.PreviewRequest(new(id,target,History:true));
        const string excerpt="第二枚引潮针";
        people.Apply(new(Key(),people.Read().Revision,"disclose",shen.Id,BranchId:sample.BranchId,
            OtherId:user.Id,Mode:"confirm",Text:excerpt,FragmentId:secret.Id));
        Deny(()=>groups.Respond(GroupOnlineChecks.Command(outdated)),"disclosure invalidates old group proof");
        var know=new KnowledgeRequest(people.Read().Revision,sample.WorldId!.Value,sample.BranchId!.Value,shen.Id,[user.Id]);
        check(CharacterProfiles.Preview(profile,know).Any(f=>f.Text==excerpt) &&
            CharacterProfiles.Preview(profile,know with {Viewers=detail.Members.Select(m=>m.Id).ToArray()})
                .All(f=>!f.Text.Contains(excerpt)) &&
            CharacterProfiles.Preview(profile,know with {ProviderId=target.Provider}).Length==0,
            "A23 local excerpt is neither common knowledge nor permission to transmit");
        var group=groups.PreviewRequest(new(id,target,History:true));
        var command=GroupOnlineChecks.Command(group);
        Deny(()=>groups.Respond(command with {Approve=false}),"global target is not group consent");
        wire.Response=p=>GroupOnlineChecks.Batch(p,2,"过河");
        var result=groups.Respond(command);
        await groups.Completion(command.OperationId).WaitAsync(Limit);
        check(groups.Respond(command)==result && group.Sequences.Length==0 && group.Actors.Length==3 &&
            groups.Page(id).Room.Detail!.Round is {State:"done",Delivered:2},
            "group replay reconciled, local messages excluded from online history");
        Compare(CallPurpose.OnlineGroup,group.Address,group.Payload,group.Quote);

        var studio=new CreationStudio(demo,live);
        var material=new Manuscript(card.Name,"CREATION-ONLY",Archive:new(card.Level,own.Select(f=>
            new FragmentInput(f.Id,f.Section,f.Text,f.Visibility,f.ProviderId,f.ProviderRevision)).ToArray()));
        var draft=studio.Write(new(Key(),Guid.Empty,"person",card.CardId,card.Id,material));
        var edit=CreationChecks.Input(draft,"speech") with {Target=target,References=CharacterProfiles.Sections};
        var preview=studio.Preview(edit);
        Deny(()=>studio.Start(new(preview.Id,false,true)),"draft requires independent approval");
        wire.Response=_=>"""{"speech":"CREATION-REPLY"}""";
        var job=studio.Start(new(preview.Id,true));
        await job.Finished.WaitAsync(Limit);
        Compare(CallPurpose.ReviseCharacter,preview.Address+"/chat/completions",preview.Payload,preview.Quote);
        check(preview.Omitted==own.Length && studio.Results(draft.Id).Single().Items.Length==1 &&
            studio.Read(draft.Id).Content.Text("speech")==material.Text("speech"),"draft omits local fragments and waits for adoption");

        var room=groups.OpenPrivate(new(Key(),id,shen.Id,groups.Page(id).Room.Detail!.Stamp,shen.Label));
        var choice=new ChatChoice(room);
        check(chat.Page(room).Room.ActorId==shen.Id && chat.Options(choice) is {Available.Length:0,Source:"全局默认"} &&
            chat.Options(choice).Target==target,"private chat retains exact example actor and separate service permission");
        Deny(()=>OnlineChatChecks.Draft(chat,choice,"PRIVATE-ONLY"),"group approval not reused for private chat");
        Allow(chat,choice);
        var turn=OnlineChatChecks.Draft(chat,choice,"PRIVATE-ONLY");
        wire.Response=_=>"回信";
        var sent=chat.Send(turn.Send);
        await ChatChecks.Wait(live,sent.TurnId!.Value);
        Compare(CallPurpose.OnlineChat,turn.View.Address,turn.View.Payload,turn.View.Quote);
        var bodies=wire.Requests.Skip(2).Select(p=>Json(p.Body)).ToArray();
        string[] markers=["TRIAL-ONLY","谁来送药？","CREATION-ONLY","PRIVATE-ONLY"];
        check(bodies.Length==markers.Length && bodies.Select((body,i)=>body.Contains(markers[i]) &&
            markers.Count(body.Contains)==1 && all.All(f=>!body.Contains(f.Text)) &&
            !new[]{excerpt,"LOCAL-ONLY","TRIAL-REPLY","CREATION-REPLY"}.Any(body.Contains)).All(ok=>ok),
            "A23 all four POST bodies exclude every local fragment, disclosed excerpt, and unrelated history");

        var impact=examples.Preview();
        var after=Accounts();
        var tasks=Tasks();
        check(!impact.CanRemove && impact.CanVisit && impact.Blockers.Any(reason=>reason.Contains("费用")),
            "used example protected with explicit accounting reason");
        Deny(()=>examples.Execute(Command(impact,"remove")),"cannot remove protected example");
        for(int pass=1;pass<=2;pass++)
        {
            Store.Initialize(profile);
            demo.Ledger.Recover();
            live.Ledger.Recover();
            using var reopened=new GroupChat(profile,demo,online:live);
            var privateChat=new PrivateChat(demo,online:live);
            privateChat.Recover();
            reopened.Recover();
            var ledger=live.Ledger.Capture();
            check(new Examples(profile).Preview().BatchId==sample.BatchId && Accounts()==after &&
                Tasks().SequenceEqual(tasks) && wire.Count==6 &&
                ledger.Entries.Length==6 && ledger.Entries.Single(c=>c.State=="pending") is {Tokens:null,Amount:null} &&
                demo.Ledger.Capture().Entries.Length==2 && reopened.Page(id).Items.Length==7 &&
                privateChat.Page(room).Items is [{Text:"PRIVATE-ONLY"},{Text:"回信"}] &&
                studio.Read(draft.Id).Content.Text("speech")==material.Text("speech"),
                "A27/A31 reopen "+pass+" same two ledgers, no resend, no adoption or duplicate delivery");
        }
    }
}
