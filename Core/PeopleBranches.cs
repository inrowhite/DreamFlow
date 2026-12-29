namespace DreamFlow.Core;

internal static class PeopleBranches
{
    // 同世界分支共享不可变修订。复制整个世界时，每份版本只复制一次，保留实例固定的旧稿。
    internal static Dictionary<Guid,Guid> CopyCards(Store db, Guid source, Guid target)
    {
        var cards = db.CharacterCards.Where(c => c.WorldId == source).ToArray();
        foreach(var card in cards)Archives.RequireCard(db,card.Id);
        var mapped = cards.ToDictionary(c => c.Id, _ => Guid.NewGuid());
        foreach (var card in cards)
        {
            db.CharacterCards.Add(card with { Id=mapped[card.Id], WorldId=target });
            Visuals.Copy(db,card.Id,mapped[card.Id],"card","card");
        }
        var keys = mapped.Keys.ToArray();
        var revisions = db.CardRevisions.Where(r => keys.Contains(r.CardId) &&
            (!db.CardRevisions.Any(n => n.CardId == r.CardId && n.Number > r.Number)
             || db.Instances.Any(i => i.CardRevisionId == r.Id))).ToArray();
        var ids = revisions.ToDictionary(r => r.Id, _ => Guid.NewGuid());
        foreach (var r in revisions)
            db.CardRevisions.Add(r with { Id=ids[r.Id], CardId=mapped[r.CardId], SourceRevisionId=r.Id });
        var existing = ids.Keys.ToArray();
        foreach (var f in db.ProfileFragments.Where(f => existing.Contains(f.RevisionId)).ToArray())
            db.ProfileFragments.Add(f with { Id=Guid.NewGuid(), RevisionId=ids[f.RevisionId], SourceFragmentId=f.Id,
                LocalOnly=true, ProviderId=null, ProviderRevision=null });
        return ids;
    }

    // 建群副本只复制实际固定的稿件，每个来源卡建立新的可编辑目标卡。
    internal static Dictionary<Guid,Guid> CopyFixed(Store db,Branch source)
    {
        var versions=db.CardRevisions.Where(r=>db.Instances.Any(i=>i.BranchId==source.Id && i.CardRevisionId==r.Id)).ToArray();
        var cards=new Dictionary<Guid,Guid>();
        var ids=new Dictionary<Guid,Guid>();
        foreach(var v in versions)
        {
            Archives.RequireCard(db,v.CardId);
            if(!cards.TryGetValue(v.CardId,out var card))
            {
                cards[v.CardId]=card=Guid.NewGuid();
                db.CharacterCards.Add(db.CharacterCards.Find(v.CardId)! with {Id=card});
                Visuals.Copy(db,v.CardId,card,"card","card");
            }
            ids[v.Id]=Guid.NewGuid();
            db.CardRevisions.Add(v with {Id=ids[v.Id],CardId=card,SourceRevisionId=v.Id});
        }
        var keys=ids.Keys.ToArray();
        foreach(var f in db.ProfileFragments.Where(f=>keys.Contains(f.RevisionId)).ToArray())
            db.ProfileFragments.Add(f with {Id=Guid.NewGuid(),RevisionId=ids[f.RevisionId],SourceFragmentId=f.Id,
                LocalOnly=true,ProviderId=null,ProviderRevision=null});
        return ids;
    }

    internal static void Initialize(Store db, World world, Branch branch, Branch? origin, Dictionary<Guid,Guid>? revisions)
    {
        var environments = db.LifeEnvironments.Local.Where(e => e.BranchId == branch.Id).ToArray();
        if (origin == null)
        {
            if (branch.Purpose == "life")
                db.Instances.Add(new(Guid.NewGuid(), branch.Id, null, world.IsSpace ? null : environments.Single().Id,
                    null, null, null, world.IsSpace ? "remote" : "local", Guid.NewGuid(), Guid.NewGuid(), "user")
                    { WorldId=branch.WorldId, Purpose=branch.Purpose });
            return;
        }

        var originals = db.Instances.Where(i => i.BranchId == origin.Id).ToArray();
        var ids = originals.ToDictionary(i => i.Id, _ => Guid.NewGuid());
        foreach (var i in originals)
        {
            if(Archives.Paused(db,i))throw new CatalogError("来源分支含已归档人物版本，请先恢复。");
            Visuals.Copy(db,i.Id,ids[i.Id],"instance","instance");
            db.Instances.Add(i with
            {
                Id=ids[i.Id], BranchId=branch.Id, WorldId=branch.WorldId, Purpose=branch.Purpose, SourceInstanceId=i.Id,
                EnvironmentId=i.EnvironmentId == null ? null : environments.Single(e => e.SourceEnvironmentId == i.EnvironmentId).Id,
                CardRevisionId=i.CardRevisionId is Guid r && revisions != null ? revisions[r] : i.CardRevisionId,
                Notes=revisions!=null && world.Id==origin.WorldId && i.CardRevisionId!=null ? "" : i.Notes,
                Revision=Guid.NewGuid(), AuthorizationRevision=Guid.NewGuid(), Control=i.CardRevisionId == null ? "user" : "agent"
            });
        }
        var targets=revisions?.Values.ToHashSet();
        var fragments=db.ProfileFragments.Local.Where(f=>f.SourceFragmentId.HasValue && targets?.Contains(f.RevisionId)==true)
            .ToDictionary(f=>f.SourceFragmentId!.Value,f=>f.Id);
        foreach(var grant in CharacterProfiles.Active(db).Where(g=>g.BranchId==origin.Id).ToArray())
        {
            if (!ids.TryGetValue(grant.SubjectId,out var subject) || !ids.TryGetValue(grant.ViewerId,out var viewer)) continue;
            var fragment=grant.FragmentId;
            if (revisions!=null && !fragments.TryGetValue(fragment,out fragment)) continue;
            db.Disclosures.Add(grant with {Id=0,BranchId=branch.Id,SubjectId=subject,ViewerId=viewer,FragmentId=fragment});
        }
        foreach (var rel in db.InitialRelations.Where(r => r.BranchId == origin.Id).ToArray())
            db.InitialRelations.Add(rel with { Id=Guid.NewGuid(), BranchId=branch.Id, FromId=ids[rel.FromId],
                ToId=ids[rel.ToId], SourceRelationId=rel.Id });
    }
}
