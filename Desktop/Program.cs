using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool smoke = args.Contains("--smoke");
        try
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")))
            {
                const string message = "界面文件缺失，请重新完整解压 DreamFlow。";
                if (smoke) Console.Error.WriteLine(message);
                else MessageBox.Show(message, "DreamFlow");
                return 4;
            }
            var profile = smoke ? new Profile(Directory.CreateTempSubdirectory("DreamFlow-smoke-").FullName) : Profile.Current;
            var code = Run(profile, smoke);
            if (code != 0 || !smoke) return code;
            return Run(profile, true, true);
        }
        catch (Exception e)
        {
            if (smoke) Console.Error.WriteLine(e.GetType().Name);
            else MessageBox.Show("启动失败。请检查数据目录权限、剩余空间及数据库版本。", "DreamFlow");
            return 1;
        }
    }

    static FileStream Acquire(Profile profile) => File.Open(Path.Combine(profile.Root, ".instance"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    static int Run(Profile profile, bool smoke, bool restart = false)
    {
        Directory.CreateDirectory(profile.Root);
        FileStream lease;
        try { lease = Acquire(profile); }
        catch (IOException)
        {
            if (!smoke) MessageBox.Show("此资料库已打开或无法锁定，请检查托盘和目录权限。", "DreamFlow");
            return 2;
        }
        using var guard = lease;
        if (smoke)
        {
            try { using var second = Acquire(profile); return 3; }
            catch (IOException) { }
        }
        Store.Initialize(profile);
        if (smoke && !restart)
        {
            using var seed = new Store(profile.Database);
            Workspace.Write(seed, "window", "{bad");
            Workspace.Write(seed, "workspace", """{"active":99,"tabs":[0,0],"drafts":{"0//":{"text":"原始草稿"}}}""");
            seed.SaveChanges();
        }
        string previous = "";
        if (smoke)
        {
            using var old = new LocalServer(profile);
            previous = old.Key;
        }
        using var server = new LocalServer(profile, smoke);
        if (smoke) server.Verify(previous).GetAwaiter().GetResult();
        var home = server.Home;
        using var window = new Shell(smoke, profile);
        var web = window.Web;
        int result = 1;
        using var timeout = new System.Windows.Forms.Timer { Interval = 30000 };
        timeout.Tick += (_, _) => { result = 1; window.Stop(); };
        if (smoke) timeout.Start();
        window.Shown += async (_, _) =>
        {
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(profile.Root, "Browser"));
                await web.EnsureCoreWebView2Async(env);
                var core = web.CoreWebView2;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.WebMessageReceived += (_, e) =>
                {
                    if (e.Source == home.AbsoluteUri) window.Receive(e.WebMessageAsJson);
                };
                core.Settings.AreDevToolsEnabled = false;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
                core.WebResourceRequested += (_, e) =>
                {
                    if (new Uri(e.Request.Uri).GetLeftPart(UriPartial.Authority) == home.GetLeftPart(UriPartial.Authority))
                        e.Request.Headers.SetHeader(LocalServer.Header, server.Key);
                    else e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
                };
                core.NavigationStarting += (_, e) => e.Cancel = new Uri(e.Uri) != home;
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.NavigationCompleted += async (_, e) =>
                {
                    try
                    {
                    for (int attempt = 0; e.IsSuccess && attempt < 80; attempt++)
                    {
                        if (await core.ExecuteScriptAsync("!!document.querySelector('[data-ready]')") == "true")
                        { result = 0; break; }
                        await Task.Delay(100);
                    }
                    window.Ready = result == 0;
                    if (smoke && window.Ready && restart) await window.VerifyRestart();
                    else if (smoke && window.Ready) await window.Exercise();
                    else if (smoke) window.Stop();
                    }
                    catch (Exception error)
                    {
                        result = 1;
                        if (smoke) Console.Error.WriteLine(error.GetType().Name + " " + new System.Diagnostics.StackTrace(error, true).GetFrame(0)?.GetFileLineNumber());
                        if (!window.IsDisposed) window.Stop();
                    }
                };
                core.Navigate(home.AbsoluteUri);
            }
            catch
            {
                if (!smoke) MessageBox.Show("请检查 WebView2 运行环境和数据目录写入权限。");
                window.Stop();
            }
        };
        Application.Run(window);
        return result;
    }
}
