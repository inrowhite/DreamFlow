using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamFlow.Core;

[JsonConverter(typeof(JsonStringEnumConverter<CallPurpose>))]
public enum CallPurpose { Trial, Compatibility, SampleDraft, SampleReview, InitializeWorld, Directions, CreateCharacter, ReviseCharacter, LocalChat, OnlineChat, CharacterTrial, LocalGroup, OnlineGroup, Life }

public record Participant(Guid Id,Guid Revision,Guid AuthorizationRevision,string Control)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ArchiveRevision {get;init;}
}
public record ProfileScope(Guid WorldId,Guid BranchId,Guid InstanceId,Guid[] Viewers);
public record ProfileSource(ProfileScope Scope,Guid WorldRevision,Guid BranchRevision,long Generation,
    Guid CardRevision,Guid LatestRevision,Participant[] Participants,Guid[] Fragments,long[] Disclosures);
public record CallOwner(CallPurpose Purpose,string AgentId,Guid AgentRevision,string Selection,
    Guid? ObjectId=null,ProfileSource? Source=null,Guid? ObjectRevision=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ArchiveRevision {get;init;}
}
public record CallOrigin(Guid OperationId,Guid TaskId,Guid AttemptId,Guid ResultId,CallOwner Owner,string Approval);
internal record CallReceipt(string Outcome,string Notice,Meter? Usage,string? ProviderRequestId,string BodyHash,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? SavedChars=null)
{
    // 只有可修正流需要记住首份暂定凭据的摘要，以识别清理失败或迟到重现的旧副本。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstProof {get;init;}
}
internal record CallEvent(Guid TaskId,string Stage,string Reply,CallReceipt? Receipt=null,string ResultState="waiting");
internal record CallResult(ModelCall Task, Charge Charge, CallReceipt? Receipt, CallBody Body)
{
    internal string Reply => Body.Text;
}

// 预览仅由后端业务创建，页面只能按原预览标识确认。摘要排除每次预览分配的流水号。
internal sealed class CallPlan
{
    public Guid OperationId { get; }
    public CallOwner Owner { get; }
    public CompletionRequest Request { get; }
    public Quote Quote { get; }
    public string Digest { get; }
    internal CreationContract? Creation { get; }
    internal TrialContract? Trial { get; }
    // 只在本次后端调度存活。恢复收件不能重建授权。
    internal LifeAuthority? Authority {get;init;}

    internal CallPlan(Guid operationId,CallOwner owner,CompletionRequest request,Quote quote,CreationContract? creation=null,TrialContract? trial=null)
    {
        OperationId=operationId;
        Owner=owner;
        Request=request;
        Quote=quote;
        Creation=creation;
        Trial=trial;
        Digest=Fingerprint();
    }

    string Fingerprint() => Hash(new { Owner,Request,Quote=Quote with {Request=Quote.Request with {Id=Guid.Empty}} });
    internal static string Hash<T>(T data) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    internal CallPlan Freeze()
    {
        // 不共享可变的消息、参与者或片段数组。
        var copy=new CallPlan(OperationId,JsonSerializer.Deserialize<CallOwner>(JsonSerializer.SerializeToUtf8Bytes(Owner))!,
            Request with {Messages=[..Request.Messages]},Quote,
            Creation==null?null:JsonSerializer.Deserialize<CreationContract>(JsonSerializer.SerializeToUtf8Bytes(Creation)),
            Trial==null?null:JsonSerializer.Deserialize<TrialContract>(JsonSerializer.SerializeToUtf8Bytes(Trial))){Authority=Authority};
        if (copy.Digest!=Digest) throw new CatalogError("预览内容已变化，请重新核对。");
        return copy;
    }

    internal void Verify(Store db,bool online,Billing? ledger=null)
    {
        if(Owner.Purpose==CallPurpose.Life)
        {
            LifeService.Verify(db,this,online,ledger);
            return;
        }
        if(Owner.Purpose is CallPurpose.LocalGroup or CallPurpose.OnlineGroup)
        {
            GroupChat.Verify(db,this,online,ledger);
            return;
        }
        if(Owner.Purpose==CallPurpose.CharacterTrial)
        {
            CharacterTrials.Verify(db,this,online,ledger);
            return;
        }
        if(Owner.Purpose is CallPurpose.LocalChat or CallPurpose.OnlineChat)
        {
            PrivateChat.Verify(db,this,online,ledger);
            return;
        }
        var r=Quote.Request;
        var agent=Agents.Load(db);
        var selected=agent.Items.SingleOrDefault(a=>a.Id==Owner.AgentId);
        if (OperationId==Guid.Empty || !Enum.IsDefined(Owner.Purpose) || selected==null || agent.Revision!=Owner.AgentRevision ||
            Request.AgentId!=Owner.AgentId || Request.Target!=new Target(r.Provider,r.Model) ||
            Request.ProviderRevision!=Quote.ProviderRevision || Request.Output!=r.Output || Request.Input!=r.Input ||
            Request.Probe!=(r.Test!=null) || Request.Probe!=(Owner.Purpose==CallPurpose.Compatibility) ||
            Request.Messages.Length==0 || Request.Temperature is <0 or >2)
            throw new CatalogError("目标、Agent 或发送参数已变化，请重新预览。");
        if (Request.Target!=Agents.Demo)
        {
            var row=db.Providers.Find(r.Provider);
            if (row==null || row.Revision!=Quote.ProviderRevision || ModelCatalog.Decode(row).Address!=Request.Address)
                throw new CatalogError("接收服务已变化，请重新预览。");
            var model=ModelCatalog.Decode(row).Models.SingleOrDefault(m=>m.ModelId==r.Model);
            if (model==null || !Request.Probe && (Request.Stream && !model.Streaming || Request.Json && !model.Structured))
                throw new CatalogError("目标模型或能力已变化。");
        }
        if (CreationStudio.IsCreation(Owner.Purpose))
        {
            if (Creation==null || ledger==null || Owner.Source!=null || r.Background || online!=(r.Provider!=Guid.Empty))
                throw new CatalogError("创作请求缺少正式预览。");
            CreationStudio.Verify(db,this,ledger);
            return;
        }
        if (Creation!=null) throw new CatalogError("用途与草稿不符。");
        if (!Request.Probe && (selected.Output!=Request.Output || selected.Json!=Request.Json ||
            selected.Temperature!=Request.Temperature || r.Input>selected.Context-r.Output))
            throw new CatalogError("生成参数与 Agent 配置不符。");
        if (Owner.Purpose is CallPurpose.SampleDraft or CallPurpose.SampleReview)
        {
            if (online || Owner.ObjectId is null || Owner.ObjectId==Guid.Empty)
                throw new CatalogError("演练任务仅允许本机模拟。");
        }
        else if (Owner.Source!=null || Owner.ObjectId!=null || Owner.ObjectRevision!=null || r.Background)
            throw new CatalogError("隔离请求不接受业务资料。");
        if (!Current(db,Owner,Quote)) throw new CatalogError("资料或授权已变化，请重新预览。");
    }

