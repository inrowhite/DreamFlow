using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DreamFlow.Core;

// 传输只接收已绑定的协议参数。模拟器额外使用场景、Agent 和估算输入。
public record CompletionRequest(Target Target, Guid ProviderRevision, string Address, ChatLine[] Messages,
    decimal Temperature, bool Json, bool Stream, bool Thinking, int Output, bool Probe,
    string AgentId, string Scenario, int Input)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxLines {get;init;}
}
public record Completion(string Text, Meter? Usage, bool Done, bool Incomplete=false, bool Truncated=false, string? ProviderRequestId=null);
public interface ICompletions
{
    IAsyncEnumerable<Completion> Read(CompletionRequest plan, CancellationToken token);
}

// 故障注入只作用于内存响应。这里不持有 HttpClient、凭据或可访问的服务地址。
public sealed class MockCompletions : ICompletions
{
    static string Reply(CompletionRequest p)
    {
        if(p.Scenario is "life/schedule" or "life/speak")return LifeService.Sample(p);
        if(p.Scenario=="group")return GroupProtocol.Simulate(p);
        if(p.Scenario.StartsWith("rewrite/",StringComparison.Ordinal))
        {
            string[] alternatives=["（轻轻点头）我听到了。让我再想一想。","【檐下】风渐渐小了。你刚才说的，我记下了。","嗯，知道了。如果你愿意，就再说一点吧。"];
            return alternatives[(int.Parse(p.Scenario[8..])-1)%alternatives.Length];
        }
        if(p.Scenario=="chat")
        {
            var input=p.Messages[^1].Content;
            if(input.Contains("晚安")) return "晚安。剩下的事，明天慢慢说。";
            if(input.Contains('雨')) return "雨还没停吗？我倒喜欢听雨落在屋檐上的声音。";
            if(input.Contains("你好") || input.Contains("在吗")) return "嗯，我在。方才有些出神，刚看见你的消息。";
            if(input.Contains("明天")) return "明天的事我还没定下来，等我想一想。";
            if(input.Contains("谢谢")) return "举手之劳，不必放在心上。";
            if(input.Contains('？') || input.Contains('?')) return "让我想想。这件事，我一时还拿不准。";
            string[] replies=["我听着呢。你慢慢说。","原来如此。我倒是没往这个方向想过。",
                "等一下，刚才那句话，我想再琢磨琢磨。","嗯。你提到的这些，我会好好想一想。"];
            return replies[(p.Messages[0].Content.Sum(c=>(int)c)+p.Messages.Length+input.Length)%replies.Length];
        }
        if (p.Scenario.StartsWith("create/",StringComparison.Ordinal)) return CreationOutput.Example(p.Scenario);
        var text=p.AgentId switch
        {
            "world" => "山中有一座听雨阁。每逢晨钟，阁前的云海就会显出一条只存在一炷香的石径。",
            "character" => "她说话很轻，遇事总先替旁人留一条退路。真正让她犹豫的，是有人愿意留下来等她。",
            "plan" => "一、夜雨封山。二、旧约将至，两人在山门重逢。三、晨光照出石阶上的第三行脚印。",
            "author" => "雨停时，檐下还剩一滴水。她伸手去接，远处的钟声恰好落进掌心。",
            "scene" => "风从山口穿过，拂开了竹帘。案上两盏茶，一盏尚温，一盏已经凉透。",
            "editor" => "建议把时间线索提前到人物动身之前，再用一处具体动作交代她为何决定赴约。",
            "director" => "晨雾遮住山路，赴约者可以留在原地等候，也可以循钟声寻找另一条上山的路。",
            "memory" => "来源：本次试运行。已知：用户提出了新的请求。待确认：后续安排尚未成为正式经历。",
            "actor" when p.Messages[0].Content.Contains("卯时") => "沈清霜：卯时在山门见。山路湿滑，你带上灯，我来备茶。",
            _ => "这是一段隔离的模拟回复。你可以继续追问，或调整模板后重新预览。"
        };
        if (p.Messages.Length>2) text="接着上一轮，"+text;
        if (p.Scenario=="invalid") return p.Json?"{\"wrong\":1}":" ";
        while (text.Length>0 && Agents.Tokens(p.Json?JsonSerializer.Serialize(new { text }):text)>p.Output)
            text=text[..^1];
        return p.Json?JsonSerializer.Serialize(new { text }):text;
    }

    public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,[EnumeratorCancellation] CancellationToken token)
    {
        var scenario=plan.Scenario;
        if (scenario=="timeout") await Task.Delay(Timeout.Infinite,token);
        if (scenario=="refuse") throw new CatalogError("模拟服务拒绝了请求。");
        if (scenario=="limit") throw new CatalogError("模拟服务限流，请稍后手动重试。");
        var text=Reply(plan);
        var usage=scenario=="missing"?null:new { prompt_tokens=plan.Input,
            completion_tokens=Agents.Tokens(text), prompt_tokens_details=new { cached_tokens=0 } };
        using var wire=new StringWriter();
        if (!plan.Stream)
        {
            if (scenario=="disconnect") throw new IOException();
            wire.Write(JsonSerializer.Serialize(new { choices=new[] { new { message=new { content=text }, finish_reason="stop" } }, usage }));
        }
        else
        {
            for (int i=0;i<text.Length;i+=3)
            {
                var content=text.Substring(i,Math.Min(3,text.Length-i));
                wire.WriteLine("data: "+JsonSerializer.Serialize(new { choices=new[] { new { delta=new { content } } } }));
                wire.WriteLine();
                if (scenario=="disconnect") break;
            }
            if (scenario!="disconnect")
            {
                wire.WriteLine("data: "+JsonSerializer.Serialize(new { choices=new[] { new { finish_reason="stop" } } }));
                wire.WriteLine();
                wire.WriteLine("data: "+JsonSerializer.Serialize(new { choices=Array.Empty<object>(), usage }));
                wire.WriteLine();
                wire.WriteLine("data: [DONE]");
            }
        }
        using var reader=new StringReader(wire.ToString());
        await foreach (var part in CompletionReader.Parse(reader,plan.Stream,token))
        {
            if (!part.Done) await Task.Delay(85,token);
            yield return part;
        }
    }
}
