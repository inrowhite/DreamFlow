using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace DreamFlow.Core;

public record Suggestion(string Key,string Before,string After,string State,string? Original);
public record CreationStatus(Guid TaskId,Guid ResultId,CallPurpose Purpose,string Service,string Model,bool Online,
    string Stage,string Notice,string Billing,string Currency,decimal Estimate,decimal? Amount,Suggestion[] Items,
    string[] Accepted,DateTimeOffset Created,bool Dismissed,string[]? NotShared);
public record PriorText(string Key,string Text);
public record UndoFill(Guid Id,Guid Revision,Guid ResultId,PriorText[] Items);

public sealed partial class CreationStudio
{
    ModelCallExecutor Engine(ModelCall call) => call.OnlineChargeId.HasValue?live:demo;

    public void Stop(Guid id,Guid task)
    {
        using var db=new Store(profile.Database);
        if(db.CreationJobs.Find(task)?.DraftId!=id) throw Changed();
        Engine(db.ModelCalls.Find(task)!).Stop(task);
    }

    static string[] Accepted(CreationJob job) => job.Accepted.Split(',',StringSplitOptions.RemoveEmptyEntries);
    static bool Valid(Store db,CreationJob job,CallResult result,bool reselect=false)
    {
        var attempt=result.Charge.Details;
        var origin=attempt.Origin!;
        return result.Task.ResultState==(reselect?"applied":"candidate") && result.Task.Id==job.Id &&
            result.Body.State==BodyState.Available && result.Receipt?.Outcome=="成功" &&
            CallPlan.Current(db,origin.Owner,attempt.Quote) &&
            (reselect?CanReselect(db,job,origin):Current(db,origin));
    }

