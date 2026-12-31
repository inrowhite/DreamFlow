using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
#if PORTABLE
        if (args.Length != 0) return 4;
#else
        bool probe = args.Contains("--smoke-reopen");
        bool chatOnly = args.Contains("--chat-smoke");
        bool group = args.Contains("--group-child");
        bool smoke = group || probe || chatOnly || args.Contains("--smoke");
#endif
        try
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")))
            {
                const string message = "界面文件缺失，请重新完整解压 DreamFlow。";
#if !PORTABLE
                if (smoke) Console.Error.WriteLine(message);
                else
#endif
                MessageBox.Show(message, "DreamFlow");
                return 4;
            }
#if PORTABLE
            return Run(Profile.Current);
#else
            if(args is ["--clock-smoke"] or ["--life-smoke"] or ["--social-smoke"] or ["--exit-smoke"] or ["--reconnect-smoke"] or ["--automatic-smoke"])
                return GroupSmoke.JourneyLaunch(args[0]);
            if(args is ["--journey-smoke"] or ["--example-smoke"] or ["--example-clean-smoke"])
                return GroupSmoke.JourneyLaunch(args[0]);
            if(args is ["--archive-smoke"])return GroupSmoke.ArchiveLaunch();
            if(args is ["--group-online-smoke"])return GroupSmoke.OnlineLaunch();
            if(args is ["--cross-smoke"])return GroupSmoke.CrossLaunch();
            if(args is ["--group-smoke"] or ["--group-reply-smoke"])return GroupSmoke.Launch(args[0]=="--group-reply-smoke");
            if(group)return Run(GroupSmoke.Child(),true,args.Contains("--restart"),group:true);
            if (probe) return Run(ReopenSmoke.ProfileForChild(), true, probe: true);
            if(smoke)
            {
                var chat=new Profile(Directory.CreateTempSubdirectory("DreamFlow-private-").FullName);
                var temp=Directory.CreateDirectory(Path.Combine(chat.Root,"Temp"));
                var bad=Path.Combine(temp.FullName,"character-locked.json");
                File.WriteAllText(bad,"{bad");
                int trial;
                using(File.Open(bad,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    trial=Run(chat,true,chat:true);
                if(trial==0 && File.Exists(bad))Console.WriteLine("PASS desktop startup, both ledgers and full exit with locked trial index");
                else return 1;
                trial=Run(chat,true,true,chat:true);
                if(trial==0 && !File.Exists(bad))Console.WriteLine("PASS desktop restart clears unlocked residue");
                else return 1;
                if(chatOnly)return trial;
            }
            if (smoke)
            {
                var empty = new Profile(Directory.CreateTempSubdirectory("DreamFlow-smoke-").FullName);
                var start = Run(empty, true, first: true);
                if (start != 0) return start;
            }
            var profile = smoke ? new Profile(Directory.CreateTempSubdirectory("DreamFlow-smoke-").FullName) : Profile.Current;
            var code = Run(profile, smoke);
            if (code != 0 || !smoke) return code;
            return Run(profile, true, true);
#endif
        }
        catch (Exception e)
        {
#if !PORTABLE
            if(group)GroupFailure(e);
            else if (smoke) Console.Error.WriteLine(e.GetType().Name);
            else
#endif
            if (BackupSpaceException.Matches(e)) MessageBox.Show("升级空间不足，请释放磁盘空间后重新启动。", "DreamFlow");
            else MessageBox.Show("启动失败。请检查数据目录权限、剩余空间及数据库版本。", "DreamFlow");
            return 1;
        }
    }

#if PORTABLE
    static int Run(Profile profile)
