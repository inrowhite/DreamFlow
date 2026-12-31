using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LifeAutomationCommand(Guid BranchId,string Version,string Action,Guid[]? Rooms=null,
    int IntervalSeconds=0,string? Model=null,bool Confirmed=false);
public record LifeControl(string Version,string State,Guid[] Rooms,int IntervalSeconds,bool CanStart,
    decimal Daily,decimal Monthly,decimal DayHeld,decimal MonthHeld,decimal DaySpent,decimal MonthSpent,
    string? Next,string? Last,Guid? Generation);

public sealed partial class LifeService
{
    // 桌面资料库已经有跨进程租约。进程内额外防止多个服务在同一库签发持续授权。
    // 所有者、授权和控制命令都由与请求预留、发送、落库相同的 Writes.Gate 串行化。
    static readonly Dictionary<string,LifeService> owners=new(StringComparer.OrdinalIgnoreCase);
    string Library=>Path.GetFullPath(profile.Database);
    Guid version=Guid.NewGuid();
    volatile bool disposed;
    bool paused;
    string? lastActivity;
    decimal blockedEstimate;

    void CheckOwner()
    {
        if(disposed || owners.TryGetValue(Library,out var current) && current!=this)
            throw new CatalogError("本资料库已有自动互动服务，或当前服务正在退出。");
    }

    void ReleaseOwner()
    {
        if(owners.GetValueOrDefault(Library)==this)owners.Remove(Library);
    }

    // 刻意排除聊天游标、经历与提示文本。正常送达不会使授权失效，改动授权范围则须重新核对。
    internal static string BindScope(Store db,LifeScope scope,IEnumerable<Guid> rooms)
    {
        var ids=rooms.Order().ToArray();
        var group=db.GroupRevisions.Where(r=>ids.Contains(r.ConversationId))
            .GroupBy(r=>r.ConversationId).Select(g=>g.OrderByDescending(r=>r.Number).First()).ToArray()
            .OrderBy(g=>g.ConversationId).Select(g=>new{g.Id,model=Model(db,$"group.target.{g.Id:N}")?.Revision});
        return CallPlan.Hash(new {
            scope.World.Revision,branch=scope.Branch.Revision,
            settings=db.Set<LifeSetting>().Find(scope.Branch.Id)?.Revision,
            world=Model(db,$"chat.world.{scope.World.Id:N}")?.Revision,
            actors=scope.Actors.Select(a=>new{a.Id,model=Model(db,$"chat.actor.{a.Id:N}")?.Revision,
                card=Archives.Epoch(db,"card",db.CardRevisions.Find(a.CardRevisionId!.Value)!.CardId)}),
            group,rooms=ids.Select(id=>new{id,epoch=db.Set<LifeRoomEpoch>().Find(id)?.Revision,
                chat=Archives.Epoch(db,"private",id),group=Archives.Epoch(db,"group",id),
                model=Model(db,$"chat.room.{id:N}")?.Revision})
        });
    }

