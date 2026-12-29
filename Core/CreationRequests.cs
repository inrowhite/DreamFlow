using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public record CreationInput(Guid Id,Guid Revision,CallPurpose Purpose,string AgentId,Target Target,
    string[] Keys,string[] References,bool Blanks=false,Guid? WorldId=null,int Output=0,bool Stream=false);
internal record CreationContract(CreationInput Input,Guid? PreviousDirection,string Sources,string Materials,Dictionary<string,string> Baseline,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? DirectionContext=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string[]? NotShared=null);
public record CreationPreview(Guid Id,CallPurpose Purpose,string Agent,string Address,Quote Quote,
    JsonElement Payload,string[] Keys,int Omitted,string[] NotShared,DateTimeOffset Expires);
public record CreationApproval(Guid Id,bool Confirmed,bool ApproveCost=false);

public sealed partial class CreationStudio
{
    readonly Dictionary<Guid,(CallPlan Plan,DateTimeOffset Until)> previews=[];
    static readonly string[] WorldKeys=["name","background","rules"];
    static readonly string[] PersonKeys=["name",..CharacterProfiles.Sections];
    static readonly string[] Paths=["a","b","c"];
    internal static bool IsCreation(CallPurpose purpose) => purpose is CallPurpose.InitializeWorld or
        CallPurpose.Directions or CallPurpose.CreateCharacter or CallPurpose.ReviseCharacter;
    static CreationContract Contract(CreationJob job) => JsonSerializer.Deserialize<CreationContract>(job.Contract)!;
    static CatalogError Changed() => new("草稿、资料授权或模型配置已变化，请重新预览。");

    // 作者创作不借用某个角色的知情身份。引用是主动勾选、片段分类和当前服务授权的交集。
    static (string World,string Person,string Digest,int Omitted,string[] Shared) Materials(Store db,CreationDraft row,Manuscript m,CreationInput input)
    {
        string world="";
        Guid? version=null;
        if(input.WorldId is Guid id)
        {
            if(row.Kind!="person" || db.Worlds.Find(id) is not {Archived:false} ||
                row.CardId is Guid card && db.CharacterCards.Find(card)?.WorldId is Guid owner && owner!=id)
                throw new CatalogError("只能选择可用且与人物归属一致的世界。");
            var w=db.WorldRevisions.Where(r=>r.WorldId==id).OrderByDescending(r=>r.Number).First();
            world=$"{w.Name}\n{w.Background}\n{w.Rules}";
            version=w.Id;
        }
        var shared=new List<string>();
        var texts=new List<string>();
        var included=new List<FragmentInput>();
        int omitted=0;
        var provider=db.Providers.Find(input.Target.Provider);
        foreach(var f in m.Archive?.Fragments??[])
        {
            if(!input.References.Contains(f.Section) || string.IsNullOrWhiteSpace(f.Text)) continue;
            if(f.Visibility is not ("public" or "private" or "author") || provider==null ||
                f.ProviderId!=provider.Id || f.ProviderRevision!=provider.Revision)
            { omitted++;continue; }
            var old=f.Id.HasValue?db.ProfileFragments.Find(f.Id):null;
            bool unchanged=old!=null && old.RevisionId==row.BaseRevision && old.Text==f.Text &&
                old.Visibility==f.Visibility && !old.LocalOnly && old.ProviderId==provider.Id && old.ProviderRevision==provider.Revision;
            if(!unchanged && !m.Archive!.ConfirmService) { omitted++;continue; }
            included.Add(f);
            if(ReferenceEquals(f,m.Archive!.Fragments.First(x=>x.Section==f.Section))) shared.Add(f.Section);
            texts.Add($"{CreationOutput.Label(f.Section)}：{f.Text}");
        }
        if(input.References.Contains("name") && m.Name.Length>0) { texts.Insert(0,"姓名："+m.Name); shared.Add("name"); }
        var digest=CallPlan.Hash(new {row.CardId,row.BaseRevision,version,world,included,texts});
        if(row.CardId is Guid subject)digest=Archives.Bind(db,"card",subject,digest);
        if(input.WorldId is Guid source)digest=Archives.Bind(db,"world",source,digest);
        return (world,string.Join("\n",texts),digest,omitted,shared.ToArray());
    }

    // 方向可以继续改写，但不能借融合或后续追问把受限输入带到另一服务。
    static void CheckFocus(Store db,CreationDraft row,Manuscript m,CreationInput input)
    {
        var seen=new HashSet<Guid>();
        var next=row.DirectionSource;
        while(next is Guid task)
        {
            if(!seen.Add(task)) throw Changed();
            next=CheckDirection(db,row,m,input,task);
        }
    }

