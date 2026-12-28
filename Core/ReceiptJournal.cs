using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

// 仅在 sent 与数据库收件之间补足进程退出窗口。可修正流的首值与终态分别发布，
// 正文、自由文本、供应商回包和凭据均不进入这里。写文件时不持有数据库事务。
internal sealed class ReceiptJournal
{
    const string LibraryKey="model.receipts.library";
    const int Legacy=1,Provisional=2,Sealed=3,Single=4;
    readonly string path;
    readonly string binding;
    readonly Guid task;
    readonly bool online;
    Evidence? published;
    internal string? FirstProof {get;private set;}

    internal sealed record Evidence(int Format,Guid Task,bool Online,Meter Usage,bool Final,
        string Outcome,string BodyHash,int? SavedChars,string Proof)
    {
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public string? FirstProof {get;init;}
        // 旧在线首份文件无法区分整包和仍能修正的流。旧的最终文件和固定单值模拟不受影响。
        internal bool Unconfirmed()=>Format==Provisional || Format==Legacy && Online && !Final;
        internal CallReceipt Receipt()=>Unconfirmed()
            ? new("失败","流式用量未能确认，请保留预留并核对流水。",null,null,BodyHash,SavedChars){FirstProof=Proof}
            : new(Outcome,Outcome=="成功"?"":"中断后已找回用量，请核对流水和已保存的片段。",
                Usage,null,BodyHash,SavedChars){FirstProof=FirstProof};
        internal bool Matches(CallReceipt receipt)
        {
            if(Unconfirmed() && receipt.FirstProof==Proof)return true;
            return Format!=Provisional && FirstProof==receipt.FirstProof && Usage==receipt.Usage &&
                (!Final || Outcome==receipt.Outcome && BodyHash==receipt.BodyHash && SavedChars==receipt.SavedChars);
        }
    }

    static readonly JsonSerializerOptions Strict=new(){RespectRequiredConstructorParameters=true};
    internal static string Folder(Profile profile)=>Path.Combine(profile.Root,"Receipts");
    internal static string FileName(Profile profile,Guid task)=>Path.Combine(Folder(profile),$"{task:N}.json");
    internal static bool StorageError(Exception e)=>e is IOException or UnauthorizedAccessException;

    internal ReceiptJournal(Store db,Profile profile,ModelCall row,Charge charge,bool dispatch=false)
    {
        path=FileName(profile,row.Id);
        online=row.OnlineChargeId.HasValue;
        task=row.Id;
        var library=db.Settings.Find(LibraryKey)?.Value;
        if(dispatch && library==null)
        {
            library=Guid.NewGuid().ToString("N");
            db.Settings.Add(new(LibraryKey,library));
        }
        // 来源、请求、原价和汇率都在原始 Snapshot 中。不复制它们，也不依赖当前设置。
        binding=Guid.TryParseExact(library,"N",out var id) && id!=Guid.Empty
            ?CallPlan.Hash(new {Library=id,online,row.Id,row.OperationId,row.AttemptId,row.ResultId,row.Digest,
                row.Sent,Charge=charge.Id,charge.Day,charge.Snapshot}):"";
        if(dispatch && binding=="")throw new CatalogError("无法核对本机收件归属，请检查资料库。");
    }

    internal void Verify(ReceiptJournal expected)
    {
        if(binding=="" || binding!=expected.binding)throw new InvalidDataException("收件与原流水不匹配。");
    }

    string Proof(Evidence value)=>CallPlan.Hash(new {binding,Receipt=value with {Proof=""}});

    internal static bool Reliable(Meter usage)=>!usage.Manual && Billing.Valid(usage) &&
        !(usage.Reasoning<0 || usage.Reasoning>usage.Output);

    internal Evidence? Read()
    {
        var first=ReadFile(path,false);
        var last=online?ReadFile(path+".seal",true):null;
        if(last!=null && first!=null && (first.Format!=Provisional || first.Proof!=last.FirstProof))
            throw new InvalidDataException("流式收件与首份凭据冲突。");
        return last??first;
    }

