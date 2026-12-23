namespace DreamFlow.Core;

internal static class PeopleBranches
{
    // 同世界分支共享不可变修订。复制整个世界时，每份版本只复制一次，保留实例固定的旧稿。
    internal static Dictionary<Guid,Guid> CopyCards(Store db, Guid source, Guid target)
    {
        var cards = db.CharacterCards.Where(c => c.WorldId == source).ToArray();
        var mapped = cards.ToDictionary(c => c.Id, _ => Guid.NewGuid());
        foreach (var card in cards)
            db.CharacterCards.Add(card with { Id=mapped[card.Id], WorldId=target });
        var keys = mapped.Keys.ToArray();
        var revisions = db.CardRevisions.Where(r => keys.Contains(r.CardId) &&
            (!db.CardRevisions.Any(n => n.CardId == r.CardId && n.Number > r.Number)
             || db.Instances.Any(i => i.CardRevisionId == r.Id))).ToArray();
        var ids = revisions.ToDictionary(r => r.Id, _ => Guid.NewGuid());
        foreach (var r in revisions)
            db.CardRevisions.Add(r with { Id=ids[r.Id], CardId=mapped[r.CardId], SourceRevisionId=r.Id });
        var existing = ids.Keys.ToArray();
        foreach (var f in db.ProfileFragments.Where(f => existing.Contains(f.RevisionId)).ToArray())
            db.ProfileFragments.Add(f with { Id=Guid.NewGuid(), RevisionId=ids[f.RevisionId], SourceFragmentId=f.Id });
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
            db.Instances.Add(i with
            {
                Id=ids[i.Id], BranchId=branch.Id, WorldId=branch.WorldId, Purpose=branch.Purpose, SourceInstanceId=i.Id,
                EnvironmentId=i.EnvironmentId == null ? null : environments.Single(e => e.SourceEnvironmentId == i.EnvironmentId).Id,
                CardRevisionId=i.CardRevisionId is Guid r && revisions != null ? revisions[r] : i.CardRevisionId,
                Revision=Guid.NewGuid(), AuthorizationRevision=Guid.NewGuid(), Control=i.CardRevisionId == null ? "user" : "agent"
            });
        }
        foreach (var rel in db.InitialRelations.Where(r => r.BranchId == origin.Id).ToArray())
            db.InitialRelations.Add(rel with { Id=Guid.NewGuid(), BranchId=branch.Id, FromId=ids[rel.FromId],
                ToId=ids[rel.ToId], SourceRelationId=rel.Id });
    }
}