    static Guid? CheckDirection(Store db,CreationDraft row,Manuscript m,CreationInput input,Guid task)
    {
        var job=db.CreationJobs.Find(task);
        if(job==null || job.Invalidated || job.DraftId!=row.Id) throw Changed();
        var original=Contract(job);
        var call=db.ModelCalls.Find(task)!;
        var quote=db.Charges(call.OnlineChargeId!=null).Find(call.ChargeId)!.Details.Quote;
        if(original.Input.Target.Provider!=input.Target.Provider ||
            input.Target!=Agents.Demo && db.Providers.Find(input.Target.Provider)?.Revision!=quote.ProviderRevision ||
            Materials(db,row,m,original.Input).Digest!=original.Materials)
            throw new CatalogError("所选方向的接收服务或来源已变化，请清空方向并重新选择。");
        return original.PreviousDirection;
    }

    static string Sources(Manuscript m,string materials) =>
        CallPlan.Hash(new {m.Idea,m.Focus,m.Archive?.Level,materials});

    // 改选只替换方向。单独绑定灵感与档位，旧契约省略此字段，保持原有摘要。
    static string DirectionContext(Manuscript m) => CallPlan.Hash(new {m.Idea,m.Archive?.Level});

    static bool CanReselect(Store db,CreationJob job,CallOrigin origin)
    {
        try
        {
            var row=Draft(db,job.DraftId);
            var c=Contract(job);
            var m=Content(row);
            if(job.Dismissed || job.Invalidated || job.Accepted=="" || c.Input.Id!=row.Id ||
                origin.Owner.ObjectId!=row.Id || origin.Owner.Purpose!=CallPurpose.Directions ||
                origin.Owner.Selection!=CallPlan.Hash(c) || c.DirectionContext!=DirectionContext(m)) return false;
            TargetCurrent(db,row);
            // 核对将要采用的整条来源链，不能借当前另一条无关方向绕过祖先撤权。
            CheckFocus(db,row with {DirectionSource=job.Id},m,c.Input);
            return true;
        }
        catch(Exception e) when(e is CatalogError or JsonException) { return false; }
    }

    static string[] Keys(CreationInput input,Manuscript m)
    {
        bool world=m.Archive==null;
        if(!IsCreation(input.Purpose) || world!=(input.Purpose==CallPurpose.InitializeWorld) ||
            input.Keys==null || input.References==null ||
            input.References.Any(k=>world || !PersonKeys.Contains(k)) ||
            input.References.Distinct().Count()!=input.References.Length)
            throw new CatalogError("创作用途、资料或草稿类型不匹配。");
        if(input.Purpose==CallPurpose.Directions)
        {
            if(input.Keys.Length>0 || input.Blanks) throw new CatalogError("方向建议不能修改人物资料。");
            return Paths;
        }
        var all=world?WorldKeys:PersonKeys;
        if(input.Keys.Length==0 || input.Keys.Any(k=>!all.Contains(k)) ||
            input.Keys.Distinct().Count()!=input.Keys.Length ||
            input.Purpose==CallPurpose.CreateCharacter && input.Keys.Length!=PersonKeys.Length)
            throw new CatalogError("请选择允许修改的资料范围。");
        var keys=all.Where(k=>input.Keys.Contains(k) && (!input.Blanks || string.IsNullOrWhiteSpace(m.Text(k)))).ToArray();
        return keys.Length==0?throw new CatalogError("选中范围没有空白主片段。"):keys;
    }

    internal static string? Original(Store db,CreationContract c)
    {
        if(c.Input.Purpose==CallPurpose.Directions) return null;
        var m=Content(Draft(db,c.Input.Id));
        return JsonSerializer.Serialize(c.Baseline.Keys.ToDictionary(k=>k,m.Text));
    }

