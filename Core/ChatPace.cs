using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public sealed partial class LifeService
{
    // 节奏只改变送达时机。前台没有生活时钟时，私聊沿用即时，群聊保留旧的分条间隔。
    internal static TimeSpan Pace(Store db,Guid branch,Guid room,Guid actor,bool following=false)=>
        Delay(db,branch,room,actor,following)??TimeSpan.Zero;

    internal static TimeSpan GroupPace(Profile profile,Guid room,Guid actor,bool following,TimeSpan interval)
    {
        if(interval==TimeSpan.Zero)return TimeSpan.Zero;
        using var db=new Store(profile.Database){ClockTime=profile.ClockTime,ClockRecoveryPending=BranchClocks.RecoveryPending(profile)};
        using var snapshot=db.ReadSnapshot();
        var group=db.GroupRooms.Find(room)??throw Outdated();
        return Delay(db,group.BranchId,room,actor,following)??(following?interval:TimeSpan.Zero);
    }

    static TimeSpan? Delay(Store db,Guid branch,Guid room,Guid actor,bool following)
    {
        if(!db.Database.GetAppliedMigrations().Contains(LifeSchema.Id) || db.BranchClocks.Find(branch) is not {} saved)
            return null;
        var book=Settings(db,branch);
        if(book.Policies.GetValueOrDefault(room)?.Pace=="instant")return TimeSpan.Zero;
        var target=db.ClockTargets.Single();
        var now=target.BranchId==branch?BranchClocks.Current(db,target)!:saved;
        var person=book.Profiles.GetValueOrDefault(actor)??new();
        var busy=At(book,person,actor,new DateTime(now.StoryTicks)).Busy;
        // 只参考本人和发言人的已存关系，不读私密动机或关系正文。
        var user=db.Instances.Single(i=>i.BranchId==branch && i.CardRevisionId==null).Id;
        var known=db.InitialRelations.Any(r=>r.BranchId==branch &&
            (r.FromId==actor && r.ToId==user || r.ToId==actor && r.FromId==user));
        var milliseconds=400+busy*180+(2-person.ReplySpeed)*100+(2-person.Initiative)*80+(known?0:80);
        return TimeSpan.FromMilliseconds(Math.Clamp(milliseconds,400,1200)+(following?100:0));
    }
}
