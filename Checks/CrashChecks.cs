using System.Diagnostics;
using System.Net;
using DreamFlow.Core;

static class CrashChecks
{
    sealed class Vault : DreamFlow.Core.ICredentials
    {
        public bool Available(Guid id,string address)=>true;
        public void Remove(Guid id) { }
    }

    sealed class Wire(string root) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            File.AppendAllText(Path.Combine(root,"calls"),"1");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""
                data: {"choices":[{"delta":{"content":"O"}}]}

                data: {"choices":[{"delta":{"content":"K"},"finish_reason":"stop"}]}

                data: {"choices":[],"usage":{"prompt_tokens":12,"completion_tokens":2}}

                data: [DONE]

                """)});
        }
    }

    public static async Task Child(string root,string stage)
    {
        var p=new Profile(root);
        Store.Initialize(p);
        if(stage=="recover")RevisionCrash.Cleanup(p);
        new Billing(p).Recover();
        if(stage.StartsWith("online-group-"))await GroupReplyChecks.OnlineChild(p,stage[13..]);
        if(stage.StartsWith("group-"))await GroupReplyChecks.Child(p,stage[6..]);
        if(stage==RevisionCrash.Stage)await RevisionCrash.Child(p);
        if(stage=="preview3-archive")await Preview3Checks.Archive(p);
        if(stage==ChatHttpCrash.Stage)await ChatHttpCrash.Child(p);
        if(stage.StartsWith("online-chat-")) await ChatCrash.Child(p,stage[12..],true);
        if(stage.StartsWith("chat-")) await ChatCrash.Child(p,stage[5..]);
        if(stage=="recover")
        {
            using var local=new ModelCallExecutor(p,new MockCompletions());
            new Billing(p,online:true).Recover();
            using var sink=new Wire(root);
            using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture",sink));
            new PrivateChat(local,online:live).Recover();
            using var db=new Store(p.Database);
            if(Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetAppliedMigrations(db.Database).Contains("20261229000018_GroupReplies"))
                new GroupChat(p).Recover();
        }
        if(stage.StartsWith("studio-")) await CreationCrash.Child(p,stage[7..]);
        if (stage=="multiple")
        {
            await Multiple(p);
            throw new Exception("missing concurrent checkpoint");
        }
        var ledger=new Billing(p,online:true);
        ledger.Recover();
        using var wire=new Wire(root);
        using var gateway=new ModelGateway(p,new OnlineCompletions(p,(_,_)=>"fixture",wire)){
            Persisted=t=>{
                if(stage=="recover" || (t.State=="running" && t.Reply.Length>0?"partial":t.State)!=stage)return;
                Console.WriteLine("checkpoint");
                Thread.Sleep(Timeout.Infinite);
            }
        };
        if(stage=="recover")return;
        var catalog=new ModelCatalog(p,new Vault());
        var model=new ModelSpec("test",8192,512,1,true,true,true,"priced","CNY",1,4,null,"");
        var id=catalog.Save(new(Guid.Empty,Guid.Empty,new("test","https://test.invalid/v1",[model])));
        catalog.Bind(id,catalog.List().Single().Revision,Guid.NewGuid());
        ledger.Configure(new(Guid.Empty,"CNY",null,1,1,0,0,1));
        var plan=gateway.Preview(new(Guid.Empty,"actor",new(id,"test"),"","","stream",true,Guid.Empty));
        gateway.Start(plan.Quote.Request.Id,true);
        await gateway.WaitAsync();
        throw new Exception("missing checkpoint");
    }

    static async Task Multiple(Profile p)
    {
        var source=new ExecutorChecks.Controlled();
        using var engine=new ModelCallExecutor(p,source);
        var names=new Dictionary<string,Guid>();
        async Task Freeze(string name,string stage)
        {
            var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var job=engine.Submit(ExecutorChecks.Preview(engine,name),true,_=>true,update=>
            {
                if(update.Stage!=stage)return;
                reached.TrySetResult();
                Thread.Sleep(Timeout.Infinite);
            });
            names.Add(name,job.TaskId);
            source[name].Resume.SetResult();
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
        await Freeze("corrupt","received");
        await Freeze("received","received");
        await Freeze("billed","accounted");
        await Freeze("completed","finished");
        foreach (var key in new[]{"stream","no-response","queued"})
        {
            var job=engine.Submit(ExecutorChecks.Preview(engine,key),true,_=>true);
            names.Add(key,job.TaskId);
            if(key!="queued") await source[key].Ready;
        }
        if (names.Any(n=>source[n.Key].Count!=(n.Key=="queued"?0:1))) throw new Exception("wrong attempt count");
        File.WriteAllText(Path.Combine(p.Root,"tasks"),System.Text.Json.JsonSerializer.Serialize(names));
        Console.WriteLine("checkpoint");
        Thread.Sleep(Timeout.Infinite);
    }

    internal static async Task LaunchChild(string root,string mode,string? assembly=null)
    {
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        foreach(var arg in new[]{assembly??typeof(CrashChecks).Assembly.Location,"--crash",root,mode})info.ArgumentList.Add(arg);
        using var child=Process.Start(info)!;
        try
        {
            if(mode!="recover")
            {
                if(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30))!="checkpoint")
                    throw new Exception("checkpoint "+mode);
                child.Kill();
            }
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if(mode=="recover" && child.ExitCode!=0)throw new Exception("recovery "+root);
        }
        finally { if(!child.HasExited)child.Kill(); }
    }

    internal static async Task BeforeResponse(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"crash-"+ChatHttpCrash.Stage));
        await LaunchChild(p.Root,ChatHttpCrash.Stage);
        await ChatHttpCrash.Verify(p,()=>LaunchChild(p.Root,"recover"),check);
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        await BeforeResponse(parent,check);
        foreach(var stage in new[]{"reserved","running","partial","received","completed","multiple"}.Concat(CreationCrash.Stages).Concat(ChatCrash.Stages)
            .Concat(ChatCrash.Stages.Select(s=>"online-"+s)).Append("online-chat-append-failed"))
        {
            var root=Path.Combine(parent.Root,"crash-"+stage);
            var p=new Profile(root);
            Task Launch(string mode)=>LaunchChild(root,mode);
            await Launch(stage);
            if(stage=="preview3-archive")await Preview3Checks.Archive(p);
        if(stage==ChatHttpCrash.Stage)await ChatHttpCrash.Child(p);
        if(stage.StartsWith("online-chat-"))
            {
                await ChatCrash.Verify(p,stage[12..],()=>Launch("recover"),check,true);
                continue;
            }
            if(stage.StartsWith("chat-"))
            {
                await ChatCrash.Verify(p,stage[5..],()=>Launch("recover"),check);
                continue;
            }
            if(stage.StartsWith("studio-"))
            {
                await CreationCrash.Verify(p,stage[7..],()=>Launch("recover"),check);
                continue;
            }
            if(stage=="partial")
            {
                using var db=new Store(p.Database);
                var file=CallJournal.FileName(p,db.ModelCalls.Single().Id);
                using var tail=new BinaryWriter(File.Open(file,FileMode.Append));
                tail.Write(20);
                tail.Write((byte)1);
            }
            if (stage=="multiple")
            {
                var names=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,Guid>>(File.ReadAllText(Path.Combine(root,"tasks")))!;
                using var engine=new ModelCallExecutor(p,new MockCompletions());
                CallResult Read(string key) => engine.Store.Read(names[key]);
                check(Read("billed") is {Task.Stage:"accounted",Charge.State:"settled"} &&
                    Read("stream").Reply=="stream-" && Read("queued").Task.Stage=="reserved","distinct durable stages at process kill");
                File.WriteAllText(CallJournal.FileName(p,names["corrupt"]),"invalid");
                await Launch("recover");
                check(Read("queued") is {Charge.State:"released",Task.Sent:null} &&
                    Read("no-response") is {Charge.State:"pending",Reply:""} &&
                    Read("stream") is {Charge.State:"pending",Reply:"stream-"},"concurrent pre-send, sent, stream recovery");
                check(Read("corrupt") is {Charge.State:"settled",Task.ResultState:"draft",Reply:""} &&
                    Read("received") is {Charge.State:"settled",Task.ResultState:"candidate",Reply:"received-end"},
                    "corrupt body isolated, saved meters still settle");
                check(Read("billed") is {Charge.State:"settled",Task.ResultState:"candidate",Reply:"billed-end"} &&
                    Read("completed") is {Charge.State:"settled",Task.ResultState:"candidate",Reply:"completed-end"},
                    "recover after settlement and before client notification");
                var snapshot=names.Keys.Select(Read).ToArray();
                await Launch("recover");
                check(snapshot.SequenceEqual(names.Keys.Select(Read)) && engine.Ledger.Capture().Entries.Length==7,
                    "second process restart changes no receipt, charge or result");
                continue;
            }
            await Launch("recover");
            var entry=new Billing(p,online:true).Capture().Entries.Single();
            var calls=Path.Combine(root,"calls");
            var count=File.Exists(calls)?File.ReadAllText(calls).Length:0;
            var valid=stage switch {
                "reserved"=>entry.State=="released" && count==0,
                "running"=>entry.State=="pending" && count==0,
                "partial"=>entry.State=="pending" && count==1 &&
                    System.Text.Json.JsonSerializer.Deserialize<TrialTurn>(File.ReadAllText(Path.Combine(root,"Temp","online-trial.json")))
                        is {State:"draft",Reply:"O"},
                _=>entry.State=="settled" && entry.Amount==0.000020m && count==1
            };
            check(valid,"process kill and restart "+stage);
        }
    }
}
