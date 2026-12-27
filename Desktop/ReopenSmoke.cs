using System.Diagnostics;
using DreamFlow.Core;

namespace DreamFlow;

static class ReopenSmoke
{
    const string Variable = "DREAMFLOW_SMOKE_REOPEN";

    public static Profile ProfileForChild()
    {
        var leaf = Environment.GetEnvironmentVariable(Variable);
        if (leaf is null || !leaf.StartsWith("DreamFlow-smoke-", StringComparison.Ordinal) ||
            leaf.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.')))
            throw new InvalidOperationException();
        // 子进程只读本次临时目录名，不接受任意路径，也不回退到开发库或用户库。
        return new Profile(Path.Combine(Path.GetTempPath(), leaf, "."));
    }

    static async Task Launch(Profile profile, int expected = 0)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException();
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--smoke-reopen");
        info.Environment.Remove("DREAMFLOW_DATA");
        info.Environment[Variable] = Path.GetFileName(profile.Root);
        using var child = Process.Start(info) ?? throw new InvalidOperationException();
        try
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (child.ExitCode != expected)
            {
                Console.Error.WriteLine($"FAIL second launch expected={expected} actual={child.ExitCode}");
                throw new InvalidOperationException();
            }
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    public static async Task Visible(Shell window, Profile profile)
    {
        var web=window.Web;
        int activations=window.VisibleActivations;
        string Host()=>$"pid={Environment.ProcessId} visible={window.Visible} active={Form.ActiveForm==window} state={window.WindowState} ready={window.Ready} sameView={web==window.Web} visiblePath={window.VisibleActivations-activations}";
        Console.WriteLine("S-02 before "+Host());
        if(!window.Visible || window.WindowState==FormWindowState.Minimized)throw new InvalidOperationException("S-02 precondition");
        var before=await web.ExecuteScriptAsync("""
            (()=>{
              const shell=document.querySelector('.shell')
              window.activationCheck={reload:window.reloadWorkspace,text:area.value,calls:0,changes:0}
              activationCheck.observer=new MutationObserver(()=>activationCheck.changes++)
              activationCheck.observer.observe(shell,{attributes:true,attributeFilter:['data-connection']})
              window.reloadWorkspace=()=>{activationCheck.calls++;activationCheck.reload()}
              return {length:area.value.length,connected:shell.dataset.connection,same:area===document.querySelector('aside textarea')}
            })()
            """);
        Console.WriteLine("S-02 baseline "+before);
        try
        {
            await Launch(profile);
            Console.WriteLine("S-02 after "+Host()+" "+await window.Web.ExecuteScriptAsync("""
                ({reloads:activationCheck.calls,changes:activationCheck.changes,before:activationCheck.text.length,
                  after:area.value.length,equal:area.value===activationCheck.text,attached:area.isConnected,
                  same:area===document.querySelector('aside textarea'),connection:document.querySelector('.shell')?.dataset.connection,
                  failed:document.querySelectorAll('footer button')[1]?.innerText.includes('失败')})
                """));
            if(window.Web!=web || !window.Visible || window.WindowState==FormWindowState.Minimized ||
               window.VisibleActivations!=activations+1)throw new InvalidOperationException("S-02 activation path");
            await SmokeCheck.Expect(web,"S-02","second launch preserves unsaved input without reloading a visible window","""
                zeroReload:activationCheck.calls===0,exact:area.value===activationCheck.text,
                attached:area.isConnected,same:area===document.querySelector('aside textarea'),
                connection:!!document.querySelector('[data-ready]'),
                retry:!!document.querySelectorAll('footer button')[1]?.innerText.includes('失败')
                """,Host,1);
        }
        finally
        {
            await window.Web.ExecuteScriptAsync("activationCheck.observer.disconnect();window.reloadWorkspace = activationCheck.reload; delete window.activationCheck");
        }
    }

    public static async Task Hidden(Shell window, Profile profile)
    {
        var original = window.Web;
        var hidden = false;
        void Track(object? sender, EventArgs args) => hidden |= !window.Visible;
        window.VisibleChanged += Track;
        try
        {
            window.Close();
            await Launch(profile);
            if (!hidden || !window.Visible || window.Web != original || !window.Ready) throw new InvalidOperationException();
            Console.WriteLine("PASS close then immediately launch same profile restores original window");
        }
        finally { window.VisibleChanged -= Track; }

        window.Enabled = false;
        try
        {
            if (await InstanceActivation.Request(profile) != ActivationResult.Busy) throw new InvalidOperationException();
            Console.WriteLine("PASS busy window does not acknowledge activation");
        }
        finally { window.Enabled = true; }

        var other = new Profile(Directory.CreateTempSubdirectory("DreamFlow-smoke-").FullName);
        var path = Path.Combine(other.Root, ".instance");
        using (File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            if (await InstanceActivation.Request(other) != ActivationResult.Unavailable) throw new InvalidOperationException();
        }
        await Launch(other, 3);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try { await Launch(other, 5); }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        if (File.Exists(other.Database)) throw new InvalidOperationException();
        Console.WriteLine("PASS separate profile, unavailable listener and denied lock never open a database");
    }
}
