using DreamFlow.Core;

namespace DreamFlow;

sealed partial class Shell
{
    readonly LocalServer server;
    readonly ToolStripMenuItem clockAction = new();
    ClockCommand? trayCommand;
    bool resumeFailed;

    // 菜单打开时固定目标、修订和动作。点击前窗口内若已切换，后端将拒绝旧命令。
    void PrepareClockAction()
    {
        trayCommand = null;
        clockAction.Enabled = false;
        clockAction.Text = "后台未选择生活分支";
        if (changing || exiting || quitting)
        {
            clockAction.Text = "正在保存，请稍后重试";
            return;
        }
        if (resumeFailed)
        {
            clockAction.Text = "重试唤醒分支时钟";
            clockAction.Enabled = true;
            return;
        }
        try
        {
            var state = server.Clock.Read();
            if (state.ActiveId is not Guid id) return;
            var branch = state.Choices.Single(c => c.Id == id);
            var action = branch.Paused ? "恢复时钟" : "暂停时钟";
            if (state.Sleeping) action = "时钟挂起中";
            var suffix = branch.Mode == "frozen" ? "（时间冻结）" : "";
            var name = $"{branch.World} / {branch.Name}".Replace("&", "&&");
            clockAction.Text = $"{action} · {name}{suffix}";
            if (state.Sleeping) return;
            trayCommand = state.Command(id, branch.Paused ? "resume" : "pause");
            clockAction.Enabled = true;
        }
        catch
        {
            clockAction.Text = "时钟暂不可读，请重新打开菜单";
        }
    }

    void ApplyClockAction()
    {
        if (exiting || quitting || changing) return;
        if (resumeFailed)
        {
            PowerClock(false);
            return;
        }
        if (trayCommand is not { } command) return;
        trayCommand = null;
        try { server.ChangeClock(command); }
        catch
        {
            if (!interactive) throw;
            MessageBox.Show("后台状态可能已变化。请打开窗口核对目标和时钟，再决定是否重试。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void PersistClockOnExit()
    {
        try { server.StopClock(); }
        catch
        {
            // 仅用于系统结束会话、异常关闭或用户已经确认强制退出的路径。
            if (!interactive) throw;
            tray.ShowBalloonTip(1000, Text, "时钟未能保存，下次启动将使用上次保存的时间。", ToolTipIcon.Warning);
        }
    }

    void PowerClock(bool suspend)
    {
        try
        {
            server.PowerChanged(suspend);
            resumeFailed = false;
        }
        catch
        {
            if (!interactive) throw;
            resumeFailed = !suspend;
            tray.ShowBalloonTip(3000, Text, suspend ? "挂起前时钟未能保存，请在恢复后核对进度。" :
                "时钟暂未恢复，请在托盘菜单重试唤醒。", ToolTipIcon.Warning);
        }
        finally { _=server.NotifyClock(); }
    }

    protected override void WndProc(ref System.Windows.Forms.Message message)
    {
        const int WmSysCommand = 0x0112;
        if (message.Msg == WmSysCommand && (message.WParam & 0xFFF0) == QuitMenuId)
        {
            if (!exiting && !changing && !restoring && !recovering && Enabled)
                BeginInvoke(async () => await LeaveWindow(true));
            return;
        }
        // WebView 随关窗挂起不会触发电源通知。系统恢复时可能相继收到自动与交互两次通知。
        const int WmPowerBroadcast = 0x0218;
        const int Suspend = 4, ResumeCritical = 6, ResumeSuspend = 7, ResumeAutomatic = 18;
        if (message.Msg == WmPowerBroadcast && !exiting && server != null && tray != null)
        {
            if (message.WParam == Suspend) PowerClock(true);
            else if (message.WParam is ResumeCritical or ResumeSuspend or ResumeAutomatic) PowerClock(false);
        }
        base.WndProc(ref message);
    }
}
