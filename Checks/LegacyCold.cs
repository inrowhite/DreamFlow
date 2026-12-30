using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

// CR-V01-002。旧 TrialTurn 没有 TaskId，旧 Attempt 没有 Origin。
// 130783b 的流式在线试聊用 Append 写帧。本地模拟通常直接更新索引，分片是兼容性反例。
internal static partial class LegacyCold
{
    static readonly bool[] Modes=[false,true];
    static string Name(bool online)=>online?"online-trial":"trial";
    static string Index(Profile p,bool online)=>Path.Combine(p.Root,"Temp",Name(online)+".json");
    static string Text(bool online)=>online?"在线旧版片段":"旧版片段";
    static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static readonly string Core=typeof(ModelGateway).Assembly.Location;
    static readonly TimeSpan Limit=TimeSpan.FromSeconds(60);

    sealed class Counter : HttpMessageHandler,ICompletions
    {
        public int Attempts;
        public IAsyncEnumerable<Completion> Read(CompletionRequest plan,CancellationToken token)
        {
            Interlocked.Increment(ref Attempts);
            throw new InvalidOperationException("unexpected local dispatch");
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Interlocked.Increment(ref Attempts);
            throw new InvalidOperationException("unexpected HTTP dispatch");
        }
        internal ModelGateway Open(Profile p,bool online)=>new(p,
            online?new OnlineCompletions(p,(_,_)=>"fixture-key",this):this);
    }

    static void Write(string path,TrialTurn turn)
    {
        var index=JsonSerializer.SerializeToNode(turn)!.AsObject();
        index.Remove("TaskId");
        File.WriteAllText(path,index.ToJsonString());
    }
    static void Frame(string path,Guid id,byte[] bytes)
    {
        using var writer=new BinaryWriter(File.Create(path));
        writer.Write(id.ToByteArray());
        writer.Write(bytes.Length);
        writer.Write(bytes);
        writer.Write(20); // 最后一帧只写入长度
    }
    static TrialTurn Load(string path)=>JsonSerializer.Deserialize<TrialTurn>(File.ReadAllBytes(path))!;
    static Charge Charge(Profile p,bool online)
    {
        using var db=new Store(p.Database);
        return db.Charges(online).Single();
    }

    static void Seed(Profile p,Action<bool,string> check)
    {
        foreach(var dir in new[]{"Temp","Resources","Database","Backups"})Directory.CreateDirectory(Path.Combine(p.Root,dir));
        using(var db=new Store(p.Database))db.GetService<IMigrator>().Migrate("20261223000010_Profiles");
        foreach(var online in Modes)
        {
            var target=online?ExecutorChecks.Provider(p,"legacy"):Agents.Demo;
            var ledger=new Billing(p,online:online);
            if(online)ledger.Configure(Budget.Demo);
            var id=Guid.NewGuid();
            var quote=ledger.Preview(new(id,target.Provider,target.Model,32,64,false));
            ledger.Reserve(quote,true);
            ledger.Dispatch(id);
            ledger.Finish(id,"超时",null);
            var path=Index(p,online);
            Write(path,new(id,"actor",Guid.Empty,target,quote.ProviderRevision,"试聊输入","","running","",
                DateTimeOffset.UtcNow.AddMinutes(-2),false,Stream:true));
            Frame(path+".parts",id,Encoding.UTF8.GetBytes(Text(online)));
            var charge=Charge(p,online);
            check(Load(path).TaskId==null && !File.ReadAllText(path).Contains("TaskId") &&
                charge is {State:"pending",Tokens:null,Amount:null,Details.Origin:null} &&
                !charge.Snapshot.Contains("Origin") && charge.Details.Quote==quote && quote.Estimate>0 &&
                CallJournal.Read(path+".parts",id).Text==Text(online),"legacy migration 10 "+Name(online)+" valid prefix and torn tail");
        }
        using var original=new Store(p.Database);
        check(original.Database.GetAppliedMigrations().Count()==10,"legacy real migration 10 source");
    }

    static Profile Copy(Profile source,string name)
    {
        var p=new Profile(Path.Combine(Path.GetDirectoryName(source.Root)!,name));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        Directory.CreateDirectory(Path.Combine(p.Root,"Temp"));
        File.Copy(source.Database,p.Database);
        foreach(var online in Modes)
            foreach(var suffix in new[]{"",".parts"})File.Copy(Index(source,online)+suffix,Index(p,online)+suffix);
        return p;
    }

    static void Recover(Profile p)
    {
        Store.Initialize(p);
        CharacterTrials.Cleanup(p,false);
        foreach(var online in Modes)new Billing(p,online:online).Recover();
    }

    sealed record Boot(int Process,string CoreHash,TrialView[] Views,int Attempts);

    internal static async Task Child(Profile p,string mode)
    {
        if(mode is not ("lock" or "read") || Profile.Current!=p || Directory.GetParent(p.Root)?.Name!="legacy-cold" ||
            Path.GetFileName(p.Root) is not ("control" or "experiment") || !File.Exists(p.Database))
            throw new ArgumentException("expected isolated legacy trial fixture");
        Recover(p);
        using var sink=new Counter();
        var views=new List<TrialView>();
        foreach(var online in Modes)
        {
            var path=Index(p,online);
            using var gateway=sink.Open(p,online);
            var view=gateway.Read();
            var hash=Hash(path);
            if(mode=="lock")
            {
                if(CallJournal.Read(path+".parts",view.Turn!.Id).State!=BodyState.Unavailable)
                    throw new Exception("missing exclusive lock");
                gateway.Stop(view.Turn.Id);
            }
            try {gateway.Start(view.Turn!.Id,true);throw new Exception("replayed legacy approval");}
            catch(CatalogError){ }
            await gateway.WaitAsync().WaitAsync(Limit);
            if(Hash(path)!=hash || JsonSerializer.Serialize(view)!=JsonSerializer.Serialize(gateway.Read()))
                throw new Exception("read changed trial");
            views.Add(view);
        }
        Console.WriteLine(JsonSerializer.Serialize(new Boot(Environment.ProcessId,Hash(Core),[..views],sink.Attempts)));
    }