    LifeControl Control(Store db,LifeScope? scope,ClockTarget clock,DateOnly day,out string reason)
    {
        var grant=authority;
        bool current=scope!=null && grant!=null && (paused || grant.Enabled) && grant.Matches(db,scope);
        var ledger=simulation.Ledger;
        var budget=ledger.Settings(db);
        var (today,month)=ledger.Usage(db,day);
        bool pending=db.Settings.Find("simulation.review")?.Value=="true" || db.Charges(false).Any(c=>c.State=="pending");
        string? blocker=scope==null?"请先选定一个生活分支。":
            clock.Sleeping || db.ClockRecoveryPending?"请先核对挂起的时钟。":
            scope.Clock.Paused?"请先恢复分支时钟。":
            scope.Clock.Mode!="real"?"请先将时钟设为现实时间。":
            !simulation.IsLocalSimulation?"当前执行器不支持本地自动互动。":
            pending?"模拟用量待核对。请先在用量页核对账本。":
            budget.BackgroundLimit<=0?"请到模拟用量与预算设置每日后台次数上限。":
            today.Background>=budget.BackgroundLimit?"今日后台请求次数已达上限，明日重新核对。":
            today.Settled+today.Held>=budget.Daily?"今日模拟预算已达上限，请核对用量与预留。":
            month.Settled+month.Held>=budget.Monthly?"本月模拟预算已达上限，请核对用量与预留。":
            budget.Currency!="CNY" && budget.CnyPerUsd==null?"请先设置模拟账本汇率。":null;
        var rooms=current?grant!.Rooms.Order().ToArray():[];
        var policies=current?Settings(db,scope!.Branch.Id).Policies:null;
        bool capped=current && rooms.All(r=>db.Set<LifeDelivery>().Count(d=>d.RoomId==r && d.Day==day)>=
            policies!.GetValueOrDefault(r,new(r)).Limit);
        if(capped)blocker??="所选会话今日主动消息已达上限，时钟和待办仍继续。";
        if(current && (today.Settled+today.Held+blockedEstimate>budget.Daily ||
            month.Settled+month.Held+blockedEstimate>budget.Monthly))
            blocker??="剩余模拟预算不足以完成上次估价，请核对日月限额和预留。";
        string state=!current?(grant!=null || held!=null?"invalid":"off"):
            paused?"paused":pending?"pending":blocker!=null?"limited":"running";
        reason=state switch {
            "invalid"=>held??"分支、时钟、会话、人物或预算已变化。请重新核对并开启。",
            "paused"=>blocker??"自动互动已暂停。恢复前请核对范围，错过的机会不会补发。",
            "running" when grant!.Anchor==null=>"仅在本次隔离环境运行，已禁用真实请求。",
            "running"=>"仅使用本地模拟，不外发。关闭窗口后继续，完全退出后授权失效。",
            _=>blocker??"请在作者管理中选择会话并确认本地模拟。"
        };
        // 已授权时控制权只与本次签发绑定，送达首条后仍能用原按钮停止。
        var stamp=CallPlan.Hash(new{version,clock.Revision,budget=budget.Revision,
            basis=current?null:scope?.Stamp,current});
        long? next=current && !paused?db.Set<LifeJob>().Where(j=>j.BranchId==clock.BranchId &&
            j.Background && j.ClockRevision==clock.Revision && j.Kind=="opportunity" && j.State=="ready")
            .Min(j=>(long?)j.Wake):null;
        return new(stamp,state,rooms,current?(int)grant!.Interval.TotalSeconds:300,
            !disposed && blocker==null && (!current || paused),budget.Daily,budget.Monthly,
            today.Held,month.Held,today.Settled,month.Settled,
            next.HasValue?new DateTime(next.Value).ToString(Calendar,Invariant):null,
            current?lastActivity:null,current?grant!.Session:null);
    }

    void Launch(LifeAuthority grant)
    {
        CheckOwner();
        owners[Library]=this;
        authority=grant;
        paused=false;
        lastActivity=null;
        blockedEstimate=0;
        held=null;
        previousSource=null;
        var prior=worker;
        worker=Task.Run(async ()=>{
            if(prior!=null)await prior;
            await Direct(grant);
        });
    }

    static Guid[] StopBackground(Store db,LifeAuthority grant)
    {
        var rows=db.Set<LifeJob>().Where(j=>j.Background && j.BranchId==grant.Branch && j.ClockRevision==grant.Generation &&
            (j.State=="ready" || j.State=="running" || j.State=="delivering")).ToArray();
        foreach(var row in rows)LifeQueue.Stop(db,row,row.Kind=="speak"?"cancelled":"skipped");
        return rows.Where(j=>j.TaskId!=null).Select(j=>j.TaskId!.Value).ToArray();
    }

    public void SuspendAutomation()
    {
        lock(Writes.Gate)
        {
            if(disposed || authority==null)return;
            authority.Revoke();
            paused=false;
            version=Guid.NewGuid();
            held="时钟已挂起或程序正在退出。恢复后请重新核对并开启。";
        }
        Wake();
    }

