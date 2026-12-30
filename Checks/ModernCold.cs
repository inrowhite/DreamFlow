using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;

// KIMI-V01-001。两本账各自从真实的首帧刷盘点退出，复制已关闭的现场。
// 父进程持有分片独占锁直至两次冷启动均退出。所有恢复均在新的子进程中进行。
internal static class ModernCold
{
    const string Prefix="渡口的风 · recover-end";
    const string Input="还在渡口吗？";
    const int Interrupted=71;
    static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static string Attempts(Profile p)=>Path.Combine(p.Root,"attempts.txt");
    static void Count(Profile p,string transport)
    {
        using var file=new FileStream(Attempts(p),FileMode.Append,FileAccess.Write);
        file.WriteByte(transport=="online"?(byte)'H':(byte)'D');
        file.Flush(true);
    }

    sealed class Local(Profile p):ICompletions
    {
        public async IAsyncEnumerable<Completion> Read(CompletionRequest request,[EnumeratorCancellation] CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Count(p,"demo");
            await Task.Yield();
            yield return new(Prefix,null,false);
        }
    }

    static async Task Seed(Profile p,bool online)
    {
        using var demo=new ModelCallExecutor(p,new Local(p));
        using var wire=new ChatContextChecks.Wire{Response=_=>{
            Count(p,"online");
            var frame=JsonSerializer.Serialize(new{choices=new[]{new{delta=new{content=Prefix}}}});
            return Task.FromResult(new HttpResponseMessage{Content=new StringContent($"data: {frame}\n\n")});
        }};
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(demo,online:live){Checkpoint=(point,turn)=>{
            if(point!="streaming")return;
            Console.WriteLine($"streaming after flush {turn} online={online} http={wire.Count}");
            Console.Out.Flush();
            Environment.Exit(Interrupted);
        }};
        var room=ChatChecks.Create(p,chat);
        // 在未选中的输入框留一份独立草稿，检验延迟恢复不会顺带清空输入。
        chat.Edit(new(Guid.NewGuid(),room,0,"留稿",2,online?"demo":"online"));
        ChatSend command;
        if(online)
        {
            var choice=new ChatChoice(room,OnlineEstimateChecks.Priced(p));
            live.Ledger.Configure(new(Guid.Empty,"CNY",null,1,2,1,0));
            ChatContextChecks.Allow(chat,choice);
            command=OnlineChatChecks.Draft(chat,choice,Input).Send;
        }
        else command=ChatChecks.Say(chat,room,Input);
        File.WriteAllText(Path.Combine(p.Root,"input.json"),JsonSerializer.Serialize(command));
        var turn=chat.Send(command).TurnId!.Value;
        using var db=new Store(p.Database);
        var id=db.ChatTurns.Find(turn)!.TaskId!.Value;
        await (online?live:demo).Completion(id).WaitAsync(TimeSpan.FromSeconds(30));
        throw new Exception("missing streaming checkpoint");
    }

    sealed record Report(string Stage,string Result,string Charge,string Body,string? ReceiptHash,string? BodyHash,
        string Turn,string? Visible,string? Notice,bool? Retry,string Identity,string Durable,string Page);

