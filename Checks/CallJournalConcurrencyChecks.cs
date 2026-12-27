using DreamFlow.Core;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

static class CallJournalConcurrencyChecks
{
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(12);
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    static Profile Setup(Profile parent,string name)
    {
        var p=new Profile(Path.Combine(parent.Root,"journal-"+name));
        Store.Initialize(p);
        return p;
    }

    // 锁和真实句柄始终由同一线程持有和释放。控制端只等写者排队，先放行再等其完成。
    static async Task Hold(string path,Func<Task> during,bool writer=false)
    {
        var ready=Signal();
        using var release=new ManualResetEventSlim();
        var owner=Task.Factory.StartNew(()=>{
            using var access=writer?JournalAccess.Write(path):JournalAccess.TryRead(path)??throw new IOException();
            using var file=writer?File.Open(path,FileMode.Open,FileAccess.Write,FileShare.None):File.OpenRead(path);
            ready.SetResult();
            if(!release.Wait(Limit))throw new TimeoutException("release journal handle");
        },TaskCreationOptions.LongRunning);
        try
        {
            await ready.Task.WaitAsync(Limit);
            await during().WaitAsync(Limit);
        }
        finally {release.Set();await owner;}
    }

    static async Task Queued(string path)
    {
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed<Limit)
        {
            using(var access=JournalAccess.TryRead(path))if(access==null)return;
            await Task.Delay(5);
        }
        throw new TimeoutException("writer not queued");
    }

    static async Task Frames(Profile p,Action<bool,string> check)
    {
        var id=Guid.NewGuid();
        var path=CallJournal.FileName(p,id);
        const string first="听🌧",middle=first+"雨",last=middle+"声。";
        var receipt=new CallReceipt("成功","",null,null,CallJournal.Hash(last));
        CallJournal.Append(p,id,first,0);
        check(CallJournal.Read(path,id)==new CallBody(BodyState.Available,first),"first whole UTF-8 frame");
        CallJournal.Append(p,id,middle,first.Length);
        check(CallJournal.Read(path,id).Text==middle,"append after completed read");
        await Hold(path,()=>{
            check(CallJournal.Read(path,id).State==BodyState.Unavailable,"writer in progress never exposes partial bytes");
            return Task.CompletedTask;
        },true);
        Task pending=Task.CompletedTask;
        await Hold(path,()=>Hold(path,async ()=>{
            pending=Task.Run(()=>CallJournal.Append(p,id,last,middle.Length));
            await Queued(Path.Combine(Path.GetDirectoryName(path)!,".",Path.GetFileName(path).ToUpperInvariant()));
            check(!pending.IsCompleted && CallJournal.Read(path,id).State==BodyState.Unavailable,
                "two readers keep one writer queued across equivalent paths");
        }));
        await pending.WaitAsync(Limit);
        check(Enumerable.Range(0,8).All(_=>CallJournal.Read(path,id,receipt)==new CallBody(BodyState.Available,last)),
            "complete frame order and digest stable across repeated reads");
        check(CallJournal.Read(path,Guid.NewGuid()).State==BodyState.Corrupt &&
            CallJournal.Read(path,id,receipt with {BodyHash=CallJournal.Hash(first)}).State==BodyState.Corrupt,
            "reject foreign task and mismatched success digest");
        using(var f=File.OpenWrite(path))f.SetLength(f.Length-1);
        var failed=receipt with {Outcome="失败",BodyHash=CallJournal.Hash(middle),SavedChars=middle.Length};
        check(CallJournal.Read(path,id,receipt).State==BodyState.Corrupt && CallJournal.Read(path,id,failed).Text==middle &&
            CallJournal.Read(path,id,failed with {SavedChars=last.Length}).State==BodyState.Corrupt,
            "truncated tail restores only confirmed whole frames, never a successful receipt");
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddHours(-25));
        check(CallJournal.Read(path,id).State==BodyState.Expired,"expired body withheld");
        await Hold(path,async ()=>{
            pending=Task.Run(()=>CallJournal.Clean(p));
            await Queued(path);
            check(File.Exists(path) && !pending.IsCompleted,"expiry waits for current reader");
        });
        await pending.WaitAsync(Limit);
        try {CallJournal.Append(p,id,last,middle.Length);throw new Exception("late append recreated body");}
        catch(FileNotFoundException){check(!File.Exists(path),"removed body stays absent on late continuation");}
        for(int i=0;i<128;i++)
        {
            var task=Guid.NewGuid();
            CallJournal.Append(p,task,first,0);
            CallJournal.Delete(CallJournal.FileName(p,task));
        }
    }

    sealed class Stream : ICompletions
    {
        internal readonly TaskCompletionSource First=Signal(),Next=Signal(),Second=Signal(),End=Signal();
        internal int Calls;
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            int n=Interlocked.Increment(ref Calls);
            yield return new($"第{n}段",null,false);
            First.TrySetResult();
            await Next.Task.WaitAsync(Limit,token);
            yield return new("续",null,false);
            Second.TrySetResult();
            await End.Task.WaitAsync(Limit,token);
            yield return new("完",new(80,4,0),true);
        }
    }

    static void Ledger(Profile p,int count,int settled,Action<bool,string> check,string name)
    {
        using var db=new Store(p.Database);
        check(db.ModelCalls.Count()==count && db.Charges(false).Count()==count && !db.Charges(true).Any() &&
            db.Charges(false).Count(c=>c.State=="settled")==settled &&
            db.Charges(false).Count(c=>c.State=="pending")==count-settled,name);
    }

    static async Task Chat(Profile p,Action<bool,string> check)
    {
        var wire=new Stream();
        using var engine=new ModelCallExecutor(p,wire);
        var chat=new PrivateChat(engine);
        var room=ChatChecks.Create(p,chat);
        var people=new People(p);
        var card=people.Apply(new(Guid.NewGuid(),people.Read().Revision,"prototype",Name:"听雨"));
        using var lookup=new Store(p.Database);
        var other=chat.Open(new(Guid.NewGuid(),people.Read().Revision,card,"听雨",WorldId:lookup.Worlds.Single(w=>!w.IsSpace).Id));
        Guid TaskFor(Guid turn)
        {
            using var db=new Store(p.Database);
            return db.ChatTurns.Find(turn)!.TaskId!.Value;
        }
        var first=chat.Send(ChatChecks.Say(chat,room,"你好")).TurnId!.Value;
        await wire.First.Task.WaitAsync(Limit);
        var path=CallJournal.FileName(p,TaskFor(first));
        var reopened=new PrivateChat(engine);
        check(chat.Page(room).Progress is {State:"waiting",Text:"第1段"} && chat.Page(other).Progress==null &&
            reopened.Page(room).Progress?.Text=="第1段","switch room and reopen during streaming");
        await Hold(path,async ()=>{
            wire.Next.SetResult();
            await Queued(path);
            check(reopened.Page(room).Progress is {State:"waiting",Text:""} && !wire.Second.Task.IsCompleted,
                "real Page returns while second frame queued, no early completion");
        });
        await wire.Second.Task.WaitAsync(Limit);
        for(int i=0;i<3;i++)
        {
            await Task.Delay(300);
            check(chat.Page(room).Progress is {State:"waiting",Text:"第1段续"} && wire.Calls==1,"normal refresh "+i);
        }
        var second=chat.Send(ChatChecks.Say(chat,other,"明天")).TurnId!.Value;
        var secondId=TaskFor(second);
        await Hold(path,()=>Hold(path,async ()=>{
            wire.End.SetResult();
            await Queued(path);
            await engine.Completion(secondId).WaitAsync(Limit);
            check(chat.Page(other).Items[1].Text=="第2段续完" && chat.Page(room).Items.Length==1,
                "independent room finishes while final append blocked by readers");
        }));
        await ChatChecks.Wait(engine,first);
        var page=chat.Page(room);
        var line=page.Items[1];
        check(line.Text=="第1段续完" && !File.Exists(path),"complete reply committed once and temp released");
        var target=new ChatTarget(line.Id,line.Version,page.Room.History,page.Room.Last);
        var streaming=Signal();
        using var resume=new ManualResetEventSlim();
        var received=Signal();
        using var settle=new ManualResetEventSlim();
        var rewriting=new PrivateChat(engine){Checkpoint=(stage,_)=>{
            if(stage=="streaming" && streaming.TrySetResult())resume.Wait(Limit);
            if(stage=="received"){received.TrySetResult();settle.Wait(Limit);}
        }};
        ChatSend Rewrite()=>new(Guid.NewGuid(),room,page.Items[0].Id,page.Input.Revision,"",Rewrite:target);
        var turn=rewriting.Send(Rewrite()).TurnId!.Value;
        var id=TaskFor(turn);
        var candidate=CallJournal.FileName(p,id);
        try
        {
            await streaming.Task.WaitAsync(Limit);
            await Hold(candidate,async ()=>{
                check(chat.Page(room).Progress is {State:"waiting",Text:"第3段"},"regeneration first frame read by another service");
                resume.Set();
                await Queued(candidate);
                check(chat.Page(room).Items[1].Text==line.Text && reopened.Page(room).Progress?.State=="waiting",
                    "queued regeneration preserves active reply");
            });
            await received.Task.WaitAsync(Limit);
            check(chat.Page(room).Progress is {State:"waiting",Text:"第3段续完"} &&
                engine.Store.Read(id).Task.Stage=="received","query full receipt before accounting is read-only");
        }
        finally {resume.Set();settle.Set();}
        await engine.Completion(id).WaitAsync(Limit);
        var result=engine.Store.Read(id);
        check(result.Receipt is {Outcome:"成功",SavedChars:null} && result.Receipt.BodyHash==CallJournal.Hash("第3段续完") &&
            result.Charge.State=="settled" && result.Task.ResultState=="candidate","candidate complete with exact hash and usage");
        check(Enumerable.Range(0,4).All(_=>chat.Page(room) is {Room.History:0,Items.Length:2,Progress:{State:"candidate",Text:"第3段续完"}}) &&
            chat.Page(room).Items[1].Text==line.Text && wire.Calls==3,"repeated candidate views preserve original and calls");
        check(chat.Stop(new(room,turn)) && chat.Page(room).Items[1].Version==line.Version && chat.Page(room).Room.History==0,
            "discard leaves formal version unchanged");
        var adopt=chat.Send(Rewrite()).TurnId!.Value;
        await engine.Completion(TaskFor(adopt)).WaitAsync(Limit);
        var edit=new ChatRevision(Guid.NewGuid(),room,target,adopt);
        edit=edit with {Confirmation=chat.Impact(edit).Confirmation};
        check(chat.Revise(edit).Committed && chat.Revise(edit).Committed && chat.Page(room).Items[1] is {Version:2,Text:"第4段续完"} &&
            chat.Page(room).Room.History==1 && wire.Calls==4,"explicit adoption replay advances one version, no extra request");
        Ledger(p,4,4,check,"chat refresh, discard and adopt settle only the four actual calls");
    }

    static async Task Trial(Profile p,Action<bool,string> check)
    {
        var now=DateTimeOffset.Now;
        var wire=new Stream();
        using var demo=new ModelCallExecutor(p,wire,()=>now);
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",new ChatContextChecks.Wire()),()=>now);
        var service=new CharacterTrials(demo,live,()=>now);
        var people=new People(p);
        TrialKey Card(string name)
        {
            var card=people.Apply(new(Guid.NewGuid(),people.Read().Revision,"prototype",Name:name));
            return new(card,people.Read().Revisions.Single(x=>x.CardId==card).Id,false);
        }
        var a=Card("甲");
        var b=Card("乙");
        var version=service.Edit(new(a,service.Page(a).Version,"你好"));
        var preview=service.Preview(new(new(a,version,"你好"),Agents.Demo,[],false,true));
        service.Send(new(a,preview.Id));
        await wire.First.Task.WaitAsync(Limit);
        using var db=new Store(p.Database);
        var id=db.ModelCalls.Single().Id;
        var path=CallJournal.FileName(p,id);
        var initial=service.Page(a);
        check(initial.Parts is [{State:"waiting",Reply:"第1段"}],"trial retrieves first saved frame");
        await Hold(path,async ()=>{
            wire.Next.SetResult();
            await Queued(path);
            service.Edit(new(a,initial.Version,"下一条")); // 不接收写入结果，按真实页面的版本和文本重新核对。
            var view=service.Page(a);
            check(view.Version==initial.Version+1 && view.Draft=="下一条" && view.Parts is [{State:"waiting"}],
                "lost draft response reconciled during queued append");
            check(service.Page(b).Draft=="" && service.Page(a with {Online=true}).Parts.Length==0,
                "trial card and online mode isolated during generation");
        });
        await wire.Second.Task.WaitAsync(Limit);
        service.Expire();
        check(File.Exists(path) && service.Page(a).Parts.Single().Reply=="第1段续","cleanup retains active trial frames");
        wire.End.SetResult();
        await demo.Completion(id).WaitAsync(Limit);
        check(service.Page(a) is {Draft:"下一条",Parts:[{State:"complete",Reply:"第1段续完",Charge:"settled"}]} &&
            wire.Calls==1,"completed trial and next draft coexist");
        now=initial.Expires;
        service.Expire();
        check(!File.Exists(path) && service.Page(a).Parts.Length==0,"absolute expiry releases trial body");
        Ledger(p,1,1,check,"expired trial retains exactly one settled charge");
    }

    // 独立进程在已确认的第一帧之后独占该测试文件，直至父进程检查完失败收件。
    internal static void LockFile(string path)
    {
        using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);
        Console.WriteLine("held");
        Console.In.ReadLineAsync().Wait(Limit);
    }

    static async Task Faults(Profile p,Action<bool,string> check)
    {
        var wire=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,wire);
        Execution Start(string key)=>engine.Submit(ExecutorChecks.Preview(engine,key),true,_=>true);
        var blocked=Start("missing");
        await wire["missing"].Ready;
        string PathFor(Execution job)=>CallJournal.FileName(p,job.TaskId);
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardInput=true};
        foreach(var arg in new[]{typeof(CallJournalConcurrencyChecks).Assembly.Location,"--journal-lock",PathFor(blocked)})
            info.ArgumentList.Add(arg);
        using(var child=Process.Start(info)!)
        {
            try
            {
                check(await child.StandardOutput.ReadLineAsync().WaitAsync(Limit)=="held" &&
                    engine.Store.Read(blocked.TaskId).Body.State==BodyState.Unavailable,"external process really holds exclusive file");
                var other=Start("second");
                await wire["second"].Ready;
                wire["missing"].Resume.SetResult();
                wire["second"].Resume.SetResult();
                await Task.WhenAll(blocked.Finished,other.Finished).WaitAsync(Limit);
                check(engine.Store.Read(other.TaskId) is {Reply:"second-end",Charge.State:"settled",Task.ResultState:"candidate"},
                    "other task unaffected by external failure");
            }
            finally {child.StandardInput.Close();await child.WaitForExitAsync().WaitAsync(Limit);}
            check(child.ExitCode==0,"external lock process exits cleanly");
        }
        check(engine.Store.Read(blocked.TaskId) is {Receipt:{Outcome:"失败",SavedChars:8,Usage:null},Reply:"missing-",
            Task.ResultState:"draft",Charge:{State:"pending",Tokens:null}},"exclusive failure preserves saved prefix and unknown usage");
        var denied=Start("denied");
        await wire["denied"].Ready;
        var path=PathFor(denied);
        File.SetAttributes(path,FileAttributes.ReadOnly);
        try {wire["denied"].Resume.SetResult();await denied.Finished.WaitAsync(Limit);}
        finally {File.SetAttributes(path,FileAttributes.Normal);}
        check(engine.Store.Read(denied.TaskId) is {Receipt:{Outcome:"失败",SavedChars:7,Usage:not null},Reply:"denied-",
            Task.ResultState:"draft",Charge.State:"settled"},"real read-only file preserves reliable meter and confirmed prefix");
        var cancel=Start("cancel");
        await wire["cancel"].Ready;
        await Hold(PathFor(cancel),async ()=>{
            engine.Stop(cancel.TaskId);
            await cancel.Finished.WaitAsync(Limit);
            check(engine.Store.Read(cancel.TaskId) is {Receipt.Outcome:"已取消",Reply:"cancel-",Charge.State:"pending"},
                "cancel with active reader retains prefix without resending");
        });
        var exit=Start("exit");
        await wire["exit"].Ready;
        await Task.Run(engine.Dispose).WaitAsync(Limit);
        check(exit.Finished.IsCompletedSuccessfully,"shutdown drains active task");
        using var restarted=new ModelCallExecutor(p,wire);
        restarted.Ledger.Recover();
        restarted.Ledger.Recover();
        check(new[]{"missing","second","denied","cancel","exit"}.All(k=>wire[k].Count==1) &&
            restarted.Store.Read(blocked.TaskId).Reply=="missing-" && restarted.Store.Read(denied.TaskId).Reply=="denied-",
            "two recoveries preserve prefixes and do not resend");
        Ledger(p,5,2,check,"two reliable meters settled, three unknown pending after recovery");
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        await Frames(Setup(parent,"frames"),check);
        await Chat(Setup(parent,"chat"),check);
        await Trial(Setup(parent,"trial"),check);
        await Faults(Setup(parent,"faults"),check);
        var entries=(System.Collections.IDictionary)typeof(JournalAccess).GetField("Files",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        lock(entries)check(entries.Count==0,"journal registry empty after churn, failures, cancellation and shutdown");
    }
}