    public CreationStatus[] Results(Guid id)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        var m=Content(Draft(db,id));
        var list=new List<CreationStatus>();
        foreach(var job in db.CreationJobs.Where(j=>j.DraftId==id).ToArray())
        {
            var call=db.ModelCalls.Find(job.Id)!;
            var result=Engine(call).Store.Read(db,job.Id);
            var charge=result.Charge;
            var quote=charge.Details.Quote;
            var c=Contract(job);
            bool paths=c.Input.Purpose==CallPurpose.Directions;
            string notice=Engine(call).InterruptedCall(call)?ModelCallExecutor.Interrupted:result.Receipt?.Notice??"";
            var items=new List<Suggestion>();
            var accepted=Accepted(job);
            bool history=paths && call.ResultState=="applied";
            if(!job.Dismissed && call.Stage=="finished" && (history || call.ResultState!="applied"))
            {
                if(result.Body.State!=BodyState.Available && result.Receipt?.Outcome=="成功")
                    notice=result.Body.Notice;
                else if(result.Receipt?.Outcome!="成功")
                {
                    if(result.Reply.Length>0 && notice.StartsWith("输出未完成"))
                        notice=CreationOutput.Parse(result.Reply,c).Warning is {Length:>0} error?error:notice;
                }
                else if(!history && !Valid(db,job,result)) notice="来源、权限或配置已变化，建议已失效。";
                else
                {
                    var output=CreationOutput.Parse(result.Reply,c);
                    bool readOnly=history && !Valid(db,job,result,true);
                    notice=readOnly?"灵感、档位、来源或授权已变化，仅供回看。":output.Warning;
                    var original=job.Original==null?null:JsonSerializer.Deserialize<Dictionary<string,string>>(job.Original);
                    foreach(var (key,after) in output.Items)
                    {
                        string field=paths?"direction":key;
                        var state=history?(readOnly?"readonly":"ready"):accepted.Contains(key)?"accepted":
                            c.Baseline[key]!=m.Fingerprint(field)?"conflict":m.Text(field)==after?"same":"ready";
                        items.Add(new(key,m.Text(field),after,state,state=="conflict"?original?.GetValueOrDefault(key):null));
                    }
                }
            }
            list.Add(new(job.Id,call.ResultId,c.Input.Purpose,quote.Service,quote.Request.Model,call.OnlineChargeId!=null,
                call.Stage,notice,charge.State,quote.Price.Accounting,quote.Estimate,charge.Amount,items.ToArray(),accepted,call.Created,job.Dismissed,c.NotShared));
        }
        return list.OrderByDescending(x=>x.Created).ToArray();
    }

    // 一个桌面窗口同时只编辑一稿。仅保存最后一次填入的摘要，旧文字留在当前编辑页内存。
    string? undoDigest;
    static Manuscript ClearConfirmations(Manuscript m) => m.Archive is { } archive
        ? m with {Archive=archive with {ConfirmKnowledge=false,ConfirmService=false}} : m;

    public DraftEdit Undo(UndoFill change) => Writes.Run(profile,db=>{
        var row=Draft(db,change.Id);
        Match(row,change.Revision);
        TargetCurrent(db,row);
        if(change.Items is not {Length:>0 and <=8} || CallPlan.Hash(change)!=Volatile.Read(ref undoDigest))
            throw new CatalogError("无法核对上次填入，请对照原文手动恢复。");
        var text=Content(row);
        foreach(var item in change.Items) text=text.Replace(item.Key,item.Text);
        // 只还原文字，不复活已处理的候选、旧知情范围或服务授权，也不回滚费用。
        return View(Update(db,row,ClearConfirmations(text),row.DirectionSource));
    });

    // 文件在写事务外读取并校验摘要。事务内核对同一收件、同一草稿和每个选中组的基线。
    public DraftEdit Decide(CreationDecision decision)
    {
        CallResult? result=null;
        using(var db=new Store(profile.Database))
        {
            var call=db.ModelCalls.SingleOrDefault(c=>c.ResultId==decision.ResultId)??throw Changed();
            if(db.CreationJobs.Find(call.Id)?.DraftId!=decision.Id || call.Stage!="finished") throw Changed();
            if(!decision.Dismiss) result=Engine(call).Store.Read(call.Id);
        }
        Guid? clear=null;
        string? receipt=null;
        var view=Writes.Run(profile,db=>{
            var row=Draft(db,decision.Id);
            var call=db.ModelCalls.Single(c=>c.ResultId==decision.ResultId);
            var job=db.CreationJobs.Find(call.Id)!;
            if(job.DraftId!=row.Id) throw Changed();
            if(decision.Dismiss)
            {
                Dismiss(db,job,call);
                clear=job.Id;
                return View(row);
            }
            var keys=decision.Keys;
            if(keys is not {Length:>0} || keys.Distinct().Count()!=keys.Length) throw new CatalogError("请选择有效的建议。");
            var c=Contract(job);
            bool paths=c.Input.Purpose==CallPurpose.Directions;
            var prior=Accepted(job);
            bool reselect=paths && prior.Length>0;
            if(!paths && keys.All(prior.Contains) || reselect && keys.SequenceEqual(prior) &&
                (!decision.ReplaceDirection || decision.Revision!=row.Revision)) return View(row);
            Match(row,decision.Revision);
            if(reselect!=decision.ReplaceDirection || job.Dismissed || call.ResultState!=(reselect?"applied":"candidate") ||
                result!.Task.Receipt!=call.Receipt || !Valid(db,job,result,reselect))
                throw new CatalogError("候选正文不可用或实际来源已变化，请重新核对。");
            var output=CreationOutput.Parse(result.Reply,c);
            var before=Content(row);
            var m=before;
            if(keys.Any(k=>k==null || !output.Items.ContainsKey(k) || !reselect &&
                (prior.Contains(k) || c.Baseline[k]!=m.Fingerprint(paths?"direction":k))))
                throw new CatalogError("选中项目已修改或已采纳，请刷新差异。手稿未被替换。");
            Checkpoint?.Invoke("before-adopt");
            if(paths) m=m.Replace("direction",string.Join("\n",keys.Select(k=>output.Items[k])));
            else
            {
                foreach(var key in keys) m=m.Replace(key,output.Items[key]);
                // 只有被替换首段原来涉及授权时才需重核，不能使另一组合法参考无故失效。
                if(before.Archive is { } source && keys.Any(k=>source.Fragments.FirstOrDefault(f=>f.Section==k)
                    is {ProviderId:not null} or {Visibility:"public" or "private"}))
                    m=ClearConfirmations(m);
            }
            var next=Update(db,row,m,paths?call.Id:row.DirectionSource);
            if(!paths)
            {
                receipt=CallPlan.Hash(new UndoFill(row.Id,next.Revision,decision.ResultId,
                    keys.Select(k=>new PriorText(k,before.Text(k))).ToArray()));
            }
            var accepted=paths?keys:prior.Concat(keys).ToArray();
            db.Entry(job).Property(j=>j.Accepted).CurrentValue=string.Join(',',accepted);
            if(paths || accepted.Length==output.Items.Count)
            {
                db.Entry(call).Property(t=>t.ResultState).CurrentValue="applied";
                db.Entry(job).Property(j=>j.Original).CurrentValue=null;
                if(!paths) clear=job.Id;
            }
            if(Checkpoint!=null) { db.SaveChanges(); Checkpoint("adopting"); }
            return View(next);
        });
        if(receipt!=null) Volatile.Write(ref undoDigest,receipt);
        Checkpoint?.Invoke("adopted");
        if(clear is Guid task) CallJournal.Remove(CallJournal.FileName(profile,task));
        return view;
    }
}