#else
    static void GroupFailure(Exception error)
    {
        // 仅合成桌面用例记录租约和异常栈，不写异常正文、命令或用户路径。
        Console.Error.WriteLine($"group fixture={Environment.GetEnvironmentVariable("DREAMFLOW_GROUP_SMOKE")} pid={Environment.ProcessId}");
        for(Exception? e=error;e!=null;e=e.InnerException)
            Console.Error.WriteLine($"{e.GetType().Name} hr={e.HResult:X8} {new System.Diagnostics.StackTrace(e,false)}");
    }

    static FileStream Acquire(Profile profile, bool probe = false) => File.Open(Path.Combine(profile.Root, ".instance"),
        probe ? FileMode.Open : FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    static int Run(Profile profile, bool smoke, bool restart = false, bool probe = false, bool first = false, bool chat=false, bool group=false)
#endif
    {
        FileStream lease;
        try
        {
#if PORTABLE
            Directory.CreateDirectory(profile.Root);
            lease = File.Open(Path.Combine(profile.Root, ".instance"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
#else
            if (!probe) Directory.CreateDirectory(profile.Root);
            lease = Acquire(profile, probe);
#endif
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020)) // ERROR_SHARING_VIOLATION
        {
            var response = InstanceActivation.Request(profile).GetAwaiter().GetResult();
            if (response == ActivationResult.Opened) return 0;
#if !PORTABLE
            if (probe) Console.Error.WriteLine(response);
            if (!smoke)
#endif
            MessageBox.Show(InstanceActivation.Message(response), "DreamFlow");
            return 2;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
#if !PORTABLE
            if(group)GroupFailure(error);
            if (!smoke)
#endif
            MessageBox.Show(error is UnauthorizedAccessException
                ? "无法访问资料目录。请检查当前账户的文件夹读写权限，再重新打开 DreamFlow。"
                : "无法使用资料目录。请检查目录位置、磁盘连接与剩余空间，再重新打开 DreamFlow。", "DreamFlow");
#if !PORTABLE
            if (probe && error is UnauthorizedAccessException) return 5;
#endif
            return 2;
        }
        using var guard = lease;
#if !PORTABLE
        if(group)Console.WriteLine($"group pid={Environment.ProcessId} lease=exclusive");
        if (probe) return 3; // 探针意外取得独占锁时立即失败，绝不初始化或打开资料库。
        if (smoke)
        {
            try { using var second = Acquire(profile); return 3; }
            catch (IOException) { }
        }
#endif
        Store.Initialize(profile);
        CharacterTrials.Cleanup(profile,false);
        new Billing(profile).Recover();
        new Billing(profile,online:true).Recover();
#if PORTABLE
        using var server = new LocalServer(profile);
        using var window = new Shell(profile, server);
#else
        if (smoke && !restart && !first && !chat && !group)
        {
            using var seed = new Store(profile.Database);
            Workspace.Write(seed, "window", "{bad");
            Workspace.Write(seed, "workspace", """{"schema":1,"active":99,"tabs":[0,0],"drafts":{"0//":{"text":"原始草稿"},"1/demo-1/life":{"text":"旧示例随手记"}}}""");
            seed.SaveChanges();
        }
        string previous = "";
        if (smoke)
        {
            using var old = new LocalServer(profile);
            previous = old.Key;
        }
        using var server = new LocalServer(profile, smoke, restart,
            standardSimulation:group && Environment.GetCommandLineArgs().Contains("--automatic-smoke"));
        if (smoke) server.Verify(previous).GetAwaiter().GetResult();
        using var window = new Shell(smoke, profile, server);
#endif
        var home = server.Home;
        using var activation = new InstanceActivation(profile);
        int result = 1;
#if !PORTABLE
        int scriptErrors=0,unhandled=0;
        using var timeout = new System.Windows.Forms.Timer { Interval = group && Environment.GetCommandLineArgs().Any(a=>a is "--archive-child" or "--journey-child") ? 300000 : 120000 };
        timeout.Tick += (_, _) => { result = 1; window.Stop(); };
        if (smoke) timeout.Start();
#endif

        async Task Attach()
        {
            var web = window.Web;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(profile.Root, "Browser"));
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.WebMessageReceived += (_, e) =>
            {
                if (web != window.Web || e.Source != home.AbsoluteUri) return;
#if !PORTABLE
                if(smoke && e.WebMessageAsJson is "\"smoke:error\"" or "\"smoke:unhandledrejection\"")
                {
                    if(e.WebMessageAsJson=="\"smoke:error\"")scriptErrors++;
                    else unhandled++;
                    Console.Error.WriteLine($"FAIL script error={scriptErrors} unhandledrejection={unhandled}");
                    return;
                }
#endif
                if (e.WebMessageAsJson == "\"ready\"") ready.TrySetResult();
                else if (e.WebMessageAsJson.StartsWith("\"edit:"))
                    window.ReceiveEdit(e.TryGetWebMessageAsString()[5..]);
                else if (e.WebMessageAsJson.StartsWith("\"chat:"))
                    window.ReceiveChat(e.TryGetWebMessageAsString()["chat:".Length..]);
                else if (e.WebMessageAsJson.StartsWith("\"creation:"))
                    window.ReceiveCreation(e.TryGetWebMessageAsString()["creation:".Length..]);
                else if (e.WebMessageAsJson.StartsWith("\"credential:"))
                {
                    string command = e.TryGetWebMessageAsString();
                    window.BeginInvoke(async () =>
                    {
                        if (web != window.Web || web.IsDisposed) return;
#if PORTABLE
                        var result = await CredentialDialog.Edit(window, profile, command);
#else
                        var result = await CredentialDialog.Edit(window, profile, command, smoke);
#endif
                        if (web != window.Web || web.IsDisposed) return;
                        try { core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(result, System.Text.Json.JsonSerializerOptions.Web)); }
                        catch (InvalidOperationException) { /* 页面重建后重新读取配置。 */ }
                    });
                }
                else window.Receive(e.WebMessageAsJson);
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (new Uri(e.Request.Uri).GetLeftPart(UriPartial.Authority) == home.GetLeftPart(UriPartial.Authority))
                    e.Request.Headers.SetHeader(LocalServer.Header, server.Key);
                else e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            core.NavigationStarting += (_, e) => e.Cancel = new Uri(e.Uri) != home;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) ready.TrySetException(new IOException());
            };
            core.ProcessFailed += (_, e) =>
            {
                if (web != window.Web || window.IsDisposed) return;
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.RenderProcessExited
                    or CoreWebView2ProcessFailedKind.BrowserProcessExited)) return;
                if (!ready.TrySetException(new IOException()))
                    window.BeginInvoke(async () => { if (web == window.Web) await window.RecoverBrowser(); });
            };