    static Report Inspect(Profile p,bool online,string phase)
    {
        using var demo=new ModelCallExecutor(p,new Local(p));
        using var wire=new ChatContextChecks.Wire();
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(demo,online:live);
        if(phase!="seed")
        {
            chat.Recover();
            using var groups=new GroupChat(p);
            groups.Recover();
        }
        var command=JsonSerializer.Deserialize<ChatSend>(File.ReadAllText(Path.Combine(p.Root,"input.json")))!;
        using var db=new Store(p.Database);
        db.Database.OpenConnection();
        using var version=db.Database.GetDbConnection().CreateCommand();
        version.CommandText="PRAGMA data_version";
        var before=version.ExecuteScalar();
        var call=db.ModelCalls.Single();
        var turn=db.ChatTurns.Single();
        var charge=db.Charges(online).Single();
        var executor=online?live:demo;
        var result=executor.Store.Read(call.Id);
        var page=chat.Page(command.ConversationId);
        var usage=page.Usage;
        var message=db.ChatMessages.Single();
        var parts=CallJournal.FileName(p,call.Id);
        var attempts=File.ReadAllText(Attempts(p));
        var quote=charge.Details.Quote;
        var totals=new Billing(p,()=>charge.Details.Started,online).Current();
        var receipts=ReceiptJournal.Folder(p);
        var evidence=Directory.Exists(receipts)?Directory.EnumerateFiles(receipts,"*",SearchOption.AllDirectories).Count():0;
        var raw=CallJournal.Read(parts,call.Id);
        bool locked=phase.StartsWith("lock",StringComparison.Ordinal);
        if(db.Database.GetAppliedMigrations().Count()!=22 || db.Charges(!online).Any() ||
            CallStore.NeedsReview(db,call.Id) || executor.Ledger.Capture().Incomplete ||
            !CallStore.Matches(call,charge,online) || charge.Amount!=null || charge.Usage!=null ||
            charge.Details.Origin!.Owner.ObjectId!=turn.ConversationId || quote.Estimate<=0 ||
            call.Sent==null || call.OperationId!=turn.Id || turn.TaskId!=call.Id || turn.MessageId!=command.MessageId ||
            turn.ConversationId!=command.ConversationId || message.Id!=command.MessageId || message.Disabled ||
            message.ResultId!=null || db.ChatVersions.Count()!=1 || db.ChatChanges.Any() ||
            page.Room.Last!=1 || page.Room.History!=0 || page.Items is not [{Mine:true,Text:Input,Sequence:1}] ||
            page.Items[0].Id!=message.Id || (online?page.Input:page.OnlineInput).Text!="留稿" ||
            (online?page.OnlineInput:page.Input).Text!="" || page.Progress?.Id!=turn.Id ||
            page.Progress.MessageId!=message.Id || page.Progress.Charge!=charge.State ||
            (online ? usage==null || usage.State!=charge.State || usage.Estimate!=quote.Estimate ||
                usage.Tokens!=null || usage.Amount!=null : usage!=null) ||
            result.Receipt?.Usage!=null || evidence!=0 ||
            totals.Today!=new Totals(0,quote.Estimate,0,0,1) || totals.Month!=totals.Today ||
            (locked?raw.State!=BodyState.Unavailable:raw is not {State:BodyState.Available,Text:Prefix}) ||
            attempts!=(online?"H":"D") || wire.Count!=0 ||
            chat.Status(command)!=new ChatStatus("committed",turn.Id) ||
            CallPlan.Hash(chat.Page(command.ConversationId))!=CallPlan.Hash(page) || !Equals(before,version.ExecuteScalar()))
            throw new Exception("cold recovery identity, evidence, read purity or visible message mismatch: "+phase);
        var identity=CallPlan.Hash(new{call.Id,call.AttemptId,call.ResultId,call.OperationId,call.Sent,call.Created,
            call.Digest,call.ChargeId,charge.Snapshot,charge.Day,command,message,turn.TaskId,turn.Dependencies,
            page.Input,page.OnlineInput,page.Items,page.Room,permits=db.ChatPermits.ToArray(),
            ops=db.ChatOperations.OrderBy(o=>o.Id).ToArray()});
        var report=new Report(call.Stage,call.ResultState,charge.State,result.Body.State.ToString(),
            call.Receipt==null?null:CallJournal.Hash(call.Receipt),result.Receipt?.BodyHash,turn.State,
            page.Progress.Text,page.Progress.Notice,page.Progress.CanRetry,identity,
            CallPlan.Hash(new{call,turn,charge}),CallPlan.Hash(page));
        Console.WriteLine("TRACE "+JsonSerializer.Serialize(new{phase,online,process=Environment.ProcessId,
            task=call.Id,call.OperationId,call.AttemptId,call.ResultId,turn.ConversationId,turn.MessageId,call.ChargeId,
            quote.Estimate,currency=quote.Price.Accounting,charge.Amount,charge.Usage,snapshot=CallJournal.Hash(charge.Snapshot),
            origin=CallPlan.Hash(charge.Details.Origin),input=CallJournal.Hash(command.Text),messageCount=page.Items.Length,
            raw=raw.State.ToString(),transports=attempts.Length,http=attempts.Count(c=>c=='H'),totals.Today.Held,evidence,report}));
        return report;
    }

    internal static async Task Child(Profile p,string mode)
    {
        if(mode.Split('-') is not ["online" or "demo","seed" or "control" or "lock1" or "lock2" or "released" or "again1" or "again2"] ||
            !Path.IsPathFullyQualified(p.Root) || Environment.GetEnvironmentVariable("DREAMFLOW_DATA")!=p.Root)
            throw new ArgumentException("modern cold test parameters");
        var online=mode.StartsWith("online-",StringComparison.Ordinal);
        var phase=mode[(mode.IndexOf('-')+1)..];
        if(phase=="seed"?Directory.Exists(p.Root):!File.Exists(Path.Combine(p.Root,"input.json")) || !File.Exists(Attempts(p)))
            throw new ArgumentException("expected isolated cold fixture");
        Store.Initialize(p);
        CharacterTrials.Cleanup(p,false);
        new Billing(p).Recover();
        new Billing(p,online:true).Recover();
        if(phase=="seed")await Seed(p,online);
        else File.WriteAllText(Path.Combine(p.Root,phase+".json"),JsonSerializer.Serialize(Inspect(p,online,phase)));
    }

