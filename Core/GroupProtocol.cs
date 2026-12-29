using System.Text.Json;
using System.Text.Encodings.Web;

namespace DreamFlow.Core;

internal record GroupLine(int Item,Guid Actor,string Text);

internal static class GroupProtocol
{
    internal static readonly JsonSerializerOptions Wire=new(JsonSerializerDefaults.Web) {
        Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // item 是从 1 开始的连续批内标识。正式消息和写操作标识只在服务端分配。
    internal static GroupLine[]? Parse(string body,Guid[] speakers)
    {
        if(body.Length>32768)return null;
        try
        {
            using var doc=JsonDocument.Parse(body,new(){MaxDepth=4});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Array || root.GetArrayLength()>6)return null;
            var lines=new List<GroupLine>();
            foreach(var row in root.EnumerateArray())
            {
                if(row.ValueKind!=JsonValueKind.Object || row.EnumerateObject().Count()!=3 ||
                    !row.TryGetProperty("item",out var item) || item.ValueKind!=JsonValueKind.Number ||
                    !item.TryGetInt32(out var order) || order!=lines.Count+1 ||
                    !row.TryGetProperty("actor",out var actor) || actor.ValueKind!=JsonValueKind.String ||
                    !actor.TryGetGuid(out var id) || !speakers.Contains(id) ||
                    !row.TryGetProperty("text",out var text) || text.ValueKind!=JsonValueKind.String ||
                    text.GetString() is not {Length:>0 and <=600} value || string.IsNullOrWhiteSpace(value) ||
                    value.Any(c=>char.IsControl(c) && c is not ('\r' or '\n' or '\t')))return null;
                lines.Add(new(order,id,value));
            }
            return lines.ToArray();
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or FormatException){return null;}
    }

    // 模拟传输根据实际请求中的名单和用户原文生成结构化响应，不读取数据库或界面。
    internal static string Simulate(CompletionRequest request)
    {
        using var doc=JsonDocument.Parse(request.Messages[1].Content);
        var ids=doc.RootElement.GetProperty("speakers").EnumerateArray().Select(v=>v.GetGuid()).ToArray();
        var input=request.Messages[^1].Content;
        if(doc.RootElement.TryGetProperty("rewrite",out _))
            return JsonSerializer.Serialize(new[]{new GroupLine(1,ids.Single(),"（想了想）刚才那句话，我想换个说法。")},Wire);
        if(input.Contains("不用回复") || input.Contains("不必回复"))return "[]";
        var replies=new List<GroupLine>();
        void Say(int i,string text)=>replies.Add(new(replies.Count+1,ids[i%ids.Length],text));
        if(doc.RootElement.TryGetProperty("limits",out var limits) && limits.ValueKind==JsonValueKind.String)
        {
            var people=doc.RootElement.GetProperty("roster").EnumerateArray().ToDictionary(x=>x.GetProperty("id").GetGuid());
            for(int n=0;n<Math.Min(ids.Length,6);n++)
            {
                var person=people[ids[n]];
                var place=person.GetProperty("residence").GetString()!;
                var medium=person.GetProperty("medium").GetString()!;
                var greeting=medium.Contains("玉佩")?"（握紧玉佩）何人在传音？你如何得知我的信物？":
                    medium.Contains("手机")?"（查看手机）这是哪里来的陌生群？能先介绍一下自己吗？":
                    $"（试着用{medium}回话）你们也能看见这行字吗？";
                Say(n,greeting+(input.Contains("南门")?$"我正在{place.Split(" · ")[0]}的南门等人。你说的是哪一座？":""));
            }
        }
        else if(input.Contains("山门") || input.Contains("明天"))
        {
            Say(0,input.Contains("山门")?"山门那边风大，等人的时候可以到檐下避一避。":"明天出发的话，定个碰面的时辰吧。");
            if(ids.Length>1)Say(1,"我想早些出门。你们觉得什么时候合适？");
            Say(0,"等大家说定了再走。");
        }
        else if(input.Contains("谢谢"))Say(0,"不必客气。");
        else
        {
            Say(0,input.Contains('雨')?"好像又有雨声了。":"我在听。你接着说。");
            if(ids.Length>1)Say(1,"我也在，有什么需要一起商量的？");
        }
        return JsonSerializer.Serialize(replies,Wire);
    }
}
