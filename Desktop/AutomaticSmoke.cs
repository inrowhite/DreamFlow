#if !PORTABLE
using System.Diagnostics;
using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

sealed partial class Shell
{
    // 所有设置和授权只由页面或真实菜单发出。挂起渲染器后只观察已提交的队列和账本。
    internal async Task VerifyAutomatic(bool restart,Func<string,Task<string>> js,Func<string,Task> capture)
    {
        if(!smoke || server.TrialTest!=null)throw new InvalidOperationException();
        string step="initialization";
        void Check(bool ok,string name)
        {
            step=name;
            if(!ok)throw new InvalidOperationException(name);
            Console.WriteLine("PASS automatic "+name);
        }
        Task Wait(string script,string name)
        {
            step=name;
            return Expect(script,"automatic "+name);
        }
        async Task Tap(string selector)
        {
            await Wait($"!!el('{selector}:enabled')",selector);
            await js($"tap('{selector}')");
        }
        Task Tab(string name)=>Tap($"[data-life-tab={name}]");
        Task Button(string name)=>Tap($"[data-auto={name}]");
        Task State(string value)=>Wait($"autoState()==='{value}' && !!el('[data-ready]')","state "+value);
        async Task Budget(int prior,int limit)
        {
            await js("tap('nav button:last-child')");
            await Tap("[data-billing]");
            await Wait($"el('[data-background-limit]:enabled')?.value==='{prior}'","previous simulation limit "+prior);
            await js($"typeWorld('[data-background-limit]','{limit}')");
            await Tap("[data-budget-save]");
            await Wait($"document.body.innerText.includes('已保存模拟预算') && el('[data-background-limit]').value==='{limit}'",
                "explicit local budget "+limit);
        }
        async Task Author()
        {
            await Tap("[data-clock=life]");
            await Wait("!!el('[data-life=viewer]:enabled') && lfAuto('viewer').value==='me' && !el('[data-life-tab=automatic]')",
                "regular participant has no automatic controls");
            await js("putAuto('viewer','author')");
            await Wait("!!el('[data-life-tab=automatic]:enabled') && !!el('[data-life=actor]:enabled')","explicit author controls");
        }
        async Task<Guid> Start(Guid room)
        {
            await Wait($"!!el('[data-auto=room][value=\"{room}\"]:enabled') && !!autoField('interval') && !!autoField('confirm')",
                "actual example room offered");
            await Wait("!autoField('confirm').checked && autoField('start').disabled","no prior consent");
            await js($$"""
                if(!el('[data-auto=room][value="{{room}}"]').checked)tap('[data-auto=room][value="{{room}}"]')
                typeWorld('[data-auto=interval]','30')
                """);
            await Wait("autoField('interval')?.value==='30' && autoField('start').disabled","scope alone cannot enable");
            await Button("confirm");
            await Button("start");
            await State("running");
            var status=server.AutomationStatus();
            var c=status.Control;
            Check(status.Automatic && c.State=="running" && c.Generation.HasValue && c.Rooms.SequenceEqual([room]) &&
                c.IntervalSeconds==30 && status.Usage.Simulation is {Limit:4},
                $"local start branch={status.BranchId} generation={c.Generation} interval={c.IntervalSeconds}");
            return c.Generation!.Value;
        }
        async Task HideToTray()
        {
            Close();
            for(int i=0;i<200 && (Visible || changing || closePending);i++)await Task.Delay(50);
            Check(!Visible && tray.Visible && Web.CoreWebView2.IsSuspended,
                $"tray pid={Environment.ProcessId} at={DateTimeOffset.Now:O} renderer suspended");
        }
        async Task Reopen()
        {
            Check(await InstanceActivation.Request(profile)==ActivationResult.Opened && Visible && !Web.CoreWebView2.IsSuspended,
                $"reopen pid={Environment.ProcessId} at={DateTimeOffset.Now:O}");
        }
        void Tray(string expected,bool revoke)
        {
            menu.Show(Screen.FromControl(this).WorkingArea.Location);
            try
            {
                var item=revoke?automationRevoke:automationAction;
                Check(item.Enabled && item.Available && trayAutomation?.Control.State==expected &&
                    automationStatus.Text?.Contains(AutomaticLabel(expected))==true && clockAction.Enabled,
                    "separate clock and automatic controls "+expected);
                item.PerformClick();
            }
            finally{menu.Close();}
            Check(!Visible && Web.CoreWebView2.IsSuspended,"tray control requires no browser wake");
        }
        async Task DropSignal()
        {
            bool dropped=false;
            var core=Web.CoreWebView2;
            void Lose(object? sender,CoreWebView2WebResourceRequestedEventArgs e)
            {
                if(dropped || e.Request.Method!="GET" || new Uri(e.Request.Uri).AbsolutePath!="/changes")return;
                dropped=true;
                e.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
            }
            await js("autoSignals.length=0");
            core.WebResourceRequested+=Lose;
            try
            {
                await server.NotifyChat();
                await Wait("autoSignals.includes('reconnecting') && autoSignals.at(-1)==='connected'","SignalR reconnect");
                Check(dropped,"one local poll interrupted");
            }
            finally{core.WebResourceRequested-=Lose;}
        }
        Guid Audit(int expected)
        {
            using var db=new Store(profile.Database);
            var records=db.Set<LifeDelivery>().ToArray();
            Check(server.ClockTransportAttempts==0 && !db.Charges(true).Any() && !db.Providers.Any() &&
                !db.ChatMessages.Any() && db.ModelCalls.Count()==expected && db.Charges(false).Count()==expected &&
                db.GroupPosts.Count()==expected && records.Length==expected,
                $"mock calls={expected} group deliveries={expected} online=0");
            if(expected==0)return Guid.Empty;
            var delivery=records.Single();
            var task=db.ModelCalls.Single();
            var charge=db.Charges(false).Single();
            var post=db.GroupPosts.Single();
            var job=db.Set<LifeJob>().Single(j=>j.Id==delivery.OperationId);
            Check(job.Background && job.State=="done" && delivery.Group && !delivery.Online &&
                task.OperationId==job.Id && task.Sent!=null && task.Id==delivery.TaskId && task.SimulationChargeId==charge.Id &&
                task.OnlineChargeId==null && task.Stage=="finished" && task.ResultState=="applied" &&
                delivery.Id==post.Id && delivery.Sequence==post.Sequence && post.SenderId==delivery.ActorId &&
                db.GroupVersions.Count()==1 && db.Set<LifeTopic>().Count()==1 &&
                charge.State=="settled" && charge.Details.Quote.Request.Background && charge.Tokens!=null && charge.Amount!=null,
                $"posted id={post.Id} operation={job.Id} clock={job.ClockRevision} tokens={charge.Tokens?.Input}+{charge.Tokens?.Output} settled={charge.Amount}");
            return delivery.Id;
        }
        async Task WaitOpportunity(Guid room,int count,int delivered)
        {
            step="unattended opportunity "+count;
            var time=Stopwatch.StartNew();
            while(time.Elapsed<TimeSpan.FromSeconds(48))
            {
                if(Visible || !Web.CoreWebView2.IsSuspended)throw new InvalidOperationException("renderer resumed during unattended observation");
                using(var db=new Store(profile.Database))
                {
                    var rows=(from batch in db.Set<LifeBatch>() join job in db.Set<LifeJob>() on batch.Id equals job.Id
                              where job.Kind=="opportunity" && job.Background && job.RoomId==room
                              orderby batch.Started select batch).ToArray();
                    if(rows.Length>=count)
                    {
                        var last=rows.Last();
                        Check(rows.Length==count && last.Deliveries==delivered &&
                            (delivered!=0 || last.Outcome.Contains("没有发言") || last.Outcome.Contains("沉默") || last.Outcome=="静默"),
                            $"hidden opportunity={count} deliveries={last.Deliveries} durationMs={time.ElapsedMilliseconds} at={DateTimeOffset.Now:O}");
                        return;
                    }
                }
                await Task.Delay(350);
            }
            throw new TimeoutException("missing automatic batch "+count+" state="+server.AutomationStatus().Control.State);
        }
        async Task ReadMessage(Guid id)
        {
            await Tab("social");
            await Tap("[data-life-room]");
            await Wait($"title()==='听雨阁' && posts()===1 && many('[data-life-message]').length===1 && "+
                $"el('[data-life-message]').dataset.lifeMessage==='{id}'","exactly one persisted message in group");
        }

        try{await Run();}
        catch
        {
            Console.Error.WriteLine($"FAIL automatic stage={step} restart={restart}");
            throw;
        }

        async Task Run()
        {
            await Wait("!!el('[data-ready] [data-background]')","ready");
            await js("""
                const autoField=n=>el('[data-auto='+n+']'), autoState=()=>autoField('status')?.dataset.state,
                    lfAuto=n=>el('[data-life='+n+']'), putAuto=(k,v)=>typeWorld('[data-life='+k+']',v),
                    autoSignals=[], autoActions=[], autoFetch=window.fetch
                new MutationObserver(()=>autoSignals.push(el('.shell').dataset.connection))
                    .observe(el('.shell'),{attributes:true,attributeFilter:['data-connection']})
                window.fetch=(p,o)=>{
                  if(p==='/api/life/automatic')autoActions.push(JSON.parse(o.body).action)
                  return autoFetch(p,o)
                }
                """);
            var file=Path.Combine(profile.Root,"Temp","automatic-id.txt");
            if(restart)
            {
                var id=Guid.Parse(File.ReadAllText(file));
                await Tap("[data-background]");
                await Wait("el('[data-clock=summary]')?.innerText.includes('自动互动已关闭')","cold start clock active without authorization");
                await Author();
                await Tab("automatic");
                await State("off");
                Check(server.AutomationStatus() is {Automatic:false,Control.Generation:null} &&
                    await js("autoActions.length===0")=="true" && Audit(1)==id,"cold start no grant, no replay");
                await ReadMessage(id);
                await capture("automatic-cold");
                return;
            }

            await Budget(0,4);
            await js("listWorlds()");
            await Tap("[data-examples]");
            await Tap("[data-example=confirm]");
            await Tap("[data-example=world]");
            await Tap("[data-clock-branch]");
            await Wait("!!el('[data-clock=story]:enabled')","example clock");
            await js("typeWorld('[data-clock=story]','2031-08-18T06:00');typeWorld('[data-clock=mode]','real')");
            await Tap("[data-clock=select]");
            await Tap("[data-clock=confirm]");
            await Author();
            await js("putAuto('actor',[...lfAuto('actor').options].find(o=>o.text.includes('沈清霜')).value)");
            await Tab("schedule");
            await Wait("!!el('[data-life=focus]:enabled') && lfAuto('actor').selectedOptions[0].text.includes('沈清霜')","active synthetic actor");
            await js("putAuto('focus','灯桥巡查');putAuto('preference','group')");
            await Tap("[data-life=save-profile]");
            await Wait("lfAuto('status').innerText.includes('已保存') && lfAuto('focus')?.value==='灯桥巡查' && "+
                "!!el('[data-life=retry]:enabled') && !!el('[data-life=task]:enabled') && !lfAuto('task').value && "+
                "lfAuto('preference').value==='group' && !window.editState?.copy","approved motivation reloaded, empty slot and clean editor");
            await Tab("automatic");
            await State("off");
            Audit(0);
            Guid room;
            using(var db=new Store(profile.Database))room=db.GroupRooms.Single().Id;
            var generation=await Start(room);
            await capture("automatic-start");
            await HideToTray();
            await WaitOpportunity(room,1,1);
            var message=Audit(1);
            File.WriteAllText(file,message.ToString());
            Tray("running",false);
            var clock=server.Clock.Read();
            Check(server.AutomationStatus() is {Automatic:false,Control.State:"paused"} &&
                !clock.Choices.Single(c=>c.Id==clock.ActiveId).Paused,"pause interaction only, clock continues");
            await Reopen();
            await State("paused");
            await Wait("autoField('usage')?.innerText.includes('1 / 4 次') && autoField('usage').innerText.includes('已送达 1 条')",
                "restored panel reconciles actual requests and deliveries");
            await Wait("autoField('resume')?.disabled && !autoField('confirm')?.checked","resume needs fresh consent");
            await capture("automatic-paused");
            await Button("confirm");
            await Button("resume");
            await State("running");
            var next=server.AutomationStatus().Control.Generation;
            Check(next.HasValue && next!=generation,"resume uses new generation "+next);
            await DropSignal();
            await State("running");
            Check(server.AutomationStatus().Control.Generation==next &&
                await js("autoActions.join(',')==='start,resume'")=="true","reconnect reuses active state without resubmission");
            await HideToTray();
            await WaitOpportunity(room,2,0);
            Check(Audit(1)==message,"silent opportunity keeps exact delivery and ledger");
            Tray("running",true);
            Check(server.AutomationStatus() is {Automatic:false,Control.State:"off"},"revoked in tray");
            await Reopen();
            await State("off");
            await ReadMessage(message);
            await capture("automatic-delivered");
            await Budget(4,1);
            await Tap("[data-background]");
            await Author();
            await Tab("automatic");
            await State("off");
            await Wait("autoField('start')?.disabled && autoField('usage')?.innerText.includes('已达上限')",
                "exhausted real-day simulation limit forbids new grant");
            Check(!server.AutomationStatus().Control.CanStart && Audit(1)==message,"limit cannot add another request");
            await capture("automatic-limit");
            await Tap("[data-life=close]");
            await js("listWorlds()");
            await Budget(1,4);
            await Tap("[data-background]");
            await Author();
            await Tab("automatic");
            await State("off");
            await Start(room);
            PowerClock(true);
            PowerClock(false);
            await State("invalid");
            Check(!server.AutomationStatus().Automatic,"synthetic power cycle cannot renew authorization");
            await capture("automatic-invalid");
            await Start(room);
            await Button("pause");
            await State("paused");
            await Button("revoke");
            await State("off");
            await Start(room);
            Check(Audit(1)==message,"exit during active interval with no replay");
        }
    }
}
#endif
