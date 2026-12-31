#if !PORTABLE
using System.Diagnostics;
using System.Globalization;
using DreamFlow.Core;

namespace DreamFlow;

sealed partial class Shell
{
    // 仅运行在 GroupSmoke 的专用子进程和临时资料库中，不向 Windows 广播电源消息。
    internal async Task VerifyClock(bool restart, Func<string, Task<string>> js, Func<string, Task> capture)
    {
        if (!smoke) throw new InvalidOperationException();
        var original = Web;
        var host = Environment.ProcessId;
        var clock = server.Clock;
        string marker = Path.Combine(profile.Root, "Temp", "clock-at-exit.txt");
        void Check(bool condition, string stage)
        {
            if (!condition) throw new InvalidOperationException(stage);
            Console.WriteLine("PASS clock " + stage);
        }
        ClockChoice Active()
        {
            var state = clock.Read();
            return state.Choices.Single(c => c.Id == state.ActiveId);
        }
        async Task Tap(string selector, string stage)
        {
            await Expect($"!!el('{selector}:enabled')", stage);
            await js($"tap('{selector}')");
        }
        void Power(int eventId)
        {
            var message = System.Windows.Forms.Message.Create(Handle, 0x218, eventId, 0);
            WndProc(ref message);
        }
        void Sample(string stage)
        {
            var core = Web.CoreWebView2;
            Console.WriteLine($"clock {stage} host={host} visible={Visible} suspended={core.IsSuspended} story={Active().Story}");
            var tree = core.Environment.GetProcessInfos().Select(p => (id:p.ProcessId, role:p.Kind.ToString()))
                .Prepend((id:host, role:"host"));
            foreach (var (id, role) in tree)
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    Console.WriteLine($"sample {stage} role={role} pid={id} working={process.WorkingSet64} private={process.PrivateMemorySize64} cpuMs={(long)process.TotalProcessorTime.TotalMilliseconds}");
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                {
                    Console.WriteLine($"sample {stage} role={role} pid={id} exited");
                }
            }
        }
        void Audit()
        {
            using var db = new Store(profile.Database);
            Check(server.ClockTransportAttempts == 0 && !db.ModelCalls.Any() && !db.Charges(false).Any() &&
                !db.Charges(true).Any() && !db.GroupPosts.Any() && !db.ChatMessages.Any(),
                "transport attempts=0, both ledgers and messages empty");
        }
        await Expect("!!el('[data-ready] [data-background]')", "clock workspace connected");
        await js("""
            const ck=n=>el('[data-clock='+n+']'), put=(n,v)=>typeWorld('[data-clock='+n+']',v),
              targetIs=n=>el('[data-background]').title.includes(n),
              pressEsc=ime=>window.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',isComposing:ime,cancelable:true}))
            """);
        if (restart)
        {
            var saved = File.ReadAllText(marker);
            var resumed = Active();
            Check(resumed.Paused && resumed.Story == saved && resumed.Label == "渡口清晨",
                "cold start retains exact paused time " + saved);
            await Expect("targetIs('九州仙途') && targetIs('默认生活') && targetIs('暂停')", "cold header");
            await js("tap('[data-background]')");
            await Expect("!!ck('resume') && !!ck('now')", "cold controls");
            await capture("clock-cold");
            await Tap("[data-clock=resume]", "resume after cold start");
            await Expect("!!ck('pause') && !targetIs('暂停')", "clock resumed once");
            Check(!Active().Paused && Active().Id == resumed.Id, "same active branch after restart");
            Sample("restart");
            Audit();
            return;
        }

