using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace DreamFlow.Core;

// 固定内存传输，不接收服务地址和凭据，不使用系统网络处理器。
public static class SimulatedProbe
{
    sealed class LocalReply : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/v1/chat/completions"
                || request.Headers.Authorization != null || body.GetProperty("messages")[0].GetProperty("content").GetString() != "测试")
                throw new InvalidDataException();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new {
                    model = body.GetProperty("model").GetString(),
                    choices = new[] { new { message = new { role = "assistant", content = "模拟回复" } } }
                })
            };
        }
    }

    public static async Task<string> Run(ModelSpec[] models, CancellationToken token)
    {
        if (models.Length == 0) throw new CatalogError("请先添加并保存模型。");
        using var client = new HttpClient(new LocalReply());
        foreach (var model in models)
        {
            using var result = await client.PostAsJsonAsync("https://mock.invalid/v1/chat/completions", new {
                model = model.ModelId, messages = new[] { new { role = "user", content = "测试" } },
                temperature = model.Temperature, max_tokens = model.Output, stream = false
            }, token);
            result.EnsureSuccessStatusCode();
            var reply = await result.Content.ReadFromJsonAsync<JsonElement>(token);
            if (reply.GetProperty("model").GetString() != model.ModelId ||
                reply.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() != "模拟回复")
                throw new CatalogError("模拟响应格式异常。");
        }
        return $"{models.Length} 个模型完成本地模拟。未联网，实际能力未验证。";
    }
}
