#if !PORTABLE
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DreamFlow.Core;

namespace DreamFlow;

sealed partial class Shell
{
    Func<DialogResult>? exitDecision;
    Action? exitFailure;

    [DllImport("user32.dll")]
    static extern bool PostMessage(nint window,uint msg,nint wparam,nint lparam);

    // 向当前合成宿主投递关闭命令。模拟系统结束只进入本窗事件，不发送系统级消息。
    internal async Task VerifyExit(int pass,Func<string,Task<string>> js,Func<string,Task> capture)
    {
        if(!smoke || server.TrialTest==null)throw new InvalidOperationException();
        var copies=Path.Combine(profile.Root,"Recovery","Editors");
        string[] Files()=>Directory.Exists(copies)?Directory.GetFiles(copies,"*.edit"):[];
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException(name);
            Console.WriteLine("PASS exit "+name);
        }
        Task Wait(string expression,string name)=>Expect(expression,"exit "+name);
        async Task Tap(string selector)
        {
            await Wait($"!!el('{selector}:enabled')",selector);
            await js($"tap('{selector}')");
        }
        Task Click(string name)=>Tap($"[data-life={name}]");
        Task Tab(string name)=>Tap($"[data-life-tab={name}]");
        async Task Actor(string name)
        {
            await Wait("!!el('[data-life=actor]:enabled') && ed('actor').options.length===3","three synthetic actors");
            await js($"putEd('actor',[...ed('actor').options].find(o=>o.text.includes('{name}')).value)");
            await Wait($"ed('actor')?.selectedOptions[0].text.includes('{name}')","switch to "+name);
        }
        async Task Updated(string value)
        {
            await Wait($"draftHas('{value}')","live draft "+value);
            for(int n=0;n<60 && edits.Sequence.ToString()!=await js("window.editState.seq");n++)await Task.Delay(40);
            Check(edits.Dirty && edits.Flush(TimeSpan.FromSeconds(2)) && Files().Length!=0,"encrypted snapshot flushed "+value);
            Check(!Files().Any(path=>Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(value)),
                "no plain marker in recovery file");
        }
        async Task Clean()
        {
            await Wait("!window.editState?.copy","no unsaved contribution");
            for(int n=0;n<60 && edits.Dirty;n++)await Task.Delay(40);
            Check(!edits.Dirty && edits.Flush(TimeSpan.FromSeconds(2)) && Files().Length==0,"saved or explicitly discarded copy cleared");
        }
        async Task Abandon(string tab)
        {
            await Tab(tab);
            await Click("discard");
            await Clean();
        }
        void NoCalls()
        {
            using var db=new Store(profile.Database);
            Check(server.ClockTransportAttempts==0 && !db.ModelCalls.Any() && !db.Charges(false).Any() &&
                !db.Charges(true).Any() && !db.GroupPosts.Any(),"no model, billing or activity replay");
        }
        async Task Hide()
        {
            Check(PostMessage(Handle,0x0112,0xF060,0),"post title bar close to this window only");
            for(int n=0;n<200 && (Visible || changing || closePending);n++)await Task.Delay(50);
            Check(!Visible && tray.Visible && Web.CoreWebView2.IsSuspended,"hide retains renderer and tray");
        }
        async Task CancelExit(bool direct)
        {
            bool asked=false;
            exitDecision=()=>{asked=true;return DialogResult.Cancel;};
            if(direct)Check(PostMessage(Handle,0x0010,0,0),"post WM_CLOSE only to synthetic window");
            else menu.Items[menu.Items.Count-1].PerformClick();
            for(int n=0;n<200 && (!asked || changing);n++)await Task.Delay(50);
            Check(asked && Visible && !exiting && Web.Enabled && edits.Dirty,
                direct?"WM_CLOSE prompts and cancellation preserves input":"tray exit restores editor before prompt");
            exitDecision=null;
        }

