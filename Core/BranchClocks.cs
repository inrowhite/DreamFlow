using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ClockSettings(string Label,string Mode,string Offline,string? Story);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ClockCommand(Guid Revision,Guid? ActiveId,Guid? ActiveWorldRevision,Guid BranchId,
    Guid WorldId,Guid WorldRevision,Guid BranchRevision,string Action,ClockSettings? Settings=null);

public record ClockChoice(Guid Id,Guid WorldId,string World,string Name,Guid WorldRevision,Guid BranchRevision,
    string Label,string Mode,string Offline,bool Paused,string? Story,string Notice);

public record ClockView(Guid Revision,Guid? ActiveId,bool Sleeping,ClockChoice[] Choices)
{
    public ClockCommand Command(Guid branchId,string action,ClockSettings? settings=null)
    {
        var item=Choices.Single(c=>c.Id==branchId);
        return new(Revision,ActiveId,Choices.SingleOrDefault(c=>c.Id==ActiveId)?.WorldRevision,
            item.Id,item.WorldId,item.WorldRevision,item.BranchRevision,action,settings);
    }
}

public sealed class BranchClocks(Profile profile)
{
    const string Format="yyyy-MM-dd'T'HH:mm:ss";
    readonly TimeProvider time=profile.ClockTime;
    bool started;
    // 同一资料库租约内的归档命令也要看到尚未落盘的挂起通知。不同库之间不共享切点。
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Profile,Point> pending=new();
    internal static bool RecoveryPending(Profile profile)=>pending.TryGetValue(profile,out _);
    Point? MissedSuspend=>pending.TryGetValue(profile,out var cut)?cut:null;

    sealed record Point(long Utc,long Stamp);
    static Point Now(TimeProvider source)=>new(source.GetUtcNow().UtcTicks,source.GetTimestamp());

    static BranchClock At(BranchClock value,Point now,TimeProvider source,bool offline=false)
    {
        // 运行时使用单调时间，睡眠和冷启动只读取 UTC 基准，故事日期永不经时区转换。
        long elapsed=0;
        string notice=value.Notice;
        if(!value.Paused && value.Mode=="real" && (!offline || value.Offline=="advance"))
        {
            elapsed=offline?now.Utc-value.UtcTicks:source.GetElapsedTime(value.Stamp,now.Stamp).Ticks;
            if(elapsed<0 || elapsed>TimeSpan.TicksPerDay*366)
            {
                elapsed=0;
                notice="检测到异常时间间隔，已保留上次时点。请核对故事时间。";
            }
        }
        var overflow=elapsed>DateTime.MaxValue.Ticks-value.StoryTicks;
        return value with {
            StoryTicks=overflow?DateTime.MaxValue.Ticks:value.StoryTicks+elapsed,
            // 回拨后再校时，已结算过的 UTC 区间不能第二次作为离线时间计入。
            UtcTicks=Math.Max(now.Utc,value.UtcTicks),Stamp=now.Stamp,Paused=value.Paused || overflow,
            Notice=overflow?"故事时间已到上限。请重设时间后恢复。":notice
        };
    }

    internal static BranchClock? Current(Store db,ClockTarget target)
    {
        if(target.BranchId is not Guid id)return null;
        var clock=db.BranchClocks.Find(id)??throw new InvalidDataException();
        return target.Sleeping || db.ClockRecoveryPending?clock:At(clock,Now(db.ClockTime),db.ClockTime);
    }

    public ClockView Read()
    {
        using var db=new Store(profile.Database){ClockTime=time};
        using var snapshot=db.ReadSnapshot();
        var target=db.ClockTargets.Single();
        var cut=MissedSuspend;
        var current=cut!=null && target.BranchId is Guid id ?
            At(db.BranchClocks.Find(id)!,cut,time) with {Notice="挂起保存失败，请在托盘菜单重试唤醒。"} : Current(db,target);
        var rows=(from b in db.Branches.AsNoTracking()
                  join w in db.Worlds on b.WorldId equals w.Id
                  where b.Purpose=="life" && !w.Archived
                  orderby w.Created,w.Id,b.Name,b.Id
                  select new {branch=b,world=w,Title=db.WorldRevisions.Where(v=>v.WorldId==w.Id)
                      .OrderByDescending(v=>v.Number).First().Name}).ToArray();
        var saved=db.BranchClocks.AsNoTracking().ToDictionary(x=>x.Id);
        var choices=rows.Select(row=>{
            var b=row.branch;
            var state=target.BranchId==b.Id?current:saved.GetValueOrDefault(b.Id);
            return new ClockChoice(b.Id,b.WorldId,row.Title,b.Name,row.world.Revision,b.Revision,
                state?.Label??"",state?.Mode??"real",state?.Offline??"advance",state?.Paused??false,
                state==null?null:new DateTime(state.StoryTicks).ToString(Format,CultureInfo.InvariantCulture),state?.Notice??"");
        }).ToArray();
        if(current!=null && !choices.Any(c=>c.Id==current.Id))throw new InvalidDataException();
        return new(target.Revision,target.BranchId,target.Sleeping || cut!=null,choices);
    }

