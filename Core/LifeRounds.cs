using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record LifeRound(Guid Id,Guid BranchId,Guid ActorId,Guid RoomId,string State,int Delivered,
    bool Background,bool CanStop,string Notice,bool Pending);
public record LifeQueueStatus(int Waiting,int Running,int Skipped,string? Next);

public sealed partial class LifeService
{
    static bool Active(string state)=>state is "ready" or "running" or "delivering";

    static LifeRound? Round(Store db,LifeScope scope,LifeJob job,LifeRoom[] rooms)
    {
        if(job.Kind!="speak" || job.ActorId is not Guid actor || job.RoomId is not Guid room ||
            scope.Branch.Id!=job.BranchId || job.ClockRevision!=scope.Target.Revision ||
            db.Set<LifeRun>().Find(job.Id) is not {MaxLines:>0} run ||
            !scope.Actors.Any(i=>i.Id==actor && i.Control=="agent") ||
            !rooms.Any(r=>r.Id==room && r.Actors.Contains(actor)))return null;
        bool active=Active(job.State);
        if(active && (run.Expected!=scope.Stamp || scope.Clock.Paused || scope.Target.Sleeping || db.ClockRecoveryPending))return null;
        var call=job.TaskId is Guid task?db.ModelCalls.Find(task):null;
        var charge=call==null?null:db.Charges(call.OnlineChargeId!=null).Find(call.ChargeId);
        int count=db.Set<LifeDelivery>().Count(d=>d.OperationId==job.Id);
        bool pending=charge?.State=="pending" || call?.Sent!=null && charge?.Amount==null && !active;
        var message=active
            ? (count==0?"正在等待发言。":$"已送达 {count} 条，正在等待后续发言。")
            : job.State=="done" ? (count==0?"本次选择保持沉默。":$"已送达 {count} 条消息。")
            : (count>0?$"部分送达，已送达 {count} 条，其余不再发送。":call?.Sent==null?"请求未发送。":"请求已发出，未送达消息。")+
              (job.State=="cancelled"?"本轮已停止。":run.Reason!=""?run.Reason:"原轮次已失效。");
        if(pending)message+="用量待核，请先查账。";
        else if(charge?.State=="settled")message+="本次用量已结算。";
        return new(job.Id,job.BranchId,actor,room,job.State,count,job.Background,active,message,pending);
    }

    // 只向作者返回当前授权下的操作元数据，不序列化请求、候选或回复原文。
    static LifeRound[] Rounds(Store db,LifeScope scope,LifeRoom[] rooms)
    {
        var jobs=db.Set<LifeJob>().Where(j=>j.BranchId==scope.Branch.Id && j.ClockRevision==scope.Target.Revision &&
            j.Kind=="speak").OrderByDescending(j=>j.Created).ThenBy(j=>j.Id);
        var current=jobs.Where(j=>j.State=="ready" || j.State=="running" || j.State=="delivering").ToArray();
        var recent=jobs.Where(j=>j.State!="ready" && j.State!="running" && j.State!="delivering").Take(12).ToArray();
        return current.Concat(recent).Select(j=>Round(db,scope,j,rooms)).OfType<LifeRound>().ToArray();
    }

    public async Task<LifeResult> ConfirmForPanel(LifeApproval approval)
    {
        // 只有本次实际领取了票据，才能把失败投影为该轮的终态。其他重复确认仍然拒绝。
        Guid? branch=null;
        try{return await Take(approval,b=>branch=b);}
        catch(CatalogError original) when(branch.HasValue)
        {
            LifeView view;
            try{view=Read(branch.Value,"author");}
            catch(CatalogError){throw new CatalogError(original.Message);}
            if(view.Rounds.FirstOrDefault(r=>r.Id==approval.Id && !r.CanStop) is not {} row)throw;
            return new(row.Notice,null,view.Stamp,row.RoomId,row);
        }
    }

    static LifeQueueStatus QueueStatus(Store db,LifeScope scope)
    {
        var id=scope.Branch.Id;
        var visible=Events(db,scope,scope.User.Id).Items.Select(i=>i.Id).ToArray();
        var rooms=LifeChat.Rooms(db,id).Select(r=>r.Id).ToArray();
        var rows=db.Set<LifeJob>().Where(j=>j.BranchId==id && (
            j.Kind=="appointment" && visible.Contains(j.Source) ||
            j.ClockRevision==scope.Target.Revision && j.RoomId!=null && rooms.Contains(j.RoomId.Value)));
        var now=scope.Clock.StoryTicks;
        var waiting=rows.Where(j=>j.State=="waiting" || j.State=="ready" && j.Wake>now);
        var next=waiting.Min(j=>(long?)j.Wake);
        return new(waiting.Count(),rows.Count(j=>j.State=="ready" && j.Wake<=now || j.State=="running" || j.State=="delivering"),
            rows.Count(j=>j.State=="skipped"),next is long ticks && ticks<=DateTime.MaxValue.Ticks ?
                new DateTime(ticks).ToString(Calendar,Invariant):null);
    }
}
