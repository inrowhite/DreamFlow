using DreamFlow.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Net;

namespace DreamFlow;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool smoke = args.Contains("--smoke");
        var profile = smoke ? new Profile(Directory.CreateTempSubdirectory().FullName) : Profile.Current;
        Store.Initialize(profile);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, WebRootPath = "wwwroot"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var server = builder.Build();
        server.UseDefaultFiles();
        server.UseStaticFiles();
        server.StartAsync().GetAwaiter().GetResult();
        try
        {
            var home = new Uri(server.Urls.Single());
            using var window = new Form { Text = "DreamFlow", Width = 1280, Height = 800 };
            using var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(17,19,26) };
            window.Controls.Add(web);
            int result = 1;
            using var timeout = new System.Windows.Forms.Timer { Interval = 30000 };
            timeout.Tick += (_, _) => window.Close();
            if (smoke) timeout.Start();
            window.Shown += async (_, _) =>
            {
                try
                {
                    var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(profile.Root, "Browser"));
                    await web.EnsureCoreWebView2Async(env);
                    var core = web.CoreWebView2;
                    core.NavigationStarting += (_, e) => e.Cancel = new Uri(e.Uri) != home;
                    core.NewWindowRequested += (_, e) => e.Handled = true;
                    core.NavigationCompleted += async (_, e) =>
                    {
                        if (e.IsSuccess && await core.ExecuteScriptAsync("!!document.querySelector('[data-ready]')") == "true")
                            result = 0;
                        if (smoke) window.Close();
                    };
                    core.Navigate(home.AbsoluteUri);
                }
                catch
                {
                    if (!smoke) MessageBox.Show("请检查 WebView2 运行环境和数据目录写入权限。");
                    window.Close();
                }
            };
            Application.Run(window);
            return result;
        }
        finally
        {
            server.StopAsync().GetAwaiter().GetResult();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
