using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

static partial class SqliteReceiptChecks
{
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(25);
    static readonly Meter Usage=new(86,7,3,Reasoning:2);
    const string Prefix="山雨初停", Reply=Prefix+"，明日再会。";
    static Guid Key()=>Guid.NewGuid();
    static int Count(Profile p)=>File.ReadAllText(Path.Combine(p.Root,"calls")).Length;
    static Profile Setup(Profile parent,string name)
    {
        var p=new Profile(Path.Combine(parent.Root,"sqlite-"+name));
        Store.Initialize(p);
        return p;
    }

    sealed class Wire(Profile profile) : ICompletions
    {
        internal bool Seed;
        internal string Mode="";
        internal readonly TaskCompletionSource Measured=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            File.AppendAllText(Path.Combine(profile.Root,"calls"),"1");
            if(Seed){ yield return new("原回复",Usage,true);yield break; }
            yield return new(Prefix,null,false);
            if(Mode=="before-meter")Freeze();
            if(Mode!="unknown")yield return new("",Usage,false);
            Measured.SetResult();
            await Resume.Task.WaitAsync(Limit,token);
            if(Mode is "broken" or "unknown")throw new EndOfStreamException();
            yield return new(Reply[Prefix.Length..],Usage,true);
        }
    }

    static async Task<(Guid Room,Guid TaskId)> Start(Profile p,ModelCallExecutor engine,PrivateChat chat,Wire wire,bool rewrite)
    {
        var room=ChatChecks.Create(p,chat);
        var command=ChatChecks.Say(chat,room,"九州仙途");
        if(rewrite)
        {
            wire.Seed=true;
            await ChatChecks.Wait(engine,chat.Send(command).TurnId!.Value);
            wire.Seed=false;
            var page=chat.Page(room);
            command=new(Key(),room,command.MessageId,page.Input.Revision,"",Rewrite:new(page.Items.Last().Id,1,0,2));
        }
        var turn=chat.Send(command).TurnId!.Value;
        await wire.Measured.Task.WaitAsync(Limit);
        using var db=new Store(p.Database);
        return (room,db.ChatTurns.Find(turn)!.TaskId!.Value);
    }

    static void State(Profile p,string at)
    {
        using var db=new Store(p.Database);
        var turn=db.ChatTurns.OrderByDescending(t=>t.Number).First();
        var row=db.ModelCalls.Find(turn.TaskId)!;
        var charge=db.Charges(false).Find(row.ChargeId)!;
        var receipt=row.Receipt==null?null:JsonSerializer.Deserialize<CallReceipt>(row.Receipt);
        var body=CallJournal.Read(CallJournal.FileName(p,row.Id),row.Id,receipt);
        var budget=new Billing(p).Current().Today;
        Console.WriteLine($"{at} task={row.Stage}/{row.ResultState} turn={turn.State} result={row.ResultId:N} body={body.State}/{body.Text.Length} hash={receipt?.BodyHash??CallJournal.Hash(body.Text)} fee={charge.State}/{charge.Tokens?.Input}/{charge.Tokens?.Output} paid={budget.Settled} held={budget.Held} tasks={db.ModelCalls.Count()} bills={db.Charges(false).Count()} online={db.Charges(true).Count()} messages={db.ChatMessages.Count()} history={db.ChatThreads.First().History} calls={Count(p)}");
    }

    static async Task Pressure(Profile p,bool rewrite,int readers,int delay,Action<bool,string> check)
    {
        var wire=new Wire(p);
        using var engine=new ModelCallExecutor(p,wire);
        var chat=new PrivateChat(engine);
        var (room,id)=await Start(p,engine,chat,wire,rewrite);
        var people=new People(p);
        using var lookup=new Store(p.Database);
        var card=lookup.CharacterCards.Single(c=>c.WorldId!=null);
        var other=chat.Open(new(Key(),people.Read().Revision,card.Id,"旅人",WorldId:card.WorldId,Independent:true));
        using var stop=new CancellationTokenSource();
        var loops=Enumerable.Range(0,readers).Select(n=>Task.Factory.StartNew(()=>{
            int count=0,errors=0;
            long max=0;
            while(!stop.IsCancellationRequested)
            {
                var clock=Stopwatch.StartNew();
                try
                {
                    var page=chat.Page(room);
                    if(page.Room.Last!=page.Items.Last().Sequence || page.Room.History!=0 ||
                        page.Progress is {State:"candidate"} c && (c.Text!=Reply || c.Charge!="settled") ||
                        page.Progress?.State=="stale" || page.Items.Any(m=>m.Version!=1))
                        throw new Exception("mixed page");
                    if(++count%13==0 && (chat.List().Length!=2 || chat.Page(other).Items.Length!=0 ||
                        chat.Retired(room,null).Length!=0))throw new Exception("mixed room");
                }
                catch(SqliteException e){errors++; Console.WriteLine($"reader sqlite={e.SqliteErrorCode}/{e.SqliteExtendedErrorCode}");}
                max=Math.Max(max,clock.ElapsedMilliseconds);
                if(delay>0)stop.Token.WaitHandle.WaitOne(delay);
            }
            return (count,errors,max);
        },TaskCreationOptions.LongRunning)).ToArray();
        var work=engine.Completion(id);
        await Task.Delay(delay>0?delay+260:400);
        var timer=Stopwatch.StartNew();
        wire.Resume.SetResult();
        try { await work.WaitAsync(Limit); }
        finally {timer.Stop();stop.Cancel();}
        var stats=await Task.WhenAll(loops);
        Console.WriteLine($"rewrite={rewrite} readers={readers} delay={delay} reads={stats.Sum(s=>s.count)} maxMs={stats.Select(s=>s.max).DefaultIfEmpty().Max()} errors={stats.Sum(s=>s.errors)} writeMs={timer.ElapsedMilliseconds}");
        check(stats.All(s=>s.count>0 && s.errors==0) && timer.Elapsed<Limit,"Page readers progressed "+rewrite+"/"+readers+"/"+delay);
        State(p,"after");
        Verify(p,rewrite,"after Page",check);
        for(int i=1;i<=2;i++){engine.Ledger.Recover();chat.Recover();Verify(p,rewrite,"Page restart "+i,check);}
    }

    internal static async Task Child(Profile p,string stage)
    {
        Store.Initialize(p);
        var wire=new Wire(p){Mode=stage};
        using var engine=new ModelCallExecutor(p,wire);
        if(stage=="cold")
        {
            CharacterTrials.Cleanup(p,false);
            engine.Ledger.Recover();
            using var sink=new ChatContextChecks.Wire{Response=_=>{
                File.AppendAllText(Path.Combine(p.Root,"calls"),"1");
                throw new InvalidOperationException("unexpected recovery POST");
            }};
            using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",sink));
            live.Ledger.Recover();
            new PrivateChat(engine,online:live).Recover();
            return;
        }
        var chat=new PrivateChat(engine){Checkpoint=(point,_)=>{if(point==stage)Freeze();}};
        var (room,id)=await Start(p,engine,chat,wire,stage=="kill");
        var work=engine.Completion(id);
        if(stage=="meter")Freeze();
        using var probe=new CommitProbe(stage);
        if(stage is "committing" or "lost-ack" or "received" or "accounted" or "finished")
        {
            wire.Resume.SetResult();
            await work.WaitAsync(Limit);
            if(stage!="lost-ack" || !probe.Fired)throw new Exception("missing checkpoint "+stage);
            Console.WriteLine("read-back");
            return;
        }
        Console.WriteLine("meter");
        if(Console.ReadLine()!="locked")throw new Exception();
        var watch=Stopwatch.StartNew();
        AppDomain.CurrentDomain.FirstChanceException+=(_,e)=>{
            if(e.Exception is SqliteException {SqliteErrorCode:5} error)
                Console.WriteLine($"busy={error.SqliteErrorCode}/{error.SqliteExtendedErrorCode} ms={watch.ElapsedMilliseconds}");
        };
        wire.Resume.SetResult();
        try {await work.WaitAsync(Limit);}
        catch(SqliteException e) when(stage=="exhaust" && e.SqliteErrorCode==5)
        {Console.WriteLine($"exhausted after {watch.ElapsedMilliseconds}ms");}
        if(stage=="exhaust" && chat.Page(room).Progress?.Notice!=ModelCallExecutor.Interrupted)
            throw new Exception("interruption not surfaced");
        Console.WriteLine("end");
        if(stage=="kill")await Task.Delay(Timeout.Infinite);
    }

    static async Task Locked(Profile p,string stage,int delay,Action<bool,string> check)
    {
        using var child=Launch(p,stage);
        try
        {
            if(await child.StandardOutput.ReadLineAsync().WaitAsync(Limit)!="meter")throw new Exception("no usage");
            using(var db=new Store(p.Database))
            using(var tx=db.Database.BeginTransaction())
            {
                child.StandardInput.WriteLine("locked");
                await Task.Delay(delay);
                State(p,stage+" held "+delay);
                var call=db.ModelCalls.Single(c=>c.Stage=="sent");
                var evidence=new ReceiptJournal(db,p,call,db.Charges(false).Find(call.ChargeId)!).Read();
                check(evidence is {Final:true} && evidence.Usage==Usage && evidence.BodyHash==CallJournal.Hash(Reply) &&
                    call.Receipt==null && db.Charges(false).Find(call.ChargeId)!.State=="sent",
                    "independent durable receipt while SQLite still locked "+stage);
                if(stage=="kill")
                {
                    child.Kill();
                    await child.WaitForExitAsync().WaitAsync(Limit);
                }
            }
            await child.WaitForExitAsync().WaitAsync(Limit);
            var output=await child.StandardOutput.ReadToEndAsync();
            Console.Write(output);
            check((stage=="kill" || child.ExitCode==0) && (delay<2000 || output.Contains("busy=5/5")),"observed lock boundary "+stage);
            State(p,"exit");
            if(stage is "short" or "long")Verify(p,false,"live "+stage,check);
            await Restart(p,stage,check);
        }
        finally {if(!child.HasExited)child.Kill();}
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        Snapshot(Setup(parent,"view"),check);
        await Locked(Setup(parent,"long"),"long",2650,check);
        await Locked(Setup(parent,"kill"),"kill",2650,check);
        await Locked(Setup(parent,"short"),"short",240,check);
        await Locked(Setup(parent,"exhaust"),"exhaust",5100,check);
        int i=0;
        foreach(bool rewrite in new[]{false,true})
        foreach(var (readers,delay) in new[]{(0,0),(1,1000),(1,900),(1,300),(1,0),(2,0),(1,0),(2,0)})
            await Pressure(Setup(parent,"page"+i++),rewrite,readers,delay,check);
        foreach(var stage in new[]{"before-meter","meter","committing","received","lost-ack","accounted","finished"})
            await Crash(Setup(parent,stage),stage,check);
        await FailureCases(parent,check);
    }
}
