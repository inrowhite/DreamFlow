using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record Manuscript(string Name,string Idea,string Focus="",string Background="",string Rules="",
    bool IsMain=false,ProfileInput? Archive=null,Guid? Avatar=null,Guid? Portrait=null)
{
    internal string Text(string key) => key switch {
        "name"=>Name,"background"=>Background,"rules"=>Rules,"direction"=>Focus,
        _=>Archive?.Fragments.FirstOrDefault(f=>f.Section==key)?.Text??""
    };

    internal string Fingerprint(string key) => Archive!=null && CharacterProfiles.Sections.Contains(key)
        ? CallPlan.Hash(Archive.Fragments.Where(f=>f.Section==key)) : CallPlan.Hash(Text(key));

    internal Manuscript Replace(string key,string value)
    {
        if (key=="name") return this with {Name=value};
        if (key=="background") return this with {Background=value};
        if (key=="rules") return this with {Rules=value};
        if (key=="direction") return this with {Focus=value};
        var archive=Archive!;
        var list=archive.Fragments.ToList();
        int index=list.FindIndex(f=>f.Section==key);
        // 未指定的秘密、披露来源和附加片段不参与替换。新文字不沿用旧的服务或知情权限。
        if(index<0) list.Add(new(null,key,value));
        else list[index]=new(list[index].Id,key,value);
        return this with {Archive=archive with {Fragments=list.ToArray()}};
    }
}
public record DraftEdit(Guid Id,Guid Revision,string Kind,Guid? CardId,Guid? BaseRevision,Manuscript Content);
public record DraftKey(Guid Id,Guid Revision,bool UseIdea=false);
public record DraftTitle(Guid Id,string Title,Guid? CardId,bool FromIdea,string Stage);
public record DraftLink(Guid Id,Guid TaskId,string Kind);
public record CreationDecision(Guid Id,Guid Revision,Guid ResultId,string[] Keys,bool Dismiss=false,bool ReplaceDirection=false);

public sealed partial class CreationStudio(ModelCallExecutor demo,ModelCallExecutor live,Func<Task>? notify=null)
{
    readonly Profile profile=demo.Profile;
    internal Action<string>? Checkpoint { get; init; }
    static CreationDraft Draft(Store db,Guid id) => db.CreationDrafts.Find(id) ??
        throw new CatalogError("找不到这份草稿，请刷新列表。");
    static Manuscript Content(CreationDraft draft) => draft.Data==null ?
        throw new CatalogError("这份草稿已关闭，请刷新查看。") : JsonSerializer.Deserialize<Manuscript>(draft.Data)!;
    static DraftEdit View(CreationDraft row) => new(row.Id,row.Revision,row.Kind,row.CardId,row.BaseRevision,Content(row));
    static void Match(CreationDraft row,Guid revision)
    {
        if (row.Revision!=revision || row.Data==null) throw new CatalogError("草稿已变化，请重新打开核对。");
    }
    internal static void TargetCurrent(Store db,CreationDraft row)
    {
        if(row.CardId is Guid id)
        {
            var card=db.CharacterCards.Find(id);
            if(card==null || Archives.Own(db,"card",id) || card.WorldId is Guid world && db.Worlds.Find(world) is not {Archived:false} ||
                db.CardRevisions.Where(r=>r.CardId==id).OrderByDescending(r=>r.Number).First().Id!=row.BaseRevision)
                throw new CatalogError("正式角色已有新版，或角色、世界已归档。保留本稿，请重新核对正式资料。");
        }
    }
    public DraftTitle[] List(string kind)
    {
        using var db=new Store(profile.Database);
        return db.CreationDrafts.AsNoTracking().Where(d=>d.Kind==kind && d.Data!=null).AsEnumerable()
            .Select(d=>{
                var m=Content(d);
                bool idea=string.IsNullOrWhiteSpace(m.Name) && !string.IsNullOrWhiteSpace(m.Idea);
                var title=idea?string.Concat(m.Idea.Trim().EnumerateRunes().Take(24)):m.Name.Trim();
                var stage=m.Archive?.Fragments.Any(f=>!string.IsNullOrWhiteSpace(f.Text))==true?"有档案":
                    !string.IsNullOrWhiteSpace(m.Background) || !string.IsNullOrWhiteSpace(m.Rules)?"有设定":
                    !string.IsNullOrWhiteSpace(m.Focus)?"已选方向":idea?"灵感":"手稿";
                return new DraftTitle(d.Id,title.Length==0?"未命名":title,d.CardId,idea,stage);
            }).ToArray();
    }
    // 账本只需知道当前仍能打开的对应关系，不传稿名、灵感或模型正文。
    public DraftLink[] Links()
    {
        using var db=new Store(profile.Database);
        return (from job in db.CreationJobs
                join draft in db.CreationDrafts on job.DraftId equals draft.Id
                where draft.Data!=null && !job.Dismissed
                select new DraftLink(draft.Id,job.Id,draft.Kind)).ToArray();
    }
    public DraftEdit Read(Guid id)
    {
        using var db=new Store(profile.Database);
        return View(Draft(db,id));
    }