#if !PORTABLE
            // 仅隔离冒烟统计顶层页面的脚本异常，换窗或重建浏览器也保留本次宿主的计数。
            if(smoke)await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                if(window===window.top){
                  for(const type of ['error','unhandledrejection'])
                    window.addEventListener(type,()=>window.chrome.webview.postMessage('smoke:'+type))
                }
                """);
#endif
            core.Navigate(home.AbsoluteUri);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (web == window.Web) window.Ready = true;
        }

        window.Attach = Attach;
        window.Shown += async (_, _) =>
        {
            try
            {
                _ = activation.Listen(window);
                await Attach();
                result = 0;
#if !PORTABLE
                if (!smoke) return;
                var ratio = await window.Web.ExecuteScriptAsync("window.devicePixelRatio");
                Console.WriteLine($"DPI host={window.DeviceDpi} web={ratio} window={window.Width}x{window.Height}");
                if (Environment.GetEnvironmentVariable("DREAMFLOW_SMOKE_DPI") is string expected &&
                    (window.DeviceDpi.ToString() != expected ||
                     double.Parse(ratio, System.Globalization.CultureInfo.InvariantCulture) != window.DeviceDpi / 96.0))
                    throw new InvalidOperationException("DPI mismatch");
                if(group) await window.VerifyGroup(restart,server);
                else if(chat) await window.VerifyChat(restart,server);
                else if (first) await window.VerifyFirstRun();
                else if (restart)
                {
                    if (!window.Ready) throw new InvalidOperationException();
                    Console.WriteLine("PASS delayed startup");
                    await window.RecoverBrowser();
                    if (!window.Ready || !(await window.Web.ExecuteScriptAsync("location.origin")).Contains(home.Authority)) throw new InvalidOperationException();
                    Console.WriteLine("PASS browser replacement on same host");
                    await window.VerifyRestart();
                }
                else await window.Exercise();
#endif
            }
#if PORTABLE
            catch (Exception)
#else
            catch (Exception error)
#endif
            {
                result = 1;
                if (window.IsDisposed) return;
#if !PORTABLE
                if(group)GroupFailure(error);
                if (smoke) Console.Error.WriteLine(error.GetType().Name + " " + new System.Diagnostics.StackTrace(error, true).GetFrame(0)?.GetFileLineNumber());
                else
#endif
                MessageBox.Show("界面加载失败。请检查资料版本、WebView2 运行环境和目录权限，再重新打开。", "DreamFlow");
                window.Stop();
            }
        };
        Application.Run(window);
#if !PORTABLE
        if(smoke)
        {
            Console.WriteLine($"script-audit error={scriptErrors} unhandledrejection={unhandled}");
            if(scriptErrors!=0 || unhandled!=0)return 1;
        }
#endif
        return result;
    }
}
