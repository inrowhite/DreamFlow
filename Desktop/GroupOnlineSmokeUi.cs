using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Text.Json;

namespace DreamFlow;

static partial class GroupSmoke
{
    static async Task Online(Shell window,Profile profile,bool restart,Func<string,string,Task> expect,
        Func<string,Task<string>> js,Func<string,Task> capture,LocalServer server)
    {
        Console.WriteLine("WebView2 synthetic control input, Ctrl+Enter, isolated in-memory HTTP, verify mode");
        string FileAt(string name)=>Path.Combine(profile.Root,"Temp",name+".json");
        async Task WaitFor(Func<Store,bool> condition,string stage)
        {
            var watch=Stopwatch.StartNew();
            while(true)
            {
                using(var db=new Store(profile.Database))if(condition(db))return;
                if(watch.Elapsed>TimeSpan.FromSeconds(14))throw new TimeoutException(stage);
                await Task.Delay(70);
            }
        }
        await js("""
            const textAt=i=>el('[data-sequence="'+i+'"] [data-chat-message]')?.textContent,
              tools=i=>tap('[data-sequence="'+i+'"] [data-message-tools]'),
              visible=s=>{const r=el(s)?.getBoundingClientRect()
                return !!r && r.width>0 && r.height>0 && r.left>=0 && r.right<=innerWidth && r.top>=0 && r.bottom<=innerHeight},
              state=t=>!!el('[data-group-state]')?.innerText.includes(t),
              dialogOpen=()=>!!el('[data-group-preview]:modal'),
              previewReady=()=>dialogOpen() && !!el('[data-start-reply]:enabled') && !!el('[data-group-target]') &&
                el('[data-group-address]')?.innerText.includes('https://group.invalid/v1/chat/completions') &&
                el('[data-group-estimate]')?.innerText.includes('CNY') &&
                el('[data-group-preview]').innerText.includes('ensemble') &&
                !/不可见资料|隐蔽动机|私人草稿|两城的明天/.test(el('[data-group-preview]').textContent),
              compareReady=()=>!!el('[data-group-history]:modal') && !!el('[data-adopt]:enabled') &&
                el('[data-current]')?.innerText.includes('我在白塔城的南门') &&
                el('[data-alternative]')?.innerText.includes('不能擅离岗位')
            """);
        if(restart)
        {
            await expect("title()==='两座南门' && posts()===3 && input()?.value==='两城的明天' && !!el('[data-compare]:enabled')",
                "cold candidate, exact draft and three messages");
            await expect("el('.chat-scroll.immersive:not(.left)') && !!el('[data-room][aria-current=true] [aria-label=已置顶]') && !!el('[data-room][aria-current=true] [aria-label=免打扰]')",
                "cold pinned muted and immersive bubble preferences");
            await js("select('听雨阁')");
            await expect("title()==='听雨阁' && posts()===6 && state('待核对') && !!el('.chat-scroll.left:not(.immersive)') && !el('.transcript').innerText.includes('旧轮')",
                "cold interrupted suffix not replayed, pending charge still visible");
            await capture("online-pending-cold");
            await js("select('两座南门')");
            await expect("title()==='两座南门' && !!el('[data-compare]:enabled') && textAt(2)?.includes('我在白塔城的南门')",
                "original remains active after return");
            window.Size=new(720,480);
            await js("tap('[data-compare]')");
            await expect("compareReady() && visible('[data-adopt]')","narrow candidate comparison after complete exit");
            await capture("online-compare-cold");
            await js("tap('[data-adopt]')");
            await expect("!!el('[data-impact]') && visible('[data-revision-confirm]')","review impact before adoption");
            await capture("online-impact");
            await js("tap('[data-revision-confirm]')");
            await expect("posts()===3 && !el('[data-compare]') && textAt(2)?.includes('不能擅离岗位') && textAt(3)?.includes('海州市南门') && state('已采纳')",
                "single replacement, same order, later speaker and draft intact");
            await js("tools(2)");
            await expect("!!el('[data-group-history]:modal') && el('[data-group-history]').textContent.includes('我在白塔城的南门') && el('[data-group-history]').textContent.includes('不能擅离岗位')",
                "narrow version two with previous wording");
            await capture("online-history");
            await js("tap('[data-close-history]')");
            await expect("!el('[data-group-history]:modal') && input()?.value==='两城的明天' && !el('.transcript').textContent.includes('我在白塔城的南门')",
                "only current version in transcript");
            if(requests!=0 || server.TrialTest!.Calls!=0)throw new InvalidOperationException("cold replay");
            Console.WriteLine("PASS restart, comparison, impact, adoption and version lookup zero transport");
            return;
        }
        SeedOnline(profile);
        await js("tap('nav button:nth-child(4)')");
        await expect("title()==='听雨阁' && posts()===0 && !!input() && clean() && !!el('.chat-scroll.left')","empty local group");
        async Task Send(string content,int count)
        {
            await js($"write('{content}');key();key()");
            await expect($"posts()==={count} && input()?.value==='' && !!el('[data-online-reply]:enabled')",
                "one local input despite double shortcut "+count);
        }
        async Task Preview()
        {
            await js("tap('[data-online-reply]')");
            await expect("previewReady()","actual service, address, model, estimate visible");
        }
        async Task Cost()
        {
            await js("tap('[data-start-reply]')");
            await expect("!!el('[data-group-cost]') && visible('[data-approve-group-cost]')","separate cost approval");
        }
        async Task Approve(int n,bool lost=false)
        {
            var view=await js("({address:el('[data-group-address]').innerText.slice(5).trim(),body:JSON.parse(el('[data-group-wire] pre').textContent)})");
            using(var file=File.Open(FileAt("group-view-"+n),FileMode.CreateNew))
                JsonSerializer.Serialize(file,JsonSerializer.Deserialize<JsonElement>(view));
            await Cost();
            await js("{const b=el('[data-approve-group-cost]');b.click();b.click()}");
            if(lost)
            {
                await expect("el('[data-start-reply]:enabled')?.innerText==='核对回应'","response acknowledgement dropped after server acceptance");
                await js("tap('[data-start-reply]')");
            }
            await expect("!dialogOpen()","group operation confirmed "+n);
            await WaitFor(db=>db.Charges(true).Count(c=>c.State=="pending" || c.State=="settled")==n,"complete synthetic HTTP");
            var actual=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(FileAt("group-http-"+n)));
            if(requests!=n || !JsonElement.DeepEquals(actual,JsonSerializer.Deserialize<JsonElement>(view)))
                throw new InvalidOperationException("preview differs from HTTP");
            Console.WriteLine("PASS rendered body and POST endpoint exactly match capture "+n);
        }
        await Send("谢谢",1);
        await js("tap('[data-invite-reply]')");
        await expect("dialogOpen() && !!el('[data-start-reply]:enabled') && !el('[data-group-address]')","local simulation available");
        await js("tap('[data-start-reply]')");
        await expect("posts()===2 && state('模拟') && state('1/1') && clean()","local simulation finished once");
        await Send("下雨了，大家到了吗？",3);
        await Preview();
        await js("tap('[data-group-wire] summary')");
        await expect("el('[data-group-wire]')?.open && el('[data-group-wire]').textContent.includes('speakers') && !el('[data-group-wire]').textContent.includes('谢谢')",
            "no automatic export of simulation history");
        await js("el('[data-group-wire] summary').scrollIntoView({block:'start'})");
        await capture("online-wire");
        await js("tap('[data-group-cancel]')");
        await expect("!dialogOpen() && posts()===3 && textAt(3).includes('下雨')","cancel keeps exact local message");
        window.Size=new(720,480);
        await Preview();
        await expect("visible('[data-start-reply]') && visible('[data-group-estimate]')","narrow approval amount and action");
        await capture("online-narrow");
        await Cost();
        await capture("online-cost");
        await js("tap('[data-group-cancel]')");
        await expect("!dialogOpen() && posts()===3 && textAt(3).includes('下雨')","cost refusal leaves input");
        using(var db=new Store(profile.Database))
            if(requests!=0 || db.Charges(true).Any() || db.ModelCalls.Count()!=1 || db.GroupRounds.Count()!=1)
                throw new InvalidOperationException("premature transmission");
        Console.WriteLine("PASS cancel, cost refusal and single user posting zero HTTP or online charges");
        window.Size=new(1366,768);
        await Preview();
        await Approve(1);
        await expect("posts()===4 && state('1/2') && textAt(4)?.includes('山门起雾') && !!el('[data-chat-stop]')",
            "first item arrived");
        await Send("等等，先别出门。",5);
        await expect("state('失效') && !el('.transcript').innerText.includes('旧轮')","interruption leaves exact prefix");
        await capture("online-interrupted");
        await Preview();
        await Approve(2);
        await expect("posts()===6 && state('待核对') && textAt(6)?.includes('先等一等')","unknown usage, delivered answer and pending charge");
        await js("select('两座南门')");
        await expect("title()==='两座南门' && posts()===0 && !!input() && clean()","other group unchanged");
        await Send("你们在哪一座南门？",1);
        await Preview();
        await capture("online-cross");
        await Approve(3);
        await WaitFor(db=>db.GroupRounds.Count(r=>r.State=="done")==3,"two-speaker delivery");
        await expect("posts()===3 && state('2/2') && textAt(2)?.includes('白塔城') && textAt(3)?.includes('海州市') && el('.group-cover').innerText.includes('两座南门')",
            "one billed request for two speakers, group space unchanged");
        await js("tap('[data-chat-settings]')");
        await expect("!!el('[data-pin]') && !el('[data-pin]').checked && !el('[data-mute]').checked","initial group display defaults");
        await js("tap('[data-align-sides]');tap('[data-immersive]');tap('[data-pin]');tap('[data-mute]');tap('[data-apply-display]')");
        await expect("!!el('.chat-scroll.immersive:not(.left)') && !el('dialog:modal')","group display changes preserved");
        await js("write('两城的明天');many('[data-member]').find(m=>m.innerText.includes('女骑士')).click()");
        await expect("!!el('[data-member-private]') && el('.member-card').innerText.includes('白塔城')","same instance card");
        await js("tap('[data-member-private]')");
        await expect("!!el('[data-return-group]') && title()==='骑士' && posts()===0 && input()?.value===''","same private room empty");
        await js("tap('[data-chat-settings]')");
        await expect("!!el('[data-pin]') && !el('[data-pin]').checked && !el('[data-mute]').checked && el('[data-immersive]').getAttribute('aria-pressed')==='false'",
            "private display independent");
        await js("tap('[aria-label=关闭会话设置]');write('私人草稿');tap('[data-return-group]')");
        await expect("title()==='两座南门' && input()?.value==='两城的明天' && posts()===3 && clean()","return to original draft");
        await expect("el('.send-bar').innerText.includes('草稿已保存')","draft persisted before regeneration");
        await js("tools(2)");
        await expect("!!el('[data-regenerate-online]:enabled') && !!el('[data-group-history]:modal')","one speaker eligible for regeneration");
        await js("tap('[data-regenerate-online]')");
        await expect("previewReady() && !el('[data-group-wire]').textContent.includes('海州市南门') && !el('[data-group-wire]').textContent.includes('两城的明天')",
            "regeneration preview excludes later speech and draft");
        await js("""
            const originalOnline=window.fetch
            window.fetch=async(p,o)=>{
              const r=await originalOnline(p,o)
              if(p==='/api/groups/respond' && r.ok){window.fetch=originalOnline;return new Response('{}',{status:507})}
              return r
            }
            """);
        await Approve(4,true);
        await expect("!!el('[data-compare]:enabled') && state('候选') && posts()===3 && textAt(2).includes('我在白塔城的南门') && !el('.transcript').innerText.includes('不能擅离岗位')",
            "candidate pending original unchanged");
        var core=window.Web.CoreWebView2;
        var drop=true;
        void Lose(object? _,CoreWebView2WebResourceRequestedEventArgs e)
        {
            if(!drop || new Uri(e.Request.Uri).AbsolutePath!="/changes" || e.Request.Method!="GET")return;
            drop=false;
            e.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
        }
        await js("""
            const links=[];
            new MutationObserver(()=>links.push(el('.shell').dataset.connection))
              .observe(el('.shell'),{attributes:true,attributeFilter:['data-connection']})
            """);
        core.WebResourceRequested+=Lose;
        try
        {
            await server.NotifyChat();
            await expect("links.includes('reconnecting') && links.at(-1)==='connected'","real SignalR reconnect on injected 503");
        }
        finally {core.WebResourceRequested-=Lose;}
        await server.NotifyChat();
        await server.NotifyChat();
        await expect("!!el('[data-compare]:enabled') && posts()===3 && state('候选') && input()?.value==='两城的明天'",
            "candidate retained across reconnect and duplicate notifications");
        await js("tap('[data-compare]')");
        await expect("compareReady()","compare before restart");
        await capture("online-candidate");
        await js("tap('[data-close-history]')");
        await expect("!el('dialog:modal') && posts()===3 && !!el('[data-compare]')","close without adoption");
        if(requests!=4 || server.TrialTest!.Calls!=1)throw new InvalidOperationException("unexpected transport count");
        Console.WriteLine("PASS latest candidate still pending, 4 synthetic POSTs, one simulation, no replay");
    }
}
