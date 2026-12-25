using System.Text.Json;
using System.Text.RegularExpressions;

namespace DreamFlow.Core;

public record Target(Guid Provider, string Model);
public record Agent(string Id, string Name, string Role, string Template, Target? DefaultTarget,
    decimal Temperature, int Context, int Output, bool Json, bool UseSample, bool UseHistory);
public record AgentBook(Guid Revision, Agent[] Items, Target? DefaultTarget);
public record AgentEdit(Guid Revision, string Action, Agent Item);
public record TrialInput(Guid Revision, string AgentId, Target? Target, string Text, string Extra,
    string Scenario, bool Stream, Guid Previous, bool Thinking=false);
public record ChatLine(string Role, string Content);
public record TrialPreview(TrialInput Input, Target Target, string Address, string Reason, ChatLine[] Messages,
    decimal Temperature, bool Json, Quote Quote, int Omitted)
{
    internal CompletionRequest Transport() => new(Target,Quote.ProviderRevision,Address,[..Messages],Temperature,
        Json,Input.Stream,Input.Thinking,Quote.Request.Output,Quote.Request.Test!=null,Input.AgentId,Input.Scenario,Quote.Request.Input);
}

public sealed class Agents(Profile profile)
{
    const string Key = "agents.v1";
    public static readonly Target Demo = new(Guid.Empty,"demo");
    static Agent Preset(string id, string name, string role, string instruction) =>
        new(id, name, role, instruction + "\n世界：{{world}}\n人物：{{characters}}", null, 0.7m, 8192, 512, false, true, true);
    static readonly Agent[] Defaults = [
        Preset("world","世界构建师","构建世界草稿","给出地点、规则和可供作者选择的冲突。"),
        Preset("character","角色设计师","设计人物档案","从动机和矛盾出发，给出性格与口吻示例。"),
        Preset("plan","小说策划","规划章节","按起因、转折和结果列出情节提纲。"),
        Preset("author","小说主笔","起草小说正文","以行动和细节呈现情节，保持既有设定。"),
        Preset("scene","场景补写","补写选定片段","只补写指定场景，衔接前后文。"),
        Preset("editor","小说编辑","审阅草稿","指出逻辑和文风问题，说明修改理由。"),
        Preset("actor","群聊演员","扮演沈清霜","以角色口吻回应林远，只写自己的话。"),
        Preset("director","世界导演","提出生活事件","说明参与者、事件条件和可选行动。"),
        Preset("memory","记录员","整理有来源的记忆","区分事实、推测和待确认信息，标注来源。")
    ];
    static readonly Regex Variable = new(@"\{\{([^{}]+)\}\}", RegexOptions.CultureInvariant);
    static readonly string[] Names = ["world","characters","user_identity","selected_text"];
    static void Validate(Agent a)
    {
        if (string.IsNullOrWhiteSpace(a.Name) || a.Name.Length>50 || string.IsNullOrWhiteSpace(a.Role) ||
            a.Role.Length>300 || string.IsNullOrWhiteSpace(a.Template) || a.Template.Length>6000 ||
            a.Temperature is <0 or >2 || a.Context is <128 or >1000000 || a.Output<1 || a.Output>=a.Context)
            throw new CatalogError("请核对名称、职责、模板、温度及上下文和输出上限。");
        var literal = Variable.Replace(a.Template, m => Names.Contains(m.Groups[1].Value)
            ? "" : throw new CatalogError("模板包含未登记的变量。"));
        if (literal.Contains("{{") || literal.Contains("}}")) throw new CatalogError("模板变量格式错误。");
    }

    internal static AgentBook Load(Store db) => db.Settings.Find(Key) is { } row
        ? JsonSerializer.Deserialize<AgentBook>(row.Value)! : new(Guid.Empty, [.. Defaults], null);

    public AgentBook Read()
    {
        using var db = new Store(profile.Database);
        return Load(db);
    }

    public AgentBook Edit(AgentEdit edit) => Writes.Run(profile, db =>
    {
        var book = Load(db);
        if (book.Revision != edit.Revision) throw new CatalogError("Agent 已变化，请刷新核对。");
        var item = edit.Item ?? throw new CatalogError("缺少 Agent。");
        var list = book.Items.ToList();
        var index = list.FindIndex(a=>a.Id==item.Id);
        var preset = Defaults.SingleOrDefault(a=>a.Id==item.Id);
        if (edit.Action=="global")
        {
            Resolve(db,item.DefaultTarget ?? Demo);
            book = book with { DefaultTarget=item.DefaultTarget };
        }
        else if (edit.Action=="delete" && index>=0 && preset==null) list.RemoveAt(index);
        else
        {
            if (edit.Action=="reset" && preset!=null) item=preset;
            else if (edit.Action=="create" && list.Count<100)
            {
                item=item with { Id=Guid.NewGuid().ToString("N") };
                index=-1;
            }
            else if (edit.Action!="save" || index<0) throw new CatalogError("无法执行该操作，请核对 Agent 或数量。");
            Validate(item);
            if (item.DefaultTarget!=null) Resolve(db,item.DefaultTarget);
            if (list.Any(a=>a.Id!=item.Id && string.Equals(a.Name,item.Name,StringComparison.OrdinalIgnoreCase)))
                throw new CatalogError("Agent 名称已存在。");
            if (index<0) list.Add(item); else list[index]=item;
        }
        var next=book with { Revision=Guid.NewGuid(), Items=list.ToArray() };
        Workspace.Write(db,Key,JsonSerializer.Serialize(next));
        return next;
    });