    Evidence? ReadFile(string name,bool seal)
    {
        try
        {
            using var file=File.OpenRead(name);
            if(file.Length is <=0 or >4096)throw new InvalidDataException();
            var bytes=new byte[(int)file.Length];
            file.ReadExactly(bytes);
            var item=JsonSerializer.Deserialize<Evidence>(bytes,Strict);
            if(binding=="" || item==null || item.Task!=task || item.Online!=online ||
                (seal?item.Format!=Sealed || !item.Final || item.FirstProof is not {Length:64} || !item.FirstProof.All(char.IsAsciiHexDigit)
                    :item.Format is not (Legacy or Single or Provisional) || item.FirstProof!=null ||
                        item.Format==Provisional && (!online || item.Final)) ||
                item.Usage==null || !Reliable(item.Usage) || item.Proof!=Proof(item) ||
                item.BodyHash is not {Length:64} || !item.BodyHash.All(char.IsAsciiHexDigit) ||
                item.Outcome is not ("成功" or "失败" or "超时" or "已取消" or "结果不明") ||
                item.SavedChars is <0 or >CallJournal.MaxChars || item.SavedChars!=null && item.Outcome!="失败" ||
                !item.Final && item.SavedChars==null ||
                !bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(item)))
                throw new InvalidDataException("本机收件校验失败。");
            return item;
        }
        catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return null;}
    }

    // 可变累计值首份落盘之前即标记为暂定。首值文件即使被独占也不影响另行发布终态。
    internal void Observe(Meter usage,string hash,int saved,bool stream)
    {
        if(!online || !stream){Save(usage,false,"失败",hash,saved);return;}
        if(FirstProof!=null)return;
        var first=new Evidence(Provisional,task,online,usage,false,"失败",hash,saved,"");
        FirstProof=Proof(first);
        Publish(first with {Proof=FirstProof},path);
    }

    internal void Save(Meter usage,bool final,string outcome,string hash,int? saved)
    {
        var item=new Evidence(FirstProof==null?Single:Sealed,task,online,usage,final,outcome,hash,saved,""){FirstProof=FirstProof};
        Publish(item with {Proof=Proof(item)},FirstProof==null?path:path+".seal");
    }

    void Publish(Evidence item,string destination)
    {
        var staging=destination+".new";
        bool created=false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool replace=false;
            if(destination==path && published!=null && ReadFile(path,false) is {} prior)
            {
                if(prior!=published)return; // 外来内容留待核对，禁止覆盖
                replace=true;
            }
            using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                file.Write(JsonSerializer.SerializeToUtf8Bytes(item));
                file.Flush(true);
            }
            File.Move(staging,destination,replace);
            published=item;
        }
        catch(Exception e) when(StorageError(e) || e is InvalidDataException or JsonException)
        {
            // 仅清除自己创建的临时文件。原证据保留，不阻断独立 Record。
            if(created)DiscardStaging(destination);
        }
    }

    internal void Retire(CallReceipt receipt)
    {
        try
        {
            if(Read() is {} item)
            {
                if(!item.Matches(receipt))throw new InvalidDataException("本机收件与已入账记录冲突。");
                if(item.Unconfirmed() && receipt.Usage==null)return;
                File.Delete(path);
                if(item.Format==Sealed)File.Delete(path+".seal");
            }
        }
        catch(Exception e) when(StorageError(e)){ /* 下次启动重新比对。 */ }
    }

    static void DiscardStaging(string path)
    {
        try {File.Delete(path+".new");}
        catch(Exception e) when(StorageError(e)){ }
    }

    // 仅独占启动时处理未发布的半写文件。未知名称或找不到原任务的文件保留供核对。
    internal static Guid[] Pending(Profile profile)
    {
        try
        {
            var ids=new List<Guid>();
            foreach(var file in Directory.EnumerateFiles(Folder(profile),"*.json*"))
            {
                var name=Path.GetFileName(file);
                if(name.Length<32 || !Guid.TryParseExact(name[..32],"N",out var id))continue;
                if(name[32..] is ".json.new" or ".json.seal.new")DiscardStaging(file[..^4]);
                else if(name[32..] is ".json" or ".json.seal")ids.Add(id);
            }
            return ids.Distinct().ToArray();
        }
        catch(Exception e) when(StorageError(e)){return [];}
    }
}
