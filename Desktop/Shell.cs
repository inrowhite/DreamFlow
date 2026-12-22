using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using DreamFlow.Core;
using System.Text.Json;

namespace DreamFlow;

sealed class Shell : Form
{
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new();
    public Func<Task> Attach = null!;
    bool recovering;
    int replacements;
    public WebView2 Web { get; private set; } = CreateWeb();
    static WebView2 CreateWeb() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(17, 19, 26) };
    public bool Ready;
    bool exiting, changing, maximized;
    readonly bool smoke;

    readonly Profile profile;
    DraftJournal journal;
    public void Receive(string json)
    {
        if (json == "null" || json.StartsWith('{')) journal.Queue(json);
    }
    record Placement(int X, int Y, int Width, int Height, bool Maximized);

    static Placement? ParsePlacement(string? json)
    {
        if (json is null) return null;
        try
        {
            return JsonSerializer.Deserialize<Placement>(json) is { Width: >= 720, Height: >= 480 } p ? p : null;
        }
        catch (JsonException) { return null; }
    }

    public Shell(bool smoke, Profile profile)
    {
        this.smoke = smoke;
        this.profile = profile;
        journal = new(profile);
        Text = "DreamFlow";
        Size = new(1280, 800);
        MinimumSize = new(720, 480);
        StartPosition = FormStartPosition.CenterScreen;
        using var db = new Store(profile.Database);
        if (smoke && (ParsePlacement("{") != null || ParsePlacement("""{"Width":-1,"Height":900}""") != null))
            throw new InvalidOperationException();
        if (ParsePlacement(db.Settings.Find("window")?.Value) is { } p)
        {
            var area = Screen.AllScreens.Select(s => s.WorkingArea)
                .FirstOrDefault(a => a.Contains(p.X, p.Y));
            if (!area.IsEmpty)
            {
                StartPosition = FormStartPosition.Manual;
                int width = Math.Min(p.Width, area.Width), height = Math.Min(p.Height, area.Height);
                Bounds = new Rectangle(Math.Min(p.X, area.Right-width), Math.Min(p.Y, area.Bottom-height), width, height);
            }
            if (p.Maximized) WindowState = FormWindowState.Maximized;
        }
        Controls.Add(Web);
        menu.Items.Add("打开 DreamFlow", null, async (_, _) => await RestoreWindow());
        menu.Items.Add("后台模拟未开放").Enabled = false;
        menu.Items.Add("今日用量", null, async (_, _) =>
        {
            await RestoreWindow();
            MessageBox.Show(this, "尚未接入模型，今日无调用。", "今日用量");
        });
        menu.Items.Add("完全退出", null, async (_, _) => await LeaveWindow(true));
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = Text, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += async (_, _) => await RestoreWindow();
        FormClosing += (_, e) =>
        {
            if (exiting) return;
            if (e.CloseReason != CloseReason.UserClosing)
            {
                // 系统结束会话时不能同步等待 WebView UI 回调，只等待独立的本机写入。
                if (!journal.Flush(TimeSpan.FromMilliseconds(1200)) && !smoke)
                    tray.ShowBalloonTip(1000, Text, "最新输入可能未保存。", ToolTipIcon.Warning);
                return;
            }
            e.Cancel = true;
            BeginInvoke(async () => await LeaveWindow(false));
        };
        Resize += async (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) await LeaveWindow(false);
            else maximized = WindowState == FormWindowState.Maximized;
        };
    }

    public void Stop()
    {
        exiting = true;
        Close();
    }

    async Task LeaveWindow(bool quit)
    {
        if (changing) return;
        changing = true;
        try
        {
            if (Ready)
            {
                Web.CoreWebView2.Resume();
                await Web.ExecuteScriptAsync("window.saveWorkspace()").WaitAsync(TimeSpan.FromSeconds(2));
                bool saved = false;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                for (int i = 0; i < 100; i++)
                {
                    string status = await Web.ExecuteScriptAsync("window.saveResult").WaitAsync(limit.Token);
                    if (status == "\"ok\"") { saved = true; break; }
                    if (status == "\"error\"") break;
                    await Task.Delay(50);
                }
                if (!saved) throw new IOException();
            }
            var rect = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            lock (Backup.Gate)
            {
                using var db = new Store(profile.Database);
                Workspace.Write(db, "window", JsonSerializer.Serialize(new Placement(
                    rect.X, rect.Y, rect.Width, rect.Height, maximized)));
                db.SaveChanges();
            }
            journal.Flush(TimeSpan.FromSeconds(1));
            if (quit) { Stop(); return; }
            Web.Visible = false;
            Hide();
            await Task.Yield();
            if (!smoke) tray.ShowBalloonTip(2000, Text, "仍在托盘运行。右键托盘图标可完全退出。", ToolTipIcon.Info);
            if (Ready) await Web.CoreWebView2.TrySuspendAsync();
        }
        catch (Exception)
        {
            if (smoke) throw;
            Web.Visible = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (MessageBox.Show(this, "保存或挂起失败，输入可能尚未保存。仍要完全退出吗？", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) Stop();
        }
        finally { changing = false; }
    }

    public async Task RecoverBrowser()
    {
        if (recovering || exiting || IsDisposed) return;
        recovering = true;
        Ready = false;
        try
        {
            if (++replacements > 2) throw new InvalidOperationException();
            journal.Flush(TimeSpan.FromSeconds(1));
            journal = new(profile);
            var old = Web;
            Web = CreateWeb();
            Controls.Remove(old);
            old.Dispose();
            Controls.Add(Web);
            Show();
            await Attach();
            if (!smoke) tray.ShowBalloonTip(2500, Text, "界面已重建，请核对最近输入。", ToolTipIcon.Info);
        }
        catch
        {
            if (smoke) throw;
            if (!IsDisposed)
            {
                MessageBox.Show("界面无法恢复，请重新打开 DreamFlow 并检查草稿恢复副本。", Text);
                Stop();
            }
        }
        finally { recovering = false; }
    }

    async Task RestoreWindow()
    {
        if (changing || exiting || recovering) return;
        try
        {
            if (Ready) Web.CoreWebView2.Resume();
            WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            Web.Visible = true;
            Show();
            Activate();
            if (Ready && await Web.ExecuteScriptAsync("!!window.reloadWorkspace && (window.reloadWorkspace(),true)")
                .WaitAsync(TimeSpan.FromSeconds(5)) != "true") throw new IOException();
        }
        catch { await RecoverBrowser(); }
    }

    async Task Expect(string expression, string name)
    {
        for (int i = 0; i < 60; i++)
        {
            if (await Web.ExecuteScriptAsync(expression) == "true") { Console.WriteLine("PASS " + name); return; }
            await Task.Delay(50);
        }
        Console.Error.WriteLine("FAIL " + name);
        throw new InvalidOperationException();
    }

    public async Task VerifyRestart()
    {
        await Expect("""
            document.querySelector('aside textarea')?.value.startsWith('测试灵感') &&
            document.querySelector('aside textarea').scrollTop>0 &&
            document.querySelector('aside').style.width==='368px' &&
            document.querySelectorAll('select')[0].value==='demo-1' &&
            document.querySelectorAll('select')[1].value==='life' &&
            document.querySelectorAll('.tabs .selected')[0].innerText.includes('角色')
            """, "workspace restart");
        await Expect("document.querySelector('[data-recovery] textarea')?.value.endsWith('未确认') && !document.querySelector('aside textarea').value.endsWith('未确认')", "shutdown copy isolated");
        if (Width != 930) throw new InvalidOperationException();
        await LeaveWindow(true);
    }

    public async Task Exercise()
    {
        await Expect("document.body.innerText.includes('已恢复可用草稿')", "malformed layout fallback");
        await Web.ExecuteScriptAsync("""
            const pick = (i,v) => {const s=document.querySelectorAll('select')[i];s.value=v;s.dispatchEvent(new Event('change'))};
            pick(0,'demo-1')
            """);
        await Web.ExecuteScriptAsync("pick(1,'life');const openerButton=document.querySelector('[data-background]');openerButton.focus();openerButton.click()");
        if (await Web.ExecuteScriptAsync("document.querySelectorAll('select')[1].value==='life' && document.body.innerText.includes('未选择后台生活分支')") != "true")
            throw new InvalidOperationException();
        await Expect("document.querySelector('dialog:modal button')===document.activeElement", "dialog initial focus");
        await Web.ExecuteScriptAsync("""
            const modalKey=(key,props={})=>window.dispatchEvent(new KeyboardEvent('keydown',{key,...props}));
            modalKey('Tab');modalKey('Tab',{shiftKey:true});modalKey('F11');modalKey('f',{ctrlKey:true});
            modalKey('Escape',{isComposing:true});openerButton.focus()
            """);
        await Expect("document.activeElement===document.querySelector('dialog:modal button') && !document.querySelector('.focus,aside')", "dialog focus and shortcut isolation");
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string previewFile)
        {
            await Task.Delay(200);
            using var output = File.Open(previewFile + ".dialog.png", FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
        }
        await Web.ExecuteScriptAsync("modalKey('Escape')");
        await Expect("document.activeElement===openerButton && !document.querySelector('dialog[open]')", "restore trigger");
        await Web.ExecuteScriptAsync("pick(0,'')");
        await Expect("document.querySelectorAll('nav svg').length===6 && !!document.querySelector('header svg') && document.querySelectorAll('footer svg').length===2", "lucide icons");
        for (int i = 0; i < 6; i++)
        {
            await Web.ExecuteScriptAsync($"document.querySelectorAll('nav button')[{i}].click()");
            if (await Web.ExecuteScriptAsync($"document.querySelectorAll('nav button')[{i}].getAttribute('aria-current')==='true' && !!document.querySelector('main h2')") != "true")
                throw new InvalidOperationException();
            if (i == 0 && Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string preview)
            {
                await Task.Delay(250);
                using var file = File.Open(preview, FileMode.CreateNew);
                await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            }
        }
        await Web.ExecuteScriptAsync("document.querySelector('[data-backup]').click()");
        await Expect("document.body.innerText.includes('空间不足')", "backup disk feedback");
        await Web.ExecuteScriptAsync("document.querySelector('[data-backup]').click()");
        for (int i = 0; i < 100; i++)
        {
            if (await Web.ExecuteScriptAsync("document.body.innerText.includes('已校验备份')") == "true") break;
            if (i == 99) throw new InvalidOperationException();
            await Task.Delay(50);
        }
        await Web.ExecuteScriptAsync("document.querySelector('nav button').click()");
        await Web.ExecuteScriptAsync("document.querySelector('.guide button').click()");
        await Expect("!!document.querySelector('textarea')", "guide");
        await Web.ExecuteScriptAsync("""
            const keypress = (key,ctrlKey=false) => window.dispatchEvent(new KeyboardEvent('keydown',{key,ctrlKey}));
            keypress('Escape')
            """);
        await Expect("!document.querySelector('aside')", "collapse");
        await Web.ExecuteScriptAsync("keypress('f',true)");
        await Expect("document.activeElement.type==='search'", "find shortcut");
        await Web.ExecuteScriptAsync("document.querySelector('.grip').dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft'}))");
        await Expect("document.querySelector('aside').style.width==='368px'", "resize");
        await Web.ExecuteScriptAsync("keypress('F11')");
        await Expect("!!document.querySelector('.focus')", "focus shortcut");
        await Web.ExecuteScriptAsync("keypress('Escape');pick(0,'demo-1')");
        await Web.ExecuteScriptAsync("pick(1,'life')");
        await Web.ExecuteScriptAsync("""
            const realFetch = window.fetch;
            window.fetch=(path,options)=>path==='/api/workspace'&&options?.method==='POST'
              ? Promise.reject(new Error()) : realFetch(path,options);
            const area = document.querySelector('textarea');
            area.value='测试灵感\\n'.repeat(80);
            area.dispatchEvent(new Event('input'));
            area.scrollTop=180;
            window.dispatchEvent(new KeyboardEvent('keydown',{key:'s',ctrlKey:true}))
            """);
        await Expect("document.body.innerText.includes('保存失败') && area.value.startsWith('测试灵感')", "retain input on failure");
        await Web.ExecuteScriptAsync("window.fetch=realFetch;document.querySelectorAll('footer button')[1].click()");
        await Expect("document.body.innerText.includes('草稿已保存')", "retry");
        await Web.ExecuteScriptAsync("""
            window.fetch=async(path,options)=>{
              if(path!='/api/workspace') return realFetch(path,options);
              if(options?.method==='POST'){
                const reply=await realFetch(path,options);
                if(reply.ok) window.lost=true;
              }
              throw new Error();
            };
            area.value+='A';area.dispatchEvent(new Event('input'));keypress('s',true)
            """);
        await Expect("window.lost && document.body.innerText.includes('保存失败')", "committed response lost");
        await Web.ExecuteScriptAsync("""
            window.fetch=realFetch;area.value+='B';area.dispatchEvent(new Event('input'));
            window.reloadWorkspace()
            """);
        await Expect("document.body.innerText.includes('草稿已保存')", "reconnect after lost response");
        await Web.ExecuteScriptAsync("""
            realFetch('/api/workspace').then(r=>r.json()).then(r=>window.confirmed=r.state.drafts['1/demo-1/life'].text.endsWith('AB'))
            """);
        await Expect("window.confirmed", "later edit committed");
        await Web.ExecuteScriptAsync("document.querySelector('.selected button+button').click()");
        await Expect("!document.querySelector('textarea')?.value", "separate drafts");
        await Web.ExecuteScriptAsync("document.querySelectorAll('nav button')[1].click()");
        await Expect("document.querySelector('textarea')?.value.startsWith('测试灵感')", "reopen tab");
        foreach (var size in new[] { new Size(1366, 768), new Size(1920, 1080), new Size(930, 650) })
        {
            Size = size;
            await Task.Delay(150);
            await Expect("document.body.scrollWidth<=innerWidth && document.querySelector('textarea').clientHeight>70", "layout " + Width);
        }
        await Task.Delay(300);
        await Web.ExecuteScriptAsync("document.querySelector('textarea').scrollTop=200");
        await Task.Delay(150);
        var env = Web.CoreWebView2.Environment;
        for (int i = 0; i < 5; i++)
        {
            await LeaveWindow(false);
            if (Visible || !tray.Visible) throw new InvalidOperationException();
            await RestoreWindow();
            if (!Visible || await Web.ExecuteScriptAsync("!!document.querySelector('[data-ready]')") != "true")
                throw new InvalidOperationException();
            var ids = env.GetProcessInfos().Select(p => p.ProcessId).Append(Environment.ProcessId).Distinct();
            long bytes = 0, cpu = 0;
            foreach (int id in ids)
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    bytes += process.WorkingSet64;
                    cpu += (long)process.TotalProcessorTime.TotalMilliseconds;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            Console.WriteLine($"cycle={i + 1} workingMiB={bytes >> 20} cpuMs={cpu}");
        }
        await Web.ExecuteScriptAsync("""
            window.fetch=()=>Promise.reject(new Error());
            const last=document.querySelector('aside textarea');
            last.value+='未确认';last.dispatchEvent(new Event('input'))
            """);
        await Expect("document.body.innerText.includes('保存失败')", "pending shutdown input");
        OnFormClosing(new FormClosingEventArgs(CloseReason.WindowsShutDown, false));
        if (!DraftJournal.Read(profile).Any(c => c.Texts.Values.Any(t => t.EndsWith("未确认"))))
            throw new InvalidOperationException();
        Stop();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tray.Dispose(); menu.Dispose(); }
        base.Dispose(disposing);
    }
}