    static ModelSpec Resolve(Store db, Target target)
    {
        if (target==Demo) return Billing.Sample;
        var row=db.Providers.Find(target.Provider) ?? throw new CatalogError("所选供应商已删除，请重新选择。");
        return ModelCatalog.Decode(row).Models.SingleOrDefault(m=>m.ModelId==target.Model)
            ?? throw new CatalogError("所选模型不可用，请重新选择。");
    }

    // 在线文本按完整 UTF-8 字节估算，协议开销由各请求契约另计。实际用量以服务回传为准。
    internal static int OnlineTokens(string text) => System.Text.Encoding.UTF8.GetByteCount(text);
    internal static int Tokens(string text) => (System.Text.Encoding.UTF8.GetByteCount(text)+1)/2;
    internal static TrialPreview Build(Store db, TrialInput input, Guid id, ChatLine[] history, Billing ledger, bool online)
    {
        var book=Load(db);
        if (input.Revision!=book.Revision) throw new CatalogError("Agent 已变化，请重新加载。");
        var agent=book.Items.SingleOrDefault(a=>a.Id==input.AgentId) ?? throw new CatalogError("请选择 Agent。");
        if (online && input.Scenario is "plain" or "stream" or "json")
        {
            var selected=input.Target ?? throw new CatalogError("请选择要验证的供应商及模型。");
            var provider=db.Providers.Find(selected.Provider) ?? throw new CatalogError("测试需要已配置的供应商。");
            var testModel=Resolve(db,selected);
            var json=input.Scenario=="json";
            var prompt=json ? "Return only this JSON object: {\"text\":\"OK\"}" : "Reply with only the word OK.";
            var requestId=new EstimateRequest(id,selected.Provider,selected.Model,64,Math.Min(256,testModel.Output),false,input.Scenario);
            var testQuote=Billing.Calculate(db,requestId,ledger.Settings(db));
            return new(input with {Text=prompt,Extra="",Stream=input.Scenario=="stream"},selected,
                ModelCatalog.Decode(provider).Address,"TP-03 固定测试",[new("user",prompt)],1,json,testQuote,0);
        }
        if (online && (input.Scenario!="ok" || input.Target==null || input.Target==Demo))
            throw new CatalogError("在线试聊需要明确选择目标模型。");
        if (string.IsNullOrWhiteSpace(input.Text) || input.Text.Length>6000 || input.Extra is null or { Length:>4000 }
            || input.Scenario is not ("ok" or "missing" or "timeout" or "disconnect" or "refuse" or "invalid" or "limit"))
            throw new CatalogError("请核对试运行输入与模拟结果。");
        var target=input.Target ?? agent.DefaultTarget ?? book.DefaultTarget ?? Demo;
        var model=Resolve(db,target);
        if ((agent.Json && !model.Structured) || (input.Stream && !model.Streaming))
            throw new CatalogError("当前模型未声明所需能力，请调整流式或结构化输出设置。");
        if (agent.Output>model.Output) throw new CatalogError("Agent 输出上限超过模型限制。");
        var template=Variable.Replace(agent.Template, m=>m.Groups[1].Value switch
        {
            "world" when agent.UseSample => "九州仙途 · 听雨阁",
            "characters" when agent.UseSample && agent.Id=="actor" => "沈清霜与林远相约观日，卯时在山门会合。",
            "characters" when agent.UseSample => "沈清霜、林远、白夜在听雨阁相识。",
            "user_identity" => "试运行者",
            "selected_text" when !string.IsNullOrWhiteSpace(input.Extra) => input.Extra,
            _ => throw new CatalogError("模板缺少所需资料，请勾选九州仙途、填写参考文字或修改模板。")
        });
        var system=new ChatLine("system",$"隔离试运行。仅使用提供的资料，不改变正式经历。\n职责：{agent.Role}\n{template}\n"+
            (agent.Json ? "只返回含非空 text 字段的 JSON 对象。" : "输出简体中文文本。"));
        var user=new ChatLine("user",(!string.IsNullOrWhiteSpace(input.Extra) && !agent.Template.Contains("{{selected_text}}")
            ? "本次参考资料：\n"+input.Extra+"\n" : "") + input.Text);
        int limit=Math.Min(agent.Context,model.Context)-agent.Output;
        int Estimate(string s)=>online ? OnlineTokens(s) : Tokens(s);
        int count=Estimate(system.Content)+Estimate(user.Content)+(online?48:16);
        if (count>limit) throw new CatalogError("必要内容和输出预留超出上下文，请缩短输入或调整上限。");
        int first=history.Length;
        while (agent.UseHistory && first>=2)
        {
            int pair=Estimate(history[first-1].Content)+Estimate(history[first-2].Content)+(online?32:12);
            if (count+pair>limit) break;
            first-=2;
            count+=pair;
        }
        var request=new EstimateRequest(id,target.Provider,target.Model,count,agent.Output,false);
        var quote=Billing.Calculate(db,request,ledger.Settings(db));
        var address=target==Demo?"本机内存":ModelCatalog.Decode(db.Providers.Find(target.Provider)!).Address;
        return new(input,target,address,input.Target!=null?"本次指定":agent.DefaultTarget!=null?"Agent 默认":"全局默认",
            [system,..history[first..],user],agent.Temperature,agent.Json,quote,first/2);
    }
}
