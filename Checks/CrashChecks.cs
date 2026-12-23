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

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        foreach(var stage in new[]{"reserved","running","partial","received","completed"})
        {
            var root=Path.Combine(parent.Root,"crash-"+stage);
            var p=new Profile(root);
            async Task Launch(string mode)
            {
                var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
                foreach(var arg in new[]{typeof(CrashChecks).Assembly.Location,"--crash",root,mode})info.ArgumentList.Add(arg);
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
                    if(mode=="recover" && child.ExitCode!=0)throw new Exception("recovery "+stage);
                }
                finally { if(!child.HasExited)child.Kill(); }
            }
            await Launch(stage);
            if(stage=="partial")
            {
                using var tail=new BinaryWriter(File.Open(Path.Combine(root,"Temp","online-trial.json.parts"),FileMode.Append));
                tail.Write(20);
                tail.Write((byte)1);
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