    public LifeStatus Automation(LifeAutomationCommand command)
    {
        Guid[] stop=[];
        lock(Writes.Gate)
        {
            CheckOwner();
            var before=ReadStatus();
            var control=before.Control;
            var prior=authority;
            if(command==null || before.BranchId!=command.BranchId || command.Version!=control.Version ||
                prior is {Anchor:null} || command.Action!="start" &&
                (command.Rooms!=null || command.Model!=null || command.IntervalSeconds!=0))throw Outdated();
            Guid[] rooms;
            int seconds;
            switch(command.Action)
            {
                case "start" when control.CanStart && control.Generation==null && command.Confirmed &&
                    command.Model=="local" && command.Rooms is {Length:>0 and <=64} requested &&
                    command.IntervalSeconds is 30 or 60 or 300 or 900 or 1800 or 3600:
                    rooms=requested.ToArray();
                    seconds=command.IntervalSeconds;
                    break;
                case "resume" when control.State=="paused" && control.CanStart && command.Confirmed:
                    rooms=control.Rooms;
                    seconds=control.IntervalSeconds;
                    break;
                case "pause" when control.Generation!=null && !paused && !command.Confirmed:
                case "revoke" when control.Generation!=null && !command.Confirmed:
                    rooms=[];
                    seconds=0;
                    break;
                default:throw new CatalogError("请核对分支、所选会话、本地模拟、间隔与额度后再确认。");
            }
            LifeAuthority? grant=null;
            if(rooms.Length!=0)
            {
                if(!simulation.IsLocalSimulation || rooms.Contains(Guid.Empty) || rooms.Distinct().Count()!=rooms.Length)
                    throw Outdated();
                grant=new LifeAuthority(simulation,command.BranchId,before.Revision,Agents.Demo,rooms,
                    TimeSpan.FromSeconds(seconds),localSession:true);
            }
            stop=Writes.Run(profile,db=>{
                var cancelled=prior==null?Array.Empty<Guid>():StopBackground(db,prior);
                if(grant!=null)
                {
                    var scope=Scope(db,grant.Branch);
                    if(!grant.Current(db,scope))throw Outdated();
                    var selected=LifeChat.Rooms(db,scope.Branch.Id).Where(r=>rooms.Contains(r.Id)).ToArray();
                    var settings=Settings(db,grant.Branch);
                    if(selected.Length!=rooms.Length || selected.Any(r=>settings.Policies.GetValueOrDefault(r.Id,new(r.Id))
                        is {Enabled:false} or {Quiet:true} or {Limit:0}))
                        throw new CatalogError("会话不可用、已免打扰或未允许主动发言。请重新选择。");
                    if(selected.Any(r=>RoomModel(db,r) is {} model && model!=Agents.Demo ||
                        r.Actors.Any(id=>Personal(db,settings,id).Model is {} actor && actor!=Agents.Demo)))
                        throw new CatalogError("所选会话或人物指定了其他模型，无法使用本地模拟。");
                    foreach(var id in rooms)ScheduleNext(db,scope,grant,id,"opportunity",scope.Clock.StoryTicks);
                    ScheduleNext(db,scope,grant,grant.Branch,"note",scope.Clock.StoryTicks);
                }
                return cancelled;
            });
            prior?.Revoke();
            version=Guid.NewGuid();
            if(grant!=null)Launch(grant);
            else
            {
                paused=command.Action=="pause";
                if(!paused)
                {
                    authority=null;
                    held=null;
                    lastActivity=null;
                    ReleaseOwner();
                }
            }
        }
        // 调度任务已在事务中取消，授权也已作废。执行器可能仍在持锁登记任务，
        // 不在托盘线程等候它，发送和提交各自仍须重验授权。
        foreach(var task in stop)_=Task.Run(()=>simulation.Stop(task));
        Wake();
        _=Notify();
        return Status();
    }
}
