using DreamFlow.Core;
using System.Text.Json;
using static ChatContextChecks;
using Scene = GroupOnlineChecks.Scene;

static partial class ArchiveChecks
{
    // Checkpoint 在个别阶段是观察者。观察者异常不会中断执行器，必须在业务完成后核对屏障是否真正走完。
    static async Task Delivery(Profile parent,Action<bool,string> check)
    {
        using var s=new Scene(parent,"archive-delivery",check);
        var service=new Archives(s.Profile);
        var g=s.Groups;
        var a=s.A;
        var priv=s.Private;
        var chat=s.Chat;
        var choice=new ChatChoice(priv,s.Primary);
        var ledger=s.Live.Ledger;
        s.Say(a,"先看批准");
        s.Budget=ledger.Configure(s.Budget with {Reminder=0});
        var group=s.Ask(a);
        var cost=s.Confirm(group);
        Allow(chat,choice,false);
        var old=OnlineChatChecks.Draft(chat,choice,"批准保留测试");
        var ticket=chat.ApproveCost(new(old.View.Id,old.View.Quote.Estimate,old.View.Quote.BudgetRevision));
        Cycle(service,"world",s.World);
        s.Refuse(()=>g.Respond(GroupOnlineChecks.Command(group) with {Cost=cost}),"A25 group approval and cost do not revive");
        s.Refuse(()=>s.Confirm(group),"A25 archived world invalidates prior group cost dialog");
        s.Refuse(()=>chat.Send(old.Send with {Cost=ticket}),"A25 private preview and cost do not revive");
        s.Refuse(()=>chat.ApproveCost(new(old.View.Id,old.View.Quote.Estimate,old.View.Quote.BudgetRevision)),
            "A25 archived world invalidates prior private cost dialog");
        check(s.Wire.Count==0 && s.Read(db=>!db.Charges(true).Any() && !db.ChatTurns.Any() && !db.GroupRounds.Any()),
            "A16 invalid authorization creates no operation or reservation");
        s.Budget=ledger.Configure(s.Budget with {Reminder=1});

        foreach(var phase in new[]{"reserved","sent","transport","received","accounted","finished","committed-1","notified-1"})
        {
            var kind=phase switch {"received"=>"world","finished"=>"card",_=>"group"};
            var target=kind switch {
                "world"=>s.World,
                "card"=>s.Read(db=>db.CardRevisions.Find(db.Instances.Find(s.First)!.CardRevisionId)!.CardId),
                _=>a
            };
            s.Say(a,"归档节点 "+phase);
            var preview=s.Ask(a);
            var cmd=GroupOnlineChecks.Command(preview);
            var wire=s.Wire.Count;
            var before=g.Page(a);
            int reached=0;
            void Invalidate()
            {
                Cycle(service,kind,target);
                Interlocked.Increment(ref reached);
            }
            s.Gate=(step,id)=>{if(step==phase && id==cmd.OperationId)Invalidate();};
            s.Wire.Missing=phase=="transport";
            s.Wire.Barrier=_=>{if(phase=="transport")Invalidate();return Task.CompletedTask;};
            g.Respond(cmd);
            await g.Completion(cmd.OperationId).WaitAsync(Limit);
            s.Gate=null;
            s.Wire.Barrier=null;
            s.Wire.Missing=false;
            var prefix=phase is "committed-1" or "notified-1"?1:0;
            var actual=phase is "reserved" or "sent"?0:1;
            var after=g.Page(a);
            var charge=s.Read(db=>db.Charges(true).Find(preview.Quote.Request.Id)!);
            var metered=phase switch {
                "reserved"=>charge is {State:"released",Tokens:null,Amount:null},
                "sent" or "transport"=>charge is {State:"pending",Tokens:null,Amount:null},
                _=>charge is {State:"settled",Tokens:{Input:70,Output:12,Cached:10},Amount:0.001875m}
            };
            check(reached==1 && s.Wire.Count==wire+actual && metered &&
                g.ResponseStatus(cmd).State=="committed" && s.Last(a).Delivered==prefix &&
                after.Items.Length==before.Items.Length+prefix && after.Items.Take(before.Items.Length).SequenceEqual(before.Items) &&
                s.Read(db=>db.ModelCalls.Single(c=>c.OperationId==cmd.OperationId) is {Stage:"finished",Receipt:not null} &&
                    db.GroupDeliveries.Count(d=>d.RoundId==cmd.OperationId)==prefix),
                "A25 group immediate archive and restore, exact charges, stale suffix, "+phase);
            if(actual==1)
                s.Record(cmd.OperationId,phase,s.Wire.Requests.Last(),preview.Payload,preview.Address,preview.Source,
                    preview.Quote,preview.Sequences,preview.Actors);
            if(phase=="transport")
            {
                var retry=g.PreviewRequest(new(a,s.Primary,Retry:cmd.OperationId));
                Apply(service,"group",a);
                s.Refuse(()=>g.PreviewRequest(new(a,s.Primary,Retry:cmd.OperationId)),"A25 retry denied while archived");
                ledger.Recover();g.Recover();
                check(s.Read(db=>db.Charges(true).Find(charge.Id)==charge) && g.Page(a).Items.Length==before.Items.Length,
                    "A27 archived unknown usage still pending on recovery");
                var corrected=ledger.Reconcile(charge.Id,new(80,20,10));
                s.Refuse(()=>ledger.Reconcile(charge.Id,new(1,1,0)),"A27 manual reconciliation exactly once");
                check(corrected is {State:"settled",Tokens.Manual:true,Amount:>0},"A27 manual accounting possible through archive");
                Apply(service,"group",a,"restore");
                s.Refuse(()=>g.Respond(GroupOnlineChecks.Command(retry)),"A25 stale retry preview refused after restore");
            }
        }

        s.Wire.Response=_=>"迟到的私聊答复";
        foreach(var phase in new[]{"reserved","sent","received","before-chat"})
        {
            Allow(chat,choice,false);
            var draft=OnlineChatChecks.Draft(chat,choice,"私聊 "+phase,false);
            var count=s.Wire.Count;
            var length=chat.Page(priv).Items.Length;
            int reached=0;
            s.Gate=(step,_)=>{
                if(step!=phase)return;
                Cycle(service,"private",priv);
                Interlocked.Increment(ref reached);
            };
            var turn=chat.Send(draft.Send).TurnId!.Value;
            await ChatChecks.Wait(s.Live,turn);
            s.Gate=null;
            var charge=s.Read(db=>db.Charges(true).Find(draft.View.Quote.Request.Id)!);
            var sent=phase is "received" or "before-chat";
            check(reached==1 && s.Wire.Count==count+(sent?1:0) &&
                (sent?charge is {State:"settled",Tokens.Input:70,Amount:0.001875m}:
                    charge.State==(phase=="reserved"?"released":"pending") && charge.Amount==null) &&
                chat.Page(priv).Items.Length==length+1 && chat.Page(priv).Items.Last().Mine &&
                chat.Status(draft.Send).State=="committed" && s.Read(db=>db.ChatTurns.Find(turn)!.State!="waiting"),
                "A25 private immediate archive and restore, own message only "+phase);
            if(sent) s.Record(turn,phase,s.Wire.Requests.Last(),draft.View.Payload,draft.View.Address,
                draft.View.Source,draft.View.Quote,draft.View.Sequences);
        }
        var paid=s.Read(db=>db.Charges(true).OrderBy(c=>c.Id).ToArray());
        var delivered=g.Page(a).Items;
        var messages=chat.Page(priv).Items;
        for(int i=0;i<2;i++)
        {
            ledger.Recover();
            using var reset=new GroupChat(s.Profile,s.Demo,online:s.Live);
            reset.Recover();
            new PrivateChat(s.Demo,online:s.Live).Recover();
        }
        check(s.Wire.Count==s.Evidence.Count && g.Page(a).Items.SequenceEqual(delivered) &&
            chat.Page(priv).Items.SequenceEqual(messages) && s.Read(db=>db.Charges(true).OrderBy(c=>c.Id).ToArray().SequenceEqual(paid) &&
                !db.Charges(false).Any() && db.GroupDeliveries.Count()==2 && db.ModelCalls.Count()==paid.Length) &&
            ledger.Current().Today.Held==paid.Where(x=>x.State=="pending").Sum(x=>x.Details.Quote.Estimate) &&
            ledger.Current().Today.Settled==paid.Sum(x=>x.Amount??0),
            "A27 repeated recovery exact transmitted requests, reservations, amounts, no replay");
        if(Environment.GetEnvironmentVariable("DREAMFLOW_ARCHIVE_TRACE") is string path)
        {
            using var stream=File.Open(path,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(stream,new {s.Evidence,requests=s.Wire.Count,
                audit=paid.Select(x=>new{x.Id,x.State,x.Amount,x.Tokens})},GroupProtocol.Wire);
        }
    }

    static async Task Alternatives(Profile parent,Action<bool,string> check)
    {
        using var s=new Scene(parent,"archive-candidate",check);
        var service=new Archives(s.Profile);
        var chat=s.Chat;
        var g=s.Groups;
        var a=s.A;
        s.Say(a,"新问");
        await s.Execute(s.Ask(a),"A30 original");
        var before=g.Page(a);
        var target=new ChatTarget(before.Items[1].Id,1,before.Room.History,before.Room.Last);
        s.Wire.Response=body=>GroupOnlineChecks.Batch(body,1,"候选");
        await s.Execute(g.PreviewRequest(new(a,s.Primary,target)),"A30 group candidate");
        var proposal=new ChatRevision(Key(),a,target,g.Candidate(a)!.RoundId);
        proposal=proposal with {Confirmation=g.Impact(proposal).Confirmation};
        var priv=s.Private;
        var choice=new ChatChoice(priv,s.Primary);
        Allow(chat,choice,false);
        s.Wire.Response=_=>"私聊原句";
        var initial=OnlineChatChecks.Draft(chat,choice,"原问题",false);
        await ChatChecks.Wait(s.Live,chat.Send(initial.Send).TurnId!.Value);
        var page=chat.Page(priv);
        var rewrite=new ChatTarget(page.Items[1].Id,1,page.Room.History,page.Room.Last);
        var view=chat.Preview(new(choice,"",page.OnlineInput.Revision,Rewrite:rewrite));
        s.Wire.Response=_=>"私聊候选";
        var turn=chat.Send(new(Key(),priv,initial.Send.MessageId,page.OnlineInput.Revision,"",Mode:"online",Preview:view.Id,Rewrite:rewrite)).TurnId!.Value;
        await s.Live.Completion(s.Read(db=>db.ChatTurns.Find(turn)!.TaskId!.Value)).WaitAsync(Limit);
        var pending=new ChatRevision(Key(),priv,rewrite,turn);
        pending=pending with {Confirmation=chat.Impact(pending).Confirmation};
        var costs=s.Read(db=>db.Charges(true).OrderBy(c=>c.Id).ToArray());
        check(g.Candidate(a)?.Text=="候选1" && chat.Page(priv).Progress?.Text=="私聊候选" && costs.Length==4,
            "A30 both candidates readable before archive");
        var ran=false;
        s.Gate=(step,_)=>{
            if(step!="reading-candidate")return;
            Cycle(service,"group",a);
            ran=true;
        };
        check(g.Candidate(a)==null && ran,"A31 second snapshot suppresses candidate during archive-restore race");
        s.Gate=null;
        s.Refuse(()=>g.Revise(proposal),"A30 old group adoption denied");
        Apply(service,"private",priv);
        s.Refuse(()=>chat.Revise(pending),"A30 archived private adoption denied");
        Apply(service,"private",priv,"restore");
        s.Refuse(()=>chat.Revise(pending),"A30 old private adoption denied after explicit restore");
        chat.Recover();g.Recover();
        check(chat.Page(priv).Items.SequenceEqual(page.Items) && g.Page(a).Items.SequenceEqual(before.Items) &&
            g.Record(a,target.MessageId).Editions is [{Current:true}] && chat.Record(priv,rewrite.MessageId).Editions is [{Current:true}] &&
            s.Read(db=>db.Charges(true).OrderBy(c=>c.Id).ToArray().SequenceEqual(costs) && !db.ChatChanges.Any() &&
                !db.Set<GroupMessageChange>().Any() && db.GroupRounds.Find(proposal.Candidate)!.State=="stale" &&
                db.ChatTurns.Find(turn)!.State!="waiting") && s.Wire.Count==4,
            "A30 prior originals, task history and invoices survive, candidates never auto-adopted");
    }
}