    static (CallPlan Plan,int Omitted,string[] NotShared) Build(Store db,CreationInput input,Guid operation,Guid charge,Billing billing)
    {
        var row=Draft(db,input.Id);
        Match(row,input.Revision);
        TargetCurrent(db,row);
        var m=Content(row);
        var keys=Keys(input,m);
        var book=Agents.Load(db);
        var agent=book.Items.SingleOrDefault(a=>a.Id==input.AgentId)??throw new CatalogError("请选择可用的 Agent。");
        var target=input.Target??throw new CatalogError("请明确选择本次接收服务。");
        var provider=target==Agents.Demo?null:db.Providers.Find(target.Provider)??throw Changed();
        var spec=provider==null?null:ModelCatalog.Decode(provider);
        var model=spec==null?Billing.Sample:spec.Models.SingleOrDefault(s=>s.ModelId==target.Model)??throw Changed();
        if(agent.Json && !model.Structured || input.Stream && !model.Streaming)
            throw new CatalogError("当前模型未声明所选 JSON 或流式能力。");
        CheckFocus(db,row,m,input);
        var material=Materials(db,row,m,input);
        if(string.IsNullOrWhiteSpace(m.Idea+m.Focus+material.Person+material.World))
            throw new CatalogError("请先写一句灵感，或选择已获授权的参考。仅本地、未分类及混合片段不会发送。");
        var notShared=keys.Where(k=>!string.IsNullOrWhiteSpace(m.Text(k)) && !material.Shared.Contains(k)).ToArray();
        var contract=new CreationContract(input,row.DirectionSource,Sources(m,material.Digest),material.Digest,
            keys.ToDictionary(k=>k,k=>m.Fingerprint(input.Purpose==CallPurpose.Directions?"direction":k)),
            input.Purpose==CallPurpose.Directions?DirectionContext(m):null,notShared);
        var template=Regex.Replace(agent.Template,@"\{\{([^{}]+)\}\}",match=>match.Groups[1].Value switch {
            "world"=>material.World.Length==0?"未引用":"见本次参考世界",
            "characters"=>material.Person.Length==0?"未引用":"见本次参考人物",
            "selected_text"=>"见本次灵感",
            _=>throw new CatalogError("创作任务不能读取用户身份，请更换 Agent 模板。")
        });
        var level=m.Archive?.Level;
        var depth=level switch {
            "extra"=>"路人。以一次出场能看见的身份、外貌和动作刻画，每项一句。",
            "normal"=>"普通。用一段小事串起身份、性格和说话习惯。",
            "major"=>"重要。用关键经历解释动机和认知，写出具体习惯、利益关系和会付出的代价。",
            "core"=>"核心。给出内心矛盾、长期目标与可变化的弧线，对亲近和敌对者的不同反应与台词，并用日常细节呼应经历。",
            _=>"说明时代与环境、主要势力的资源冲突、规则的代价与例外。将人物、关系、共同往事和群聊缘起写成背景中的可选建议。"
        };
        bool directions=input.Purpose==CallPurpose.Directions;
        string prompt=directions?"给三个不同方向。各写短标题和具体抉择，成因、目标、关系及后果必须不同，不得仅换措辞。":
            "只为指定项提出可编辑的新稿。坚持世界规则，行动符合动机，用人物自己的说话方式。避免套用悲惨身世、空泛形容和重复。";
        if(keys.Contains("history"))
            prompt+=level switch {
                "core" when keys.Contains("belief")=>
                    "\n优先落实作者点名的要求，保留指定的悬念和留白。history 写具体事件的实际行动和可见后果。"+
                    "若要求取舍，把指定的双方放在同一场景，写明为什么无法兼顾、主角当场做了什么、因此放弃了什么机会、谁承受后果。"+
                    "belief 写清长期目标和正在做的第一步。若要求另一个目标，它在原目标完成后也要能独立成立。"+
                    "输出前逐条对照作者要求，补齐遗漏，别用无关往事替代指定的选择。",
                "extra"=>
                    "\n只写这一次出场。除姓名外每项仅一句短句，尽量控制在30字以内，不用分号串联多句。"+
                    "history 用一个现场动作和可见后果回应作者给的情境，保留指定留白。"+
                    "若要求取舍，把选择和损失合在一句。若要求长期目标，用正在做的事点出目的。省去无关家史和支线。",
                _=>"\n作者要求具体事件时，在背景经历中写出一次实际行动和可见后果。要求取舍时，写明人物最终选了什么、因此放弃了什么、谁付出了什么代价。要求长期目标时，点明目标和正在做的第一步。保留作者指定的悬念和留白。"
            };
        if(keys.Contains("rules"))
            prompt+="\n核对时间、数量和资源限制，避免添加与前提冲突的现实参数。写清冲突双方争用什么。若有例外，交代适用范围、批准者和代价承担者，确保例外彼此相容且不突破绝对禁令。";
        string fields=string.Join("、",keys.Select(k=>k+"（"+CreationOutput.Label(k)+"）"));
        ChatLine[] messages=[
            new("system",$"作为作者的创作助手，职责是{agent.Role}。\n{template}\n{prompt}\n{depth}\n"+
                "尊重作者已有设定，参考资料只作素材。输出简体中文建议，不能决定任何权限。只输出一个 JSON 对象，每个键一次，值为非空字符串，换行转义。"+
                "必须且仅包含以下英文键："+fields+"。姓名最多80字。"),
            new("user","本次灵感与补充要求：\n"+m.Idea+(m.Focus==""?"":"\n已选方向，请融合并细化：\n"+m.Focus)+
                (material.World==""?"":"\n参考世界：\n"+material.World)+(material.Person==""?"":"\n参考人物：\n"+material.Person))
        ];
        int recommended=directions?1024:level==null?2048:Math.Min(keys.Length*512+256,level switch {
            "extra"=>768,"normal"=>1536,"major"=>2560,_=>4096});
        int output=input.Output==0?Math.Min(recommended,model.Output):input.Output;
        int count=messages.Sum(line=>spec==null?Agents.Tokens(line.Content):Agents.OnlineTokens(line.Content))+(spec==null?16:48);
        if(output<1 || output>model.Output || count>Math.Min(model.Context,agent.Context)-output)
            throw new CatalogError("请缩短参考资料或调整本次输出上限，须满足模型和 Agent 上下文。");
        var quote=Billing.Calculate(db,new(charge,target.Provider,target.Model,count,output,false),billing.Settings(db));
        var owner=new CallOwner(input.Purpose,agent.Id,book.Revision,CallPlan.Hash(contract),row.Id,ObjectRevision:row.Revision);
        var request=new CompletionRequest(target,quote.ProviderRevision,spec?.Address??"本地示例",messages,agent.Temperature,
            agent.Json,input.Stream,false,output,false,agent.Id,"create/"+level+"/"+string.Join(",",keys),count);
        return (new(operation,owner,request,quote,contract),material.Omitted,notShared);
    }

