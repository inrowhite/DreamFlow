using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using DreamFlow.Core;
using Microsoft.Win32.SafeHandles;

namespace DreamFlow;

enum ActivationResult : byte { Unavailable, Opened, Busy, Exiting, Unverified, NoResponse }

// .instance 始终由主进程独占。管道只有“显示原窗”一个动作，不承载路径、参数或应用会话。
sealed class InstanceActivation(Profile profile) : IDisposable
{
    const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    const byte ShowWindow = 1;
    readonly CancellationTokenSource stopping = new();
    NamedPipeServerStream? pipe;

    static string Name(Profile profile)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.Root)).ToUpperInvariant();
        return "DreamFlow.Show.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint pid);

    static bool VerifyHost(NamedPipeClientStream channel)
    {
        if (!GetNamedPipeServerProcessId(channel.SafePipeHandle, out var pid)) return false;
        using var host = Process.GetProcessById((int)pid);
        using var self = Process.GetCurrentProcess();
        if (self.SessionId == 0 || host.SessionId != self.SessionId) return false;
        if (string.Equals(host.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            AllowSetForegroundWindow(pid);
        return true;
    }

    public static async Task<ActivationResult> Request(Profile profile)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        using var channel = new NamedPipeClientStream(".", Name(profile), PipeDirection.InOut, Options,
            TokenImpersonationLevel.Identification);
        try
        {
            await channel.ConnectAsync(1500, timeout.Token).ConfigureAwait(false);
            if (!VerifyHost(channel)) return ActivationResult.Unverified;
            byte[] data = [ShowWindow];
            await channel.WriteAsync(data, timeout.Token).ConfigureAwait(false);
            await channel.ReadExactlyAsync(data, timeout.Token).ConfigureAwait(false);
            var result = (ActivationResult)data[0];
            return Enum.IsDefined(result) ? result : ActivationResult.Unverified;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            return ActivationResult.Unverified;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            return channel.IsConnected ? ActivationResult.NoResponse : ActivationResult.Unavailable;
        }
    }

    // 从 Shown 启动，所有恢复动作都回到原来窗口的 UI 线程。空闲时只等连接。
    public async Task Listen(Shell window)
    {
        var token = stopping.Token;
        try
        {
            using var self = Process.GetCurrentProcess();
            int session = self.SessionId;
            if (session == 0) return;
            pipe = new NamedPipeServerStream(Name(profile), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                Options | PipeOptions.FirstPipeInstance);
            while (!token.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var client) || client != session)
                        continue;
                    var data = new byte[1];
                    await pipe.ReadExactlyAsync(data, limit.Token);
                    if (data[0] != ShowWindow) continue;
                    // 用户关窗后立刻重开时，等保存、隐藏或浏览器恢复收尾，忙碌时不并发执行。
                    limit.CancelAfter(TimeSpan.FromSeconds(8));
                    var result = await window.RestoreWindow();
                    for (int i = 0; result == ActivationResult.Busy && i < 16; i++)
                    {
                        await Task.Delay(100, limit.Token);
                        result = await window.RestoreWindow();
                    }
                    data[0] = (byte)result;
                    limit.CancelAfter(TimeSpan.FromSeconds(1));
                    await pipe.WriteAsync(data, limit.Token);
                    // 对端读取结果后关闭。提前 Disconnect 会丢弃缓冲区里尚未读走的结果。
                    _ = await pipe.ReadAsync(data, limit.Token);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException) { }
                finally { if (!token.IsCancellationRequested) pipe.Disconnect(); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                   or OperationCanceledException or Win32Exception)
        {
            // 管道不可用不影响独占锁和托盘，二次启动显示手动恢复方法。
            pipe?.Dispose();
        }
    }

    public static string Message(ActivationResult result) => result switch
    {
        ActivationResult.Busy => "原窗口正在保存、恢复或等待操作。请稍候重试，或双击托盘里的 DreamFlow 图标。",
        ActivationResult.Exiting => "DreamFlow 正在完全退出。请稍候再打开。",
        ActivationResult.Unverified => "无法验证原窗口。请确认使用相同的 Windows 账户、登录会话及运行权限，或从托盘打开。",
        ActivationResult.NoResponse => "原窗口没有及时响应。请稍候重试，或双击托盘里的 DreamFlow 图标。",
        _ => "资料库正被占用，暂时无法打开原窗口。请双击托盘里的 DreamFlow 图标，或核对资料目录，稍候重试。"
    };

    public void Dispose()
    {
        stopping.Cancel();
        pipe?.Dispose();
        stopping.Dispose();
    }
}
