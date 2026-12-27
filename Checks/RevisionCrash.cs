using DreamFlow.Core;
using static ChatContextChecks;
using static OnlineChatChecks;

// 在同一独立进程留下已结算待选回复，以及已发出、尚未返回的临时试聊。
static class RevisionCrash
{
    internal const string Stage="preview4-candidate";
    // 旧核心只负责生成留样，不可在它加载的 Child 方法中直接引用新版类型。
    internal static void Cleanup(Profile p)=>CharacterTrials.Cleanup(p,false);
    internal static async Task Child(Profile p)
    {
        var wire=new Wire();
        using var local=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,5,10,1,0));
        var chat=new PrivateChat(local,online:live);
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room,Provider(p));
        Allow(chat,choice);
        var first=Draft(chat,choice,"原提问").Send;
        await ChatChecks.Wait(live,chat.Send(first).TurnId!.Value);
        var target=new ChatTarget(chat.Page(room).Items.Last().Id,1,0,2);
        var preview=chat.Preview(new(choice,"",1,Rewrite:target));
        var turn=chat.Send(new(Key(),room,first.MessageId,1,"",Mode:"online",Preview:preview.Id,Rewrite:target));
        using var db=new Store(p.Database);
        await live.Completion(db.ChatTurns.Find(turn.TurnId)!.TaskId!.Value);
        var card=db.CharacterCards.Single(c=>c.WorldId==null);
        var key=new TrialKey(card.Id,db.CardRevisions.Single(r=>r.CardId==card.Id).Id,true);
        var trial=new CharacterTrials(local,live);
        var version=trial.Edit(new(key,0,"临时输入"));
        var prepared=trial.Preview(new(new(key,version,"临时输入"),choice.Once!,[],false,true));
        wire.Response=async token=>{
            Console.WriteLine("checkpoint");
            await Task.Delay(Timeout.Infinite,token);
            throw new InvalidOperationException();
        };
        trial.Send(new(key,prepared.Id));
        await Task.Delay(Timeout.Infinite);
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,Stage));
        await CrashChecks.LaunchChild(p.Root,Stage);
        DateTimeOffset? deadline=null;
        using var local=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",new Wire()));
        var chat=new PrivateChat(local,online:live);
        for(int i=1;i<=2;i++)
        {
            await CrashChecks.LaunchChild(p.Root,"recover");
            using var db=new Store(p.Database);
            var room=db.ChatThreads.Single().Id;
            var card=db.CharacterCards.Single(c=>c.WorldId==null);
            var key=new TrialKey(card.Id,db.CardRevisions.Single(r=>r.CardId==card.Id).Id,true);
            var trial=new CharacterTrials(local,live).Page(key);
            deadline??=trial.Expires;
            check(trial.Expires==deadline && trial.Parts is [{Text:"临时输入",State:"failed",Charge:"pending"}] &&
                db.Charges(true).Single(c=>c.State=="pending").Tokens==null,"trial process interruption, absolute expiry and pending fee "+i);
            var page=chat.Page(room);
            check(page.Progress is {State:"candidate",Text:"三钱。"} && page.Items is [_,{Version:1}] &&
                db.Charges(true).Count(c=>c.State=="settled")==2 && !db.ChatChanges.Any() &&
                !File.Exists(Path.Combine(p.Root,"calls")),"no auto-adoption or redispatch on restart "+i);
            if(i==2)
            {
                var edit=new ChatRevision(Key(),room,new(page.Items.Last().Id,1,0,2),page.Progress!.Id);
                check(chat.Revise(edit).Committed && chat.Revise(edit).Committed && chat.Page(room).Items.Last().Version==2 &&
                    db.ChatChanges.Count()==1 && db.ModelCalls.Count()==3,"only explicit local adoption after second restart");
            }
        }
        CharacterTrials.Cleanup(p,true);
    }
}