    static async Task Launch(Profile p,string ledger,string phase)
    {
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        info.Environment["DREAMFLOW_DATA"]=p.Root;
        foreach(var arg in new[]{typeof(ModernCold).Assembly.Location,"--modern-cold-child",p.Root,ledger+"-"+phase})
            info.ArgumentList.Add(arg);
        using var child=Process.Start(info)!;
        try
        {
            var output=child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            var log=await output;
            Console.Write(log);
            if(child.ExitCode!=(phase=="seed"?Interrupted:0) || phase=="seed" && !log.Contains("streaming after flush"))
                throw new Exception($"modern cold {ledger} {phase} exit {child.ExitCode}");
        }
        finally
        {
            if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}
        }
    }

    static Profile Copy(Profile p,string name)
    {
        var copy=new Profile(p.Root+"-"+name);
        if(Directory.Exists(copy.Root))throw new IOException("copy exists");
        foreach(var file in Directory.EnumerateFiles(p.Root,"*",SearchOption.AllDirectories))
        {
            var target=Path.Combine(copy.Root,Path.GetRelativePath(p.Root,file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target);
            if(Hash(file)!=Hash(target))throw new IOException("copy mismatch");
        }
        return copy;
    }

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var core=typeof(CallStore).Assembly;
        Console.WriteLine($"MODERN {Environment.Version} {core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} {core.Location} {Hash(core.Location)}");
        var cases=new List<(bool ok,string title)>();
        foreach(bool online in new[]{false,true})
        {
            var ledger=online?"online":"demo";
            var p=new Profile(Path.Combine(parent.Root,"modern-"+ledger));
            await Launch(p,ledger,"seed");
            var original=Inspect(p,online,"seed");
            var id=TaskId(p);
            var parts=CallJournal.FileName(p,id);
            var bytes=Hash(parts);
            var modified=File.GetLastWriteTimeUtc(parts);
            var first=Copy(p,"control");
            var second=Copy(p,"locked");
            Console.WriteLine($"FILES {ledger} db={Hash(p.Database)} parts={bytes} chars={Prefix.Length} body={CallJournal.Hash(Prefix)} written={modified:O}");
            void Add(bool ok,string title)=>cases.Add((ok,$"modern cold {ledger} {title}"));
            Add(original is {Stage:"sent",Result:"waiting",Body:"Available",ReceiptHash:null,Charge:"sent",Turn:"waiting"},
                "first frame flushed before any meter or receipt");
            async Task<Report> Cold(Profile library,string phase)
            {
                await Launch(library,ledger,phase);
                var result=JsonSerializer.Deserialize<Report>(File.ReadAllText(Path.Combine(library.Root,phase+".json")))!;
                Add(result.Identity==original.Identity,phase+" immutable origin, quote, history and both inputs");
                return result;
            }
            bool FileIntact(Profile library)
            {
                var path=CallJournal.FileName(library,id);
                return Hash(path)==bytes && File.GetLastWriteTimeUtc(path)==modified &&
                    CallJournal.Read(path,id) is {State:BodyState.Available,Text:Prefix};
            }
            static bool Recovered(Report report)=>report is {Stage:"finished",Result:"draft",Body:"Available",
                Turn:"failed",Visible:Prefix,Charge:"pending",ReceiptHash:not null} && report.BodyHash==CallJournal.Hash(Prefix);
            var control=await Cold(first,"control");
            Add(Recovered(control) && FileIntact(first),"unlocked control preserves full prefix and held quote");
            using(var hold=File.Open(CallJournal.FileName(second,id),FileMode.Open,FileAccess.Read,FileShare.None))
            {
                for(int i=1;i<=2;i++)
                {
                    var locked=await Cold(second,"lock"+i);
                    Add(locked.Durable==original.Durable && locked is {Stage:"sent",Charge:"sent",Result:"waiting",
                        Turn:"waiting",Body:"Unavailable",ReceiptHash:null,BodyHash:null,Retry:false,Visible:""} &&
                        locked.Notice?.Contains("重启")==true && locked.Notice.Contains("重复发送"),
                        $"exclusive lock {i} preserves checkpoint and directs user to restart without retry");
                }
            }
            Add(FileIntact(second),"locked file unchanged, readable and not renewed after unlock");
            var restored=await Cold(second,"released");
            Add(Recovered(restored) && restored.ReceiptHash==control.ReceiptHash && restored.Page==control.Page,
                "unlock restores exactly the control receipt and failed draft");
            for(int i=1;i<=2;i++)
                Add(await Cold(second,"again"+i)==restored && Recovered(restored) && FileIntact(second),
                    $"reopen {i} identical task, receipt, failed draft and pending reservation");
        }
        // 两本账都走完再报告，失败时也保留另一账和解锁后的反例现场。
        foreach(var c in cases.Where(c=>!c.ok))Console.WriteLine("FAIL "+c.title);
        foreach(var c in cases)check(c.ok,c.title);
    }

    static Guid TaskId(Profile p)
    {
        using var db=new Store(p.Database);
        return db.ModelCalls.Single().Id;
    }
}