    static CatalogError Changed()=>new("生活分支或后台状态已变化，请重新核对。");
    static BranchClock Configure(BranchClock? prior,Branch branch,ClockSettings? settings,Point now)
    {
        if(settings==null)return prior??throw new CatalogError("请先设置故事时间。");
        if(settings.Label is null or {Length:>40} || settings.Label.Any(char.IsControl) ||
            settings.Mode is not ("real" or "frozen") || settings.Offline is not ("advance" or "freeze"))
            throw new CatalogError("请核对时钟显示名、模式和离线策略。");
        long story=prior?.StoryTicks??0;
        if(settings.Story!=null || prior==null)
        {
            if(!DateTime.TryParseExact(settings.Story,[Format,"yyyy-MM-dd'T'HH:mm"],CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var value))throw new CatalogError("请填写有效的故事日期与时间。");
            story=value.Ticks;
        }
        return new(branch.Id,branch.WorldId,"life",settings.Label.Trim(),settings.Mode,settings.Offline,
            prior?.Paused??false,story,settings.Story==null?Math.Max(now.Utc,prior!.UtcTicks):now.Utc,
            now.Stamp,settings.Story==null?prior?.Notice??"":"");
    }

    public ClockView Apply(ClockCommand command)
    {
        Writes.Run(profile,db=>{
            var target=db.ClockTargets.Single();
            if(!started || MissedSuspend!=null || target.Sleeping || command.Revision!=target.Revision || command.ActiveId!=target.BranchId ||
                db.Branches.Find(command.BranchId) is not {Purpose:"life"} branch || command.WorldId!=branch.WorldId ||
                branch.Revision!=command.BranchRevision || db.Worlds.Find(branch.WorldId) is not {Archived:false} world ||
                world.Revision!=command.WorldRevision)throw Changed();
            var old=target.BranchId is Guid id?db.BranchClocks.Find(id):null;
            if(old!=null && (db.Worlds.Find(old.WorldId) is not {Archived:false} active ||
                active.Revision!=command.ActiveWorldRevision))throw Changed();
            var now=Now(time);
            var same=branch.Id==target.BranchId;
            var stored=db.BranchClocks.Find(branch.Id);
            var value=same?At(stored!,now,time):stored;
            Guid? selected=target.BranchId;
            switch(command.Action)
            {
                case "select" when !same:
                    if(old!=null)db.Entry(old).CurrentValues.SetValues(At(old,now,time));
                    value=Configure(value,branch,command.Settings,now);
                    value=value with {UtcTicks=Math.Max(value.UtcTicks,now.Utc),Stamp=now.Stamp};
                    selected=branch.Id;
                    break;
                case "save" when command.Settings!=null:
                    value=Configure(value,branch,command.Settings,now);
                    break;
                case "pause" when same && command.Settings==null && value is {Paused:false}:
                    value=value with {Paused=true};
                    break;
                case "resume" when same && command.Settings==null && value is {Paused:true}:
                    value=value with {Paused=false};
                    break;
                case "clear" when same && command.Settings==null:
                    selected=null;
                    break;
                default:throw Changed();
            }
            if(stored==null)db.BranchClocks.Add(value!);
            else db.Entry(stored).CurrentValues.SetValues(value!);
            db.Entry(target).CurrentValues.SetValues(target with {BranchId=selected,Revision=Guid.NewGuid()});
            return true;
        });
        return Read();
    }

    internal static void Archive(Store db,Guid world)
    {
        if(!db.HasClocks)return;
        var target=db.ClockTargets.Single();
        if(target.BranchId is not Guid id || db.BranchClocks.Find(id) is not {} clock || clock.WorldId!=world)return;
        if(db.ClockRecoveryPending)throw new CatalogError("后台时钟尚未恢复，请先在托盘菜单重试唤醒。");
        db.Entry(clock).CurrentValues.SetValues(Current(db,target)!);
        db.Entry(target).CurrentValues.SetValues(target with {BranchId=null,Revision=Guid.NewGuid()});
        db.SaveChanges(); // 先解除运行引用，和随后归档在同一事务中。
    }

    // 只有持有资料库租约的宿主发送这些通知。多次恢复、重复挂起和正常退出均允许重入。
    public void Start()=>Transition("start");
    public void Suspend()
    {
        lock(Writes.Gate)
        {
            if(!started || MissedSuspend!=null)return;
            var point=Now(time);
            try { Transition("sleep"); }
            catch { pending.AddOrUpdate(profile,point); throw; }
        }
    }
    public void Resume()=>Transition("wake");
    public void Stop()=>Transition("stop");
    public void Checkpoint()=>Transition("checkpoint");

    void Transition(string action)
    {
        lock(Writes.Gate)
        {
            if(started==(action=="start"))return;
            var missedSuspend=MissedSuspend;
            if(action=="checkpoint")
            {
                if(missedSuspend!=null)return;
                using var db=new Store(profile.Database);
                using var snapshot=db.ReadSnapshot();
                if(!(from t in db.ClockTargets join c in db.BranchClocks on t.BranchId equals c.Id
                    where !t.Sleeping && !c.Paused && c.Mode=="real" select c.Id).Any())return;
            }
            Writes.Run(profile,db=>{
                var target=db.ClockTargets.Single();
                if(action=="wake" && !target.Sleeping && missedSuspend==null ||
                    action!="start" && target.Sleeping && action!="wake")return false;
                if(target.BranchId is Guid id)
                {
                    var clock=db.BranchClocks.Find(id)!;
                    var baseline=missedSuspend is Point cut && !target.Sleeping ? At(clock,cut,time) : clock;
                    db.Entry(clock).CurrentValues.SetValues(At(baseline,Now(time),time,
                        missedSuspend!=null || action is "start" or "wake"));
                }
                if(action!="checkpoint")
                    db.Entry(target).CurrentValues.SetValues(target with {
                        Sleeping=action is "sleep" or "stop",Revision=Guid.NewGuid()
                    });
                return true;
            });
            started=action!="stop";
            pending.Remove(profile);
        }
    }
}