        await js("listWorlds();el('[data-background]').focus();tap('[data-background]')");
        await Expect("el('dialog:modal')?.innerText.includes('未选择后台生活分支')", "no automatic target");
        await capture("clock-empty");
        await js("pressEsc(true)");
        await Expect("!!el('dialog:modal')", "composing Escape keeps clock panel");
        await js("pressEsc(false)");
        await Expect("!el('dialog:modal') && document.activeElement===el('[data-background]')", "Escape restores trigger");
        await Tap("[data-examples]", "open example");
        await Tap("[data-example=confirm]", "import example");
        await Tap("[data-example=world]", "world detail");
        await Tap("[data-clock-branch]", "first life clock from detail");
        await Expect("!!ck('story') && !!ck('label') && ck('offline')?.value==='advance'", "default offline advance");
        var a = clock.Read().Choices.Single().Id;
        Check(clock.Read().ActiveId == null, "import and browse do not select");
        await js("put('story','2031-08-16T06:00');put('label','渡口清晨');put('mode','real')");
        await Tap("[data-clock=select]", "choose first target");
        await Tap("[data-clock=confirm]", "confirm first target");
        await Expect("targetIs('九州仙途') && targetIs('默认生活') && !!ck('pause') && !!ck('now')", "header matches panel");
        Check(Active() is {Label:"渡口清晨",Mode:"real",Offline:"advance"} && Active().Story!.StartsWith("2031-08-16T06:00:"),
            "custom story calendar");
        await capture("clock-active");
        await js("ck('close').click();listWorlds()");
        await Tap("[data-new-world]", "second world");
        await Expect("!!el('[data-world-name]')", "new world form");
        await js("worldName('潮汐港');saveWorld()");
        await Expect("el('.world-hero h2')?.innerText==='潮汐港' && targetIs('九州仙途')", "browsing another world");
        foreach (var (purpose, name) in new[] { ("creation","手稿"), ("life","灯下") })
        {
            await Tap("[data-new-branch]", "add " + purpose);
            await Expect("!!el('[data-purpose]')", "branch purpose");
            await js($"typeWorld('[data-purpose]','{purpose}');worldName('{name}');saveWorld()");
            await Expect($"el('.branch-item.browsing')?.innerText.includes('{name}')", "browse " + purpose);
        }
        await Expect("many('[data-clock-branch]').length===1 && targetIs('九州仙途')", "creation has no clock action");
        await capture("clock-browse");
        await Tap("[data-clock-branch]", "second life branch");
        var b = clock.Read().Choices.Single(c => c.World == "潮汐港").Id;
        await Expect($"ck('target')?.value==='{b}' && !!ck('story')", "actual branch id");
        await js("put('story','2040-03-01T18:00');put('mode','frozen');put('offline','freeze')");
        await Tap("[data-clock=select]", "preview switch");
        await Expect("['默认生活','九州仙途','潮汐港','灯下'].every(n=>el('dialog:modal')?.innerText.includes(n))",
            "old and new world and branch shown");
        WindowState = FormWindowState.Normal;
        Size = new(720,480);
        await Expect("""
            innerWidth<=720 && ['header','dialog:modal'].every(s=>el(s).scrollWidth<=el(s).clientWidth+1) &&
            ck('confirm')?.getBoundingClientRect().bottom<=innerHeight && ck('cancel')?.getBoundingClientRect().top>=0
            """, "narrow clock confirmation reachable");
        await capture("clock-narrow");
        await Tap("[data-clock=cancel]", "cancel switch");
        Check(Active().Id == a, "cancel keeps first target");
        Size = new(1366,768);
        await Tap("[data-clock=select]", "review switch again");
        await Tap("[data-clock=confirm]", "switch to frozen branch");
        await Expect("targetIs('灯下') && targetIs('潮汐港') && !!ck('now')", "frozen target visible");
        var held = clock.Read().Choices.Single(c => c.Id == a).Story;
        await Task.Delay(1150);
        Check(Active() is {Mode:"frozen",Offline:"freeze",Story:"2040-03-01T18:00:00"} &&
            clock.Read().Choices.Single(c => c.Id == a).Story == held, "both clocks held");
        await js($"put('target','{a}')");
        await Tap("[data-clock=select]", "return to original");
        await Tap("[data-clock=confirm]", "confirm return");
        await Expect("targetIs('九州仙途') && !!ck('pause') && !ck('pause').disabled", "returned target");
        await js("ck('close').click()");
        await js("""
            const getClock=window.fetch
            window.fetch=(p,o)=>p==='/api/clock' ? Promise.reject(new TypeError('mock')) : getClock(p,o)
            tap('[data-background]')
            """);
        await Expect("!!ck('retry')", "synthetic disconnected clock fetch offers retry");
        await capture("clock-retry");
        await js("window.fetch=getClock;ck('retry').click()");
        await Expect("!!ck('pause') && !ck('pause').disabled && targetIs('九州仙途')", "read-only retry restores actual state");
        await js("ck('close').click()");
        Sample("before");
        await ClockTrayCycles(a, Sample, Check);
        Power(4);
        var asleep = clock.Read();
        Power(4);
        Check(asleep.Sleeping && asleep.Revision == clock.Read().Revision, "synthetic duplicate suspend");
        await Task.Delay(1150);
        Power(18);
        var awake = clock.Read();
        Power(7);
        Check(!awake.Sleeping && awake.Revision == clock.Read().Revision && Active().Id == a, "synthetic duplicate wake");
        await js("tap('[data-background]')");
        await Tap("[data-clock=pause]", "pause from panel");
        await Expect("targetIs('暂停') && !!ck('resume')", "paused before full exit");
        Check(Active().Paused && Active().Id == a, "server matches paused panel");
        File.WriteAllText(marker, Active().Story!);
        await capture("clock-paused");
        Check(original == Web && Environment.ProcessId == host, "same host and WebView");
        Sample("exit");
        Audit();
    }

    async Task ClockTrayCycles(Guid active, Action<string> sample, Action<bool,string> check)
    {
        var core = Web.CoreWebView2;
        DateTime Story() => DateTime.ParseExact(server.Clock.Read().Choices.Single(c=>c.Id==active).Story!,
            "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        void Toggle(string action)
        {
            menu.Show(Screen.FromControl(this).WorkingArea.Location);
            try
            {
                check(clockAction.Enabled && trayCommand?.BranchId == active && trayCommand.Action == action,
                    "tray menu " + action);
                clockAction.PerformClick();
            }
            finally { menu.Close(); }
        }
        for (int i=0; i<4; i++)
        {
            Close();
            for (int n=0; n<200 && (Visible || changing || closePending); n++) await Task.Delay(50);
            check(!Visible && tray.Visible && core.IsSuspended, "window hidden and renderer suspended");
            sample("tray-" + i);
            if (i == 0)
            {
                var elapsed = Stopwatch.StartNew();
                var initial = Story();
                var start = elapsed.Elapsed;
                await Task.Delay(2100);
                var end = elapsed.Elapsed;
                var delta = (Story() - initial).TotalSeconds;
                var min = (end - start).TotalSeconds;
                var max = elapsed.Elapsed.TotalSeconds;
                check(delta >= min-1 && delta <= max+1 && delta > 0 && core.IsSuspended,
                    $"tray elapsed={min:F3}..{max:F3}s story={delta}s resolution=1s");
                Toggle("pause");
                var paused = Story();
                await Task.Delay(1250);
                check(Story() == paused && server.Clock.Read().Choices.Single(c=>c.Id==active).Paused,
                    "tray pause holds while WebView suspended");
            }
            if (i == 1) Toggle("resume");
            check(await InstanceActivation.Request(profile) == ActivationResult.Opened &&
                Visible && !core.IsSuspended && Web.CoreWebView2 == core, "only original host serves wake");
            await Expect(i==0 ? "targetIs('暂停')" : "targetIs('默认生活') && !targetIs('暂停')",
                "reopened header matches tray");
            sample("reopen-" + i);
        }
    }
}
#endif
