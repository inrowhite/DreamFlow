using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record FragmentInput(Guid? Id, string Section, string Text, string Visibility="unclassified",
    Guid? ProviderId=null, Guid? ProviderRevision=null);
public record ProfileInput(string Level, FragmentInput[] Fragments, bool ConfirmKnowledge=false, bool ConfirmService=false);
public record Receiver(Guid Id, Guid Revision, string Name);
public record KnowledgeRequest(Guid Revision, Guid WorldId, Guid BranchId, Guid SubjectId, Guid[] Viewers,
    Guid? ProviderId=null);
public record VisibleText(string Section,string Text);
public record ReviewItem(Guid FragmentId,string Reason);

public static class CharacterProfiles
{
    internal static readonly string[] Sections=["basic","appearance","personality","history","belief","speech","life"];
    internal static void Save(Store db, CardRevision revision, PersonCommand cmd, CardRevision? source)
    {
        var prior=source==null ? [] : db.ProfileFragments.Where(f=>f.RevisionId==source.Id).OrderBy(f=>f.Position).ToArray();
        var old=prior.ToDictionary(f=>f.Id);
        var profile=cmd.Archive;
        if (revision.Level is not ("extra" or "normal" or "major" or "core"))
            throw new CatalogError("请选择人物详细程度。");
        if (profile!=null && profile.Fragments==null) throw new CatalogError("缺少档案内容。");
        var inputs=profile?.Fragments ?? prior.Select((f,index)=>{
            var text=index==0 && cmd.Text!=null?cmd.Text:f.Text;
            return new FragmentInput(f.Id,f.Section,text,text==f.Text && cmd.Action!="version"?f.Visibility:"unclassified");
        }).ToArray();
        if (inputs.Length==0) inputs=[new(null,"basic",cmd.Text??"")];
        if (inputs.Any(f=>f==null || f.Text==null || !Sections.Contains(f.Section) || f.Text.Length>50000 ||
                f.Visibility is not ("unclassified" or "mixed" or "private" or "author" or "public")) ||
            inputs[0].Section!="basic" || inputs.Length>256 || inputs.Sum(f=>f.Text.Length)>400000)
            throw new CatalogError("请核对档案分组，每个片段最多 5 万字，合计最多 40 万字、256 个片段。");
        // 组内保持作者顺序。新加的片段与同组正文一起展示、比较和筛选。
        inputs=inputs.OrderBy(f=>Array.IndexOf(Sections,f.Section)).ToArray();
        var used=new HashSet<Guid>();
        for(int pos=0;pos<inputs.Length;pos++)
        {
            var input=inputs[pos];
            ProfileFragment? previous=null;
            if (input.Id is Guid id && (!used.Add(id) || !old.TryGetValue(id,out previous) || previous.Section!=input.Section))
                throw new CatalogError("片段来源已变化，请重新核对。");
            bool same=previous!=null && input.Text==previous.Text && previous.Visibility==input.Visibility;
            if ((!same || cmd.Action=="version") && input.Visibility is "public" or "private" && input.Text!="" &&
                profile?.ConfirmKnowledge!=true && profile!=null)
                throw new CatalogError("请单独确认公开和本人知情范围。");
            if (input.ProviderId is Guid target)
            {
                if (input.Visibility is "unclassified" or "mixed" || input.ProviderRevision==null ||
                    (target==Guid.Empty?Guid.Empty:db.Providers.Find(target)?.Revision)!=input.ProviderRevision)
                    throw new CatalogError("接收服务已变化或资料未分类，请重新选择。");
                if ((!same || previous?.ProviderId!=target || previous.ProviderRevision!=input.ProviderRevision ||
                    cmd.Action=="version") && profile?.ConfirmService!=true)
                    throw new CatalogError("请单独确认接收服务授权。");
            }
            else if (input.ProviderRevision!=null) throw new CatalogError("请核对接收服务。");
            db.ProfileFragments.Add(new(Guid.NewGuid(),revision.Id,input.Section,input.Text,input.Visibility,
                input.ProviderId==null,previous?.Id){Position=pos,ProviderId=input.ProviderId,ProviderRevision=input.ProviderRevision});
        }
    }

