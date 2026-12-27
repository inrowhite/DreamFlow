using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DreamFlow;

// 仅在隔离冒烟流程调用。记录每个子条件，不输出页面文字、请求或凭据。
static class SmokeCheck
{
    internal static async Task Expect(WebView2 web,string point,string name,string checks,
        Func<string>? backend=null,int attempts=60,string? details=null)
    {
        var clock=Stopwatch.StartNew();
        string? previous=null;
        string script=$$"""
            (()=>{
              try{
                const details={{details??"undefined"}}
                const checks={ {{checks}} }
                return {checks,details,connection:document.querySelector('.shell')?.dataset.connection,
                  visible:document.visibilityState,focus:document.hasFocus(),trustedEdits:window.trustedEdits}
              }catch(e){return {error:e.name} }
            })()
            """;
        for(int i=0;i<attempts;i++)
        {
            var line=await web.ExecuteScriptAsync(script);
            if(line!=previous || i+1==attempts)
            {
                Console.WriteLine($"{point} {clock.ElapsedMilliseconds}ms {line} {backend?.Invoke()}");
                previous=line;
            }
            using var doc=JsonDocument.Parse(line);
            if(details!=null && (doc.RootElement.ValueKind!=JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("details",out var info) || info.GetProperty("errors").GetArrayLength()!=0))
                throw new InvalidOperationException(point+" script");
            if(doc.RootElement.ValueKind==JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("checks",out var values) &&
                values.EnumerateObject().All(x=>x.Value.ValueKind==JsonValueKind.True))
            {
                Console.WriteLine("PASS "+name);
                return;
            }
            await Task.Delay(50);
        }
        Console.Error.WriteLine($"FAIL {point} {name} {previous}");
        if(web.Visible && Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string prefix)
        {
            using var file=File.Open(prefix+"."+point+".failure.png",FileMode.CreateNew);
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        throw new InvalidOperationException(point);
    }
}
