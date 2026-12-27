using DreamFlow.Core;
using System.Text;
using static ChatContextChecks;

static class CharacterTrialChecks
{
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"character-trial"));
        Store.Initialize(p);
        var wire=new Wire();
        var now=DateTimeOffset.Now;
        using var demo=new ModelCallExecutor(p,new MockCompletions(),()=>now);
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),()=>now);
        var service=new CharacterTrials(demo,live,()=>now);
        var people=new People(p);
        var provider=Provider(p);
        var revision=people.Read().Receivers.Single().Revision;
        var card=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"MANAGER-SECRET",Archive:new("core",[
            new(null,"basic","PUBLIC", "public",provider.Provider,revision),
            new(null,"personality","LOCAL","public"),new(null,"speech","UNKNOWN"),
            new(null,"history","REAL-NAME","private",provider.Provider,revision),
            new(null,"life","HIDDEN","author",provider.Provider,revision)],true,true)));
        var other=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"OTHER"));
        TrialKey For(Guid id,bool online)=>new(id,people.Read().Revisions.Single(r=>r.CardId==id).Id,online);
        var a=For(card,false);
        var b=For(card,true);
        var local=service.Page(a);
        var view=service.Page(b,provider);
        check(local.Available.Length==2 && view.Available is [{Text:"PUBLIC"}] && view.Models.Length==1,
            "character trial projects only public fragments with receiver revision");
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,4,20,0,0));
        TrialQuery Input(TrialKey key,string text)
        {
            var current=service.Page(key,provider);
            var version=service.Edit(new(key,current.Version,text));
            return new(new(key,version,text),key.Online?provider:Agents.Demo,current.Available.Select(x=>x.Key).ToArray(),true,true);
        }
        async Task<ModelCall> Submit(TrialKey key,CharacterTrialPreview preview)
        {
            var q=preview.Quote;
            Guid? approval=null;
            if(q.NeedsConfirmation)
            {
                Reject(()=>service.Send(new(key,preview.Id)),check,"trial cannot bypass cost");
                approval=service.Approve(key,new(preview.Id,q.Estimate,q.BudgetRevision));
            }
            var cmd=new TrialSend(key,preview.Id,approval);
            service.Send(cmd);service.Send(cmd);
            using var db=new Store(p.Database);
            var task=db.ModelCalls.Single(c=>c.OperationId==preview.Id);
            await (key.Online?live:demo).Completion(task.Id).WaitAsync(TimeSpan.FromSeconds(10));
            return task;
        }
        var simulated=await Submit(a,service.Preview(Input(a,"SIMULATED-MARK")));
        var query=Input(b,"ONLINE-MARK");
        Reject(()=>service.Preview(query with {Fragments=[local.Available.Last().Key]}),check,"unapproved local fragment denied");
        var first=service.Preview(query);
        var task=await Submit(b,first);
        check(wire.Count==1 && wire.Body==first.Payload.GetRawText() &&
            new[]{"MANAGER-SECRET","LOCAL","UNKNOWN","REAL-NAME","HIDDEN","SIMULATED-MARK"}.All(t=>!wire.Body.Contains(t)) &&
            wire.Body.Contains("PUBLIC") && service.Page(b).Parts is [{Reply:"三钱。",Charge:"settled"}],
            "exact trial HTTP, no private text, one settled call");
        var earlier=service.Preview(Input(b,"FOLLOW-UP"));
        check(earlier.Payload.GetProperty("messages").GetArrayLength()==4,"matching history opt-in includes pair");
        var later=service.Preview(Input(b,"NO-HISTORY") with {History=false});
        Reject(()=>service.Send(new(b,earlier.Id)),check,"no stale trial approval");
        wire.Response=_=>Task.FromResult(new HttpResponseMessage{Content=new StringContent("""
            data: {"choices":[{"delta":{"content":"PARTIAL-MARK"}}]}

            """)});
        var pending=await Submit(b,later);
        check(wire.Count==2 && later.Payload.GetProperty("messages").GetArrayLength()==2 &&
            service.Page(b).Parts.Last() is {State:"failed",Charge:"pending"},"interrupted trial keeps unknown fee and isolated draft");
        service.Edit(new(b,service.Page(b).Version,"DRAFT-MARK"));
        check(service.Page(For(other,true)) is {Draft:"",Parts.Length:0} &&
            service.Page(a).Parts is [{Text:"SIMULATED-MARK"}],"separate card, local and online storage");
        using(var db=new Store(p.Database))
        {
            check(!db.ChatThreads.Any() && !db.Worlds.Any() && !db.Instances.Any() && !db.ChatVersions.Any() &&
                db.ModelCalls.Count()==3 && db.Charges(true).Count()==2,"no formal world, participants, summary or message");
        }
        var backup=Backup.Create(p);
        Backup.Verify(backup);
        var bytes=Encoding.UTF8.GetString(File.ReadAllBytes(new Profile(backup).Database));
        check(!bytes.Contains("-MARK") && !Directory.Exists(Path.Combine(backup,"Temp")),"backup and ledgers omit ephemeral body and input");
        var deadline=service.Page(b).Expires;
        foreach(var i in new[]{1,2})
        {
            now=now.AddHours(6);
            CharacterTrials.Cleanup(p,false,now);
            service=new CharacterTrials(demo,live,()=>now);
            var page=service.Page(b);
            check(page.Expires==deadline && page.Draft=="DRAFT-MARK" && page.Parts.Length==2 && wire.Count==2,
                "restart preserves absolute deadline and no redispatch "+i);
        }
        var chat=new PrivateChat(demo,online:live);
        var room=chat.Open(new(Key(),people.Read().Revision,card,"旅人"));
        check(chat.Page(room) is {Items.Length:0,OnlineInput.Text:"",Usage:null},"opening private chat carries nothing across");
        now=deadline.AddTicks(-1);
        check(service.Page(b).Parts.Length==2,"trial available before boundary");
        var dispatched=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Response=token=>{dispatched.TrySetResult();return late.Task.WaitAsync(token);};
        var inFlight=Submit(b,service.Preview(Input(b,"LAST-MARK")));
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(10));
        now=deadline;
        check(service.Page(b) is {Draft:"",Parts.Length:0} && new[]{task,pending,simulated}.All(c=>
            !File.Exists(CallJournal.FileName(p,c.Id))),"24h boundary removes drafts, parts, recovery references");
        late.SetResult(new(){Content=new StringContent(Wire.Sse)});
        var expired=await inFlight;
        using(var audit=new Store(p.Database))
            check(!File.Exists(CallJournal.FileName(p,expired.Id)) && service.Page(b).Parts.Length==0 &&
                audit.Charges(true).Single(c=>c.Id==expired.ChargeId).State=="settled",
                "reply after absolute expiry settles without recreating trial parts");
        var finish=await Submit(a,service.Preview(Input(a,"END-MARK")));
        using(var closed=new ModelCallExecutor(p,new MockCompletions(),()=>now))
        {
            var stopped=new CharacterTrials(closed,live,()=>now);
            var draft=Input(a,"UNSENT-MARK");
            var denied=stopped.Preview(draft);
            closed.Dispose();
            Reject(()=>stopped.Send(new(a,denied.Id)),check,"refuse trial when executor no longer accepts reservations");
            var restored=stopped.Page(a);
            check(restored.Draft==draft.Input.Text && restored.Version==draft.Input.Version &&
                restored.Parts.Length==1,"failed reservation preserves exact trial draft and version");
            using var audit=new Store(p.Database);
            check(restored.RolledBack==denied.Id && new CharacterTrials(demo,live,()=>now).Page(a).RolledBack==denied.Id &&
                !audit.ModelCalls.Any(c=>c.OperationId==denied.Id) &&
                !audit.Charges(false).Any(c=>c.Id==denied.Quote.Request.Id),"original operation rollback receipt survives reread, no reservation");
            Reject(()=>stopped.Send(new(a,denied.Id)),check,"rolled back preview cannot be resubmitted");
        }
        CharacterTrials.Cleanup(p,true,now);
        using var final=new Store(p.Database);
        check(!File.Exists(CallJournal.FileName(p,finish.Id)) && service.Page(a).Parts.Length==0 &&
            final.Charges(true).Single(c=>c.State=="pending").Tokens==null && wire.Count==3,
            "full exit deletes temporary transcript and retains unresolved fee");
    }
}
