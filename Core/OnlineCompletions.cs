using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace DreamFlow.Core;

// 只能由后端构造。目标来自已保存的供应商修订，调用方不能提供任意 URL 或凭据引用。
public sealed class OnlineCompletions(Profile profile, Func<Guid,string,string> readKey,
    HttpMessageHandler? testHandler=null) : ICompletions
{
    internal bool IsIsolated=>testHandler!=null && testHandler is not HttpClientHandler and not SocketsHttpHandler;
    Guid Binding(CompletionRequest plan)
    {
        using var db=new Store(profile.Database);
        var row=db.Providers.Find(plan.Target.Provider);
        if (row?.Credential is not Guid key || row.Revision!=plan.ProviderRevision ||
            ModelCatalog.Decode(row).Address!=plan.Address)
            throw new CatalogError("供应商凭据或配置已变化，请核对后重新预览。");
        if (!Uri.TryCreate(plan.Address,UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
            uri.IsLoopback || uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="")
            throw new CatalogError("在线模型需要有效的 HTTPS 地址。");
        return key;
    }

    public void Validate(CompletionRequest plan)
    {
        if (!plan.Probe && plan.Thinking && ThinkingMode(plan.Address,plan.Target.Model)=="default")
            throw new CatalogError("当前模型未确认思考参数，请使用服务默认设置。");
        if (string.IsNullOrWhiteSpace(readKey(Binding(plan),plan.Address)))
            throw new CatalogError("请重新设置本机 API Key。");
    }

    internal static string ThinkingMode(string address,string model)
    {
        var preset=ProviderDirectory.Match(address)?.Code;
        return (preset,model) switch
        {
            ("deepseek","deepseek-flash" or "deepseek-pro" or "deepseek-v4-flash" or "deepseek-v4-pro")=>"toggle",
            ("kimi","kimi-k2.5" or "kimi-k2.6")=>"toggle",
            ("kimi",var id) when id.StartsWith("kimi-k3",StringComparison.Ordinal)=>"level",
            ("gemini",var id) when id.StartsWith("gemini-2.5-flash",StringComparison.Ordinal) &&
                !id.Contains("image") && !id.Contains("tts")=>"effort",
            ("gemini",var id) when id is "gemini-helium" or "gemini-2.5-pro" ||
                (id.StartsWith("gemini-3") || id.StartsWith("gemini-4")) && !id.Contains("image")=>"level",
            ("grok","grok-4.3")=>"effort",
            ("grok","grok-4.5" or "grok-4.6" or "grok-4.7")=>"level",
            ("openai","gpt-5.1" or "gpt-5.2" or "gpt-5.4" or "gpt-5.4-mini" or "gpt-5.4-nano" or "gpt-5.5")=>"effort",
            ("openai","gpt-5" or "gpt-5-mini" or "gpt-5-nano" or "o3" or "o4-mini")=>"level",
            _=>"default"
        };
    }

    internal static Dictionary<string,object> Payload(CompletionRequest plan)
    {
        var preset=ProviderDirectory.Match(plan.Address)?.Code;
        var body=new Dictionary<string,object> {
            ["model"]=plan.Target.Model,
            ["messages"]=plan.Messages,
            ["stream"]=plan.Stream,
            [preset is "openai" or "kimi" ? "max_completion_tokens":"max_tokens"]=plan.Output
        };
        if (!plan.Probe)
        {
            var mode=ThinkingMode(plan.Address,plan.Target.Model);
            if (mode=="toggle")
                body["thinking"]=new { type=plan.Thinking?"enabled":"disabled" };
            if (mode is "effort" or "level")
                body["reasoning_effort"]=plan.Thinking?"high":mode=="level"?"low":"none";
            if (mode=="default" || preset is "deepseek" or "gemini")
                body["temperature"]=plan.Temperature;
        }
        if (plan.Stream) body["stream_options"]=new { include_usage=true };
        if (plan.Json) body["response_format"]=new { type="json_object" };
        return body;
    }

    internal static HttpRequestMessage Create(CompletionRequest plan)
    {
        var request=new HttpRequestMessage(HttpMethod.Post,plan.Address+"/chat/completions");
        request.Content=JsonContent.Create(Payload(plan),options:JsonSerializerOptions.Web);
        request.Headers.Accept.Add(new(plan.Stream?"text/event-stream":"application/json"));
        return request;
    }

    public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,[EnumeratorCancellation] CancellationToken token)
    {
        using var client=new HttpClient(testHandler ?? new SocketsHttpHandler {
            AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(12),
            ActivityHeadersPropagator=null
        },disposeHandler:testHandler==null) {Timeout=Timeout.InfiniteTimeSpan};
        using var request=Create(plan);
        var secret=readKey(Binding(plan),plan.Address);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",secret);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        if (!response.IsSuccessStatusCode) throw new CatalogError(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "服务拒绝认证，请核对密钥与模型权限。",
            HttpStatusCode.TooManyRequests => "服务限流或额度不足，请核对后手动操作。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "服务拒绝参数，请核对模型、输出上限和能力。",
            _ => "服务未接受请求，未跳转或自动重试。"
        });
        // 供应商标识只用于对账，不能当成本地去重键。拒绝超长、非标或回显凭据的值。
        string? requestId=null;
        if (response.Headers.TryGetValues("x-request-id",out var values) && values.FirstOrDefault() is {Length:>0 and <=128} id
            && id.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !id.Contains(secret,StringComparison.Ordinal))
            requestId=id;
        using var stream=await response.Content.ReadAsStreamAsync(token);
        using var reader=new LimitedReader(stream,plan.Stream,plan.Output);
        var prefix=new StringBuilder();
        await foreach (var part in CompletionReader.Parse(reader,plan.Stream,token))
        {
            // 不把服务回显的完整密钥写入页面、恢复副本或日志。
            prefix.Append(part.Text);
            if (prefix.ToString().Contains(secret,StringComparison.Ordinal))
                throw new CatalogError("返回内容包含敏感信息，已停止接收。");
            if (prefix.Length>secret.Length) prefix.Remove(0,prefix.Length-secret.Length);
            yield return part with {ProviderRequestId=requestId};
        }
    }

    // SSE 每个片段都有独立 JSON 信封。总传输量与单行分别限流，避免整条流驻留内存。
    sealed class LimitedReader(Stream stream,bool streaming,int output) : TextReader
    {
        readonly StreamReader inner=new(stream,Encoding.UTF8);
        const int MaxLine=16*1024*1024;
        readonly long limit=streaming?Math.Clamp(1024L*output,8L<<20,1024L<<20):MaxLine;
        readonly char[] buffer=new char[8192];
        int position, count, total;
        async ValueTask<int> Next(CancellationToken token)
        {
            if (position==count)
            {
                count=await inner.ReadAsync(buffer.AsMemory(),token);
                position=0;
                if (count==0) return -1;
                total+=count;
                if (total>limit) throw new CatalogError("响应超过本机读取范围，请核对用量并降低单次输出。");
            }
            return buffer[position++];
        }
        public override async ValueTask<string?> ReadLineAsync(CancellationToken token)
        {
            var line=new StringBuilder();
            while (true)
            {
                int next=await Next(token);
                if (next<0) return line.Length==0?null:line.ToString();
                if (next=='\n') return line.ToString().TrimEnd('\r');
                if (line.Length>=MaxLine) throw new CatalogError("单行响应过长，请核对用量。");
                line.Append((char)next);
            }
        }
        public override async Task<string> ReadToEndAsync(CancellationToken token)
        {
            var text=new StringBuilder();
            while (await ReadLineAsync(token) is string line) text.AppendLine(line);
            return text.ToString();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