    internal static bool Current(Store db,CallOwner owner,Quote quote)
    {
        if(owner.Purpose==CallPurpose.Life)return LifeService.Current(db,owner,quote);
        if(owner.Purpose is CallPurpose.LocalGroup or CallPurpose.OnlineGroup)
            return (quote.Request.Provider!=Guid.Empty)==(owner.Purpose==CallPurpose.OnlineGroup) && GroupChat.Current(db,owner);
        if(owner.Purpose==CallPurpose.OnlineChat)
            return quote.Request.Provider!=Guid.Empty && PrivateChat.Current(db,owner);
        if(owner.Purpose==CallPurpose.LocalChat)
            return quote.Request.Provider==Guid.Empty && PrivateChat.Current(db,owner);
        var book=Agents.Load(db);
        var r=quote.Request;
        if (book.Revision!=owner.AgentRevision || !book.Items.Any(a=>a.Id==owner.AgentId) ||
            r.Provider!=Guid.Empty && db.Providers.Find(r.Provider)?.Revision!=quote.ProviderRevision) return false;
        if(owner.Purpose==CallPurpose.CharacterTrial)
            return owner.ObjectId is Guid card && owner.ObjectRevision is Guid revision &&
                owner.ArchiveRevision==Archives.Epoch(db,"card",card) &&
                CharacterTrials.Eligible(db,new(card,revision,r.Provider!=Guid.Empty));
        if (owner.Source is not { } source) return true;
        try { return Hash(ProfileContext.Resolve(db,source.Scope,r.Provider).Source)==Hash(source); }
        catch (CatalogError) { return false; }
    }
}

internal static class ProfileContext
{
    // 没有图片、作者核对响应、别名或备注入口。仅按实际接收服务取每位参与者共同获准的文字。
    internal static (ProfileSource Source,VisibleText[] Text) Resolve(Store db,ProfileScope scope,Guid provider)
    {
        if (provider==Guid.Empty || db.Providers.Find(provider)==null ||
            db.Worlds.Find(scope.WorldId) is not {Archived:false} world ||
            db.Branches.Find(scope.BranchId) is not {} branch || branch.WorldId!=world.Id ||
            db.Instances.Find(scope.InstanceId) is not {CardRevisionId:Guid revision,Control:"agent"} subject ||
            subject.BranchId!=branch.Id || scope.Viewers is not {Length:>0})
            throw new CatalogError("任务归属、控制权或服务已失效。");
        var viewers=scope.Viewers.Order().ToArray();
        if(Archives.Paused(db,subject) || db.Instances.Where(i=>viewers.Contains(i.Id)).ToArray().Any(i=>Archives.Paused(db,i)))
            throw new CatalogError("人物已归档，请重新选择。");
        var visible=CharacterProfiles.Select(db,new(People.Revision(db),world.Id,branch.Id,subject.Id,viewers,provider));
        if (visible.Length==0) throw new CatalogError("没有共同获准的可用资料。");
        var card=db.CardRevisions.Find(revision)!.CardId;
        var latest=db.CardRevisions.Where(c=>c.CardId==card).OrderByDescending(c=>c.Number).First().Id;
        var ids=visible.Select(x=>x.Id).ToArray();
        var participants=db.Instances.Where(i=>i.Id==subject.Id || viewers.Contains(i.Id)).OrderBy(i=>i.Id)
            .ToArray().Select(i=>new Participant(i.Id,i.Revision,i.AuthorizationRevision,i.Control){
                ArchiveRevision=i.CardRevisionId is Guid key?Archives.Epoch(db,"card",db.CardRevisions.Find(key)!.CardId):null
            }).ToArray();
        var grants=CharacterProfiles.Active(db).Where(d=>d.SubjectId==subject.Id && ids.Contains(d.FragmentId) &&
            viewers.Contains(d.ViewerId)).Select(d=>d.Id).OrderBy(id=>id).ToArray();
        return (new(scope with {Viewers=viewers},world.Revision,branch.Revision,branch.Generation,revision,latest,
            participants,ids,grants),visible.Select(x=>x.Content).ToArray());
    }
}