    static CreationDraft Update(Store db,CreationDraft row,Manuscript m,Guid? direction)
    {
        if(m.Name is null or {Length:>80} || m.Idea is null or {Length:>6000} || m.Focus is null or {Length:>12000} ||
            m.Background is null or {Length:>20000} || m.Rules is null or {Length:>20000})
            throw new CatalogError("请核对姓名、灵感、方向及世界设定长度。");
        if(row.Kind=="person")
        {
            if(m.Archive is not {Fragments:{Length:>0 and <=256} items,Level:"extra" or "normal" or "major" or "core"} ||
                items[0]?.Section!="basic" || items.Any(f=>f==null || !CharacterProfiles.Sections.Contains(f.Section) ||
                    f.Text is null or {Length:>50000} || f.Visibility is not ("public" or "author" or "private" or "mixed" or "unclassified")) ||
                items.Sum(f=>f.Text.Length)>400000 || row.CardId!=null && (m.Portrait!=null || m.Avatar!=null))
                throw new CatalogError("请核对七组资料、详细程度、片段数量及图片归属。");
            var ids=items.Where(f=>f.Id.HasValue).Select(f=>f.Id!.Value).ToArray();
            if(ids.Length>0)
            {
                var sources=db.ProfileFragments.Where(f=>f.RevisionId==row.BaseRevision && ids.Contains(f.Id)).ToDictionary(f=>f.Id);
                if(sources.Count!=ids.Length || items.Any(f=>f.Id is Guid id && sources[id].Section!=f.Section))
                    throw new CatalogError("片段不属于本稿的来源修订。");
            }
        }
        else if(m.Archive!=null || m.Portrait!=null || m.Focus!="") throw new CatalogError("世界草稿不能包含人物档案。");
        foreach(var image in new[]{m.Avatar,m.Portrait}.OfType<Guid>())
            if(db.ImageSizes.Find(image)==null) throw new CatalogError("图片已不可用，请重新导入。");
        var next=row with {Revision=Guid.NewGuid(),Data=JsonSerializer.Serialize(m),Avatar=m.Avatar,Portrait=m.Portrait,
            DirectionSource=string.IsNullOrWhiteSpace(m.Focus)?null:direction};
        // 撤权后即使把文字或勾选改回原样，旧候选也不能复活。未读取的组不参与此检查。
        if(row.Data!=null)
        {
            var jobs=db.CreationJobs.Where(j=>j.DraftId==row.Id && !j.Invalidated &&
                (!j.Dismissed || j.Accepted!="")).ToArray();
            foreach(var job in jobs)
            {
                var c=Contract(job);
                bool changed;
                try
                {
                    var digest=Materials(db,row,m,c.Input).Digest;
                    changed=c.Materials!=digest || job.Id!=direction && c.Sources!=Sources(m,digest) &&
                        (job.Accepted=="" || c.Input.Purpose!=CallPurpose.Directions);
                }
                catch(CatalogError) { changed=true; }
                if(changed) db.Entry(job).Property(j=>j.Invalidated).CurrentValue=true;
            }
        }
        db.Entry(row).CurrentValues.SetValues(next);
        return next;
    }

