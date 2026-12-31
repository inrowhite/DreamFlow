#if !PORTABLE
using DreamFlow.Core;
using System.Diagnostics;

namespace DreamFlow;

sealed partial class Shell
{
    // 两个进程使用同一份合成资料。所有写入走实际界面，数据库只核对结果。
    internal async Task VerifySocial(bool restart,Func<string,Task<string>> js,Func<string,Task> capture)
    {
        if(!smoke || server.TrialTest==null)throw new InvalidOperationException();
        void Check(bool condition,string name)
        {
            if(!condition)throw new InvalidOperationException(name);
            Console.WriteLine("PASS social "+name);
        }
        Task Wait(string expression,string name)=>Expect(expression,"social "+name);
        async Task Tap(string selector,string name)
        {
            await Wait($"!!el('{selector}:enabled')",name);
            await js($"tap('{selector}')");
        }
        Task Click(string name)=>Tap($"[data-life={name}]",name);
        Task Tab(string name)=>Tap($"[data-life-tab={name}]","tab "+name);
        async Task Actor(string name)
        {
            await Wait("!!el('[data-life=actor]:enabled') && sf('actor').options.length===3","three available actors");
            await js($"setLife('actor',[...sf('actor').options].find(o=>o.text.includes('{name}')).value)");
            await Wait($"sf('actor')?.selectedOptions[0].text.includes('{name}')","choose "+name);
        }
        async Task Author()
        {
            await Tap("[data-clock=life]","open branch life");
            await Wait("okLife() && sf('viewer')?.value==='me' && !sf('actor')","participant view by default");
            await js("setLife('viewer','author')");
            await Actor("沈清霜");
        }
        void Audit(int total,int userLines)
        {
            using var db=new Store(profile.Database);
            var mine=db.GroupRooms.Single().UserId;
            var posts=db.GroupPosts.OrderBy(p=>p.Sequence).ToArray();
            var authored=posts.Where(p=>p.SenderId!=mine).ToArray();
            int count=total-(restart?1:0);
            Check(server.TrialTest.Calls==count && server.ClockTransportAttempts==count &&
                db.ModelCalls.Count()==total && !db.Charges(true).Any() && db.Charges(false).Count()==total &&
                db.Charges(false).All(c=>c.State=="settled" && c.Amount!=null) &&
                !db.ChatMessages.Any() && posts.Length==total+userLines && authored.Length==total &&
                authored.All(p=>db.CardRevisions.Find(db.Instances.Find(p.SenderId)!.CardRevisionId!.Value)!.Name=="沈清霜"),
                $"real=0 simulated transport={count} saved={total} posted={authored.Length} user={userLines}");
            if(total>1)
                Check(authored.Select(p=>db.GroupVersions.Single(v=>v.MessageId==p.Id).Text).Distinct().Count()==total &&
                    posts[1].SenderId==mine,"new topic follows real user input without duplicating a line");
        }
        async Task Policy(bool enabled,bool quiet,int limit,int cooldown,string pace)
        {
            await Tab("settings");
            await Wait("okLife() && !!el('[data-life=save-policy]:enabled') && sf('policy-room')?.selectedOptions[0].text.includes('听雨阁')",
                "actual group policy");
            await js($"""
                flagLife('enabled',{(enabled?"true":"false")});flagLife('quiet',{(quiet?"true":"false")})
                setLife('pace','{pace}');setLife('limit','{limit}');setLife('cooldown','{cooldown}')
                """);
            await Click("save-policy");
            await Wait($"""
                okLife() && sf('status').innerText.includes('已保存') && sf('limit')?.value==='{limit}' &&
                sf('cooldown').value==='{cooldown}' && sf('pace').value==='{pace}' &&
                sf('enabled').checked==={(enabled?"true":"false")} && sf('quiet').checked==={(quiet?"true":"false")}
                """,$"saved enabled={enabled} quiet={quiet} limit={limit} cooldown={cooldown} pace={pace}");
        }
        async Task TrySpeech(bool automatic=true)
        {
            await Tab("social");
            await Wait("okLife() && sf('method')?.selectedOptions[0].text==='本地模拟' && !!el('[data-life=choose-speaker]:enabled')",
                "local simulation and explicit speaker selection");
            // 程序选人时让下拉框停在另一位，验证真正按资格和动机选择。
            await Actor(automatic?"白夜":"沈清霜");
            await js($"flagLife('choose-speaker',{(automatic?"true":"false")})");
            await Wait($"sf('choose-speaker')?.checked==={(automatic?"true":"false")} && sf('room')?.value===''",
                automatic?"choose actor and channel automatically":"explicit actor checks cooldown");
            await Click("speak");
        }
        async Task Silent(string reason,string expected,bool specific=false)
        {
            await TrySpeech(!specific);
            await Wait("okLife() && sf('status')?.innerText.includes('这次没有发言') && !sf('approve')",
                "no preview or paid request "+reason);
            await Wait($"sf('status').innerText.includes('{expected}')","reported reason "+reason);
        }
        async Task Preview()
        {
            await TrySpeech();
            await Wait("""
                !!sf('approve') && sf('confirm')?.disabled && sf('speaker')?.innerText.includes('沈清霜') &&
                hasLife('听雨阁') && hasLife('本机内存') && !many('[data-life=dialog] pre').some(e=>
                  /石桥的暗记|守灯密约|未公开信号/.test(e.innerText))
                ""","chosen actor, channel and sanitized request before explicit approval");
        }
        async Task Confirm(string pace)
        {
            await Click("approve");
            await js("sf('cost')?.click()");
            var elapsed=Stopwatch.StartNew();
            await Click("confirm");
            // 含网关、事务及 UI 刷新的端到端观测，不把界面耗时等同于后台人为延迟。
            for(int i=0;i<100 && await js("!!sf('status') && sf('status').innerText.includes('正在处理')")=="true";i++)
                await Task.Delay(60);
            await Wait("okLife() && sf('status')?.innerText.includes('已送达 1 条') && !!el('[data-life-room]')",
                "exactly one line delivered "+pace);
            Check(pace!="mixed" || elapsed.ElapsedMilliseconds>=350,$"{pace} confirmation through page refresh {elapsed.ElapsedMilliseconds} ms");
        }
        async Task Summary(int delivered)
        {
            await Wait($"""
                !!el('[data-clock=summary]') && ['自动互动已关闭','待办 1 项','本地模拟','在线账本',
                '主动消息已送达 {delivered} 条','后台请求','已结算'].every(s=>el('[data-clock=summary]').innerText.includes(s))
                """,$"clock reports pending activity, two ledgers, {delivered} delivered, automatic disabled");
        }
        await Wait("!!el('[data-ready] [data-background]')","workspace ready");
        await js("""
            const sf=n=>el('[data-life='+n+']'),setLife=(n,v)=>typeWorld('[data-life='+n+']',v),
              flagLife=(n,b)=>{if(sf(n).checked!==b)sf(n).click()},
              hasLife=t=>sf('dialog')?.innerText.includes(t),
              okLife=()=>!!el('[data-life=retry]:enabled') && !sf('error'),
              setStory=t=>typeWorld('[data-clock=story]','2031-08-18T'+t)
            """);
        if(!restart)
        {
            await js("listWorlds()");
            await Tap("[data-examples]","open optional example");
            await Tap("[data-example=confirm]","import synthetic group");
            await Tap("[data-example=world]","world detail");
            await Tap("[data-clock-branch]","life clock");
            await Wait("!!el('[data-clock=story]:enabled')","editable story calendar");
            await js("setStory('06:00');typeWorld('[data-clock=mode]','frozen')");
            await Tap("[data-clock=select]","select life branch");
            await Tap("[data-clock=confirm]","confirm clock");
            await Author();
            await Silent("no actor with motive","暂无适合分享");
            Audit(0,0);
            await Tab("activity");
            await js("""
                setLife('plan-time','2031-08-18T08:00');setLife('event-place','灯塔');setLife('event-text','守灯密约')
                many('[data-life-person]').find(x=>x.parentElement.innerText.trim()==='我').click()
                """);
            await Click("plan");
            await Wait("okLife() && hasLife('未来约定')","appointment saved without automatic participation");
            await Click("clock");
            await Tap("[data-clock=reset]","change frozen calendar");
            await Wait("!!el('[data-clock=story]:enabled')","clock reset ready");
            await js("setStory('08:00')");
            await Tap("[data-clock=save]","appointment due");
            await Wait("el('[data-clock=now]')?.innerText.includes('08:00:00')","due time displayed");
            await Summary(0);
            await Author();
            await Tab("schedule");
            await js("""
                setLife('focus','石桥的暗记');setLife('mood','未公开信号');setLife('preference','group')
                setLife('sharing','1');setLife('initiative','1');setLife('reply-speed','1')
                setLife('tone','2');setLife('openness','2');setLife('length','1')
                """);
            await Click("save-profile");
            await Wait("okLife() && sf('status')?.innerText.includes('已保存') && sf('tone').value==='2' && sf('focus').value==='石桥的暗记'",
                "actor preferences and private motivation saved");
            await Tab("settings");
            await Wait("sf('pace')?.value==='mixed' && many('[data-life-cap]').length===5","five activity levels, mixed by default");
            foreach(var cap in new[]{5,20,60,150,300})
            {
                await js($"tap('[data-life-cap=\"{cap}\"]')");
                await Wait($"sf('limit').value==='{cap}' && el('[data-life-cap=\"{cap}\"]').ariaPressed==='true'","activity cap "+cap);
            }
            await js("setLife('cooldown','1441')");
            await Wait("sf('save-policy').disabled","invalid cooldown blocked");
            await js("setLife('cooldown','30')");
            await Policy(true,true,5,30,"mixed");
            await Silent("quiet group","免打扰");
            await Policy(false,false,5,30,"mixed");
            await Silent("group disabled","关闭主动互动");
            await Policy(true,false,0,30,"mixed");
            await Silent("zero delivered limit","上限");
            Audit(0,0);
            await Policy(true,false,5,30,"mixed");
            await Preview();
            await capture("social-preview");
            await Click("cancel");
            await Wait("okLife() && !!sf('speak') && !sf('approve')","cancelled preview has no effect");
            Audit(0,0);
            await Preview();
            await Confirm("mixed");
            Audit(1,0);
            await Silent("immediate repeat","冷却",true);
            await capture("social-cooldown");
            await Click("clock");
            await Summary(1);
            WindowState=FormWindowState.Normal;
            Size=new(720,480);
            await Wait("""
                innerWidth<=720 && ['header','dialog:modal','dialog:modal section'].every(s=>
                  el(s).scrollWidth<=el(s).clientWidth+1) && el('[data-clock=close]').getBoundingClientRect().top>=0
                ""","narrow summary and header");
            await capture("social-narrow");
            Size=new(1366,768);
            Audit(1,0);
            return;
        }

        await Tap("[data-background]","cold start header");
        await Summary(1);
        await capture("social-cold");
        await Author();
        await Tab("schedule");
        await Wait("sf('focus')?.value==='石桥的暗记' && sf('tone').value==='2' && sf('openness').value==='2'",
            "cold social preferences");
        await Silent("no user input across restart","冷却",true);
        Audit(1,0);
        await Policy(true,false,5,0,"instant");
        await Silent("same topic after cooldown removed","已分享",true);
        await Silent("no unmotivated follow-up from a different actor","已分享");
        await Tap("[data-life-room]","inspect actual recipient group");
        await Wait("title()==='听雨阁' && posts()===1 && many('[data-life-message]').length===1 && !!input()",
            "one persisted life line after cold restart");
        await Tap("[data-life-message] [data-message-tools]","life line history");
        await Wait("""
            el('[data-group-history]:modal')?.innerText.includes('生活发言不能重新生成') &&
            !!el('[data-delete-message]') && !el('[data-group-history] [data-regenerate]')
            ""","life line is inspectable without replay");
        await capture("social-history");
        await Tap("[data-close-history]","close versions");
        await js("write('我回来了，换个话题聊聊河面上的雾吧。')");
        await Tap("[data-send-chat]","author starts a fresh topic");
        await Wait("posts()===2 && input()?.value==='' && many('[data-life-message]').length===1","user input posted once");
        Audit(1,1);
        await Tap("[data-background]","open clock from chat");
        await Author();
        await Policy(true,false,1,0,"instant");
        await Silent("daily message cap already used","上限");
        Audit(1,1);
        await Policy(true,false,5,0,"instant");
        await Preview();
        await Confirm("instant");
        Audit(2,1);
        await Tap("[data-life-room]","open refreshed history");
        await Wait("posts()===3 && many('[data-life-message]').length===2 && el('.transcript').innerText.includes('河面上的雾')",
            "user line flanked by two distinct life messages");
        await capture("social-topic");
        await Tap("[data-background]","final clock");
        await Summary(2);
        await capture("social-summary");
        Audit(2,1);
        await Tap("[data-clock=close]","return to chat");
        await js("write('先在桥头等我。')");
        await Tap("[data-send-chat]","another user topic");
        await Wait("posts()===4 && input()?.value===''","user topic committed");
        await Tap("[data-background]","open interruption controls");
        await Author();
        await Policy(true,false,5,0,"mixed");
        await Preview();
        var gate=server.TrialTest.Pause();
        try
        {
            await Click("approve");
            await js("sf('cost')?.click()");
            await Click("confirm");
            await Wait("!!el('[data-life=stop]:enabled') && !!el('[data-life=interrupt]:enabled')","stop and interrupt enabled");
            for(int i=0;i<100 && server.TrialTest.Calls<2;i++)await Task.Delay(60);
            Check(server.TrialTest.Calls==2,"held one simulated response");
            await capture("social-interrupt");
            await Click("interrupt");
            await Wait("!sf('dialog') && title()==='听雨阁' && posts()===4 && !!input()","return to same room to interrupt");
        }
        finally {gate.TrySetResult();}
        for(int i=0;i<100;i++)
        {
            using var db=new Store(profile.Database);
            if(db.Charges(false).All(c=>c.State!="reserved"))break;
            await Task.Delay(60);
        }
        using(var db=new Store(profile.Database))
            Check(db.GroupPosts.Count()==4 && !db.Charges(true).Any() && db.Charges(false).Count()==3 &&
                db.ModelCalls.Count()==3 && server.ClockTransportAttempts==2 &&
                await js("many('[data-life-message]').length===2")=="true",
                "no late reply, no replay, simulated usage retained, real=0");
    }
}
#endif
