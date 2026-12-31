#if !PORTABLE
using DreamFlow.Core;

namespace DreamFlow;

sealed partial class Shell
{
    // 专用合成资料库。仅通过 WebView2 页面操作，持久化结果与模拟传输独立计数。
    internal async Task VerifyLife(bool restart, Func<string,Task<string>> js, Func<string,Task> capture)
    {
        if (!smoke || server.TrialTest==null) throw new InvalidOperationException();
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            Console.WriteLine("PASS life "+label);
        }
        async Task Tap(string selector,string label)
        {
            await Expect($"!!el('{selector}:enabled')","life "+label);
            await js($"tap('{selector}')");
        }
        Task Click(string key)=>Tap($"[data-life={key}]",key);
        Task Page(string tab)=>Tap($"[data-life-tab={tab}]","page "+tab);
        async Task Author()
        {
            await Expect("lf('viewer')?.value==='me' && !lf('actor') && !!el('[data-life-tab=now]:enabled')",
                "life opens as participant without management");
            await js("fillLife('viewer','author')");
            await Expect("!!el('[data-life=actor]:enabled') && lf('actor').options.length===3","life author sees three actors");
            await js("fillLife('actor',[...lf('actor').options].find(o=>o.text.includes('沈清霜')).value)");
            await Expect("lf('actor')?.selectedOptions[0].text.includes('沈清霜')","life selects exact actor");
        }
        void Audit(int saved,int inProcess,int posts)
        {
            using var db=new Store(profile.Database);
            Check(server.TrialTest.Calls==inProcess && server.ClockTransportAttempts==inProcess &&
                db.ModelCalls.Count()==saved && db.Charges(false).Count()==saved &&
                db.Charges(false).All(c=>c.State=="settled" && c.Amount!=null) &&
                !db.Charges(true).Any() && db.GroupPosts.Count()==posts && !db.ChatMessages.Any(),
                $"simulated calls this process={inProcess}, saved={saved}, online=0, posts={posts}");
        }
        async Task Simulate(string key)
        {
            await Expect("lf('method')?.selectedOptions[0].text==='本地模拟'","life local by default");
            await Click(key);
            await Expect("!!lf('approve') && lifeHas('本地模拟') && lifeHas('本机内存') && lf('confirm')?.disabled",
                "life exact simulation preview and explicit approval");
            await capture("life-"+key);
            await Click("approve");
            await js("if(lf('cost'))lf('cost').click()");
            await Click("confirm");
        }
        async Task JumpToAppointment()
        {
            await Click("clock");
            await Tap("[data-clock=reset]","explicit author time setting");
            await Expect("!!el('[data-clock=story]:enabled')","life time editable");
            await js("setClock('story','2031-08-18T18:00')");
            await Tap("[data-clock=save]","save later story time");
            await Expect("el('[data-clock=now]')?.innerText.includes('18:00:00') && !el('[data-clock=reset]').checked",
                "life later frozen story time");
            await Tap("[data-clock=life]","reopen from current clock");
        }
        await Expect("!!el('[data-ready] [data-background]')","life workspace connected");
        await js("""
            const lf=n=>el('[data-life='+n+']'), fillLife=(n,v)=>typeWorld('[data-life='+n+']',v),
              setClock=(n,v)=>typeWorld('[data-clock='+n+']',v), lifeHas=t=>lf('dialog')?.innerText.includes(t),
              lifeReady=()=>!!el('[data-life=retry]:enabled') && !lf('error'),
              lifeSlots=()=>many('[data-life-slot]').length, lifeItems=()=>many('[data-life-item]'),
              lifeAction=k=>el('[data-life-action='+k+']')
            """);
        if(restart)
        {
            var cold=server.Clock.Read();
            Check(cold.Choices.Single(c=>c.Id==cold.ActiveId) is {Mode:"frozen",Story:"2031-08-18T18:00:00"},
                "cold clock still frozen");
            await Tap("[data-background]","cold header");
            await Tap("[data-clock=life]","cold clock to life");
            await Expect("lifeReady() && lifeHas('观潮约定') && !lifeHas('河岸拾贝') && !lf('actor')",
                "life cold participant sees own activity only");
            await Author();
            await Page("schedule");
            await Expect("lifeSlots()===4 && lf('focus')?.value==='看潮水' && lf('goal')?.value==='修好石桥'",
                "life cold adopted template and personal state");
            await Page("events");
            await Expect("lifeItems().length===3 && lifeHas('河岸拾贝') && lifeHas('搬到渡口') && !lifeAction('approve')",
                "life cold one copy of daily, approved and activity");
            await capture("life-cold");
            await Page("activity");
            await js("""
                fillLife('plan-time','2031-08-18T21:00');fillLife('event-place','松林');fillLife('event-text','夜观星河')
                many('[data-life-person]').find(x=>x.parentElement.innerText.trim()==='我').click()
                """);
            await Click("plan");
            await Expect("lifeReady() && lifeHas('夜观星河') && lifeItems().length===2","life second appointment");
            await Click("clock");
            await Tap("[data-clock=reset]","later evening");
            await js("setClock('story','2031-08-18T21:00')");
            await Tap("[data-clock=save]","activate evening interval");
            await Expect("el('[data-clock=now]')?.innerText.includes('21:00:00')","due evening");
            await Tap("[data-clock=life]","activity as self");
            await Page("activity");
            await Tap("[data-life-action=enter]","enter local activity");
            await Click("apply");
            await Tap("[data-life-action=act]","record an action");
            await js("fillLife('action-text','私人标记只留在本次活动');fillLife('outcome','observe')");
            await Expect("lf('apply')?.disabled && !!lf('public-outcome')","shared outcome needs separate choice");
            await Click("public-outcome");
            await Click("apply");
            await Expect("lifeReady() && lifeHas('私人标记') && lifeHas('一起观察了周围的景物')","actual shared action");
            await Tap("[data-life-action=finish]","finish local activity");
            await Click("apply");
            await Expect("lifeReady() && !lifeAction('finish') && lifeHas('一起观察了周围的景物')","activity outcome retained");
            await capture("life-activity");
            await js("fillLife('viewer','observer')");
            await Expect("lifeReady() && lf('viewer')?.value==='observer' && !el('[data-life-tab=activity]') && !lifeHas('私人标记') && !lifeHas('夜观星河') && !lf('actor')",
                "observer has no controls, participation or personal action");
            await capture("life-read-only");
            Audit(2,0,1);
            return;
        }
        await js("listWorlds()");
        await Tap("[data-examples]","example entry");
        await Tap("[data-example=confirm]","import");
        await Tap("[data-example=world]","detail");
        Check(server.Clock.Read().ActiveId==null,"import does not activate");
        await Tap("[data-life-branch]","inactive branch");
        await Expect("!!lf('error') && !lf('actor')","life inactive guidance");
        await Click("clock");
        await Expect("!!el('[data-clock=story]:enabled')","life choose actual branch");
        await js("setClock('story','2031-08-18T06:00');setClock('mode','frozen')");
        await Tap("[data-clock=select]","freeze");
        await Tap("[data-clock=confirm]","activate explicitly");
        await Tap("[data-clock=life]","clock to life");
        var initial=server.Clock.Read();
        Check(initial.Choices.Single(c=>c.Id==initial.ActiveId) is {Mode:"frozen",Story:"2031-08-18T06:00:00"},
            "frozen morning");
        await Expect("lifeReady() && lifeHas('当前没有可见记录')","life empty participant view");
        await capture("life-me");
        await Author();
        await Page("social");
        await Click("speak");
        await Expect("lifeReady() && lifeHas('没有发言') && !lf('approve')","life no motive, no simulated request");
        Audit(0,0,0);
        await Page("schedule");
        await js("fillLife('focus','看潮水');fillLife('goal','修好石桥');fillLife('mood','好奇');fillLife('ongoing','观察潮位')");
        await Click("save-profile");
        await Expect("lifeReady() && lifeHas('已保存生活设置') && lf('goal')?.value==='修好石桥'","life profile saved");
        await js("fillLife('task','巡桥');fillLife('place','石桥');fillLife('start','05:00');fillLife('end','07:00')");
        await Click("save-slot");
        await Expect("lifeReady() && lifeSlots()===1 && lifeHas('巡桥')","life workday slot");
        await js("fillLife('task','冲突安排');fillLife('start','06:00');fillLife('end','07:30')");
        await Click("save-slot");
        await Expect("lf('error')?.innerText.includes('重叠') && lifeSlots()===1 && lf('task').value==='冲突安排'",
            "life overlapping slot rejected without losing input");
        await capture("life-conflict");
        await js("fillLife('day','rest');fillLife('task','看潮')");
        await Click("save-slot");
        await Expect("lifeReady() && lifeSlots()===2 && lifeHas('休息日')","life rest template independent");
        await Simulate("suggest");
        await Expect("!!el('[data-life=adopt]:enabled') && lifeHas('巡桥') && lifeHas('散步看风景')",
            "life proposed versus existing slots");
        Audit(1,1,0);
        await capture("life-proposal");
        await Click("adopt");
        await Expect("lifeReady() && lifeSlots()===4 && !lifeHas('巡桥') && lifeHas('散步看风景')",
            "life adopted only after explicit click");
        await Page("events");
        await js("fillLife('event-text','河岸拾贝')");
        await Click("simulate");
        await Expect("lifeReady() && lifeItems().length===1 && lifeItems()[0].innerText.includes('河岸拾贝')",
            "life daily event only");
        await js("fillLife('event-kind','move');fillLife('event-text','搬到渡口')");
        await Click("simulate");
        await Expect("lifeReady() && !!lifeAction('approve') && !!lifeAction('reject') && lifeHas('待事前审批')",
            "life major event awaits author");
        await Tap("[data-life-action=approve]","review one approval");
        await capture("life-review");
        await Click("apply");
        await Expect("lifeReady() && lifeHas('已批准') && !lifeAction('approve') && lifeItems().length===2",
            "life single approval consumed");
        await Page("activity");
        await js("""
            fillLife('plan-time','2031-08-18T18:00');fillLife('event-place','听雨阁');fillLife('event-text','观潮约定')
            many('[data-life-person]').find(x=>x.parentElement.innerText.trim()==='我').click()
            """);
        await Click("plan");
        await Expect("lifeReady() && lifeItems().length===1 && lifeHas('未来约定') && !lifeAction('summary')",
            "life plan is not an experience");
        await capture("life-plan");
        Audit(1,1,0);
        await JumpToAppointment();
        await Expect("lifeReady() && lf('viewer')?.value==='me' && !lifeHas('河岸拾贝')","life identity reset");
        await Page("activity");
        await Expect("!!lifeAction('summary') && !!lifeAction('enter')","life due activity choices");
        await Tap("[data-life-action=summary]","review summary");
        await Click("apply");
        await Expect("lifeReady() && lifeHas('已经结束') && !lifeAction('enter') && !lifeAction('summary')",
            "life summary settles once");
        await Author();
        await Page("social");
        await Simulate("speak");
        await Expect("lifeReady() && lifeHas('已送达 1 条') && !!el('[data-life-room]')","life simulated delivery");
        Audit(2,2,1);
        await Page("settings");
        await Expect("lifeHas('主动消息已送达 1 条') && lifeHas('在线账本') && lifeHas('已结算')",
            "life separate delivery count and ledgers");
        WindowState=FormWindowState.Normal;
        Size=new(720,480);
        await Expect("""
            innerWidth<=720 && ['dialog:modal','.life-body'].every(s=>el(s).scrollWidth<=el(s).clientWidth+1) &&
            lf('retry').getBoundingClientRect().bottom<=innerHeight && lf('close').getBoundingClientRect().top>=0
            ""","life narrow actions reachable");
        await capture("life-narrow");
        Size=new(1366,768);
        await js("""
            const lifeFetch=window.fetch
            window.fetch=(p,o)=>p.startsWith('/api/life/') && !o?.method ? Promise.reject(new TypeError('fixture')) : lifeFetch(p,o)
            lf('retry').click()
            """);
        await Expect("!!lf('error') && !el('[data-life=save-policy]:enabled')","life read failure prevents stale writes");
        await capture("life-retry");
        await js("window.fetch=lifeFetch;lf('retry').click()");
        await Expect("lifeReady() && !!el('[data-life=save-policy]:enabled')","life read-only recovery");
        await Page("social");
        await Tap("[data-life-room]","open actual chat");
        await Expect("title()==='听雨阁' && posts()===1 && !!input()","life visible in existing chat");
        await capture("life-delivered");
        Audit(2,2,1);
    }
}
#endif
