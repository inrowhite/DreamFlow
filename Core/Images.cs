using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using System.Text.Json;

namespace DreamFlow.Core;

public sealed class Images(Profile profile)
{
    public const int Limit=30*1024*1024;
    static readonly SemaphoreSlim DecodeGate=new(1);
    internal static string Relative(string hash) => Path.Combine("Resources","Images",hash);
    string Original(string hash) => Path.Combine(profile.Root,Relative(hash));
    string Thumbnail(string hash) => Path.Combine(profile.Root,"Thumbnails",hash+".png");
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    static CatalogError Damaged() => new("图片已损坏或不完整，请重新选择。");
    static CatalogError StaticOnly() => new("仅支持静态 PNG、JPEG、WebP 图片。");

    internal static void Dimensions(int w,int h)
    {
        if (w<1 || h<1) throw Damaged();
        if (w>8192 || h>8192 || (long)w*h>40000000)
            throw new CatalogError("单边不能超过 8192 像素，总计不能超过 4000 万像素。");
    }

    // Skia 的部分解码器会容忍缺失尾块或把动画当成首帧，另核对容器。
    static string Container(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[]{137,80,78,71,13,10,26,10}))
        {
            for (int p=8;p<=data.Length-12;)
            {
                uint length=BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
                if (length>data.Length-p-12) throw Damaged();
                var type=data.Slice(p+4,4);
                if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8)) throw StaticOnly();
                p+=12+(int)length;
                if (type.SequenceEqual("IEND"u8) && length==0 && p==data.Length) return "image/png";
            }
            throw Damaged();
        }
        if (data.StartsWith(new byte[]{255,216,255}))
        {
            if (!data.EndsWith(new byte[]{255,217})) throw Damaged();
            return "image/jpeg";
        }
        if (!data.StartsWith("RIFF"u8) || data.Length<20 || !data.Slice(8,4).SequenceEqual("WEBP"u8))
            throw StaticOnly();
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[4..])!=data.Length-8) throw Damaged();
        for (int p=12;p<data.Length;)
        {
            if (p>data.Length-8) throw Damaged();
            var type=data.Slice(p,4);
            var length=BinaryPrimitives.ReadUInt32LittleEndian(data[(p+4)..]);
            if (length>data.Length-p-8 || length+(length&1)>data.Length-p-8) throw Damaged();
            if (type.SequenceEqual("ANIM"u8) || type.SequenceEqual("ANMF"u8) ||
                type.SequenceEqual("VP8X"u8) && length>0 && (data[p+8]&2)!=0) throw StaticOnly();
            p+=8+(int)length+(int)(length&1);
        }
        return "image/webp";
    }

    static (string Type,int Width,int Height,byte[] Thumb) Decode(byte[] data)
    {
        string type=Container(data);
        using var stream=new MemoryStream(data,false);
        using var codec=SKCodec.Create(stream) ?? throw Damaged();
        int w=codec.Info.Width,h=codec.Info.Height;
        Dimensions(w,h);
        if (codec.FrameCount>1) throw StaticOnly();
        using var pixels=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
        if (codec.GetPixels(pixels.Info,pixels.GetPixels())!=SKCodecResult.Success) throw Damaged();
        float scale=Math.Min(1f,480f/Math.Max(w,h));
        var orientation=(int)codec.EncodedOrigin;
        int x=Math.Max(1,(int)Math.Round(w*scale)), y=Math.Max(1,(int)Math.Round(h*scale));
        using var small=new SKBitmap(orientation>=5?y:x,orientation>=5?x:y);
        using (var canvas=new SKCanvas(small))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(small.Width/2f,small.Height/2f);
            canvas.RotateDegrees(orientation switch {3 or 4=>180,5 or 6=>90,7 or 8=>270,_=>0});
            if (orientation is 2 or 4 or 5 or 7) canvas.Scale(-1,1);
            using var image=SKImage.FromBitmap(pixels);
            canvas.DrawImage(image,new SKRect(-x/2f,-y/2f,x/2f,y/2f),new SKSamplingOptions(SKFilterMode.Linear));
        }
        using var thumb=small.Encode(SKEncodedImageFormat.Png,100);
        return (type,w,h,thumb.ToArray());
    }

    public async Task<Asset> Import(Stream input, CancellationToken token=default, Action<string>? stage=null)
    {
        await DecodeGate.WaitAsync(token);
        var temp=Path.Combine(profile.Root,"Temp",Guid.NewGuid().ToString("N")+".import");
        try
        {
            await using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var chunk=new byte[65536];
                int count;
                while ((count=await input.ReadAsync(chunk,token))!=0)
                {
                    if (file.Length+count>Limit) throw new CatalogError("单张图片不能超过 30 MB。");
                    await file.WriteAsync(chunk.AsMemory(0,count),token);
                }
                file.Flush(true);
            }
            stage?.Invoke("staged");
            var data=await File.ReadAllBytesAsync(temp,token);
            var (type,width,height,thumb)=Decode(data);
            var hash=Hash(data);
            var path=Original(hash);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            lock (Writes.Gate)
            {
                token.ThrowIfCancellationRequested();
                // 原图只增加，不覆盖。落盘后中断留下的完整文件可按哈希认领。
                if (!File.Exists(path)) File.Move(temp,path);
                else if (new FileInfo(path).Length!=data.Length || Hash(File.ReadAllBytes(path))!=hash)
                    throw new CatalogError("本机同名资源损坏，请从备份核对。");
                stage?.Invoke("published");
                var result=Writes.Run(profile,db=>{
                    if (db.Assets.SingleOrDefault(a=>a.Hash==hash) is { } existing) return existing;
                    var asset=new Asset(Guid.NewGuid(),hash,data.Length,type,"import");
                    db.Assets.Add(asset);
                    db.ImageSizes.Add(new(asset.Id,width,height));
                    stage?.Invoke("metadata");
                    token.ThrowIfCancellationRequested();
                    return asset;
                });
                Cache(hash,thumb);
                return result;
            }
        }
        finally
        {
            DecodeGate.Release();
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    void Cache(string hash,byte[] thumb)
    {
        try
        {
            var path=Thumbnail(hash);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,thumb);
            File.WriteAllText(path+".sha256",Hash(thumb));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 可从原图重建 */ }
    }

    public async Task<(byte[] Bytes,string Type)> Read(Guid id,bool small,CancellationToken token=default)
    {
        await DecodeGate.WaitAsync(token);
        try
        {
            using var db=new Store(profile.Database);
            var asset=db.Assets.Find(id)??throw new CatalogError("找不到图片。");
            var path=Original(asset.Hash);
            if (!File.Exists(path) || new FileInfo(path).Length!=asset.Bytes) throw Damaged();
            var cache=Thumbnail(asset.Hash);
            if (small && File.Exists(cache) && new FileInfo(cache).Length<2*1024*1024 && File.Exists(cache+".sha256"))
            {
                var thumb=await File.ReadAllBytesAsync(cache,token);
                if (Hash(thumb)==File.ReadAllText(cache+".sha256")) return (thumb,"image/png");
            }
            var data=await File.ReadAllBytesAsync(path,token);
            if (Hash(data)!=asset.Hash) throw Damaged();
            if (!small) return (data,asset.MediaType);
            var generated=Decode(data).Thumb;
            Cache(asset.Hash,generated);
            return (generated,"image/png");
        }
        finally { DecodeGate.Release(); }
    }

    static IQueryable<Asset> Unused(Store db)
    {
        // 世界编辑可暂存到工作区。无法核对草稿时禁止清理。
        Guid? draft=null;
        if (db.Settings.Find("workspace") is { } row)
        {
            try
            {
                using var state=JsonDocument.Parse(row.Value);
                if (state.RootElement.TryGetProperty("worldDraft",out var world) && world.ValueKind!=JsonValueKind.Null &&
                    world.TryGetProperty("cover",out var cover) && cover.TryGetProperty("id",out var id) &&
                    id.ValueKind!=JsonValueKind.Null) draft=id.GetGuid();
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            { throw new CatalogError("工作区草稿无法核对，请恢复后重试。"); }
        }
        return db.Assets.Where(a=>a.Id!=draft && !db.Visuals.Any(v=>v.Avatar==a.Id || v.Portrait==a.Id)
            && !db.AlbumItems.Any(i=>i.AssetId==a.Id)
            && !db.ChatVersions.Any(v=>v.Avatar==a.Id)
            && !db.GroupRevisions.Any(v=>v.Cover==a.Id)
            && !db.GroupEntries.Any(e=>e.Avatar==a.Id)
            && !db.GroupVersions.Any(v=>v.Avatar==a.Id)
            && !db.CreationDrafts.Any(d=>d.Avatar==a.Id || d.Portrait==a.Id));
    }

    public Guid[] Review()
    {
        using var db=new Store(profile.Database);
        return Unused(db).Select(a=>a.Id).ToArray();
    }

    public void RemoveUnused(Guid id)
    {
        lock (Writes.Gate)
        {
            var hash=Writes.Run(profile,db=>{
                var asset=Unused(db).SingleOrDefault(a=>a.Id==id)??throw new CatalogError("资源已有引用或已清理，请重新核对。");
                db.ImageSizes.Remove(db.ImageSizes.Single(i=>i.Id==id));
                db.Assets.Remove(asset);
                return asset.Hash;
            });
            File.Delete(Original(hash));
            File.Delete(Thumbnail(hash));
            File.Delete(Thumbnail(hash)+".sha256");
        }
    }
}