        await Wait("!!el('[data-ready] [data-background]')","ready");
        await js("""
            const ed=k=>el('[data-life='+k+']'), putEd=(k,v)=>typeWorld('[data-life='+k+']',v),
              putClock=(k,v)=>typeWorld('[data-clock='+k+']',v),
              draftHas=t=>!!window.editState?.copy && JSON.stringify(window.editState.copy.fields).includes(t),
              copiesWith=t=>many('[data-edit-copy] textarea').filter(e=>e.value.includes(t)).length
            """);
        if(pass==0)
        {
            await js("listWorlds()");
            await Tap("[data-examples]");
            await Tap("[data-example=confirm]");
            await Tap("[data-example=world]");
            await Tap("[data-clock-branch]");
            await Wait("!!el('[data-clock=story]:enabled')","clock editor");
            await js("putClock('story','2040-04-02T06:00');putClock('mode','frozen');putClock('offline','freeze');putClock('label','EXIT_CLOCK')");
            await Updated("EXIT_CLOCK");
            await Tap("[data-clock=close]");
            await Tap("[data-clock=keep]");
            await CancelExit(true);
            await Wait("el('[data-clock=label]').value==='EXIT_CLOCK' && draftHas('2040-04-02')","clock kept after WM_CLOSE");
            await Tap("[data-clock=select]");
            await Tap("[data-clock=confirm]");
            await Wait("!!el('[data-clock=life]:enabled') && !!el('[data-clock=now]')","clock saved");
            await Clean();
        }
        else
        {
            await Tap("[data-background]");
            await Wait("el('[data-clock=label]')?.value==='EXIT_CLOCK' && el('[data-clock=offline]').value==='freeze'",
                "cold saved clock retained");
        }
        await Tap("[data-clock=life]");
        await Wait("ed('viewer')?.value==='me' && !ed('viewer').disabled && !el('[data-edit-copy]')","no private copies for participant");
        await js("putEd('viewer','author')");
        await Actor("白夜");
        await Tab("schedule");
        await Wait("!!ed('focus') && !ed('focus').value","other actor focus unchanged");
        if(pass==0)
        {
            await js("putEd('task','EXIT_SLOT')");
            await Updated("EXIT_SLOT");
            await Tab("events");
            await Click("keep");
            await Wait("ed('task')?.value==='EXIT_SLOT'","cancel navigation retains unsaved slot");
            await Abandon("events");
            await js("putEd('event-text','EXIT_EVENT')");
            await Updated("EXIT_EVENT");
            await Abandon("activity");
            await js("putEd('plan-time','2040-04-03T07:00');putEd('event-text','EXIT_PLAN')");
            await Updated("EXIT_PLAN");
            await Abandon("settings");
            await js("putEd('limit','892');putEd('pace','instant')");
            await Updated("892");
            await Abandon("schedule");
            await Tab("settings");
            await js("""
                const director=el('[data-life-model="世界导演"]')
                director.selectedIndex=1;director.dispatchEvent(new Event('change'))
                """);
            await Updated("世界导演");
            await Abandon("schedule");
            await js("putEd('goal','EXIT_SAVED')");
            await Updated("EXIT_SAVED");
            await Click("save-profile");
            await Wait("ed('status')?.innerText.includes('已保存') && ed('goal')?.value==='EXIT_SAVED'","official save confirmed");
            await Clean();
        }
        else
        {
            await Wait("ed('goal')?.value==='EXIT_SAVED'","positive control saved goal");
            await Task.Delay(300);
            Check(await js("!el('[data-edit-copy]')")=="true","no copy for unrelated actor");
        }

        await Actor("沈清霜");
        await Wait("ed('focus')?.value===''", "official field unchanged, no auto-fill");
        if(pass==0)
        {
            await js("putEd('focus','EXIT_OLD');putEd('focus','EXIT_KEEP')");
            await Updated("EXIT_KEEP");
            await Click("close");
            await Click("keep");
            await js("window.saveWorkspace()");
            await Wait("window.saveResult==='draft' && ed('focus')?.value==='EXIT_KEEP'","workspace success cannot mask unsaved focus");
            await capture("exit-before");
            await Hide();
            await CancelExit(false);
            await Wait("ed('focus')?.value==='EXIT_KEEP'","tray reopening on same object");
            bool failed=false;
            using(File.Open(Files().Single(),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                await js("putEd('focus','EXIT_FAILED')");
                exitDecision=()=>DialogResult.Yes;
                exitFailure=()=>failed=true;
                await LeaveWindow(true);
                exitDecision=null;
                exitFailure=null;
                Check(failed && Visible && !exiting && edits.Dirty,"locked copy prevents unconfirmed exit");
                await Wait("ed('focus')?.value==='EXIT_FAILED'","write fault keeps unsaved marker");
            }
            await js("putEd('focus','EXIT_FINAL')");
            await Wait("draftHas('EXIT_FINAL')","last value queued");
            NoCalls();
            var watch=Stopwatch.StartNew();
            OnFormClosing(new FormClosingEventArgs(CloseReason.WindowsShutDown,false));
            Check(exiting && Files().Length==1 && watch.Elapsed<TimeSpan.FromSeconds(5),
                $"simulated system end bounded {watch.ElapsedMilliseconds} ms");
            Stop();
            return;
        }

        await Wait("copiesWith('EXIT_FINAL')===1 && copiesWith('EXIT_OLD')===0 && copiesWith('EXIT_FAILED')===0",
            "only last unsubmitted value recovered after system close");
        await js("el('[data-edit-copy]').open=true");
        await capture("exit-recovered-"+pass);
        NoCalls();
        if(pass==1)
        {
            await js("putEd('focus','EXIT_TRAY')");
            await Updated("EXIT_TRAY");
            await Hide();
            exitDecision=()=>DialogResult.Yes;
            menu.Items[menu.Items.Count-1].PerformClick();
        }
        else
        {
            await Wait("copiesWith('EXIT_TRAY')===1 && many('[data-edit-copy]').length===2","second cold start retains two independent originals");
            for(int left=1;left>=0;left--)
            {
                await js("el('[data-edit-copy]').open=true");
                await Tap("[data-discard-edit]");
                await Tap("[data-discard-edit]");
                await Wait($"many('[data-edit-copy]').length==={left}","explicitly remove one copy");
            }
            await Clean();
            await js("putEd('focus','EXIT_DISCARD')");
            await Updated("EXIT_DISCARD");
            exitDecision=()=>DialogResult.No;
            Check(PostMessage(Handle,0x0112,QuitMenuId,0),"request full exit from real system menu");
        }
        // 退出应由窗体消息循环完成，等待超时由独立宿主判错，不能回退到另一条退出路径。
        await Task.Delay(TimeSpan.FromSeconds(15));
        throw new TimeoutException("expected normal exit");
    }
}
#endif
