using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DreamFlow.Core;

// 纯协议读取。模拟器提供内存流，解析器不接触地址、凭据或持久状态。
public static class CompletionReader
{
    static Meter? Usage(JsonElement root)
    {
        if (!root.TryGetProperty("usage",out var usage) || usage.ValueKind!=JsonValueKind.Object ||
            !usage.TryGetProperty("prompt_tokens",out var input) || input.ValueKind!=JsonValueKind.Number || !input.TryGetInt32(out var i) ||
            !usage.TryGetProperty("completion_tokens",out var output) || output.ValueKind!=JsonValueKind.Number || !output.TryGetInt32(out var o) ||
            i is <0 or >100000000 || o is <0 or >100000000) return null;
        int? cached=null;
        if (usage.TryGetProperty("prompt_tokens_details",out var details) && details.ValueKind==JsonValueKind.Object &&
            details.TryGetProperty("cached_tokens",out var n) && n.ValueKind==JsonValueKind.Number &&
            n.TryGetInt32(out var count) && count>=0 && count<=i) cached=count;
        if (usage.TryGetProperty("prompt_cache_hit_tokens",out var hit) ||
            usage.TryGetProperty("prompt_cache_miss_tokens",out _))
        {
            cached=hit.ValueKind==JsonValueKind.Number && hit.TryGetInt32(out var h) && h>=0 && h<=i &&
                usage.TryGetProperty("prompt_cache_miss_tokens",out var miss) &&
                miss.ValueKind==JsonValueKind.Number && miss.TryGetInt32(out var m) && m==i-h &&
                (cached==null || cached==h) ? h : null;
        }
        int? reasoning=null;
        if (usage.TryGetProperty("completion_tokens_details",out var outputDetails) &&
            outputDetails.ValueKind==JsonValueKind.Object && outputDetails.TryGetProperty("reasoning_tokens",out var r) &&
            r.ValueKind==JsonValueKind.Number && r.TryGetInt32(out var used) && used>=0 && used<=o) reasoning=used;
        return new(i,o,cached,Reasoning:reasoning);
    }

    public static async IAsyncEnumerable<Completion> Parse(TextReader reader,bool stream,
        [EnumeratorCancellation] CancellationToken token=default)
    {
        if (!stream)
        {
            var json=JsonSerializer.Deserialize<JsonElement>(await reader.ReadToEndAsync(token));
            var choice=json.GetProperty("choices")[0];
            var message=choice.GetProperty("message");
            var text=message.TryGetProperty("content",out var content)?content.GetString()??"":"";
            // 整包先一起通过传输层的敏感回显检查，再由执行器先存计量、后追加正文。
            var reportedUsage=Usage(json);
            yield return new(text,reportedUsage,false);
            var finish=choice.GetProperty("finish_reason").GetString();
            yield return new("",reportedUsage,true,finish!="stop",finish=="length");
            yield break;
        }
        Meter? usage=null;
        bool finished=false, incomplete=false, truncated=false;
        while (await reader.ReadLineAsync(token) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(':') ||
                line.StartsWith("event:",StringComparison.Ordinal) || line.StartsWith("id:",StringComparison.Ordinal) ||
                line.StartsWith("retry:",StringComparison.Ordinal)) continue;
            if (!line.StartsWith("data:",StringComparison.Ordinal)) throw new InvalidDataException();
            var data=line[5..].Trim();
            if (data.Length==0) continue;
            if (data=="[DONE]")
            {
                if (!finished) throw new InvalidDataException();
                yield return new("",usage,true,incomplete,truncated);
                yield break;
            }
            var json=JsonSerializer.Deserialize<JsonElement>(data);
            if (Usage(json) is {} reported)
            {
                usage=reported;
                yield return new("",usage,false);
            }
            var choices=json.GetProperty("choices");
            if (choices.GetArrayLength()==0) continue;
            if (finished || choices.GetArrayLength()!=1) throw new InvalidDataException();
            var choice=choices[0];
            if (choice.TryGetProperty("delta",out var delta) && delta.TryGetProperty("content",out var text)
                && text.GetString() is { Length:>0 } part) yield return new(part,null,false);
            if (choice.TryGetProperty("finish_reason",out var reason) && reason.ValueKind!=JsonValueKind.Null)
            {
                incomplete=reason.GetString()!="stop";
                truncated=reason.GetString()=="length";
                finished=true;
            }
        }
        throw new EndOfStreamException();
    }
}
