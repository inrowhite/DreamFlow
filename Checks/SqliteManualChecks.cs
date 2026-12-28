using System.Security.Cryptography;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;

static partial class SqliteReceiptChecks
{
    internal static async Task Manual(Profile parent,Action<bool,string> check,string? only=null)
    {
        var core=typeof(Store).Assembly.Location;
        Console.WriteLine($"R2 Core={core} SHA256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core)))}");
        var cases=new[]{("kill-early",1),("no-seal",6),("unknown",6),("kill-early",6)};
        if(only!=null && !cases.Any(c=>only==c.Item1+"-"+c.Item2))throw new ArgumentException("Unknown R2 case");
        foreach(var (name,output) in cases)
        {
            string label=name+"-"+output;
            if(only!=null && only!=label)continue;
            var p=Setup(parent,"r2-"+label);
            await StreamCase(p,name,(ok,s)=>check(ok,$"R2 {label} pending: {s}"));
            await ReconcileCase(p,label,output,check);
            if(only==null && label=="kill-early-6")await ManualGuards(parent,p,check);
        }
    }

    static bool Incomplete(Billing ledger)=>JsonSerializer.SerializeToElement(ledger.Report())
        .GetProperty("incomplete").GetBoolean();

    static async Task ReconcileCase(Profile p,string label,int output,Action<bool,string> check)
    {
        bool provisional=label!="unknown-6";
        var ledger=new Billing(p,online:true);
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var wire=new ChatContextChecks.Wire{Response=_=>throw new InvalidOperationException("unexpected POST")};
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(demo,online:live);
        using var start=new Store(p.Database);
        var original=start.Charges(true).Single();
        var task=start.ModelCalls.Single();
        var turn=start.ChatTurns.Single();
        var path=ReceiptJournal.FileName(p,task.Id);
        byte[]? bytes=provisional?File.ReadAllBytes(path):null;
        decimal paid=output==1?0.00015625m:0.0009375m;
        var manual=new Meter(36,output,null,Manual:true);
        var draft=chat.Page(turn.ConversationId).Progress!.Text;
        var fingerprint=CallPlan.Hash(new {task,turn,message=start.ChatMessages.Single(),version=start.ChatVersions.Single()});
        bool notices=true,views=true;
        void Audit(string phase,Charge expected)
        {
            using var db=new Store(p.Database);
            var row=db.ModelCalls.Single();
            var entry=db.Charges(true).Single();
            var current=db.ChatTurns.Single();
            var page=chat.Page(current.ConversationId);
            var receipt=JsonSerializer.Deserialize<CallReceipt>(row.Receipt!)!;
            var proof=new ReceiptJournal(db,p,row,entry).Read();
            bool pending=phase=="pending",review=CallStore.NeedsReview(db,row.Id),incomplete=Incomplete(ledger);
            var totals=ledger.Current();
            var progress=page.Progress;
            string prefix=$"R2 {label} {phase}";
            Console.WriteLine($"{prefix} state={entry.State} manual={entry.Tokens?.Manual} paid={entry.Amount} held={totals.Today.Held} review={review} incomplete={incomplete} usage={page.Usage!=null} progress={progress?.State} retry={progress?.CanRetry} calls={Count(p)} notice={progress?.Notice}");
            check(entry==expected && entry.Id==original.Id && entry.Day==original.Day && entry.Snapshot==original.Snapshot &&
                entry.Outcome==original.Outcome && entry.DurationMs==original.DurationMs && CallStore.Matches(row,entry,true) &&
                (pending?entry is {State:"pending",Amount:null,Usage:null}:entry.State=="settled" && entry.Amount==paid && entry.Tokens==manual) &&
                totals.Today==totals.Month && totals.Today==new Totals(pending?0:paid,pending?0.08m:0,pending?0:36+output,0,pending?1:0) &&
                !db.Charges(false).Any() && !Incomplete(demo.Ledger),prefix+" original price, single settlement and hold");
            check(receipt.Usage==null && !File.Exists(path+".seal") && (provisional
                ? proof is {Format:2,Online:true,Final:false,Usage:{Input:36,Output:1}} && proof.Proof==receipt.FirstProof &&
                    proof.Receipt()==receipt && File.ReadAllBytes(path).SequenceEqual(bytes!)
                : proof==null && !File.Exists(path) && receipt.FirstProof==null),prefix+" evidence retained");
            check(fingerprint==CallPlan.Hash(new {task=row,turn=current,message=db.ChatMessages.Single(),version=db.ChatVersions.Single()}) &&
                row is {Stage:"finished",ResultState:"draft"} && page.Items is [{Sequence:1,Mine:true,Version:1}] &&
                page.Items[0].Id==turn.MessageId && page.Room.History==0 && !db.ChatChanges.Any() &&
                !db.ChatMessages.Any(m=>m.ResultId==task.ResultId) && Count(p)==1 && wire.Count==0,
                prefix+" stable ResultId, draft, no adoption or redispatch");
            views&=!review && !incomplete && page.Usage is {} usage && usage.State==entry.State &&
                usage.Tokens==entry.Tokens && usage.Amount==entry.Amount && progress is {State:"failed",CanRetry:true} &&
                progress.Charge==entry.State && progress.Text==draft;
            if(!pending)notices&=progress?.Notice.Contains("已手动核对")==true &&
                !progress.Notice.Contains("请保留预留") && !progress.Notice.Contains("请核对用量");
            Integrity(db,check);
        }
        Audit("pending",original);
        // 核对时跨日，保留原会话的预算修订。预算变化失效另行验证。
        var paying=label=="no-seal-6"?new Billing(p,()=>original.Details.Started.AddDays(1),true):ledger;
        var settled=paying.Reconcile(original.Id,new(36,output,null));
        Audit("manual",settled);
        if(label=="no-seal-6")check(paying.Current().Today==new Totals(0,0,0,0,0),"R2 no next-day charges");
        for(int n=1;n<=2;n++)
        {
            await Cold(p);
            Audit("cold"+n,settled);
        }
        try {ledger.Reconcile(original.Id,new(12,34,null));throw new Exception("duplicate paid");}
        catch(CatalogError){using var db=new Store(p.Database);check(db.Charges(true).Single()==settled,"R2 "+label+" refuses second payment");}
        check(views,"R2 "+label+" no false conflict, usage visible, original retry eligibility");
        check(notices,"R2 "+label+" reconciled notice");
    }
}
