using DreamFlow.Core;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static ChatContextChecks;
using static OnlineChatChecks;

static class OnlineChatRaces
{
    static readonly TimeSpan Timeout=TimeSpan.FromSeconds(20);

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"online-races"));
        Store.Initialize(p);
        var wire=new Wire();
        var now=new DateTimeOffset(2026,12,31,23,59,30,TimeSpan.FromHours(8));
        using var local=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),()=>now);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,5,10,1,0));
        var chat=new PrivateChat(local,online:live);
        var target=Provider(p);
        var room=ChatChecks.Create(p,chat);
        var people=new People(p);
        var card=people.Read().Cards.Single(c=>c.WorldId!=null);
        ChatChoice Register(Guid id)
        {
            var pick=new ChatChoice(id,target);
            Allow(chat,pick);
            return pick;
        }
        ChatChoice Create()=>Register(chat.Open(new(Key(),people.Read().Revision,card.Id,"药商",
            WorldId:card.WorldId,Independent:true)));
        var choice=Register(room);
        var other=Create();
        var third=Create();
        ChatTurn Read(Guid id){using var db=new Store(p.Database);return db.ChatTurns.Find(id)!;}
        Guid Send(PrivateChat service,ChatChoice who,string text)=>
            service.Send(Draft(service,who,text).Send).TurnId!.Value;
        async Task Barrier(string point,string title,Action<Guid> change,string expected)
        {
            var at=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var go=new ManualResetEventSlim();
            var gated=new PrivateChat(local,online:live){Checkpoint=(stage,id)=>{
                if(stage!=point)return;
                at.TrySetResult(id);
                if(!go.Wait(Timeout))throw new TimeoutException();
            }};
            var before=chat.Page(room).Room.Last;
            int attempts=wire.Count;
            var send=Task.Run(()=>Send(gated,choice,title));
            var id=await at.Task.WaitAsync(Timeout);
            try{change(id);}
            finally{go.Set();}
            if(await send.WaitAsync(Timeout)!=id)throw new Exception("turn identity");
            if(Read(id).TaskId is Guid task)await live.Completion(task).WaitAsync(Timeout);
            using var db=new Store(p.Database);
            var t=db.ChatTurns.Find(id)!;
            var call=t.TaskId is Guid key?db.ModelCalls.Find(key):null;
            var replies=call==null?0:db.ChatMessages.Count(m=>m.ResultId==call.ResultId);
            var cost=call==null?null:db.Charges(true).Find(call.ChargeId);
            check(t.State==expected && (point=="input"?call==null && wire.Count==attempts:
                call is {Stage:"finished"} && cost?.State=="settled" && wire.Count>=attempts+1)
                && replies==(expected=="applied"?1:0) && t.Sequence==before+1,
                "TP01 online business completion "+title);
        }
        await Barrier("input","stop before reservation",id=>{
            check(chat.Stop(new(room,id)) && !chat.Stop(new(room,id)),"TP01 stop acknowledged exactly once before task");
        },"stopped");
        var fault=new PrivateChat(local,online:live){Checkpoint=(stage,_)=>{if(stage=="input")throw new IOException();}};
        var cmd=Draft(fault,choice,"回执前失败").Send;
        try{fault.Send(cmd);throw new Exception("missing failure");}catch(IOException){ }
        check(chat.Status(cmd).State=="committed" && Read(chat.Send(cmd).TurnId!.Value) is {State:"failed",TaskId:null}
            && wire.Count==0,"pre-reserve exception after input commit reconciled, no send");
        foreach(bool metered in new[]{true,false})
        {
            // 首段触发停止。第二帧已经在同一传输缓冲中，分别提供用量和不提供用量。
            wire.Response=_=>Task.FromResult(new HttpResponseMessage{Content=new StringContent(metered?
                Wire.Sse:Wire.Sse.Split('\n')[0]+"\ndata: [DONE]\n")});
            var paused=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resume=new ManualResetEventSlim();
            var streaming=new PrivateChat(local,online:live){Checkpoint=(s,id)=>{
                if(s!="streaming")return;
                paused.TrySetResult(id);
                if(!resume.Wait(Timeout))throw new TimeoutException();
            }};
            var partial=Send(streaming,choice,"流中停止");
            try
            {
                check(await paused.Task.WaitAsync(Timeout)==partial && chat.Page(room).Progress?.Text=="三钱。" &&
                    chat.Stop(new(room,partial)),"online prefix visible before stop");
            }
            finally{resume.Set();}
            await ChatChecks.Wait(live,partial);
            var stopped=chat.Page(room);
            var usage=stopped.Usage!;
            check(stopped.Progress is {State:"stopped",Text:"三钱。"} && stopped.Items.All(m=>m.Mine) &&
                (metered ? usage.State=="settled" && usage.Tokens==new Meter(36,6,10) && usage.Amount==0.0009375m :
                    usage is {State:"pending",Tokens:null,Amount:null,Estimate:0.08m}),
                "online stop preserves prefix without adopting, exact ledger metered="+metered);
        }
        wire.Response=null;
        await Barrier("before-chat","stop wins",id=>check(chat.Stop(new(room,id)),"TP01 post receipt stop"),"stopped");
        await Barrier("committed-chat","commit wins",id=>check(!chat.Stop(new(room,id)),"TP01 stop cannot reverse commit"),"applied");
        Guid next=default;
        await Barrier("before-chat","interrupt",_=>next=Send(chat,choice,"新的一句"),"stale");
        await ChatChecks.Wait(live,next);
        check(Read(next).State=="applied" && chat.Page(room).Items.Count(m=>!m.Mine)==2,"TP01 interruption leaves only new result");
        await Barrier("before-chat","different speaker",_=>next=Send(chat,other,"另一身份独立发言"),"applied");
        await ChatChecks.Wait(live,next);
        check(Read(next).State=="applied" && !Draft(chat,choice,"核验").View.Payload.ToString().Contains("另一身份"),
            "TP01 independent conversations and requests");
        var group=Writes.Run(p,db=>ChatRaces.Group(db,db.ChatThreads.Find(room)!,db.ChatThreads.Find(other.ConversationId)!.ActorId));
        var fixture=new PrivateChat(local){Fixtures=true};
        await Barrier("before-chat","same instance in another fixture session",_=>{
            var peer=fixture.Send(ChatChecks.Say(fixture,group,"外部事件")).TurnId!.Value;
            ChatChecks.Wait(local,peer).GetAwaiter().GetResult();
            if(Read(peer).State!="applied")throw new Exception("peer must advance actor");
        },"stale");
        await Barrier("before-chat","grant ABA",_=>{chat.Revoke(room);Allow(chat,choice);},"stale");
        await Barrier("before-chat","control ABA",_=>Writes.Run(p,db=>{
            var actor=db.ChatThreads.Find(room)!.ActorId;
            db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={actor}");
            return db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='agent' WHERE Id={actor}");
        }),"stale");
        await Barrier("before-chat","new fixed edition",_=>{
            var id=chat.Page(room).Room.ActorId;
            people.Apply(new(Key(),people.Read().Revision,"edit",card.Id,Name:"新稿",Text:"内部资料"));
            var revision=people.Read().Revisions.First(x=>x.CardId==card.Id);
            people.Apply(new(Key(),people.Read().Revision,"apply",card.Id,OtherId:revision.Id,Selected:[id]));
        },"stale");
        Allow(chat,choice);
        await Barrier("before-chat","model setting changed",_=>chat.SetModel(new(choice,chat.Options(choice).Snapshot,
            "人物实例",Provider(p,"different"))),"stale");
        await Barrier("before-chat","provider revision changed",_=>Writes.Run(p,db=>
            db.Entry(db.Providers.Find(target.Provider)!).Property(x=>x.Revision).CurrentValue=Key()),"stale");
        foreach(var c in new[]{choice,other,third})Allow(chat,c);

        // 两个 HTTP 槽都已实际到达处理器。第三个排队到次日，不允许复用前一天的批准。
        var arrived=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started=0;
        wire.Response=async token=>{
            if(Interlocked.Increment(ref started)==2)arrived.TrySetResult();
            await release.Task.WaitAsync(Timeout,token);
            return new HttpResponseMessage{Content=new StringContent(Wire.Sse)};
        };
        var one=Send(chat,choice,"跨日甲");
        var two=Send(chat,other,"跨日乙");
        await arrived.Task.WaitAsync(Timeout);
        var queued=Send(chat,third,"跨日待发");
        try
        {
            using var db=new Store(p.Database);
            check(db.Charges(true).Count(c=>c.State=="reserved")==1 && db.Charges(true).Count(c=>c.State=="sent")==2,
                "TP01 exact queued reservations");
            now=now.AddMinutes(1);
        }
        finally{release.TrySetResult();}
        foreach(var id in new[]{one,two,queued})await ChatChecks.Wait(live,id);
        using(var db=new Store(p.Database))
        {
            var charges=new[]{one,two,queued}.Select(id=>db.Charges(true).Find(db.ModelCalls.Single(c=>c.OperationId==id).ChargeId)!).ToArray();
            check(started==2 && charges.All(c=>c.Day==new DateOnly(2026,12,31)) && charges[0].State=="settled" &&
                charges[1].State=="settled" && charges[2].State=="released" && Read(queued).State=="failed",
                "TP01 across month, two settle on original day, queued request released before dispatch");
        }
        wire.Response=null;
        var lost=new PrivateChat(local,online:live){Checkpoint=(s,_)=>{if(s=="before-chat")throw new IOException();}};
        var pending=new[]{Create(),Create(),Create()}.Select(c=>Send(lost,c,"核对提交")).ToArray();
        foreach(var id in pending)await live.Completion(Read(id).TaskId!.Value).WaitAsync(Timeout);
        var calls=wire.Count;
        Writes.Run(p,db=>{
            foreach(var id in pending.Take(2))
            {
                var job=db.ModelCalls.Single(c=>c.OperationId==id && c.ResultState=="candidate");
                var row=db.Charges(true).Find(job.ChargeId)!;
                var detail=row.Details;
                db.Entry(row).Property(c=>c.Snapshot).CurrentValue=id==pending[0]?"{":
                    JsonSerializer.Serialize(detail with {Origin=detail.Origin! with {AttemptId=Key()}});
            }
            return true;
        });
        for(int i=1;i<=2;i++)
        {
            live.Ledger.Recover();
            chat.Recover();
            using var db=new Store(p.Database);
            check(wire.Count==calls && pending.Take(2).All(id=>Read(id).State=="stale" &&
                CallStore.NeedsReview(db,Read(id).TaskId!.Value) && chat.Page(Read(id).ConversationId).Progress is {Text:"",CanRetry:false}) &&
                Read(pending[2]).State=="applied" && chat.Page(Read(pending[2]).ConversationId).Items.Length==2,
                "A31 mixed online recovery "+i);
        }
        Reject(()=>Send(chat,choice,"不应外发"),check,"damaged quote blocks unsafe reservation");
    }
}
