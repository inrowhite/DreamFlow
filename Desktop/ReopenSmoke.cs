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
        await window.Web.ExecuteScriptAsync("""
            window.activationCheck = { reload: window.reloadWorkspace, text: area.value, calls: 0 };
            window.reloadWorkspace = () => { activationCheck.calls++; activationCheck.reload() }
            """);
        try
        {
            await Launch(profile);
            if (await window.Web.ExecuteScriptAsync("activationCheck.calls===0 && area.value===activationCheck.text") != "true")
                throw new InvalidOperationException();
            Console.WriteLine("PASS second launch preserves unsaved input without reloading a visible window");
        }
        finally
        {
            await window.Web.ExecuteScriptAsync("window.reloadWorkspace = activationCheck.reload; delete window.activationCheck");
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