    internal static IQueryable<Disclosure> Active(Store db) => db.Disclosures.AsNoTracking().Where(d=>
        d.Excerpt!="" && !db.Disclosures.Any(n=>n.SubjectId==d.SubjectId && n.FragmentId==d.FragmentId &&
            n.ViewerId==d.ViewerId && n.Id>d.Id) &&
        db.ProfileFragments.Any(f=>f.Id==d.FragmentId && db.Instances.Any(i=>i.Id==d.SubjectId && i.CardRevisionId==f.RevisionId)));

    internal static void Tell(Store db, CharacterInstance subject, PersonCommand cmd)
    {
        if (cmd.FragmentId is not Guid id || cmd.OtherId is not Guid viewer || cmd.Text==null ||
            db.ProfileFragments.Find(id) is not { } f || f.RevisionId!=subject.CardRevisionId ||
            f.Visibility is not ("private" or "author") || db.Instances.Find(viewer)?.BranchId!=subject.BranchId ||
            !f.Text.Contains(cmd.Text,StringComparison.Ordinal) || (cmd.Text!="" && (cmd.Mode!="confirm" || string.IsNullOrWhiteSpace(cmd.Text))))
            throw new CatalogError("请核对当前分支、知情人和明确披露的连续原文。");
        db.Disclosures.Add(new(0,subject.BranchId,subject.Id,viewer,id,cmd.Text));
    }

    // 普通预览的返回类型不包含排除项、片段标识、权限标签或原文之外的元信息。
    public static VisibleText[] Preview(Profile profile, KnowledgeRequest request) => Filter(profile,request,null);
    public static ReviewItem[] Review(Profile profile, KnowledgeRequest request)
    {
        var excluded=new List<ReviewItem>();
        Filter(profile,request,excluded);
        return excluded.ToArray();
    }

    static VisibleText[] Filter(Profile profile, KnowledgeRequest request,List<ReviewItem>? excluded)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.Database.BeginTransaction();
        return Select(db,request,excluded).Select(x=>x.Content).ToArray();
    }

    // 仅后端在同一事务中使用来源标识。知情预览和外发准备共用筛选，不共用批准。
    internal static (Guid Id,VisibleText Content)[] Select(Store db, KnowledgeRequest request,List<ReviewItem>? excluded=null)
    {
        var subject=db.Instances.Find(request.SubjectId);
        if (request.Revision!=People.Revision(db) || subject?.CardRevisionId==null || subject.WorldId!=request.WorldId ||
            subject.BranchId!=request.BranchId || request.Viewers is not {Length:>0} viewers ||
            db.Instances.Count(i=>i.BranchId==request.BranchId && viewers.Contains(i.Id))!=viewers.Length)
            throw new CatalogError("分支、参与者或资料已变化，请重新选择。");
        var sameEnvironment=!db.Instances.Any(i=>viewers.Contains(i.Id) && i.EnvironmentId!=subject.EnvironmentId);
        var grants=Active(db).Where(d=>d.SubjectId==subject.Id).ToDictionary(d=>(d.FragmentId,d.ViewerId),d=>d.Excerpt);
        var providerRevision=request.ProviderId is Guid key ?
            key==Guid.Empty?Guid.Empty:db.Providers.Find(key)?.Revision : null;
        var result=new List<(Guid,VisibleText)>();
        foreach (var f in db.ProfileFragments.Where(f=>f.RevisionId==subject.CardRevisionId && f.Text!="").OrderBy(f=>f.Position))
        {
            string? reason=null;
            string shared=f.Text;
            if (f.Visibility is "mixed" or "unclassified") reason="混合或未分类，仅作者可见";
            else if (f.Visibility=="public" && !sameEnvironment) reason="参与者不在同一环境";
            else if (request.ProviderId!=null && (f.LocalOnly || providerRevision==null || f.ProviderId!=request.ProviderId || f.ProviderRevision!=providerRevision))
                reason="仅本地或接收服务未获当前授权";
            else foreach(var viewer in viewers)
            {
                if (f.Visibility=="public" || (f.Visibility=="private" && viewer==subject.Id)) continue;
                if (!grants.TryGetValue((f.Id,viewer),out var text))
                { reason="参与者中有人未获披露";break; }
                if (shared.Contains(text,StringComparison.Ordinal)) shared=text;
                else if (!text.Contains(shared,StringComparison.Ordinal)) {reason="没有共同获准的完整片段";break;}
            }
            if (reason==null) result.Add((f.Id,new(f.Section,shared)));
            if (reason!=null || shared!=f.Text) excluded?.Add(new(f.Id,reason??"只披露了部分原文"));
        }
        return result.ToArray();
    }
}