    static async Task<Boot> Start(Profile p,bool locked)
    {
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{typeof(LegacyCold).Assembly.Location,"--legacy-cold-child",p.Root,locked?"lock":"read"})
            info.ArgumentList.Add(arg);
        info.Environment["DREAMFLOW_DATA"]=p.Root;
        using var first=locked?File.Open(Index(p,false)+".parts",FileMode.Open,FileAccess.Read,FileShare.None):null;
        using var second=locked?File.Open(Index(p,true)+".parts",FileMode.Open,FileAccess.Read,FileShare.None):null;
        using var process=Process.Start(info)!;
        try
        {
            var output=process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(Limit);
            if(process.ExitCode!=0)throw new Exception("legacy child exit "+process.ExitCode);
            return JsonSerializer.Deserialize<Boot>(await output)??throw new Exception("missing child report");
        }
        finally {if(!process.HasExited)process.Kill();}
    }

    sealed record Stamp(string Hash,DateTime Modified);
    static Stamp FileStamp(string file)=>new(Hash(file),File.GetLastWriteTimeUtc(file));
    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var seed=new Profile(Path.Combine(parent.Root,"legacy-cold","seed"));
        Console.WriteLine($"CR-V01-002 Core={Core} SHA256={Hash(Core)} host={typeof(LegacyCold).Assembly.Location}");
        Seed(seed,check);
        var database=Hash(seed.Database);
        foreach(var name in new[]{"control","experiment"})
        {
            var p=Copy(seed,name);
            check(Hash(p.Database)==database,"legacy "+name+" closed migration 10 copy");
            var stamps=Modes.Select(o=>FileStamp(Index(p,o))).ToArray();
            var parts=Modes.Select(o=>FileStamp(Index(p,o)+".parts")).ToArray();
            for(int n=name=="control"?0:-2;n<=2;n++)
            {
                bool locked=n<0;
                var phase=name+" "+(locked?"locked "+(n+3):n==0?"first read":"reopen "+n);
                var boot=await Start(p,locked);
                using var db=new Store(p.Database);
                check(boot.CoreHash==Hash(Core) && boot.Attempts==0 && boot.Views.Length==2 &&
                    db.Database.GetAppliedMigrations().Count()==22 && !db.ModelCalls.Any() &&
                    !db.Messages.Any() && !db.ChatMessages.Any() && !db.GroupPosts.Any() &&
                    db.Database.SqlQueryRaw<string>("PRAGMA integrity_check").AsEnumerable().Single()=="ok" &&
                    !db.Database.SqlQueryRaw<string>("PRAGMA foreign_key_check").AsEnumerable().Any(),
                    "legacy "+phase+" schema 22, integrity, no dispatch, jobs or formal messages");
                foreach(var online in Modes)
                {
                    int i=online?1:0;
                    var path=Index(p,online);
                    var original=Load(Index(seed,online));
                    var view=boot.Views[i];
                    var disk=Load(path);
                    var fee=Charge(p,online);
                    var stamp=FileStamp(path);
                    var label="legacy "+phase+" "+Name(online);
                    Console.WriteLine($"CR-V01-002 {label} pid={boot.Process} id={original.Id} started={disk.Started:O} "+
                        $"index={stamp.Hash} parts={(File.Exists(path+".parts")?Hash(path+".parts"):"missing")} "+
                        $"state={disk.State} visible=({view.Turn?.Reply}) prefixHash={CallJournal.Hash(locked?CallJournal.Read(path+".parts",original.Id).Text:disk.Reply)} "+
                        $"ledger={fee.State} estimate={fee.Details.Quote.Estimate} quote={CallJournal.Hash(fee.Snapshot)} attempts={boot.Attempts}");
                    check(fee==Charge(seed,online) && view is {BillingState:"pending",Amount:null,History.Length:0} &&
                        view.Turn is {TaskId:null,State:"draft",Usage:null} v && v.Id==original.Id &&
                        v.Text==original.Text && v.Started==original.Started && disk.Started==original.Started &&
                        !File.Exists(path+".new"),label+" original ledger, identity and expiry");
                    if(locked)
                        check(stamp==stamps[i] && disk==original && FileStamp(path+".parts")==parts[i] &&
                            CallJournal.Read(path+".parts",original.Id).Text==Text(online) &&
                            view.Turn!.Notice.Contains("解除占用") && view.Turn.Notice.Contains("重启") &&
                            view.Turn.Notice.Contains("勿重复发送"),label+" read-only notice, original running index and bytes");
                    else
                    {
                        if(n==0)stamps[i]=stamp;
                        check(view.Turn==disk && disk.Reply==Text(online) && stamp==stamps[i] && !File.Exists(path+".parts"),
                            label+" valid prefix in stable draft, retired parts");
                    }
                }
            }
        }
        check(Hash(seed.Database)==database,"legacy migration 10 original unchanged");
        Boundaries(Copy(seed,"boundaries"),check);
    }
}
