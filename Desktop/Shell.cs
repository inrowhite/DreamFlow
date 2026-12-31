using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using DreamFlow.Core;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace DreamFlow;

sealed partial class Shell : Form
{
    readonly NotifyIcon tray;
    readonly Icon appIcon = new(typeof(Shell), "DreamFlow.ico");
    readonly ContextMenuStrip menu = new();
    public Func<Task> Attach = null!;
    bool recovering;
    int replacements;
    public WebView2 Web { get; private set; } = CreateWeb();
    static WebView2 CreateWeb() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(17, 19, 26) };
    public bool Ready;
    bool exiting, changing, maximized;
    bool closePending, quitting, restoring;
    readonly bool interactive;
#if !PORTABLE
    bool smoke => !interactive;
#endif

    readonly Profile profile;
    DraftJournal journal,creationJournal;
    EditRecovery edits;
    public void ReceiveEdit(string json)=>edits.Receive(json);
    readonly Dictionary<Guid,DraftJournal> chatJournals=new();
    public void ReceiveChat(string data)
    {
        if(data.Length<37 || !Guid.TryParse(data.AsSpan(0,36),out var room))return;
        var json=data[36..];
        if(json!="null" && !json.StartsWith('{'))return;
        if(!chatJournals.TryGetValue(room,out var output))
            chatJournals.Add(room,output=new(profile,chat:room));
        output.Queue(json);
    }
    public void ReceiveCreation(string json)
    {
        if(json=="null" || json.StartsWith('{')) creationJournal.Queue(json);
    }
    bool FlushJournals(int milliseconds)
    {
        var clock=Stopwatch.StartNew();
        bool notes=edits.Flush(TimeSpan.FromMilliseconds(milliseconds));
        notes&=journal.Flush(TimeSpan.FromMilliseconds(Math.Max(0,milliseconds-clock.ElapsedMilliseconds)));
        // 写入器独立运行，退出时共用原来的等待上限。
        foreach(var writer in chatJournals.Values)
            notes&=writer.Flush(TimeSpan.FromMilliseconds(Math.Max(0,milliseconds-clock.ElapsedMilliseconds)));
        return creationJournal.Flush(TimeSpan.FromMilliseconds(Math.Max(0,milliseconds-clock.ElapsedMilliseconds))) && notes;
    }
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

