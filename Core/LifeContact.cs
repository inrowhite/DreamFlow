namespace DreamFlow.Core;

// Clock 标识共同的分支时间基准。这里只检查环境必要条件，不推断行程或事件。
public record ContactResult(Guid? Clock,bool SameEnvironment);

public static class LifeContact
{
    public static ContactResult Check(Profile profile,Guid branch,Guid left,Guid right)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.ReadSnapshot();
        return db.Instances.Find(left) is {} a && db.Instances.Find(right) is {} b
            ? Evaluate(db,branch,a,b):new(null,false);
    }

    internal static ContactResult Evaluate(Store db,Guid branch,CharacterInstance a,CharacterInstance b)
    {
        if(a.Id==b.Id || db.Branches.Find(branch) is not {Purpose:"life"} life ||
            db.Worlds.Find(life.WorldId) is not {Archived:false} world ||
            Archives.Paused(db,a) || Archives.Paused(db,b) || !Valid(db,world,life,a) || !Valid(db,world,life,b))return new(null,false);
        return new(branch,a.EnvironmentId is Guid id && id==b.EnvironmentId);
    }

    internal static bool Valid(Store db,World world,Branch branch,CharacterInstance i)
    {
        if(branch.WorldId!=world.Id || branch.Purpose!="life" || i.Purpose!="life" ||
            i.BranchId!=branch.Id || i.WorldId!=world.Id)return false;
        if(i.CardRevisionId is Guid key)
        {
            if(i.Participation!=null || db.CardRevisions.Find(key) is not {} card ||
                db.CharacterCards.Find(card.CardId)?.WorldId!=world.Id)return false;
        }
        else
        {
            if(i.Control!="user")return false;
            if(i.Participation is "remote" or "independent")return world.IsSpace && i.EnvironmentId==null;
            if(i.Participation!="local")return false;
        }
        return i.EnvironmentId is Guid eid && db.LifeEnvironments.Find(eid) is {} env && env.BranchId==branch.Id &&
            db.WorldRevisions.Find(env.SourceRevisionId) is {} source &&
            (world.IsSpace || source.WorldId==world.Id) && db.Worlds.Find(source.WorldId) is {IsSpace:false};
    }
}
