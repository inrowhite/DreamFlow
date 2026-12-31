using DreamFlow.Core;

namespace DreamFlow;

sealed partial class Shell
{
    readonly ToolStripMenuItem automationStatus=new();
    readonly ToolStripMenuItem automationAction=new();
    readonly ToolStripMenuItem automationRevoke=new(){Text="撤销自动互动授权"};
    LifeStatus? trayAutomation;

    static string AutomaticLabel(string state)=>state switch
    {
        "off"=>"自动互动已关闭",
        "running"=>"自动互动运行中",
        "paused"=>"自动互动已暂停",
        "limited"=>"自动互动已达限",
        "pending"=>"自动互动待核对",
        "invalid"=>"自动互动授权已失效",
        _=>"自动互动状态未知"
    };

    // 每次打开菜单都从同一宿主重读。菜单打开期间若发生变更，旧版本命令只能失败。
    void PrepareAutomationActions()
    {
        trayAutomation=null;
        automationStatus.Enabled=false;
        automationStatus.Text="自动互动暂不可读，请重新打开菜单";
        automationStatus.ToolTipText="";
        automationAction.Visible=automationRevoke.Visible=false;
        if(changing || exiting || quitting || resumeFailed)return;
        try
        {
            var status=server.AutomationStatus();
            var control=status.Control;
            trayAutomation=status;
            automationStatus.Text=AutomaticLabel(control.State)+" · 查看详情";
            automationStatus.ToolTipText=status.Reason;
            automationStatus.Enabled=true;
            if(status.BranchId==null || control.Generation==null ||
                control.State is not ("running" or "paused" or "limited" or "pending"))return;
            automationAction.Text=control.State=="paused"?"核对并恢复自动互动…":"暂停自动互动";
            automationAction.Enabled=control.State!="paused" || control.CanStart;
            automationAction.ToolTipText=status.Reason;
            automationAction.Visible=automationRevoke.Visible=true;
        }
        catch { /* 时钟操作和完全退出仍可用。 */ }
    }

    static string AutomaticDetails(LifeStatus status)
    {
        var c=status.Control;
        var text=AutomaticLabel(c.State)+"\n"+status.Reason;
        if(status.Usage.Simulation is {} usage)
            text+=$"\n\n本地模拟 · 今日后台请求 {usage.Requests} / {usage.Limit} 次 · 待核 {usage.Pending} 笔"+
                $"\n今日已结算 {c.DaySpent}，预留 {c.DayHeld}，上限 {c.Daily} {usage.Currency}"+
                $"\n本月已结算 {c.MonthSpent}，预留 {c.MonthHeld}，上限 {c.Monthly} {usage.Currency}";
        if(c.Rooms.Length!=0)
            text+=$"\n{c.Rooms.Length} 个会话，每 {c.IntervalSeconds} 秒检查一次，可能保持沉默。";
        return text;
    }

    void ShowAutomationStatus()
    {
        if(changing || exiting || quitting)return;
        try
        {
            var status=server.AutomationStatus();
            MessageBox.Show(AutomaticDetails(status)+
                "\n\n打开窗口，在后台时钟中选择分支生活 → 作者管理 → 自动互动，核对会话、重新授权或撤销。"+
                "\n在设置 → 模拟用量与预算中查看限额和待核记录。恢复时钟不会恢复自动互动。",
                Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        catch { AutomationWarning(); }
    }

    bool ConfirmAutomationResume(Guid id,LifeStatus status)
    {
        var c=status.Control;
        if(c.Rooms.Length is 0 or >8 || status.Usage.Simulation==null)
        {
            MessageBox.Show("请在分支生活的作者管理中逐项核对会话和预算，再决定是否恢复。",Text);
            return false;
        }
        var view=server.ReviewAutomation(id);
        static string Label(string s)=>s.Replace('\n',' ').Replace('\r',' ').Replace('\t',' ');
        var rows=c.Rooms.Select(key=>{
            var room=view.Rooms.Single(r=>r.Id==key);
            var policy=view.Policies.Single(p=>p.RoomId==key);
            return $"{(room.Group?"群聊":"私聊")} · {Label(room.Label)} ({key.ToString("N")[..6]}) · 每日上限 {policy.Limit} 条";
        });
        var scope=$"{Label(view.World)} / {Label(view.Branch)}\n"+string.Join("\n",rows);
        if(scope.Length>600)
        {
            MessageBox.Show("请打开分支生活，在自动互动面板核对完整会话范围后恢复。",Text);
            return false;
        }
        return MessageBox.Show(scope+"\n\n"+AutomaticDetails(status)+
            "\n\n仅使用本地模拟，不外发、不扣费。关闭窗口后仍在托盘运行。可随时暂停或撤销，完全退出即停止。"+
            "\n确认恢复以上会话的自动互动吗？","核对自动互动",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }

    void ApplyAutomationAction(bool revoke)
    {
        if(changing || exiting || quitting || trayAutomation is not {BranchId:Guid branch} status)return;
        trayAutomation=null;
        var control=status.Control;
        var action=revoke?"revoke":control.State=="paused"?"resume":"pause";
        try
        {
            if(action=="resume")
            {
                var current=server.AutomationStatus();
                if(current.Control.Version!=control.Version || current.BranchId!=branch || current.Control.State!="paused" ||
                    !current.Control.CanStart)
                    throw new CatalogError("授权已变化。");
                if(!ConfirmAutomationResume(branch,current) || changing || exiting || quitting)return;
            }
            server.ChangeAutomation(new(branch,control.Version,action,Confirmed:action=="resume"));
        }
        catch { AutomationWarning(); }
    }

    void AutomationWarning()
    {
        if(!interactive)throw new InvalidOperationException("无法核对自动互动状态");
        MessageBox.Show("自动互动状态可能已变化。请重新打开菜单或在作者管理中核对范围、限额与授权。",Text,
            MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
}
