using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SkiaSharp;

static class ImageChecks
{
    public static async Task Run(Profile parent, Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"images"));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        using (var old=new Store(p.Database))
        {
            old.GetService<IMigrator>().Migrate("20261223000008_OwnershipIntegrity");
            old.Database.ExecuteSqlRaw("INSERT INTO Settings VALUES ('legacy','old')");
        }
        try {Store.Initialize(p,s=>{if(s=="switch") throw new OperationCanceledException();});throw new Exception();}
        catch (OperationCanceledException)
        {
            using var old=new Store(p.Database);
            check(old.Database.GetAppliedMigrations().Count()==8 && old.Settings.Find("legacy")?.Value=="old","eighth schema rollback");
        }
        Store.Initialize(p);
        Backup.Verify(Directory.GetDirectories(Path.Combine(p.Root,"Backups")).First());
        var images=new Images(p);
        using var pixels=new SKBitmap(720,960);
        pixels.Erase(SKColors.MediumPurple);
        byte[] Encode(SKEncodedImageFormat format) {using var data=pixels.Encode(format,90);return data.ToArray();}
        var png=Encode(SKEncodedImageFormat.Png);
        foreach (var stage in new[]{"staged","published","metadata"})
        {
            try {await images.Import(new MemoryStream(png),stage:s=>{if(s==stage) throw new IOException();});throw new Exception();}
            catch (IOException) {check(images.Review().Length==0,"no partial metadata at "+stage);}
        }
        var source=Path.Combine(p.Root,"source.jpg");
        File.WriteAllBytes(source,png);
        Asset a;
        using (var stream=File.OpenRead(source)) a=await images.Import(stream);
        File.Delete(source);
        check((await images.Read(a.Id,false)).Bytes.SequenceEqual(png) && a.MediaType=="image/png","removed source, actual content");
        var b=await images.Import(new MemoryStream(Encode(SKEncodedImageFormat.Jpeg)));
        var c=await images.Import(new MemoryStream(Encode(SKEncodedImageFormat.Webp)));
        check(b.MediaType=="image/jpeg" && c.MediaType=="image/webp","JPEG and WebP");
        var same=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>images.Import(new MemoryStream(png))));
        check(same.All(x=>x.Id==a.Id) && images.Review().Length==3,"parallel content reuse");
        foreach(var bytes in new[]{new byte[]{0},png[..^6],Encode(SKEncodedImageFormat.Jpeg)[..^5],
            Encode(SKEncodedImageFormat.Webp)[..^6],new byte[Images.Limit+1]})
        {
            try {await images.Import(new MemoryStream(bytes));throw new Exception();}
            catch(CatalogError) {check(true,"reject truncated, oversized or invalid content");}
        }
        var animation=png.ToArray();
        "acTL"u8.CopyTo(animation.AsSpan(12));
        var animatedWebP=Encode(SKEncodedImageFormat.Webp);
        "ANIM"u8.CopyTo(animatedWebP.AsSpan(12));
        using var wide=new SKBitmap(8193,1);
        using var over=wide.Encode(SKEncodedImageFormat.Png,100);
        foreach(var invalid in new[]{animation,animatedWebP,over.ToArray()})
        {
            try {await images.Import(new MemoryStream(invalid));throw new Exception();}
            catch(CatalogError ex) {check(ex.Message.Contains("静态") || ex.Message.Contains("8192"),"animation marker or real oversized dimensions");}
        }
        try {await images.Import(new MemoryStream(png),stage:s=>{if(s=="staged")throw new BackupSpaceException();});throw new Exception();}
        catch(BackupSpaceException) {check(images.Review().Length==3,"injected import space failure leaves existing files");}
        foreach(var w in new[]{8193,7000})
        {
            try {Images.Dimensions(w,w);throw new Exception();}
            catch(CatalogError) {check(true,"reject edge or area");}
        }
        Images.Dimensions(8000,5000);
        var people=new People(p);
        var worlds=new Worlds(p);
        PersonCommand Cmd(string action,Guid? id=null)=>new(Guid.NewGuid(),people.Read().Revision,action,id);
        var world=worlds.Apply(new(Guid.NewGuid(),"create",Name:"九州",Cover:new(a.Id))).WorldId;
        WorldInfo Current()=>worlds.List().Single(w=>w.Id==world);
        var life=Writes.Run(p,db=>Worlds.EnsureDefault(db,"life",world)).BranchId!.Value;
        var user=people.Read().Instances.Single().Id;
        var outfit=new Outfit("白衣","月下",a.Id,b.Id,[a.Id,c.Id]);
        var proto=people.Apply(Cmd("prototype") with {Name="清霜",Outfit=outfit});
        var first=people.Read().Looks.Single().Version;
        var set=Cmd("look",proto) with {Outfit=new("冬装","",b.Id,c.Id,[])};
        people.Apply(set);
        people.Apply(set);
        var card=people.Apply(Cmd("version",proto) with {Name="仙子",WorldId=world});
        var instance=people.Apply(Cmd("place",card) with {BranchId=life,EnvironmentId=Current().Branches.Single().Environments.Single().Id});
        Look[] List(Guid id)=>people.Read().Looks.Where(l=>l.Version.CardId==id || l.Version.InstanceId==id).ToArray();
        var second=List(proto)[0];
        people.Apply(Cmd("look",proto) with {Mode="choose",OtherId=first.Id});
        check(List(proto).Length==2 && List(proto)[0].Version.Name=="白衣" && List(card)[0].Version.Name=="冬装","fixed world, switch prototype");
        people.Apply(Cmd("look",card) with {Mode="default",OtherId=List(proto)[0].Version.Id});
        check(List(card)[0].Album.SequenceEqual([a.Id,c.Id]) && List(instance)[0].Version.Name=="冬装","apply parent look preserves instance");
        var pinned=people.Read().Instances.Single(i=>i.Id==instance).CardRevisionId;
        people.Apply(Cmd("look",instance) with {BranchId=life,Outfit=outfit with {Portrait=a.Id}});
        check(people.Read().Instances.Single(i=>i.Id==instance).CardRevisionId==pinned && List(card)[0].Version.Portrait==b.Id,
            "independent instance outfit and shared asset");
        people.Apply(Cmd("profile") with {Name="我",Picture=new(a.Id)});
        var identity=Cmd("identity",user) with {Mode="local",BranchId=life,EnvironmentId=Current().Branches.Single().Environments.Single().Id,Picture=new(b.Id)};
        people.Apply(identity);
        check(List(user)[0].Version.Avatar==b.Id && people.Read(true).Looks.All(l=>l.Version.Kind=="avatar"),"isolated user avatar");
        people.Apply(identity with {Revision=people.Read().Revision,OperationId=Guid.NewGuid(),Picture=new(null,true)});
        check(List(user)[0].Version.Inherit && people.Read(true).Looks.Any(l=>l.Version.InstanceId==null && l.Version.Avatar==a.Id),"restore avatar");
        worlds.Apply(new(Guid.NewGuid(),"edit",world,Current().Revision,"九州",Cover:new(c.Id)));
        worlds.Apply(new(Guid.NewGuid(),"archive",world,Current().Revision));
        worlds.Apply(new(Guid.NewGuid(),"restore",world,Current().Revision));
        var copy=worlds.Apply(new(Guid.NewGuid(),"copy",world,Current().Revision,"平行",IncludeBranches:true,PeopleRevision:people.Read().Revision));
        var clone=people.Read().Instances.Single(i=>i.SourceInstanceId==instance);
        check(worlds.List().Single(w=>w.Id==copy.WorldId).Cover==c.Id && List(clone.Id)[0].Version.Slot!=List(instance)[0].Version.Slot &&
            List(clone.Id)[0].Version.Portrait==a.Id,"archived cover and copied independent choices");
        worlds.Apply(new(Guid.NewGuid(),"edit",world,Current().Revision,"九州",Cover:new(null)));
        check(Current().Cover==null && worlds.List().Single(w=>w.Id==copy.WorldId).Cover==c.Id,"remove only source cover");
        try {images.RemoveUnused(a.Id);throw new Exception();}
        catch(CatalogError) {check(true,"manual cleanup refuses historical reference");}
        Store.Initialize(p);
        using (var db=new Store(p.Database))
        {
            check(db.Visuals.Find(second.Version.Id)!.Portrait==c.Id && db.Visuals.Find(first.Id)!.Portrait==b.Id,"historical visual after restart");
            try {db.Database.ExecuteSqlRaw("UPDATE Visuals SET Name='changed'");throw new Exception();}
            catch(Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode==19) {check(true,"immutable visuals");}
        }
        File.Delete(Path.Combine(p.Root,"Thumbnails",a.Hash+".png"));
        using var thumb=SKBitmap.Decode((await images.Read(a.Id,true)).Bytes);
        check(thumb.Height==480 && thumb.Width==360,"rebuild proportionate thumbnail");
        pixels.Erase(SKColors.Pink);
        var other=Encode(SKEncodedImageFormat.Png);
        var backup=Task.Run(()=>Backup.Create(p));
        var unused=await images.Import(new MemoryStream(other));
        var root=await backup;
        Backup.Verify(root);
        using(var snapshot=new Store(new Profile(root).Database))
            check(snapshot.Assets.Any(x=>x.Id==unused.Id)==File.Exists(Path.Combine(root,Images.Relative(unused.Hash))) &&
                !Directory.Exists(Path.Combine(root,"Thumbnails")),"backup snapshot matches database during import");
        var state=Workspace.Read(p);
        var saved=state with {OperationId=Guid.NewGuid(),State=System.Text.Json.JsonSerializer.SerializeToElement(
            new {worldDraft=new {cover=new {id=unused.Id}}})};
        check(saved.Save(p) && images.Review().Length==0,"persisted draft protects image");
        try {images.RemoveUnused(unused.Id);throw new Exception();}
        catch(CatalogError){check(true,"recheck draft before removal");}
        check((Workspace.Read(p) with {OperationId=Guid.NewGuid(),State=System.Text.Json.JsonSerializer.SerializeToElement(new {})}).Save(p),"clear test draft");
        images.RemoveUnused(unused.Id);
        var restored=new Profile(Path.Combine(p.Root,"isolated-copy"));
        foreach(var path in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
        {
            var dest=Path.Combine(restored.Root,Path.GetRelativePath(root,path));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(path,dest);
        }
        Backup.Verify(restored.Root);
        Store.Initialize(restored);
        var recovered=new Images(restored);
        using(var history=new Store(restored.Database))
        {
            var avatar=history.Visuals.Single(v=>v.Id==first.Id).Avatar!.Value;
            check((await recovered.Read(avatar,false)).Bytes.SequenceEqual(png) &&
                (await recovered.Read(avatar,true)).Bytes.Length>0,"isolated backup historical original and rebuilt preview");
            try
            {
                history.Visuals.Add(first with {Id=Guid.NewGuid(),CardId=null,InstanceId=user,Number=999});
                history.SaveChanges();
                throw new Exception();
            }
            catch(DbUpdateException ex) when(ex.InnerException is Microsoft.Data.Sqlite.SqliteException {SqliteErrorCode:19})
            {check(true,"reject character look attached to default user");}
        }
        check(images.Review().Length==0,"explicit orphan cleanup");
        var original=Path.Combine(p.Root,Images.Relative(a.Hash));
        File.Delete(original);
        try {Backup.Create(p);throw new Exception();}
        catch(InvalidDataException) {check(true,"missing original blocks backup");}
        File.WriteAllBytes(original,new byte[png.Length]);
        try {Backup.Create(p);throw new Exception();}
        catch(InvalidDataException) {check(true,"same length damage blocks backup");}
        Backup.Verify(root);
        File.WriteAllBytes(original,png);
        Backup.Verify(Backup.Create(p));
    }
}
