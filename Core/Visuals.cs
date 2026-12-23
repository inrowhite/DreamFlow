using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record Outfit(string Name, string Description, Guid? Avatar, Guid? Portrait, Guid[] Album, Guid? Slot = null);
public record Picture(Guid? Id, bool Inherit = false);
public record Look(Visual Version, Guid[] Album);

internal static class Visuals
{
    internal static IQueryable<Visual> Latest(Store db) => db.Visuals.AsNoTracking().Where(v =>
        !db.Visuals.Any(n=>n.Kind==v.Kind && n.CardId==v.CardId && n.InstanceId==v.InstanceId
            && n.WorldId==v.WorldId && n.Slot==v.Slot && n.Number>v.Number)).OrderByDescending(v=>v.Number);

    internal static Look[] Read(Store db, bool identityOnly)
    {
        var versions = Latest(db).Where(v=>v.Kind=="avatar" || (!identityOnly && v.Kind=="look")).ToArray();
        if (identityOnly) return versions.Select(v=>new Look(v,[])).ToArray();
        var latest = Latest(db);
        var album = db.AlbumItems.AsNoTracking().Where(i=>latest.Any(v=>v.Id==i.VisualId))
            .OrderBy(i=>i.Position).ToLookup(i=>i.VisualId,i=>i.AssetId);
        return versions.Select(v=>new Look(v,album[v.Id].ToArray())).ToArray();
    }

    static void Append(Store db, Visual next, Guid[] album)
    {
        db.Visuals.Add(next);
        for (var n=0;n<album.Length;n++) db.AlbumItems.Add(new(next.Id,n,album[n]));
    }

    // 复制只共享资源，不共享外观槽位和选择。按原来次序写入，使最后一条保持选中。
    internal static void Copy(Store db, Guid source, Guid target, string from, string to)
    {
        var query = Latest(db);
        query = from switch {
            "world" => query.Where(v=>v.WorldId==source),
            "card" => query.Where(v=>v.CardId==source),
            _ => query.Where(v=>v.InstanceId==source)
        };
        int number=0;
        foreach (var v in query.ToArray().Reverse())
        {
            var album = db.AlbumItems.Where(x=>x.VisualId==v.Id).OrderBy(x=>x.Position).Select(x=>x.AssetId).ToArray();
            Append(db,v with { Id=Guid.NewGuid(), Number=++number, Slot=v.Slot==null?null:Guid.NewGuid(),
                WorldId=to=="world"?target:null, CardId=to=="card"?target:null, InstanceId=to=="instance"?target:null,
                SourceId=v.Id },album);
        }
    }

    internal static void SetPicture(Store db, Picture picture, Guid? world=null, Guid? user=null)
    {
        if (picture.Inherit && (user==null || picture.Id!=null)) throw new CatalogError("请选择有效的继承方式。");
        if (picture.Id is Guid id && db.ImageSizes.Find(id)==null) throw new CatalogError("图片不存在，请重新导入。");
        var current = db.Visuals.Where(v=>v.WorldId==world && v.InstanceId==user && v.CardId==null)
            .OrderByDescending(v=>v.Number).FirstOrDefault();
        if (current?.Avatar==picture.Id && (current?.Inherit??user.HasValue)==picture.Inherit) return;
        Append(db,new(Guid.NewGuid(),(current?.Number??0)+1,world.HasValue?"cover":"avatar",world,null,user,
            null,"","",picture.Id,null,picture.Inherit,current?.Id),[]);
    }

    internal static void Dress(Store db, Guid? card, Guid? instance, Guid? parent, PersonCommand cmd)
    {
        var existing = Latest(db).Where(v=>v.Kind=="look" && v.CardId==card && v.InstanceId==instance).ToArray();
        int number = (existing.FirstOrDefault()?.Number??0)+1;
        if (cmd.Mode is "choose" or "default")
        {
            var v = cmd.Mode=="choose" ? existing.SingleOrDefault(x=>x.Id==cmd.OtherId)
                : parent.HasValue ? Latest(db).FirstOrDefault(x=>x.CardId==parent) : null;
            if (v==null || v.Id!=cmd.OtherId) throw new CatalogError("外观已变化，请重新核对。");
            var slot=cmd.Mode=="choose"?v.Slot:existing.FirstOrDefault(x=>x.SourceId==v.Id)?.Slot??Guid.NewGuid();
            Append(db,v with {Id=Guid.NewGuid(), Number=number, Slot=slot, CardId=card, InstanceId=instance, SourceId=v.Id},
                db.AlbumItems.Where(a=>a.VisualId==v.Id).OrderBy(a=>a.Position).Select(a=>a.AssetId).ToArray());
            return;
        }
        if (cmd.Outfit is not { } draft || string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length>80 ||
            draft.Description is null or {Length:>6000} || draft.Album==null || draft.Album.Distinct().Count()!=draft.Album.Length)
            throw new CatalogError("请核对外观名称、描述与相册。");
        var previous = existing.SingleOrDefault(x=>x.Slot==draft.Slot);
        if (draft.Slot!=null && previous==null) throw new CatalogError("外观不属于当前人物。");
        var ids=draft.Album.Cast<Guid?>().Append(draft.Avatar).Append(draft.Portrait).OfType<Guid>().Distinct().ToArray();
        if (db.ImageSizes.Count(i=>ids.Contains(i.Id))!=ids.Length) throw new CatalogError("图片不存在，请重新导入。");
        Append(db,new(Guid.NewGuid(),number,"look",null,card,instance,draft.Slot??Guid.NewGuid(),
            draft.Name.Trim(),draft.Description,draft.Avatar,draft.Portrait,false,previous?.Id),draft.Album);
    }
}
