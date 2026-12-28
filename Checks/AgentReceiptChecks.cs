using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

static partial class SqliteReceiptChecks
{
    static Process RevisionProcess(Profile p,string action)
    {
        var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,CreateNoWindow=true};
        foreach(var value in new[]{typeof(SqliteReceiptChecks).Assembly.Location,"--receipt-r1-child",p.Root,action})
            info.ArgumentList.Add(value);
        return Process.Start(info)!;
    }

    internal static async Task RevisionChild(Profile p,string action)
    {
        Console.OutputEncoding=Encoding.UTF8;
        if(action is "kill-both" or "kill-early")
        {
            await StreamCase(p,action=="kill-early"?"early-child":"kill-child",
                (ok,label)=>{if(!ok)throw new Exception(label);});
            return;
        }
        if(action is not ("agent-cold" or "agent-exit"))throw new ArgumentException("R1 child mode");
        Store.Initialize(p);
        CharacterTrials.Cleanup(p,false);
        new Billing(p).Recover();
        new Billing(p,online:true).Recover();
        using var engine=new ModelCallExecutor(p,new Wire(p));
        var gateway=new ModelGateway(engine);
        Console.WriteLine(JsonSerializer.Serialize(gateway.Read()));
        // 不释放完成视图模拟异常退出，正常退出另测。
        if(action=="agent-exit")gateway.Dispose();
    }

    static async Task<TrialView> AgentBoot(Profile p,bool exit=false)
    {
        using var child=RevisionProcess(p,exit?"agent-exit":"agent-cold");
        try
        {
            var line=await child.StandardOutput.ReadLineAsync().WaitAsync(Limit);
            await child.WaitForExitAsync().WaitAsync(Limit);
            if(line==null || child.ExitCode!=0)throw new Exception("Agent cold start failed");
            return JsonSerializer.Deserialize<TrialView>(line)!;
        }
        finally {if(!child.HasExited)child.Kill();}
    }

    static async Task AgentCase(Profile p,string name,Action<bool,string> check)
    {
        var wire=new Wire(p);
        var sample=Path.Combine(p.Root,"Temp","trial.json");
        var book=new Agents(p).Read();
        ModelCall row;
        using(var engine=new ModelCallExecutor(p,wire))
        using(var gateway=new ModelGateway(engine))
        {
            var plan=gateway.Preview(new(book.Revision,"actor",Agents.Demo,"合成试聊","","ok",false,Guid.Empty));
            gateway.Start(plan.Quote.Request.Id,true);
            await wire.Measured.Task.WaitAsync(Limit);
            using var db=new Store(p.Database);
            row=db.ModelCalls.Single();
            using var tx=db.Database.BeginTransaction();
            if(name=="agent-stop")gateway.Stop(plan.Quote.Request.Id);
            wire.Resume.SetResult();
            try {await gateway.WaitAsync().WaitAsync(Limit);throw new Exception("Agent missing BUSY");}
            catch(SqliteException e) when(e.SqliteErrorCode==5){}
        }
        string path=ReceiptJournal.FileName(p,row.Id);
        var proof=JsonSerializer.Deserialize<ReceiptJournal.Evidence>(File.ReadAllBytes(path))!;
        check(proof.Final && proof.Usage==Usage && proof.Outcome==(name=="agent-stop"?"已取消":"成功"),
            "R1 "+name+" real final evidence");
        var initial=JsonSerializer.Deserialize<TrialTurn>(File.ReadAllBytes(sample))!;
        if(name=="agent-old")
            File.WriteAllText(sample,JsonSerializer.Serialize(initial with {State="draft",Usage=null,Outcome="结果不明",
                Reply=Reply,Notice="结果无效或配置已变化，仅保留草稿。"}));
        if(name=="agent-expired")
            File.WriteAllText(sample,JsonSerializer.Serialize(initial with {Started=DateTimeOffset.UtcNow.AddHours(-25)}));
        if(name=="agent-invalid")new Agents(p).Edit(new(book.Revision,"save",book.Items.Single(a=>a.Id=="actor") with {Name="另一配置"}));
        if(name=="agent-corrupt")File.WriteAllText(CallJournal.FileName(p,row.Id),"invalid");
        bool good=name is "agent" or "agent-clear" or "agent-old";
        bool waitingOk=true,terminalOk=true;
        for(int n=1;n<=3;n++)
        {
            bool locked=n==1 && name!="agent-clear";
            using var held=locked?File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None):null;
            var view=await AgentBoot(p);
            using var db=new Store(p.Database);
            var call=db.ModelCalls.Single();
            var entry=db.Charges(false).Single();
            var v=view.Turn;
            Console.WriteLine($"R1 {name} #{n} {call.Stage}/{call.ResultState} {entry.State} amount={entry.Amount} view={v?.State}/{v?.Outcome} meter={v?.Usage?.Input}/{v?.Usage?.Output} calls={Count(p)} notice={v?.Notice}");
            var totals=new Billing(p).Current().Today;
            check(call.Id==row.Id && call.ResultId==row.ResultId && call.OperationId==row.OperationId &&
                entry.Id==row.ChargeId && CallStore.Matches(call,entry,false) && !CallStore.NeedsReview(db,row.Id) &&
                !db.Charges(true).Any() && !db.ChatMessages.Any() && Count(p)==1 &&
                (locked?call.Stage=="sent" && entry.State=="sent" && entry.Tokens==null &&
                    totals.Held==entry.Details.Quote.Estimate && totals.Settled==0:
                    call.Stage=="finished" && entry.State=="settled" && entry.Tokens==Usage &&
                    totals.Held==0 && totals.Settled==entry.Amount && entry.Amount==entry.Details.Quote.Price.Cost(86,7,3)),
                $"R1 {name} single task, matching ledger #{n}");
            if(name=="agent-expired")terminalOk&=v==null && !File.Exists(sample);
            else if(locked)
                waitingOk=v?.Notice.Contains("解除占用")==true && !v.Notice.Contains("配置已变化") &&
                    view.BillingState=="sent" && File.Exists(sample) &&
                    JsonSerializer.Deserialize<TrialTurn>(File.ReadAllBytes(sample))!.State==(name=="agent-old"?"draft":"reserved");
            else
                terminalOk&=v?.Id==row.ChargeId && v.TaskId==row.Id && v.Started==initial.Started && view.BillingState=="settled" &&
                    view.Amount==entry.Amount && (good?call.ResultState=="candidate" && v.State=="completed" &&
                    v.Outcome=="成功" && v.Reply==Reply && v.Usage==Usage:v.State=="draft");
            if(n==3)Integrity(db,check);
        }
        check(terminalOk,"R1 "+name+" terminal view, body, usage and original deadline");
        check(waitingOk,"R1 "+name+" recoverable entry and actionable notice");
        if(good)
        {
            var final=await AgentBoot(p,true);
            check(final.Turn?.State=="completed" && !File.Exists(sample) &&
                !File.Exists(CallJournal.FileName(p,row.Id)) && Count(p)==1,"R1 "+name+" normal exit cleans completed copy");
        }
    }
}
