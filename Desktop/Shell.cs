using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;

namespace DreamFlow;

sealed class Shell : Form
{
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new();
    public readonly WebView2 Web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(17, 19, 26) };
    public bool Ready;
    bool exiting, changing, maximized;
    readonly bool smoke;

    public Shell(bool smoke)
    {
        this.smoke = smoke;
        Text = "DreamFlow";
        Size = new(1280, 800);
        MinimumSize = new(720, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(Web);
        menu.Items.Add("打开 DreamFlow", null, (_, _) => RestoreWindow());
        menu.Items.Add("后台模拟未开放").Enabled = false;
        menu.Items.Add("今日用量", null, (_, _) =>
        {
            RestoreWindow();
            MessageBox.Show(this, "尚未接入模型，今日无调用。", "今日用量");
        });
        menu.Items.Add("完全退出", null, async (_, _) => await LeaveWindow(true));
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = Text, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => RestoreWindow();
        FormClosing += (_, e) =>
        {
            if (exiting || e.CloseReason != CloseReason.UserClosing) return;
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
            if (quit) { Stop(); return; }
            Web.Visible = false;
            Hide();
            await Task.Yield();
            if (!smoke) tray.ShowBalloonTip(2000, Text, "仍在托盘运行。右键托盘图标可完全退出。", ToolTipIcon.Info);
            if (Ready) await Web.CoreWebView2.TrySuspendAsync();
        }
        catch (InvalidOperationException) { if (smoke) Console.WriteLine("suspend unavailable"); }
        finally { changing = false; }
    }

    public void RestoreWindow()
    {
        if (changing || exiting) return;
        if (Ready) Web.CoreWebView2.Resume();
        WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal;
        Web.Visible = true;
        Show();
        Activate();
    }

    public async Task Exercise()
    {
        await Web.ExecuteScriptAsync("""
            const pick = (i,v) => {const s=document.querySelectorAll('select')[i];s.value=v;s.dispatchEvent(new Event('change'))};
            pick(0,'demo-1')
            """);
        await Web.ExecuteScriptAsync("pick(1,'life');document.querySelector('[data-background]').click()");
        if (await Web.ExecuteScriptAsync("document.querySelectorAll('select')[1].value==='life' && document.body.innerText.includes('未选择后台生活分支')") != "true")
            throw new InvalidOperationException();
        await Web.ExecuteScriptAsync("document.querySelector('[role=dialog] button').click();pick(0,'')");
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
        for (int i = 0; i < 100; i++)
        {
            if (await Web.ExecuteScriptAsync("document.body.innerText.includes('已校验备份')") == "true") break;
            if (i == 99) throw new InvalidOperationException();
            await Task.Delay(50);
        }
        var env = Web.CoreWebView2.Environment;
        for (int i = 0; i < 5; i++)
        {
            await LeaveWindow(false);
            if (Visible || !tray.Visible) throw new InvalidOperationException();
            RestoreWindow();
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
        await LeaveWindow(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tray.Dispose(); menu.Dispose(); }
        base.Dispose(disposing);
    }
}