#if PORTABLE
    public Shell(Profile profile, LocalServer server)
    {
        interactive = true;
#else
    public Shell(bool smoke, Profile profile, LocalServer server)
    {
        interactive = !smoke;
#endif
        this.profile = profile;
        this.server = server;
        edits = new(profile);
        journal = new(profile);
        creationJournal = new(profile,creation:true);
        Text = "DreamFlow";
        Icon = appIcon;
        Size = new(1280, 800);
        MinimumSize = new(720, 480);
        StartPosition = FormStartPosition.CenterScreen;
        using var db = new Store(profile.Database);
#if !PORTABLE
        if (smoke && (ParsePlacement("{") != null || ParsePlacement("""{"Width":-1,"Height":900}""") != null))
            throw new InvalidOperationException();
#endif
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
        menu.Items.Add(clockAction);
        menu.Items.Add(automationStatus);
        menu.Items.Add(automationAction);
        menu.Items.Add(automationRevoke);
        menu.Opening += (_, _) => {PrepareClockAction();PrepareAutomationActions();};
        clockAction.Click += (_, _) => ApplyClockAction();
        automationStatus.Click += (_, _) => ShowAutomationStatus();
        automationAction.Click += (_, _) => ApplyAutomationAction(false);
        automationRevoke.Click += (_, _) => ApplyAutomationAction(true);
        menu.Items.Add("今日用量", null, async (_, _) =>
        {
            await RestoreWindow();
            var totals = new Billing(profile).Current().Today;
            var live = new Billing(profile,online:true).Current().Today;
            MessageBox.Show(this, $"在线 {live.Tokens} Token，待结算 {live.Pending} 笔。\n模拟 {totals.Tokens} Token，待结算 {totals.Pending} 笔。", "今日用量");
        });
        menu.Items.Add("完全退出", null, async (_, _) => await LeaveWindow(true));
        tray = new NotifyIcon { Icon = appIcon, Text = Text, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += async (_, _) => await RestoreWindow();
        FormClosing += (_, e) =>
        {
            if (exiting) return;
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                exiting = true;
                PersistClockOnExit();
                // 系统结束会话时不能同步等待 WebView UI 回调，只等待独立的本机写入。
                if (!FlushJournals(1200) && interactive)
                    tray.ShowBalloonTip(1000, Text, "最新输入可能未保存。", ToolTipIcon.Warning);
                return;
            }
            e.Cancel = true;
            if (closePending || changing) return;
            closePending = true;
            bool quit=e.CloseReason!=CloseReason.UserClosing;
            BeginInvoke(async () =>
            {
                closePending = false;
                await LeaveWindow(quit);
            });
        };
        Resize += async (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) await LeaveWindow(false);
            else maximized = WindowState == FormWindowState.Maximized;
        };
    }

    // 托盘图标被收起时，仍可从标题栏右键或 Alt+空格打开系统菜单并完全退出。
    const int QuitMenuId = 0x1D70;
    [DllImport("user32.dll")]
    static extern nint GetSystemMenu(nint window, bool revert);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool AppendMenu(nint menu, uint flags, nuint item, string? text);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var systemMenu = GetSystemMenu(Handle, false);
        if (systemMenu == 0) return;
        AppendMenu(systemMenu, 0x0800, 0, null);
        AppendMenu(systemMenu, 0, QuitMenuId, "完全退出 DreamFlow");
    }

    public void Stop()
    {
        if (!exiting) PersistClockOnExit();
        exiting = true;
        Close();
    }

    DialogResult AskEditExit()
    {
#if !PORTABLE
        if (smoke) return exitDecision?.Invoke() ?? throw new InvalidOperationException("unexpected dirty exit");
#endif
        return MessageBox.Show(this,
            "时钟或分支生活中还有未保存的输入。\n\n是　保留本机加密副本并退出。重开后在同一分支和身份下核对、复制。\n否　放弃这次输入并退出。\n取消　继续编辑。\n\n保留副本不会提交设置、执行活动或批准请求。",
            "退出 DreamFlow", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
    }

    void ShowForExit()
    {
        Web.Visible=true;
        Show();
        if (WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;
        Activate();
    }

    async Task LeaveWindow(bool quit)
    {
        if (changing || exiting || IsDisposed) return;
        changing = true;
        quitting = quit;
        try
        {
            bool draft=false;
            if (Ready)
            {
                Web.CoreWebView2.Resume();
                if(quit)Web.Enabled=false;
                await Web.ExecuteScriptAsync("window.saveWorkspace()").WaitAsync(TimeSpan.FromSeconds(2));
                bool saved = false;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                for (int i = 0; i < 100; i++)
                {
                    string status = await Web.ExecuteScriptAsync("window.saveResult").WaitAsync(limit.Token);
                    if (status is "\"ok\"" or "\"draft\"") { saved=true; draft=status=="\"draft\""; break; }
                    if (status == "\"error\"") break;
                    await Task.Delay(50);
                }
                if (!saved) throw new IOException();
                var current=await Web.ExecuteScriptAsync("window.editState ?? null").WaitAsync(limit.Token);
                if(current!="null")edits.Receive(current);
                if(draft && !edits.Dirty)throw new IOException("请重新核对最新输入。");
            }
            long sequence=edits.Sequence;
            bool discard=false;
            if(quit && edits.Dirty)
            {
                ShowForExit();
                var answer=AskEditExit();
                if(answer==DialogResult.Cancel)return;
                discard=answer==DialogResult.No;
            }
            var rect = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Writes.Run(profile, db =>
            {
                Workspace.Write(db, "window", JsonSerializer.Serialize(new Placement(
                    rect.X, rect.Y, rect.Width, rect.Height, maximized)));
                return true;
            });
            if(!FlushJournals(1000))throw new IOException("恢复副本尚未写入。");
            if (quit)
            {
                if(sequence!=edits.Sequence)throw new IOException("输入已改变，请重新确认。");
                if(discard)edits.Discard(sequence);
                server.StopClock();
                exiting = true;
                Close();
                return;
            }
            Web.Visible = false;
            Hide();
            await Task.Yield();
            if (interactive) tray.ShowBalloonTip(2000, Text, "仍在托盘运行。双击图标可打开，右键可完全退出。", ToolTipIcon.Info);
            if (Ready) await Web.CoreWebView2.TrySuspendAsync();
        }
        catch (Exception)
        {
            ShowForExit();
#if !PORTABLE
            if(smoke && exitFailure!=null){exitFailure();return;}
#endif
            if (!interactive) throw;
            if(edits.Dirty)
            {
                MessageBox.Show(this,"未能完成保存或核对恢复副本，已取消关闭。请保留输入，检查资料目录、文件占用和磁盘空间后重试。",
                    Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(this, "保存或挂起失败，最新输入或时钟进度可能尚未保存。仍要完全退出吗？", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) Stop();
        }
        finally
        {
            changing = quitting = false;
            if(quit && !exiting && !Web.IsDisposed)Web.Enabled=true;
        }
    }

    public async Task RecoverBrowser()
    {
        if (recovering || exiting || IsDisposed) return;
        recovering = true;
        try
        {
            // 旧页面可能已经崩溃。宿主持有的最后快照必须先可靠落盘。
            while(!FlushJournals(1000))
            {
                if(!interactive || MessageBox.Show(this,"恢复副本暂时无法写入，已保留当前界面和待保存文字。请检查磁盘空间或文件占用后重试。",
                    Text,MessageBoxButtons.RetryCancel,MessageBoxIcon.Warning)!=DialogResult.Retry) return;
            }
            Ready = false;
            if (++replacements > 2) throw new InvalidOperationException();
            chatJournals.Clear();
            edits = new(profile);
            journal = new(profile);
            creationJournal = new(profile,creation:true);
            var old = Web;
            Web = CreateWeb();
            Controls.Remove(old);
            old.Dispose();
            Controls.Add(Web);
            Show();
            await Attach();
            if (interactive) tray.ShowBalloonTip(2500, Text, "界面已重建，请核对最近输入。", ToolTipIcon.Info);
        }
        catch
        {
            if (!interactive) throw;
            if (!IsDisposed)
            {
                MessageBox.Show("界面无法恢复，请重新打开 DreamFlow 并检查草稿恢复副本。", Text);
                Stop();
            }
        }
        finally { recovering = false; }
    }

#if !PORTABLE
    internal int VisibleActivations {get;private set;}
#endif

    public async Task<ActivationResult> RestoreWindow()
    {
        if (quitting || exiting || IsDisposed) return ActivationResult.Exiting;
        if (closePending || changing || recovering || restoring || !Ready || !Enabled)
            return ActivationResult.Busy;
        if (Visible && WindowState != FormWindowState.Minimized)
        {
#if !PORTABLE
            if(smoke)VisibleActivations++;
#endif
            // 可见时保留尚未提交的表单、选区和输入法状态。
            Activate();
            return ActivationResult.Opened;
        }
        restoring = true;
        try
        {
            Web.CoreWebView2.Resume();
            WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            Web.Visible = true;
            Show();
            Activate();
            if (await Web.ExecuteScriptAsync("!!window.reloadWorkspace && (window.reloadWorkspace(),true)")
                .WaitAsync(TimeSpan.FromSeconds(5)) != "true") throw new IOException();
        }
        catch { await RecoverBrowser(); }
        finally { restoring = false; }
        if (exiting || quitting || IsDisposed) return ActivationResult.Exiting;
        return Ready && Visible && !changing && !closePending ? ActivationResult.Opened : ActivationResult.Busy;
    }

#if !PORTABLE
    async Task Expect(string expression, string name)
    {
        for (int i = 0; i < 60; i++)
        {
            if (await Web.ExecuteScriptAsync(expression) == "true") { Console.WriteLine("PASS " + name); return; }
            await Task.Delay(50);
        }
        Console.Error.WriteLine("FAIL " + name);
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string prefix)
        {
            using var output=File.Open(prefix+".failure.png",FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        throw new InvalidOperationException();
    }

    public async Task VerifyGroup(bool restart,LocalServer server)
    {
        await GroupSmoke.Run(this,Expect,profile,restart,server);
        if(!exiting && !IsDisposed)await LeaveWindow(true);
    }

    public async Task VerifyChat(bool restart,LocalServer server)
    {
        await ChatSmoke.Run(this,Expect,profile,restart,server);
        await LeaveWindow(true);
    }
    internal async Task ChatTray()
    {
        await LeaveWindow(false);
        if(Visible || !tray.Visible) throw new InvalidOperationException();
        await RestoreWindow();
    }

    public async Task VerifyFirstRun()
    {
        await Expect("""
            !!document.querySelector('[data-ready] .world-empty [data-begin-person]:enabled') &&
            document.querySelectorAll('[data-new-world]:enabled').length===1 &&
            !!document.querySelector('[data-ai-world]:enabled') &&
            !document.querySelector('[data-resume],[data-old-notes],.world-card,[role=alert]')
            ""","fresh library starts without provider or sample data");
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string prefix)
        {
            await Task.Delay(180);
            using var output = File.Open(prefix+".first.png",FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        await LeaveWindow(true);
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
        await Expect("[...document.querySelectorAll('[data-card]')].some(c=>c.innerText.includes('沈清霜'))", "roster restart");
        await Expect("document.querySelector('[data-card] img')?.naturalWidth>0","portrait restart");
        await Expect("document.querySelector('[data-recovery] textarea')?.value.endsWith('未确认') && !document.querySelector('aside textarea').value.endsWith('未确认')", "shutdown copy isolated");
        await Expect("!!document.querySelector('[data-show-ideas]') && !document.querySelector('[data-resume]').outerHTML.includes('渡口已确认')","unnamed idea hidden until requested");
        await Web.ExecuteScriptAsync("document.querySelector('[data-show-ideas]').click()");
        await Expect("""
            document.querySelector('[data-creation-copy=person] textarea[readonly]')?.value==='渡口最后输入' &&
            document.querySelectorAll('[data-creation-copy] textarea').length===1 &&
            document.querySelector('[data-resume]')?.innerText.includes('渡口已确认')
            ""","shutdown creation copy isolated from sidebar and persisted manuscript");
        await Web.ExecuteScriptAsync("document.querySelector('[data-creation-copy] summary').click()");
        await Expect("document.querySelector('[data-creation-copy] textarea').clientHeight>0","creation copy visible for manual recovery");
        await Web.ExecuteScriptAsync("document.querySelector('[data-creation-copy] button').click()");
        await Expect("!document.querySelector('[data-creation-copy]') && !!document.querySelector('[data-recovery]') && !!document.querySelector('[data-resume]')","removing recovered text keeps sidebar and creation draft");
        await Expect("!!document.querySelector('.tabs button[title=听雨阁]') && !!document.querySelector('.tabs button[title=九州夜话]')",
            "object tabs after restart");
        await Web.ExecuteScriptAsync("document.querySelector('.tabs button[title=九州仙途]').click()");
        await Expect("document.querySelector('.browsing')?.innerText.includes('门下日常 · 副本')",
            "world branch after restart");
        if (Width != 930) throw new InvalidOperationException();
        var closing = LeaveWindow(true);
        if (await RestoreWindow() != ActivationResult.Exiting) throw new InvalidOperationException();
        Console.WriteLine("PASS exiting window rejects a competing restore");
        await closing;
    }

    async Task VerifyProviders()
    {
        await Expect("document.querySelector('.providers fieldset')?.disabled===false", "catalog ready");
        await Web.ExecuteScriptAsync("""
            const field = name=>document.querySelector('[data-'+name+']');
            const fill = (name,value)=>{const input=field(name); input.value=value;input.dispatchEvent(new Event('input'))};
            fill('name','本机模拟');fill('address','https://example.com/v1?invalid=1')
            """);
        await Web.ExecuteScriptAsync("field('save').click()");
        await Expect("document.body.innerText.includes('HTTPS 服务根地址')", "invalid provider feedback");
        await Web.ExecuteScriptAsync("fill('address','https://example.com/v1');field('add').click()");
        await Web.ExecuteScriptAsync("fill('model','demo')");
        await Web.ExecuteScriptAsync("field('save').click()");
        await Expect("document.body.innerText.includes('配置已保存到本机')", "save provider");
        await Web.ExecuteScriptAsync("field('simulate').click()");
        await Expect("document.body.innerText.includes('未联网，实际能力未验证')", "simulation only");
        await Web.ExecuteScriptAsync("field('key').click()");
        await Expect("document.body.innerText.includes('本机已配置凭据')", "native credential dialog");
        var vault = new WindowsCredentials(profile);
        var catalog = new ModelCatalog(profile, vault);
        var provider = catalog.List().Single();
        var key = Guid.Empty;
        using (var db = new Store(profile.Database)) key = db.Providers.Single().Credential!.Value;
        if (!provider.Configured || vault.Available(key, "https://other.example/v1")) throw new InvalidOperationException();
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string path)
        {
            using var file = File.Open(path + ".providers.png", FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        }
        var copy = Backup.Create(profile);
        vault.VerifyIsolation(key, provider.Spec.Address, JsonSerializer.Serialize(provider) +
            await Web.ExecuteScriptAsync("document.documentElement.outerHTML"));
        Console.WriteLine("PASS credential isolation");
        if (new ModelCatalog(new Profile(copy), new WindowsCredentials(new Profile(copy))).List().Single().Configured)
            throw new InvalidOperationException();
        await Web.ExecuteScriptAsync("field('key').click()");
        await Expect("document.body.innerText.includes('已保存本机凭据') && !field('key').matches(':disabled')", "replace credential");
        if (vault.Available(key,provider.Spec.Address)) throw new InvalidOperationException();
        await Web.ExecuteScriptAsync("fill('address','https://example.org/v1')");
        await Expect("document.body.innerText.includes('移除旧凭据')", "address warning");
        await Web.ExecuteScriptAsync("field('save').click()");
        await Expect("document.body.innerText.includes('未配置凭据') && !field('delete').matches(':disabled')", "credential reset");
        await Web.ExecuteScriptAsync("field('delete').click()");
        await Web.ExecuteScriptAsync("field('confirm').click()");
        await Expect("document.body.innerText.includes('已删除供应商')", "delete provider");
        await Expect("document.querySelectorAll('[data-preset]').length===5","preset list");
        await Web.ExecuteScriptAsync("document.querySelector('[data-preset=gemini]').click()");
        await Expect("document.querySelectorAll('.matches input').length===2 && !field('address')","native preset discovery");
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string screenshot)
        {
            await Task.Delay(180);
            using var file = File.Open(screenshot + ".directory.png",FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        await Web.ExecuteScriptAsync("fill('filter','demo-b')");
        await Expect("document.querySelectorAll('.matches input').length===1","filter models");
        await Web.ExecuteScriptAsync("document.querySelector('.matches input').click()");
        await Web.ExecuteScriptAsync("field('import').click()");
        await Expect("field('model')?.value==='demo-b' && !field('fetch').matches(':disabled')","save selected model");
        await Web.ExecuteScriptAsync("field('fetch').click()");
        await Expect("document.querySelectorAll('.matches input:disabled').length===1","preserve imported model");
        await Web.ExecuteScriptAsync("field('delete').click()");
        await Web.ExecuteScriptAsync("field('confirm').click()");
        await Expect("document.body.innerText.includes('已删除供应商') && !!field('address')","remove preset configuration");
    }

    async Task VerifyBilling()
    {
        await Web.ExecuteScriptAsync("field('billing').click()");
        await Expect("!!field('preview') && document.body.innerText.includes('暂无对应流水')", "empty simulation ledger");
        await Web.ExecuteScriptAsync("fill('estimate-output','8193')");
        await Expect("field('preview').disabled && field('estimate-error')?.innerText.includes('8192')",
            "invalid output blocks estimate and explains model limit");
        await Web.ExecuteScriptAsync("fill('estimate-output','512')");
        await Expect("!field('estimate-error') && !field('preview').disabled", "valid output restores estimate");
        await Web.ExecuteScriptAsync("fill('reminder','0.01')");
        await Web.ExecuteScriptAsync("field('budget-save').click()");
        await Expect("document.body.innerText.includes('已保存模拟预算')", "save simulation budget");
        await Web.ExecuteScriptAsync("field('preview').click()");
        await Expect("field('submit')?.innerText.includes('确认费用')", "over threshold");
        await Web.ExecuteScriptAsync("field('cancel').click()");
        await Expect("!field('entry') && !field('quote')", "cancel without reservation");
        await Web.ExecuteScriptAsync("field('scenario').value='timeout';field('scenario').dispatchEvent(new Event('change'));field('preview').click()");
        await Expect("!!field('submit')", "preview timeout");
        await Web.ExecuteScriptAsync("field('submit').click()");
        await Expect("field('entry')?.innerText.includes('超时 · 未结算')", "timeout pending");
        await Expect("field('entry')?.innerText.includes('本地示例 · 不扣费')", "simulation entry clearly states no charge");
        await Web.ExecuteScriptAsync("field('review').click()");
        await Web.ExecuteScriptAsync("fill('actual','200');field('settle').click()");
        await Expect("field('entry')?.innerText.includes('超时 · 已结算') && field('entry').innerText.includes('0.02')", "manual settlement");
        await Web.ExecuteScriptAsync("fill('daily','0.025')");
        await Web.ExecuteScriptAsync("field('budget-save').click()");
        await Expect("document.body.innerText.includes('已保存模拟预算')", "new daily limit");
        await Web.ExecuteScriptAsync("field('preview').click()");
        await Expect("!!field('submit')", "preview over budget");
        await Expect("field('submit').disabled && field('blocked')?.innerText.includes('每日硬预算不足')",
            "insufficient daily budget blocks submission before confirmation");
        await Web.ExecuteScriptAsync("field('submit').click()");
        await Expect("document.body.innerText.includes('每日硬预算不足') && document.querySelectorAll('[data-entry]').length===1", "hard limit after confirmation");
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string path)
        {
            await Web.ExecuteScriptAsync("document.querySelector('main').scrollTop=0");
            await Task.Delay(200);
            using var file = File.Open(path + ".billing.png", FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        }
    }

    async Task VerifyTrial()
    {
        await Web.ExecuteScriptAsync("fill('daily','2')");
        await Web.ExecuteScriptAsync("field('budget-save').click()");
        await Expect("document.body.innerText.includes('已保存模拟预算')","restore demo budget");
        await Web.ExecuteScriptAsync("field('agents').click()");
        await Expect("field('agent')?.options.length===9 && field('agent').value==='actor'","agent presets");
        await Web.ExecuteScriptAsync("field('copy').click()");
        await Web.ExecuteScriptAsync("fill('agent-name','试聊助手');field('agent-save').click()");
        await Expect("field('agent')?.options.length===10 && document.body.innerText.includes('Agent 设置已保存')","copy and save agent");
        await Web.ExecuteScriptAsync("field('edit').click()");
        await Web.ExecuteScriptAsync("field('plan').click()");
        await Expect("field('request')?.innerText.includes('九州仙途') && field('send').innerText.includes('确认费用')","preview and price");
        await Web.ExecuteScriptAsync("field('send').click()");
        await Expect("field('reply')?.innerText.includes('隔离') && !!field('stop')","streamed segment");
        await Web.ExecuteScriptAsync("field('stop').click()");
        await Expect("field('turn')?.innerText.includes('已停止') && field('turn').innerText.includes('未结算')","stop and retain");
        await Web.ExecuteScriptAsync("field('clear').click()");
        await Expect("!field('turn') && !field('agent').matches(':disabled')","clear trial");
        await Web.ExecuteScriptAsync("field('agent').value='actor';field('agent').dispatchEvent(new Event('change'));fill('question','明日几时动身？')");
        await Web.ExecuteScriptAsync("field('plan').click()");
        await Expect("!!field('send')","actor preview");
        await Web.ExecuteScriptAsync("field('send').click()");
        await Expect("!!field('stop')","started actor");
        var ledger=new Billing(profile);
        var live=ledger.Capture().Entries.Single(c=>c.State is "reserved" or "sent");
        await Web.ExecuteScriptAsync("field('storage').click()");
        await LeaveWindow(false);
        if (Visible || !tray.Visible) throw new InvalidOperationException();
        for (int i=0;i<100 && ledger.Capture().Entries.Single(c=>c.Id==live.Id).State!="settled";i++)
            await Task.Delay(50);
        if (ledger.Capture().Entries.Single(c=>c.Id==live.Id).State!="settled") throw new InvalidOperationException();
        Console.WriteLine("PASS active trial settled in tray");
        await RestoreWindow();
        await Web.ExecuteScriptAsync("field('agents').click()");
        await Expect("field('turn')?.innerText.includes('已结算') && field('reply').innerText.includes('卯时')","trial reattach");
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string path)
        {
            await Web.ExecuteScriptAsync("document.querySelector('main').scrollTop=0");
            await Task.Delay(220);
            using var file = File.Open(path + ".trial.png", FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        await Web.ExecuteScriptAsync("fill('question','然后呢？')");
        await Web.ExecuteScriptAsync("field('plan').click()");
        await Expect("field('request')?.innerText.includes('明日几时动身') && field('request').innerText.includes('然后呢')","multi turn preview");
        int before=new Billing(profile).Capture().Entries.Length;
        await Web.ExecuteScriptAsync("field('send').click()");
        await Expect("!!field('stop') && field('reply').innerText.includes('接着')","stream before browser recovery");
        await RecoverBrowser();
        await Web.ExecuteScriptAsync("document.querySelectorAll('nav button')[5].click()");
        await Web.ExecuteScriptAsync("document.querySelector('[data-agents]').click()");
        // 重建期间可能错过最后一次推送，须等到已连接页面的只读轮询核对正文和账本。
        await SmokeCheck.Expect(Web,"trial-recovery","recover active stream","""
            settled:!!document.querySelector('[data-turn]')?.innerText.includes('已结算'),
            reply:!!document.querySelector('[data-reply]')?.innerText.includes('接着上一轮')
            """,()=> $"entries={new Billing(profile).Capture().Entries.Length-before}",attempts:200);
        // 账本可先于试聊终态更新。等上轮完成且输入可用，再发起下一轮预览。
        await SmokeCheck.Expect(Web,"trial-ready","completed trial ready for next input","""
            completed:document.querySelector('[data-turn] .tag')?.textContent==='已完成',
            editable:!!document.querySelector('[data-ready] [data-question]:enabled')
            """);
        if (new Billing(profile).Capture().Entries.Length!=before+1) throw new InvalidOperationException();
        Console.WriteLine("PASS no second attempt after replacement");
        await VerifyTrialReconnect();
    }

    async Task VerifyTrialReconnect()
    {
        var before=new Billing(profile).Capture().Entries.Length;
        await Web.ExecuteScriptAsync("""
            // 只计数，不记录按键或内容。合成的 input 事件不计入。
            window.trustedEdits=0
            document.addEventListener('input',e=>{if(e.isTrusted)window.trustedEdits++},true)
            const trialEl=n=>document.querySelector('[data-'+n+']');
            const q=trialEl('question');q.value='重连时的试聊';q.dispatchEvent(new Event('input'));
            window.lostTrial=false;
            new MutationObserver(()=>{if(!document.querySelector('[data-ready]'))window.lostTrial=true})
              .observe(document.querySelector('.shell'),{attributes:true,attributeFilter:['data-ready']});
            """);
        await Web.ExecuteScriptAsync("trialEl('plan').click()");
        await Expect("!!trialEl('send')","preview before connection loss");
        // 只在冒烟测试中打断下一次 SignalR 长轮询，保留真实宿主、页面和模型任务。
        var core=Web.CoreWebView2;
        bool interrupted=false;
        void Drop(object? _,CoreWebView2WebResourceRequestedEventArgs args)
        {
            if (!interrupted && args.Request.Method=="GET" && new Uri(args.Request.Uri).AbsolutePath=="/changes")
            {
                interrupted=true;
                args.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
            }
        }
        core.WebResourceRequested+=Drop;
        try
        {
            await Web.ExecuteScriptAsync("trialEl('send').click()");
            await Expect("window.lostTrial && !!document.querySelector('[data-ready]')","SignalR disconnect and reconnect");
            await SmokeCheck.Expect(Web,"agent-reconnect","trial result after reconnect","""
                turn:!!trialEl('turn')?.innerText.includes('重连时的试聊'),
                settled:!!trialEl('turn')?.innerText.includes('已结算')
                """,()=>$"visible={Visible} view={Web.Visible} state={WindowState} added={new Billing(profile).Capture().Entries.Length-before}");
            if (!interrupted || new Billing(profile).Capture().Entries.Length!=before+1) throw new InvalidOperationException();
            Console.WriteLine("PASS one charge after SignalR reconnect");
        }
        finally { core.WebResourceRequested-=Drop; }
    }

    async Task VerifyOnline()
    {
        var vault=new WindowsCredentials(profile);
        var catalog=new ModelCatalog(profile,vault);
        var id=catalog.Save(new(Guid.Empty,Guid.Empty,new("离线验收","https://api.deepseek.com",[
            new("deepseek-flash",1000000,384000,1,true,true,true,"priced","CNY",1,5,null,""),
            new("unknown",8192,512,1,true,true,true,"free","CNY",null,null,null,"")])));
        catalog.Save(new(Guid.Empty,Guid.Empty,new("离线验收二","https://generativelanguage.googleapis.com/v1beta/openai",[
            new("gemini-4-neon",8192,512,1,true,true,true,"free","CNY",null,null,null,"")])));
        var row=catalog.List().Single(p=>p.Id==id);
        catalog.Bind(id,row.Revision,vault.Protect(row.Spec.Address,Guid.NewGuid().ToString("N")));
        await Web.ExecuteScriptAsync("""
            const liveField = n=>document.querySelector('[data-'+n+']');
            const setLive = (n,v)=>{const el=liveField(n);el.value=v;el.dispatchEvent(new Event('input'))};
            liveField('online').click()
            """);
        await Expect("liveField('test-limit')?.value==='0' && liveField('daily').value==='0'","online budgets start at zero");
        await Expect("document.querySelectorAll('.ledger .limit-closed').length===2 && !document.querySelector('.ledger progress')",
            "zero daily and monthly budgets show closed state without progress bars");
        await Web.ExecuteScriptAsync("setLive('daily','1');setLive('monthly','2');setLive('test-limit','0.1')");
        await Web.ExecuteScriptAsync("liveField('budget-save').click()");
        await Expect("document.body.innerText.includes('已保存在线预算')","online budget saved");
        await Expect("liveField('test-page')?.disabled===false && !!document.querySelector('[data-ready]')",
            "online page ready after budget save");
        await Web.ExecuteScriptAsync("liveField('test-page').click()");
        await Expect("liveField('test-page')?.getAttribute('aria-pressed')==='true'", "TP tab selected");
        await Expect("liveField('live-target')?.options.length===4 && !liveField('live-target').matches(':disabled')","select explicit target");
        await Web.ExecuteScriptAsync("liveField('live-target').selectedIndex=1;liveField('live-target').dispatchEvent(new Event('change'))");
        await Web.ExecuteScriptAsync("liveField('live-preview').click()");
        await Expect("!!liveField('live-send') && document.body.innerText.includes('Reply with only')","fixed TP preview");
        if (new Billing(profile,online:true).Capture().Entries.Length!=0) throw new InvalidOperationException();
        var ledger=new Billing(profile,online:true);
        string TpState()
        {
            var rows=ledger.Capture().Entries;
            var row=rows.FirstOrDefault();
            return $"rows={rows.Length} state={row?.State} tokens={row?.Tokens?.Input}/{row?.Tokens?.Output}";
        }
        await Web.ExecuteScriptAsync("""
            window.tpProbe={start:0,reads:0,ledger:0}
            window.tpFetch=window.fetch
            window.fetch=async(p,o)=>{
              const response=await tpFetch(p,o)
              if(p==='/api/online/trial/start' && response.ok)tpProbe.start++
              if(p==='/api/online/trial' && response.ok)tpProbe.reads++
              if(p==='/api/online/billing' && response.ok)tpProbe.ledger++
              return response
            }
            liveField('live-send').click()
            """);
        try
        {
            // 无推送时每两秒补查一次，允许两个查询周期加一秒渲染余量。
            await SmokeCheck.Expect(Web,"S-01","TP response and usage without push","""
                accepted:tpProbe.start===1,read:tpProbe.reads>0,ledger:tpProbe.ledger>0,
                settled:!!liveField('online-result')?.innerText.includes('已结算'),
                returned:document.body.innerText.includes('已返回'),
                usage:!!liveField('online-result')?.innerText.includes('输入 12 · 输出 2 Token'),
                reply:liveField('online-result')?.querySelectorAll('.copy')[1]?.innerText==='OK'
                """,TpState,100);
            if(ledger.Capture().Entries is not [{State:"settled",Tokens:{Input:12,Output:2}}])
                throw new InvalidOperationException("S-01 ledger");
            Console.WriteLine("PASS TP confirmed one settled receipt and exact simulated usage");
        }
        finally
        {
            Console.WriteLine("S-01 "+TpState()+" "+await Web.ExecuteScriptAsync("tpProbe"));
            await Web.ExecuteScriptAsync("window.fetch=tpFetch;delete window.tpFetch;delete window.tpProbe");
        }
        if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string path)
        {
            await Web.ExecuteScriptAsync("document.querySelector('main').scrollTop=0");
            await Task.Delay(180);
            using var file = File.Open(path+".online.png",FileMode.CreateNew);
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        await Web.ExecuteScriptAsync("liveField('chat-page').click()");
        await Expect("liveField('thinking') && !liveField('thinking').checked && !liveField('thinking').matches(':disabled') && document.body.innerText.includes('模型上限 384000')","DeepSeek chat limits and default");
        await Web.ExecuteScriptAsync("setLive('chat-question','测试')");
        await Web.ExecuteScriptAsync("liveField('live-preview').click()");
        await Expect("liveField('live-send') && document.body.innerText.includes('思考模式已关闭')","chat thinking preview");
        await Web.ExecuteScriptAsync("liveField('thinking').click()");
        await Expect("!liveField('live-send')","thinking change invalidates approval");
        await Web.ExecuteScriptAsync("const switchLive=i=>{const s=liveField('live-target');s.selectedIndex=i;s.dispatchEvent(new Event('change'))};switchLive(3)");
        await Expect("!liveField('thinking').checked && document.body.innerText.includes('增强思考')","Gemini level resets toggle");
        await Web.ExecuteScriptAsync("switchLive(2)");
        await Expect("liveField('thinking').disabled && document.body.innerText.includes('服务默认思考设置')","unknown model default");
        await Web.ExecuteScriptAsync("liveField('models').click()");
        await Expect("liveField('verification')?.innerText.includes('部分通过')","provider reflects TP record");
    }

    public async Task Exercise()
    {
        if (Icon != appIcon || tray.Icon != appIcon) throw new InvalidOperationException("应用图标未加载");
        await Expect("document.querySelector('header strong img')?.naturalWidth > 0 && !!document.querySelector('link[rel=icon]')", "DreamFlow logo");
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
            await Expect($"document.querySelectorAll('nav button')[{i}].getAttribute('aria-current')==='true' && !!document.querySelector('main h2')",
                "navigation and content ready "+i);
            if(i==3)await Expect("!!document.querySelector('.new-chat') && !document.querySelector('[data-chat-input]')",
                "empty chat offers character selection");
            if (i == 0 && Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is string preview)
            {
                await Task.Delay(250);
                using var file = File.Open(preview, FileMode.CreateNew);
                await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            }
        }
        await VerifyProviders();
        await VerifyBilling();
        await VerifyTrial();
        await VerifyOnline();
        await Web.ExecuteScriptAsync("const pick=(i,v)=>{const s=document.querySelectorAll('select')[i];s.value=v;s.dispatchEvent(new Event('change'))}");
        await Web.ExecuteScriptAsync("document.querySelector('[data-storage]').click()");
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
        await Expect("!!document.querySelector('.guide button:enabled')", "guide ready after catalog refresh");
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
        await ReopenSmoke.Visible(this, profile);
        await Expect("document.querySelectorAll('footer button')[1].innerText.includes('失败') && area.value.startsWith('测试灵感')", "retry still available after second launch");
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
        await WorldSmoke.Run(this, Web, Expect, profile);
        await PeopleSmoke.Run(this, Web, Expect);
        await CreationSmoke.Run(this, Web, Expect);
        foreach (var size in new Size[]{new(1366,768),new(1920,1080),new(1100,650),new(1058,709),new(930,500),new(720,480),new(930,650)})
        {
            Size = size;
            await Task.Delay(150);
            await Expect("document.body.scrollWidth<=innerWidth && document.querySelector('textarea').clientHeight>70", "layout " + Width);
            await Expect("""
                ['header','main','.shell','footer'].every(s=>el(s).scrollWidth<=el(s).clientWidth+1) &&
                [...document.querySelectorAll('header select')].every(s=>s.clientWidth>38) &&
                el('.tabs').clientWidth>94
                """, "workspace controls and horizontal bounds " + Width);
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
        await ReopenSmoke.Hidden(this, profile);
        await Expect("!!el('[data-ai-person]:enabled')","roster ready after tray restore");
        await Web.ExecuteScriptAsync("tap('[data-ai-person]')");
        await Expect("!!el('.studio[open] [data-idea]')","creation open before shutdown");
        await Web.ExecuteScriptAsync("typeWorld('[data-idea]','渡口已确认')");
        await Expect("el('.studio .note')?.innerText.includes('本机草稿已暂存') && el('[data-idea]').value==='渡口已确认'","creation acknowledged before shutdown");
        await Web.ExecuteScriptAsync("""
            window.fetch=()=>Promise.reject(new Error());
            typeWorld('[data-idea]','渡口保存失败');
            const last=document.querySelector('aside textarea');
            last.value+='未确认';last.dispatchEvent(new Event('input'))
            """);
        await Expect("document.body.innerText.includes('保存失败')", "pending shutdown input");
        await Expect("el('.studio [role=alert]')?.innerText.includes('连接中断') && el('[data-idea]').value==='渡口保存失败'","creation HTTP failure keeps local input");
        // 再输入一次，拦住 320ms 自动暂存，验证恢复链不依赖 HTTP 或页面计时器。
        await Web.ExecuteScriptAsync("""
            const schedule=window.setTimeout;
            window.setTimeout=(fn,ms,...args)=>ms===320?0:schedule(fn,ms,...args);
            typeWorld('[data-idea]','渡口最后输入');
            window.setTimeout=schedule;
            """);
        await Expect("el('[data-idea]')?.value==='渡口最后输入'","last keystroke before debounce");
        OnFormClosing(new FormClosingEventArgs(CloseReason.WindowsShutDown, false));
        if (DraftJournal.ReadCreation(profile).Single().Texts.Single().Value!="渡口最后输入")
            throw new InvalidOperationException();
        if (!DraftJournal.Read(profile).Any(c => c.Texts.Values.Any(t => t.EndsWith("未确认"))))
            throw new InvalidOperationException();
        Stop();
    }

#endif
    protected override void Dispose(bool disposing)
    {
        if (disposing) { tray.Dispose(); menu.Dispose(); appIcon.Dispose(); }
        base.Dispose(disposing);
    }
}
