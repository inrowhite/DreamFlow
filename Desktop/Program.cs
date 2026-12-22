using DreamFlow.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;

namespace DreamFlow;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var server = builder.Build();
        server.MapGet("/", () => "DreamFlow");
        server.StartAsync().GetAwaiter().GetResult();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(server.Urls.Single()) };
            using var window = new Form { Text = client.GetStringAsync("/").GetAwaiter().GetResult() };
            if (args.Contains("--smoke"))
                window.Shown += (_, _) => window.BeginInvoke(window.Close);
            var valid = window.Text == "DreamFlow";
            Application.Run(window);
            return valid ? 0 : 1;
        }
        finally
        {
            server.StopAsync().GetAwaiter().GetResult();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
