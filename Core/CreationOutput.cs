using System.Text.Encodings.Web;
using System.Text.Json;

namespace DreamFlow.Core;

internal record CreationOutput(Dictionary<string,string> Items,string Warning)
{
    internal static string Label(string key) => key switch {
        "name"=>"名称","background"=>"背景与可选建议","rules"=>"世界规则","basic"=>"基础资料",
        "appearance"=>"外貌与形象","personality"=>"性格与行为","history"=>"背景经历","belief"=>"认知与观念",
        "speech"=>"表达习惯","life"=>"日常生活","a"=>"方向一","b"=>"方向二","c"=>"方向三",
        _=>throw new CatalogError("未知资料组。")
    };

    internal static CreationOutput Parse(string text,CreationContract contract)
    {
        if(text.Length>500000) return new([],"建议过长，请缩小范围。");
        try
        {
            using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=6});
            if(doc.RootElement.ValueKind!=JsonValueKind.Object) return new([],"需要 JSON 对象。");
            var seen=new HashSet<string>();
            var items=new Dictionary<string,string>();
            bool ignored=false;
            bool paths=contract.Input.Purpose==CallPurpose.Directions;
            foreach(var field in doc.RootElement.EnumerateObject())
            {
                var key=field.Name;
                if(!seen.Add(key)) return new([],"返回了重复字段，无法判断应采用哪一项。");
                if(!contract.Baseline.ContainsKey(key) || field.Value.ValueKind!=JsonValueKind.String)
                { ignored=true;continue; }
                var value=field.Value.GetString()!.Trim();
                if(value.Length==0 || value.Length>(paths?3500:key=="name"?80:key is "background" or "rules"?20000:50000)
                    || key=="name" && value.Any(char.IsControl) || paths && items.ContainsValue(value))
                { ignored=true;continue; }
                items.Add(key,value);
            }
            if(items.Count==0) return new([],"没有范围内的有效文字，空值、错误类型和越界内容不会写入。");
            return new(items,ignored || items.Count!=contract.Baseline.Count?
                "有缺项、越界、重复方向或无效值，仅列出范围内有效建议。":"");
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException)
        { return new([],"未收到完整、可读的 JSON，请核对输出上限与服务格式。"); }
    }

    internal static string Example(string scenario)
    {
        var parts=scenario.Split('/');
        var sample=new Dictionary<string,string> {
            ["a"]="守渡人 · 她要查清旧案，却答应护送仇家的幼子过江。天亮之前，她必须决定把证人交给谁。",
            ["b"]="失忆的制图师 · 她能看见被抹去的路。每补回一段地形，就会忘掉一个亲近的人。",
            ["c"]="无名说书客 · 她用三种结局试探听众，想引出当年的告密者，却等来了自称死者的旅人。",
            ["name"]=parts[1]==""?"潮落九州":"陆照微",
            ["background"]="退潮后的江底露出一条灵脉。渡口人靠它照夜，山上三宗却要封江。可选往事：守渡人与巡河使曾在枯水年合刻水尺，如今两人各执半枚印信。",
            ["rules"]="灵气随潮迁移，离水一夜便散。抽取上游灵气会让下游的灯逐盏熄灭。每月只有朔夜能横渡旧河床。",
            ["basic"]="守渡的剑修，替夜行人掌灯。",["appearance"]="青布束发，右袖缝着一截旧渡绳。",
            ["personality"]="待人疏淡，总把干燥的座位留给最后上船的人。",["history"]="旧渡口失火后，她留下来查当年的船册。",
            ["belief"]="承诺比门规更重。",["speech"]="常省去主语。『上船。药在左手边。』",["life"]="天亮收船，逐盏擦净灯罩。"
        };
        if(parts[1]=="extra")
        {
            sample["basic"]="渡口的掌灯人。";
            sample["history"]="从前替人看守船只。";
            sample["personality"]="话少，肯帮忙。";
            sample["speech"]="常说『当心脚下』。";
        }
        if(parts[1] is "major" or "core")
        {
            sample["history"]+="救她的巡河使正是改写船册的人，她想借春汛调任前的最后一次查验问清真相。";
            sample["personality"]+="越想保护谁，越会先盘问对方的来路。";
        }
        if(parts[1]=="core")
        {
            sample["belief"]+="害怕真相会毁掉支撑自己多年的恩情。终有一天，她要学会让同行的人替自己作证。";
            sample["speech"]+="对旧友却会绕着问：『若明年还走这条路，灯要留几盏？』";
            sample["life"]+="每逢集市都买两只灯芯，另一只留在从未有人来取的旧信箱里。";
        }
        return JsonSerializer.Serialize(parts[2].Split(',').ToDictionary(k=>k,k=>sample[k]),
            new JsonSerializerOptions {Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
    }
}
