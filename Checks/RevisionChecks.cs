using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using static ChatContextChecks;
using static OnlineChatChecks;

static class RevisionChecks
{
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"revisions"));
        Store.Initialize(p);
        var wire=new Wire();
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(demo,online:live);
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room,Provider(p));
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,4,20,0,0));
        Allow(chat,choice);
        static HttpResponseMessage Reply(string text)=>new(){Content=new StringContent(Wire.Sse.Replace("三钱。",text))};
        ChatPage Page()=>chat.Page(room);
        ChatTarget Target(int seq)
        {
            var page=Page();
            var line=page.Items.Single(x=>x.Sequence==seq);
            return new(line.Id,line.Version,page.Room.History,page.Room.Last);
        }
        async Task<Guid> Send((ChatSend Send,ChatPreview View) draft,string response,bool rewrite=false)
        {
            var (cmd,view)=draft;
            var count=wire.Count;
            wire.Response=_=>Task.FromResult(Reply(response));
            var approval=chat.Send(cmd);
            check(approval.TurnId==null && wire.Count==count,"separate cost before "+response);
            var token=chat.ApproveCost(new(view.Id,view.Quote.Estimate,view.Quote.BudgetRevision));
            cmd=cmd with {Cost=token};
            var id=chat.Send(cmd).TurnId!.Value;
            using var db=new Store(p.Database);
            await live.Completion(db.ChatTurns.Find(id)!.TaskId!.Value).WaitAsync(TimeSpan.FromSeconds(15));
            check(wire.Count==count+1 && wire.Body==view.Payload.GetRawText() && chat.Send(cmd).TurnId==id &&
                chat.Status(cmd)==new ChatStatus("committed",id) && Page().Usage?.State=="settled" &&
                (rewrite?Page().Progress is {State:"candidate"}:Page().Progress==null),
                "exact POST, idempotent receipt and independent settlement "+response);
            return id;
        }
        (ChatSend Send,ChatPreview View) Rewrite()
        {
            var target=Target(2);
            var revision=Page().OnlineInput.Revision;
            var preview=chat.Preview(new(choice,"",revision,Rewrite:target));
            return (new(Key(),room,Page().Items.First().Id,revision,"",Mode:"online",Preview:preview.Id,Rewrite:target),preview);
        }
        await Send(Draft(chat,choice,"甲问"),"乙旧答");
        await Send(Draft(chat,choice,"丙问"),"丁答");
        chat.Edit(new(Key(),room,2,"独立草稿",4,"online"));
        var prior=Draft(chat,choice,"下一轮").View;
        check(prior.Sequences.SequenceEqual([1L,2,3,4]) && prior.Versions.All(n=>n==1),"before: 1v1 2v1 3v1 4v1");
        var initial=Rewrite();
        var lines=initial.View.Payload.GetProperty("messages");
        check(lines.GetArrayLength()==2 && lines[1].GetProperty("content").GetString()=="甲问" &&
            initial.View.Sequences.Length==0,"regeneration has only original trigger and system");
        Reject(()=>chat.Send(initial.Send with {Rewrite=null}),check,"rewrite permission cannot approve another purpose");
        var candidate=await Send(initial,"乙新答",true);
        var another=new PrivateChat(demo,online:live);
        another.Recover();another.Recover();
        check(another.Page(room) is {Items.Length:4,Progress:{State:"candidate",Text:"乙新答"},OnlineInput.Text:"独立草稿"} &&
            Page().Items[1].Text=="乙旧答" && wire.Count==3,"paid candidate survives recovery unadopted");
        var edit=new ChatRevision(Key(),room,Target(2),candidate);
        var impact=chat.Impact(edit);
        check(impact is {Inputs:1,Replies:1,Invalidates:false,Confirmation:not null} &&
            chat.RevisionStatus(edit).State=="unknown","visible downstream groups; preview read only");
        Reject(()=>chat.Revise(edit),check,"impact cannot be skipped");
        edit=edit with {Confirmation=impact.Confirmation};
        var race=edit with {OperationId=Key()};
        race=race with {Confirmation=chat.Impact(race).Confirmation};
        var fault=new PrivateChat(demo,online:live){Checkpoint=(s,_)=>{if(s=="revised")throw new IOException();}};
        try{fault.Revise(edit);throw new Exception("no rollback");}catch(IOException){}
        check(Page().Room.History==0 && Page().Progress?.State=="candidate" && chat.RevisionStatus(edit).State=="unknown",
            "fault before commit rolls back trigger, turn, result and receipt");
        bool Try(ChatRevision request)
        {
            try{return chat.Revise(request).Committed;}catch(CatalogError){return false;}
        }
        var won=await Task.WhenAll(Task.Run(()=>Try(edit)),Task.Run(()=>Try(race)));
        var winner=won[0]?edit:race;
        check(won.Count(x=>x)==1 && chat.Revise(winner).Committed && chat.RevisionStatus(winner).State=="committed" &&
            Page().Room.History==1 && wire.Count==3,"two operation IDs, one adoption and revision, no new charge");
        check(Page().Items.Select(m=>m.Text).SequenceEqual(["甲问","乙新答","丙问","丁答"]) &&
            chat.Record(room,edit.Target.MessageId).Editions is [{Version:2,Current:true},{Version:1,Current:false}] &&
            chat.Page(room,3).Items.Last().Version==2,"stable order, prior page reload and exact editions");
        var next=Draft(chat,choice,"下一轮").View;
        check(next.Sequences.SequenceEqual([1L,2,3]) && next.Versions.SequenceEqual([1,2,1]) &&
            next.Payload.GetProperty("messages")[2].GetProperty("content").GetString()=="乙新答","after: 1v1 2v2 3v1; no downstream generated text");
        var again=await Send(Rewrite(),"乙三答",true);
        var replacement=new ChatRevision(Key(),room,Target(2),again);
        chat.Revise(replacement with {Confirmation=chat.Impact(replacement).Confirmation});
        check(Target(2).Version==3 && Page().Room.History==2,"consecutive rewrites on same message");
        var outdated=await Send(Rewrite(),"待丢弃",true);
        var stale=new ChatRevision(Key(),room,Target(2),outdated);
        var approval=chat.Impact(stale);
        await Send(Draft(chat,choice,"新问题"),"新回答");
        Reject(()=>chat.Revise(stale with {Confirmation=approval.Confirmation}),check,"new message invalidates candidate");
        var abandoned=await Send(Rewrite(),"放弃",true);
        check(chat.Stop(new(room,abandoned)) && !chat.Stop(new(room,abandoned)) && Page().Items[1].Version==3,
            "discard once without replacing original");
        var old=await Send(Rewrite(),"不可采用",true);
        var denied=new ChatRevision(Key(),room,Target(2),old);
        denied=denied with {Confirmation=chat.Impact(denied).Confirmation};
        chat.Revoke(room);Allow(chat,choice);
        Reject(()=>chat.Revise(denied),check,"regrant cannot revive stale candidate");
        Reject(()=>Rewrite(),check,"cannot redisclose old trigger");
        check(Draft(chat,choice,"新范围").View.Sequences.Length==0 && Page().Progress?.Text=="","regrant isolates prior scope");
        var delete=new ChatRevision(Key(),room,Target(3));
        var final=delete with {Confirmation=chat.Impact(delete).Confirmation};
        chat.Revise(final);chat.Revise(final);
        check(Page().Room.History==3 && Page().Items.Select(m=>m.Sequence).SequenceEqual([1L,2,4,5,6]) &&
            !chat.Record(room,delete.Target.MessageId).Editions.Any(v=>v.Current),"delete middle input, retain subsequent independent messages");
        var last=new ChatRevision(Key(),room,Target(6));
        check(chat.Impact(last).Confirmation==null && chat.Revise(last).Committed && chat.List().Single().Recent=="新问题",
            "no unnecessary confirmation; list projection updated");
        using(var db=new Store(p.Database))
        {
            check(db.Charges(true).Count()==wire.Count && db.Charges(true).All(c=>c.State=="settled") &&
                db.ChatChanges.Count()==4 && db.ChatVersions.Count()==8,"immutable paid ledger, version and receipt counts");
            void RejectSql(FormattableString sql,string name)
            {
                using var tx=db.Database.BeginTransaction();
                try{db.Database.ExecuteSqlInterpolated(sql);throw new Exception(name);}
                catch(SqliteException e) when(e.SqliteErrorCode==19){check(true,name);}
            }
            RejectSql($"UPDATE ChatThreads SET History=0 WHERE Id={room}","cannot rewind revision and revive old approvals");
            RejectSql($"UPDATE ChatMessages SET Disabled=0 WHERE Id={delete.Target.MessageId}","direct resurrection denied");
            RejectSql($"INSERT INTO ChatVersions VALUES ({edit.Target.MessageId},4,'bad','bad',NULL,NULL,NULL)","no direct version 4");
            RejectSql($"UPDATE ChatChanges SET Previous=3 WHERE OperationId={winner.OperationId}","immutable change binding");
        }
        check(chat.Retired(room,null).Select(x=>x.Sequence).SequenceEqual([6L,3]) &&
            !Page().Items.Any(m=>m.Sequence==3 || m.Sequence==6),"retired lines available only by separate lookup");
        chat.Display(new(room,new(true,true,true,true)));
        chat.MarkRead(new(room,2));
        chat.MarkRead(new(room,1));
        check(another.Page(room).Room is {Unread:1,Display:{Left:true,Immersive:true,Pinned:true,Muted:true}},
            "muted counts only active later replies, old read mark never rewinds");
        chat.MarkRead(new(room,5));
        check(another.List().First().Unread==0,"reading current history clears count");
        var people=new People(p);
        var card=people.Read().Cards.Single(c=>c.WorldId!=null);
        foreach(bool revoke in new[]{true,false})
        {
            var independent=chat.Open(new(Key(),people.Read().Revision,card.Id,"新身份",WorldId:card.WorldId,Independent:true));
            var receiver=new ChatChoice(independent,choice.Once);
            Allow(chat,receiver);
            var initialSend=Draft(chat,receiver,"隔离输入");
            ChatSend Paid((ChatSend Send,ChatPreview View) input)=>input.Send with {
                Cost=chat.ApproveCost(new(input.View.Id,input.View.Quote.Estimate,input.View.Quote.BudgetRevision))};
            await ChatChecks.Wait(live,chat.Send(Paid(initialSend)).TurnId!.Value);
            var message=chat.Page(independent).Items.Last();
            var target=new ChatTarget(message.Id,1,0,2);
            var frozen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release=new ManualResetEventSlim();
            var blocked=new PrivateChat(demo,online:live){Checkpoint=(stage,_)=>{
                if(stage!="streaming")return;
                frozen.TrySetResult();
                if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();
            }};
            var view=blocked.Preview(new(receiver,"",1,Rewrite:target));
            var cmd=new ChatSend(Key(),independent,initialSend.Send.MessageId,1,"",Mode:"online",Preview:view.Id,Rewrite:target,
                Cost:blocked.ApproveCost(new(view.Id,view.Quote.Estimate,view.Quote.BudgetRevision)));
            var turn=blocked.Send(cmd).TurnId!.Value;
            try
            {
                await frozen.Task.WaitAsync(TimeSpan.FromSeconds(12));
                if(revoke){chat.Revoke(independent);Allow(chat,receiver);}
                else
                {
                    var remove=new ChatRevision(Key(),independent,target);
                    chat.Revise(remove with {Confirmation=chat.Impact(remove).Confirmation});
                }
            }
            finally{release.Set();}
            await ChatChecks.Wait(live,turn);
            var after=chat.Page(independent);
            check(after.Items.Length==(revoke?2:1) && after.Progress is {Text:"",State:"stale"} &&
                after.Usage?.State is "settled" or "pending" && Page().Room.History==4 && Page().Items[1].Version==3,
                "streaming regeneration invalidated without disturbing unrelated room: "+(revoke?"revoke/regrant":"deletion"));
            Reject(()=>chat.Revise(new(Key(),independent,target,turn)),check,"late result cannot overwrite current state");
        }
        Backup.Verify(Backup.Create(p));
    }
}
