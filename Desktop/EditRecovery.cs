using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DreamFlow.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow;

// 生活与时钟输入不写正式库，不进入备份。每次编辑一个新文件，连续修改合并为最后一次快照。
sealed class EditRecovery(Profile profile)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public record Scope(Guid Branch,Guid? Actor,string Viewer,string Kind);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Input(Guid Branch,Guid? Actor,string Viewer,string Kind,Dictionary<string,string> Fields)
        :Scope(Branch,Actor,Viewer,Kind);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Update(long Seq,Guid Id,Input? Copy);
    sealed record Saved(Guid Id,DateTimeOffset At,string Owner,Input Data);
    static readonly HashSet<string> Labels=[
        "显示名","故事时间","时间模式","离线策略","重设时间","近期关注","长期目标","持续事项","临时情绪","失效时刻",
        "偏好渠道","主动性","分享欲","回复速度","接话倾向","陌生人接受度","消息长度","专属模型",
        "活动","地点","日期","类型","开始","结束","忙碌度","会话","主动发言","免打扰","节奏","冷却分钟","每日上限",
        "世界导演","世界演员","类别","内容","时间","参与者","来源事件","操作","输入","当事人","接收人","公开行动"
    ];
    readonly object gate=new();
    readonly Dictionary<Guid,Update> pending=[];
    readonly Dictionary<Guid,string> owners=[];
    Task? writer;
    long sequence;
    Guid? active;
    bool invalid;
    const int MaxBytes=512*1024;

    static bool Valid(Scope value)=>value.Branch!=Guid.Empty && value.Actor!=Guid.Empty &&
        (value.Viewer,value.Kind,value.Actor) switch {
            ("clock","clock",null)=>true,
            ("author","settings",null)=>true,
            ("author","schedule" or "events" or "activity",not null)=>true,
            ("me","activity",not null)=>true,
            _=>false
        };

    public void Receive(string json)
    {
        try
        {
            if(json.Length>MaxBytes || JsonSerializer.Deserialize<Update>(json,JsonSerializerOptions.Web)
                is not {Seq:>0,Id:var id} item || id==Guid.Empty ||
                item.Copy is {} data && (!Valid(data) || data.Fields is not {Count:>0 and <=32} ||
                    data.Fields.Any(f=>!Labels.Contains(f.Key) || f.Value==null)))
                throw new JsonException();
            lock(gate)
            {
                if(item.Seq<=sequence)return;
                sequence=item.Seq;
                active=item.Copy==null?null:id;
                invalid=false;
                pending[id]=item;
                writer??=Task.Run(Drain);
            }
        }
        catch(JsonException) { lock(gate)invalid=true; }
    }

    void Drain()
    {
        while(true)
        {
            Update item;
            lock(gate)
            {
                if(pending.Count==0){writer=null;return;}
                item=pending.Values.First();
            }
            try
            {
                if(item.Copy==null)
                {
                    Delete(profile,item.Id);
                    owners.Remove(item.Id);
                }
                else
                {
                    if(!owners.TryGetValue(item.Id,out var proof))
                        owners[item.Id]=proof=Proof(profile,item.Copy);
                    Save(profile,new(item.Id,DateTimeOffset.UtcNow,proof,item.Copy));
                }
                lock(gate)if(pending[item.Id].Seq==item.Seq)pending.Remove(item.Id);
            }
            catch(Exception)
            {
                // 保留最新值，下次编辑或显式冲刷时再试。失败时不向日志写草稿或路径。
                lock(gate)
                {
                    if(pending[item.Id].Seq!=item.Seq)continue;
                    writer=null;
                    return;
                }
            }
        }
    }

    public bool Flush(TimeSpan limit)
    {
        Task? waiting;
        lock(gate)
        {
            if(pending.Count!=0)writer??=Task.Run(Drain);
            waiting=writer;
        }
        if(waiting!=null && !waiting.Wait(limit))return false;
        lock(gate)return !invalid && pending.Count==0 && writer==null;
    }

    public bool Dirty { get { lock(gate)return active!=null || invalid; } }
    public long Sequence { get { lock(gate)return sequence; } }

    public void Discard(long expected)
    {
        lock(gate)
        {
            if(sequence!=expected || active is not Guid id || invalid || writer!=null)throw new IOException();
            Delete(profile,id);
            pending.Remove(id);
            owners.Remove(id);
            active=null;
        }
    }

    static string Proof(Profile p,Scope scope)
    {
        if(!Valid(scope))throw new CatalogError("请重新选择分支、身份与编辑对象。");
        using var db=new Store(p.Database);
        db.Database.OpenConnection();
        using var tx=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true);
        using var binding=db.Database.UseTransaction(tx);
        if(db.Branches.Find(scope.Branch) is not {Purpose:"life"} branch ||
            db.Worlds.Find(branch.WorldId) is not {Archived:false} ||
            scope.Viewer!="clock" && db.ClockTargets.Single().BranchId!=branch.Id)
            throw new CatalogError("请核对生活分支。");
        CharacterInstance? actor=null;
        if(scope.Actor is Guid id)
        {
            actor=db.Instances.Find(id);
            if(actor==null || actor.BranchId!=branch.Id || actor.WorldId!=branch.WorldId ||
                (actor.CardRevisionId==null)!=(scope.Viewer=="me") ||
                actor.CardRevisionId is Guid version &&
                    db.ArchiveStates.Find("card",db.CardRevisions.Find(version)!.CardId) is {Archived:true})
                throw new CatalogError("当前身份或人物已失效，请重新核对。");
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            branch.Id,branch.WorldId,scope.Viewer,scope.Kind,scope.Actor,card=actor?.CardRevisionId,
            environment=actor?.EnvironmentId,mode=actor?.Participation,grant=actor?.AuthorizationRevision,control=actor?.Control
        })));
    }

    static void Check(string path)
    {
        try
        {
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("恢复目录不支持链接。");
        }
        catch(FileNotFoundException) { }
        catch(DirectoryNotFoundException) { }
    }
    static string Folder(Profile p)
    {
        var parent=Path.Combine(p.Root,"Recovery");
        var folder=Path.Combine(parent,"Editors");
        Check(parent);
        Check(folder);
        return folder;
    }
    static string FileName(Profile p,Guid id)=>Path.Combine(Folder(p),$"{id:N}.edit");
    static byte[] Entropy(Profile p,Guid id)=>Encoding.UTF8.GetBytes(
        $"DreamFlow/edition1/{Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Root)).ToUpperInvariant()}/{id:N}");

    static void Save(Profile p,Saved saved)
    {
        var path=FileName(p,saved.Id);
        Directory.CreateDirectory(Folder(p));
        Check(path);
        var temp=path+".new";
        Check(temp);
        var plain=JsonSerializer.SerializeToUtf8Bytes(saved);
        try
        {
            if(plain.Length>MaxBytes)throw new InvalidDataException();
            var bytes=ProtectedData.Protect(plain,Entropy(p,saved.Id),DataProtectionScope.CurrentUser);
            using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp,path,true);
        }
        finally {CryptographicOperations.ZeroMemory(plain);}
    }

    static void Delete(Profile p,Guid id)
    {
        var path=FileName(p,id);
        Check(path);
        Check(path+".new");
        if(File.Exists(path))File.Delete(path);
        if(File.Exists(path+".new"))File.Delete(path+".new");
    }

    static Saved? Load(Profile p,Guid id,string proof)
    {
        var path=FileName(p,id);
        Check(path);
        byte[] plain;
        try
        {
            if(new FileInfo(path).Length>MaxBytes+16384)throw new InvalidDataException();
            plain=ProtectedData.Unprotect(File.ReadAllBytes(path),Entropy(p,id),DataProtectionScope.CurrentUser);
        }
        catch(FileNotFoundException) {return null;}
        try
        {
            var saved=JsonSerializer.Deserialize<Saved>(plain)??throw new InvalidDataException();
            return saved.Id==id && saved.Owner==proof?saved:null;
        }
        finally {CryptographicOperations.ZeroMemory(plain);}
    }

    public static void Map(WebApplication app,Profile p)
    {
        app.MapGet("/api/edit-copies/{branch:guid}",(Guid branch,string kind,string viewer,Guid? actor)=>{
            var filter=new Scope(branch,actor,viewer,kind);
            var proof=Proof(p,filter);
            var dir=Folder(p);
            var copies=new List<Saved>();
            if(Directory.Exists(dir))
                foreach(var path in Directory.EnumerateFiles(dir,"*.edit"))
                    if(Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var id) &&
                        Load(p,id,proof) is {} found)copies.Add(found);
            if(Proof(p,filter)!=proof)throw new CatalogError("请重新核对当前编辑对象。");
            return copies.OrderByDescending(c=>c.At).Select(c=>new{c.Id,c.At,c.Data.Fields}).ToArray();
        });
        app.MapPost("/api/edit-copies/{id:guid}/discard",(Guid id,Scope scope)=>{
            if(Load(p,id,Proof(p,scope))==null)throw new CatalogError("副本或当前身份已改变，请重新核对。");
            Delete(p,id);
            return Results.Ok(new{removed=true});
        });
    }
}
