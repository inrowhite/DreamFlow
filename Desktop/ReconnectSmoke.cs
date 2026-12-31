#if !PORTABLE
using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

sealed partial class Shell
{
    // 仅中断本测试窗口的单次 SignalR 长轮询。生活确认 HTTP 保持在途，SQLite 事务外等待。
    internal async Task VerifyReconnect(bool restart,Func<string,Task<string>> js,Func<string,Task> capture)
    {
        if(!smoke || server.TrialTest is not {} transport)throw new InvalidOperationException();
        void Check(bool condition,string name)
        {
            if(!condition)throw new InvalidOperationException(name);
            Console.WriteLine("PASS reconnect "+name);
        }
        Task Wait(string script,string name)=>Expect(script,"reconnect "+name);
        async Task Tap(string selector)
        {
            await Wait($"!!el('{selector}:enabled')",selector);
            await js($"tap('{selector}')");
        }
        Task Click(string key)=>Tap("[data-life="+key+"]");
        Task Tab(string key)=>Tap("[data-life-tab="+key+"]");
        async Task Author()
        {
            await Tap("[data-background]");
            await Tap("[data-clock=life]");
            await Wait("lifeOk() && rc('viewer').value==='me' && !el('[data-life-round],[data-life-ended]')",
                "participant does not see author controls or rounds");
            await js("rcSet('viewer','author')");
            await Wait("lifeOk() && !!el('[data-life=actor]:enabled') && rc('actor').options.length===3","author loaded");
            await js("rcSet('actor',[...rc('actor').options].find(o=>o.text.includes('沈清霜')).value)");
            await Wait("rc('actor')?.selectedOptions[0].text.includes('沈清霜')","actual speaker selected");
        }
        async Task DropPoll(string label)
        {
            var core=Web.CoreWebView2;
            var dropped=false;
            void Lose(object? _,CoreWebView2WebResourceRequestedEventArgs e)
            {
                if(dropped || e.Request.Method!="GET" || new Uri(e.Request.Uri).AbsolutePath!="/changes")return;
                dropped=true;
                e.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
            }
            await js("rcStates.length=0");
            core.WebResourceRequested+=Lose;
            try
            {
                await server.NotifyChat();
                await Wait("rcStates.includes('reconnecting') && rcStates.at(-1)==='connected' && !!el('[data-ready]')",
                    "actual SignalR reconnect "+label);
                Check(dropped,"one failed poll "+label);
            }
            finally {core.WebResourceRequested-=Lose;}
        }
        void Audit(int calls,int sent,int self)
        {
            using var db=new Store(profile.Database);
            var room=db.GroupRooms.Single();
            var rows=db.GroupPosts.Where(p=>p.ConversationId==room.Id).OrderBy(p=>p.Sequence).ToArray();
            var versions=db.GroupVersions.OrderBy(v=>v.MessageId).ToArray();
            var expected=new[]{"候选2号第1条","候选3号第1条","候选3号第2条","候选5号第1条","候选5号第2条"};
            var actual=rows.Where(p=>p.SenderId!=room.UserId).Select(p=>versions.Single(v=>v.MessageId==p.Id).Text);
            int current=restart?0:calls;
            Check(transport.Calls==current && server.ClockTransportAttempts==current && db.ModelCalls.Count()==calls &&
                db.Charges(false).Count()==calls && db.Charges(false).All(c=>c.State=="settled" && c.Amount!=null) &&
                !db.Charges(true).Any() && !db.ChatMessages.Any() && rows.Length==sent+self &&
                versions.Length==rows.Length && actual.SequenceEqual(expected.Take(sent)),
                $"attempts={current} charged={calls} prefix={sent} user={self} hidden suffix absent online=0");
        }
        async Task Confirm(int limit,int output)
        {
            await Tab("social");
            await Wait("lifeOk() && rc('method')?.selectedOptions[0].text==='本地模拟' && !rc('choose-speaker').checked",
                "local only with fixed speaker");
            await Click("speak");
            await Wait($"rc('contract')?.innerText.includes('最多 {limit} 条') && rc('dialog').innerText.includes('至多 {limit} 条') && "+
                "rc('speaker')?.innerText.includes('沈清霜') && rc('confirm')?.disabled && rc('dialog').innerText.includes('本机内存')",
                $"preview matches numeric contract {limit} with no automatic approval");
            if(limit==2 && output==3)await capture("quota-two");
            transport.LifeLines=output;
            await Click("approve");
            await js("rc('cost')?.click()");
            await Click("confirm");
        }
        async Task Input(string text,int count)
        {
            await Wait($"title()==='听雨阁' && !!input() && posts()==={count}","original room and retained prefix");
            // 只记录焦点、输入来源和长度，出现额外原生输入时保留草稿，不提交混入的文字。
            var expected=System.Text.Json.JsonSerializer.Serialize(text);
            await js("rcBeginInput()");
            try
            {
                await Wait("input().value==='' && document.activeElement===input()","focused empty composer");
                await js($"write({expected})");
                await Wait("!!el('[data-send-chat]:enabled')","[data-send-chat]");
                var exact=await js($"rcSend({expected})");
                Check(exact=="true","focus and exact input retained before send");
                await Wait($"posts()==={count+1} && input()?.value===''", "one explicit new topic");
                using var db=new Store(profile.Database);
                var room=db.GroupRooms.Single();
                var post=db.GroupPosts.Single(p=>p.ConversationId==room.Id && p.Sequence==count+1);
                Check(post.SenderId==room.UserId && db.GroupVersions.Single(v=>v.MessageId==post.Id).Text==text,
                    "persisted user message matches the exact input");
            }
            finally
            {
                Console.WriteLine($"reconnect input length={text.Length} hostFocus={ContainsFocus} webFocus={Web.ContainsFocus} "+
                    await js("rcEndInput()"));
            }
            await Author();
        }
        async Task StopAfter(int prefix,bool interrupt)
        {
            var hold=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var steps=0;
            server.LifeStage=(stage,key)=>{
                if(prefix==0 ? stage!="received" : stage!="delivered" || Interlocked.Increment(ref steps)!=prefix)return;
                if(hold.TrySetResult(key) && !release.Task.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException();
            };
            try
            {
                await Confirm(3,3);
                var id=await hold.Task.WaitAsync(TimeSpan.FromSeconds(15));
                await Wait($"rcConfirm.at(-1)==='{id}' && !!rc('stop')","approved operation matched before disconnect");
                await DropPoll($"after {prefix}");
                var selector=$"[data-life-round=\"{id}\"]";
                var matches=$"lifeOk() && many('[data-life-round]').length===1 && el('{selector}')?.dataset.delivered==='{prefix}' && "+
                    $"!!el('{selector} [data-life=round-stop]:enabled') && !!el('{selector} [data-life=round-interrupt]:enabled') && "+
                    $"!rc('dialog').textContent.includes('候选{transport.Calls}号第{prefix+1}条')";
                await Wait(matches,"recovered exact stop without future text");
                if(prefix==1)
                {
                    await Click("close");
                    await Author();
                    await Wait(matches,"fresh panel recovers original round without cached approval");
                }
                await capture("restored-"+prefix);
                await Tap(selector+(interrupt?" [data-life=round-interrupt]":" [data-life=round-stop]"));
                await Wait($"rcStop.length==={prefix+1} && rcStop.at(-1)==='{id}' && rcConfirm.length==={prefix+1}",
                    "one stop on the same request, no repeated confirmation");
                if(interrupt)
                    await Wait("!rc('dialog') && title()==='听雨阁' && !!input()","interrupt opens original chat after stop");
                else
                    await Wait($"lifeOk() && ended('{id}','cancelled',{prefix}) && !el('[data-life-round]')",
                        "terminal cancellation retains exact prefix");
            }
            finally
            {
                server.LifeStage=null;
                release.TrySetResult();
            }
            await Wait($"rcReturned==={prefix+1}","late confirmation returned once");
            if(!interrupt)await Wait("rc('status')?.innerText.includes('已停止')","late result did not replace stop notice");
        }

        await Wait("!!el('[data-ready] [data-background]')","workspace connected");
        await js("""
            const rc=n=>el('[data-life='+n+']'),rcSet=(n,v)=>typeWorld('[data-life='+n+']',v),
              lifeOk=()=>!!el('[data-life=retry]:enabled') && !rc('error'),
              ended=(id,s,n)=>many('[data-life-ended]').some(r=>r.dataset.lifeEnded===id &&
                r.dataset.state===s && r.dataset.delivered===String(n)),
              rcStates=[],rcConfirm=[],rcStop=[],rcFetch=window.fetch
            let rcReturned=0
            let rcEvents=[],rcIme=false,rcMonitoring=false
            const rcBeginInput=()=>{rcEvents=[];rcMonitoring=true;input().focus()},
              rcSend=t=>{
                if(rcIme || document.activeElement!==input() || input().value!==t)return false
                tap('[data-send-chat]')
                return true
              },
              rcEndInput=()=>{rcMonitoring=false;return {events:rcEvents,ime:rcIme,length:input()?.value.length,
                documentFocus:document.hasFocus(),fieldFocus:document.activeElement===input()}}
            for(const key of ['beforeinput','input','compositionstart','compositionend','focus','blur']){
              document.addEventListener(key,e=>{
                if(!e.target?.matches?.('[data-chat-input]'))return
                if(key==='compositionstart')rcIme=true
                if(key==='compositionend')rcIme=false
                if(rcMonitoring && rcEvents.length<40)rcEvents.push([key,e.isTrusted,
                  e.isComposing===true,e.target.value.length,document.activeElement===e.target])
              },true)
            }
            new MutationObserver(()=>rcStates.push(el('.shell').dataset.connection))
              .observe(el('.shell'),{attributes:true,attributeFilter:['data-connection']})
            window.fetch=async(p,o)=>{
              if(p==='/api/life/confirm')rcConfirm.push(JSON.parse(o.body).id)
              if(p==='/api/life/stop')rcStop.push(JSON.parse(o.body).id)
              const response=await rcFetch(p,o)
              if(p==='/api/life/confirm')rcReturned++
              return response
            }
            """);
        if(restart)
        {
            await Author();
            await Tab("social");
            await Wait("lifeOk() && !el('[data-life-round]') && !rc('approve')","cold reopen has no prior round or approval");
            await Tap("[data-life-room]");
            await Wait("title()==='听雨阁' && posts()===7 && many('[data-life-message]').length===5",
                "cold prefix only, no extra delivery");
            Audit(5,5,2);
            await capture("reconnect-cold");
            return;
        }
        await js("listWorlds()");
        await Tap("[data-examples]");
        await Tap("[data-example=confirm]");
        await Tap("[data-example=world]");
        await Tap("[data-clock-branch]");
        await Wait("!!el('[data-clock=story]:enabled')","example life branch");
        await js("typeWorld('[data-clock=story]','2031-08-18T06:00');typeWorld('[data-clock=mode]','frozen')");
        await Tap("[data-clock=select]");
        await Tap("[data-clock=confirm]");
        await Wait("!!el('[data-clock=life]:enabled') && !!el('[data-clock=queue]')","active status and queue");
        await Tap("[data-clock=close]");
        await Author();
        await Tab("schedule");
        await js("rcSet('focus','巡桥');rcSet('sharing','2');rcSet('initiative','2');rcSet('tone','2')");
        await Click("save-profile");
        await Wait("lifeOk() && rc('status').innerText.includes('已保存') && rc('sharing').value==='2'","high sharing saved");
        await Tab("settings");
        await js("rcSet('limit','5');rcSet('cooldown','0');rcSet('pace','mixed')");
        await Click("save-policy");
        await Wait("lifeOk() && rc('status').innerText.includes('已保存') && rc('limit').value==='5' && rc('cooldown').value==='0'",
            "daily limit five, no cooldown");
        await StopAfter(0,false);
        Audit(1,0,0);
        await StopAfter(1,false);
        Audit(2,1,0);
        await Tab("social");
        await Tap("[data-life-room]");
        await Input("河边的灯快熄了，谁在附近？",1);
        await StopAfter(2,true);
        Audit(3,3,1);
        await Input("灯已经修好，再聊聊明早的船。",4);
        await Confirm(2,3);
        await Wait("lifeOk() && ended(rcConfirm.at(-1),'failed',0) && rc('status').innerText.includes('响应不符合')",
            "over-contract response rejected before first delivery");
        await capture("quota-rejected");
        Audit(4,3,2);
        await Confirm(2,2);
        await Wait("lifeOk() && ended(rcConfirm.at(-1),'done',2) && rc('status').innerText.includes('已送达 2 条')",
            "legal two lines fully delivered");
        await DropPoll("after terminal");
        await Wait("lifeOk() && ended(rcConfirm.at(-1),'done',2) && !el('[data-life-round]') && rcStop.length===3 && rcConfirm.length===5",
            "terminal disconnect never restores a stop or sends again");
        await Click("speak");
        await Wait("lifeOk() && rc('status').innerText.includes('上限') && !rc('approve')","zero remaining, no ticket");
        await capture("quota-full");
        Audit(5,5,2);
    }
}
#endif