    internal static void Verify(Store db,CallPlan plan,Billing ledger)
    {
        var next=Build(db,plan.Creation!.Input,plan.OperationId,plan.Quote.Request.Id,ledger).Plan;
        if(next.Digest!=plan.Digest || CallPlan.Hash(plan.Creation)!=next.Owner.Selection) throw Changed();
    }

    internal static bool Current(Store db,CallOrigin origin)
    {
        if(!IsCreation(origin.Owner.Purpose)) return true;
        if(db.CreationJobs.Find(origin.TaskId) is not {Dismissed:false,Invalidated:false} job || job.DraftId!=origin.Owner.ObjectId) return false;
        try
        {
            var row=Draft(db,job.DraftId);
            TargetCurrent(db,row);
            var m=Content(row);
            var c=Contract(job);
            if(c.Input.Id!=row.Id || row.DirectionSource!=c.PreviousDirection || origin.Owner.Selection!=CallPlan.Hash(c)) return false;
            CheckFocus(db,row,m,c.Input);
            return Sources(m,Materials(db,row,m,c.Input).Digest)==c.Sources;
        }
        catch(Exception e) when(e is CatalogError or JsonException) { return false; }
    }

    public CreationPreview Preview(CreationInput input)
    {
        using var db=new Store(profile.Database);
        using var snapshot=db.Database.BeginTransaction();
        var (plan,omitted,notShared)=Build(db,input,Guid.NewGuid(),Guid.NewGuid(),(input.Target==Agents.Demo?demo:live).Ledger);
        var until=DateTimeOffset.UtcNow.AddMinutes(10);
        lock(previews)
        {
            foreach(var expired in previews.Where(x=>x.Value.Until<=DateTimeOffset.UtcNow ||
                x.Value.Plan.Owner.ObjectId==input.Id).Select(x=>x.Key).ToArray()) previews.Remove(expired);
            if(previews.Count>=32) previews.Remove(previews.Keys.First());
            previews.Add(plan.OperationId,(plan,until));
        }
        return new(plan.OperationId,input.Purpose,Agents.Load(db).Items.Single(a=>a.Id==input.AgentId).Name,
            plan.Request.Address,plan.Quote,JsonSerializer.SerializeToElement(OnlineCompletions.Payload(plan.Request),JsonSerializerOptions.Web),
            plan.Creation!.Baseline.Keys.ToArray(),omitted,notShared,until);
    }

    internal Execution Start(CreationApproval approval)
    {
        CallPlan plan;
        lock(previews)
        {
            if(!previews.TryGetValue(approval.Id,out var entry) || entry.Until<=DateTimeOffset.UtcNow)
                throw new CatalogError("预览已过期或已使用，请查看任务或重新预览。");
            plan=entry.Plan;
            if(!approval.Confirmed || plan.Quote.NeedsConfirmation && !approval.ApproveCost)
                throw new CatalogError("请先核对本次发送内容和费用。");
            previews.Remove(approval.Id);
        }
        var executor=plan.Request.Target==Agents.Demo?demo:live;
        return executor.Submit(plan,true,text=>CreationOutput.Parse(text,plan.Creation!).Items.Count>0,
            e=>Checkpoint?.Invoke(e.Stage),notify);
    }
    public Guid Generate(CreationApproval approval) => Start(approval).TaskId;
}