    public DraftEdit Write(DraftEdit edit) => Writes.Run(profile,db=>{
        if(edit.Id==Guid.Empty || edit.Kind is not ("world" or "person") || edit.Content==null ||
            edit.CardId.HasValue!=edit.BaseRevision.HasValue || edit.Kind=="world" && edit.CardId.HasValue)
            throw new CatalogError("请核对草稿类型与来源。");
        var row=db.CreationDrafts.Find(edit.Id);
        if(row==null)
        {
            if(edit.Revision!=Guid.Empty) throw new CatalogError("原草稿不存在。");
            row=new(edit.Id,Guid.Empty,edit.Kind,edit.CardId,edit.BaseRevision,null,null,null);
            TargetCurrent(db,row);
            db.CreationDrafts.Add(row);
        }
        else
        {
            if(row.Kind!=edit.Kind || row.CardId!=edit.CardId || row.BaseRevision!=edit.BaseRevision)
                throw new CatalogError("不能改绑草稿。");
            if(row.Data==JsonSerializer.Serialize(edit.Content)) return View(row);
            Match(row,edit.Revision);
        }
        return View(Update(db,row,edit.Content,row.DirectionSource));
    });

    public Guid Close(DraftKey key,bool save)
    {
        var directions=new List<Guid>();
        var result=Writes.Run(profile,db=>{
            var row=Draft(db,key.Id);
            if(row.Data==null && row.Revision==key.Revision && save==row.SavedId.HasValue)
                return row.SavedId??Guid.Empty;
            Match(row,key.Revision);
            Guid? saved=null;
            if(save)
            {
                TargetCurrent(db,row);
                var m=Content(row);
                bool needsIdea=row.Kind=="person" && row.CardId==null && !string.IsNullOrWhiteSpace(m.Idea) &&
                    m.Archive!.Fragments.All(f=>string.IsNullOrWhiteSpace(f.Text));
                if(needsIdea!=key.UseIdea)
                    throw new CatalogError(needsIdea?"请确认是否将灵感填入基础资料，或继续编辑。":"手稿已变化，请核对后保存。");
                if(needsIdea) m=m.Replace("basic",m.Idea);
                Checkpoint?.Invoke("before-save");
                if(row.Kind=="world")
                    saved=Worlds.Execute(db,new(row.Id,"create",Name:m.Name,Background:m.Background,Rules:m.Rules,
                        IsMain:m.IsMain,Cover:m.Avatar.HasValue?new(m.Avatar):null)).WorldId;
                else
                {
                    Outfit? art=m.Portrait!=null || m.Avatar!=null ? new("初始外观","",m.Avatar,m.Portrait,[]) : null;
                    saved=People.ChangeCard(db,new(row.Id,People.Revision(db),row.CardId==null?"prototype":"edit",
                        row.CardId,Name:m.Name,Archive:m.Archive,Outfit:art));
                }
                People.Changed(db);
            }
            db.Entry(row).CurrentValues.SetValues(row with {Data=null,Avatar=null,Portrait=null,DirectionSource=null,SavedId=saved});
            foreach(var job in db.CreationJobs.Where(j=>j.DraftId==row.Id && !j.Dismissed))
            {
                var call=db.ModelCalls.Find(job.Id)!;
                if(call.Stage=="finished" && Contract(job).Input.Purpose==CallPurpose.Directions) directions.Add(job.Id);
                Dismiss(db,job,call);
            }
            if(save && Checkpoint!=null) { db.SaveChanges(); Checkpoint("saving"); }
            return saved??Guid.Empty;
        });
        foreach(var id in directions) CallJournal.Remove(CallJournal.FileName(profile,id));
        if(save) Checkpoint?.Invoke("saved");
        return result;
    }

    static void Dismiss(Store db,CreationJob job,ModelCall call)
    {
        db.Entry(job).Property(j=>j.Dismissed).CurrentValue=true;
        db.Entry(job).Property(j=>j.Original).CurrentValue=null;
        if(call.ResultState=="candidate") db.Entry(call).Property(c=>c.ResultState).CurrentValue="stale";
    }
}
