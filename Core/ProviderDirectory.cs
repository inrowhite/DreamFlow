using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DreamFlow.Core;

public sealed record ProviderPreset(string Code,string Name,string Address);

public static class ProviderDirectory
{
    public static IReadOnlyList<ProviderPreset> Presets { get; } = Array.AsReadOnly<ProviderPreset>([
        new("openai","OpenAI","https://api.openai.com/v1"),
        new("gemini","Gemini","https://generativelanguage.googleapis.com/v1beta/openai"),
        new("grok","Grok","https://api.grok.com/v1"),
        new("deepseek","DeepSeek","https://api.deepseek.com"),
        new("kimi","Kimi","https://api.moonshot.cn/v1")
    ]);

    public static ProviderPreset? Match(string address) => Presets.SingleOrDefault(p=>p.Address==address);

    // 目录查询只接受内置目标。每页重新构造固定地址，不跟随响应体中的外部链接。
    public static async Task<string[]> Discover(HttpClient client, string address, string key, CancellationToken token)
    {
        var preset=Match(address) ?? throw new CatalogError("仅内置供应商支持在线获取模型。");
        if (string.IsNullOrWhiteSpace(key) || key.Any(c=>c<33 || c>126))
            throw new CatalogError("请重新配置 API Key。");
        var ids=new SortedSet<string>(StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        string suffix="";
        try
        {
            for (int page=0;page<10;page++)
            {
                using var request=new HttpRequestMessage(HttpMethod.Get,preset.Address+"/models"+suffix);
                request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                request.Headers.Accept.Add(new("application/json"));
                using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
                if (!reply.IsSuccessStatusCode) throw new CatalogError(reply.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "认证失败，请核对密钥、站点和模型列表权限。",
                    HttpStatusCode.TooManyRequests => "供应商限制了请求频率，请稍后手动刷新。",
                    _ => "供应商未返回模型列表，可稍后重试或手动添加。"
                });
                await reply.Content.LoadIntoBufferAsync(4*1024*1024,token);
                using var document=JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(token));
                var root=document.RootElement;
                if (!root.TryGetProperty("data",out var data) || data.ValueKind!=JsonValueKind.Array)
                    throw new JsonException();
                foreach (var row in data.EnumerateArray())
                {
                    if (row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty("id",out var value)
                        || value.ValueKind!=JsonValueKind.String) continue;
                    string id=value.GetString()!;
                    if (preset.Code=="gemini" && id.StartsWith("models/",StringComparison.Ordinal)) id=id[7..];
                    if (id.Length is 0 or >160 || id.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))
                        || id.Contains(key,StringComparison.Ordinal)) continue;
                    ids.Add(id);
                    if (ids.Count>10000) throw new JsonException();
                }
                if (!root.TryGetProperty("has_more",out var more) || more.ValueKind==JsonValueKind.False)
                    return [..ids];
                if (more.ValueKind!=JsonValueKind.True || !root.TryGetProperty("last_id",out var last) ||
                    last.GetString() is not {Length:>0 and <=160} cursor || cursor.Contains(key,StringComparison.Ordinal) ||
                    !seen.Add(cursor)) throw new JsonException();
                suffix="?after="+Uri.EscapeDataString(cursor);
            }
            throw new JsonException();
        }
        catch (OperationCanceledException) { throw new CatalogError("获取模型超时或已取消，请稍后刷新。"); }
        catch (CatalogError) { throw; }
        catch (Exception) { throw new CatalogError("无法读取模型列表，请检查网络或手动添加模型。"); }
    }
}
