using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

static class ChatSmoke
{
    public static async Task Run(Shell window,Func<string,string,Task> expect,Profile profile,bool restart,Func<Task> notify)
    {
        Task<string> Js(string script)=>window.Web.ExecuteScriptAsync(script);
        async Task Capture(string name)
        {
            if(Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is not string prefix)return;
            await Task.Delay(180);
            using var output=File.Open(prefix+".chat-"+name+".png",FileMode.CreateNew);
            await window.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        async Task Helpers()
        {
            await Js(WorldSmoke.Helpers);
            await Js("""
                const input=()=>el('[data-chat-input]'), writeChat=t=>typeWorld('[data-chat-input]',t),
                  sendChat=t=>{writeChat(t);tap('[data-send-chat]')},
                  messages=()=>document.querySelectorAll('[data-chat-message]').length,
                  titleChat=()=>el('[data-room-title]')?.innerText,
                  keyChat=(ctrl=false,ime=false)=>input().dispatchEvent(new KeyboardEvent('keydown',
                    {key:'Enter',ctrlKey:ctrl,isComposing:ime,bubbles:true,cancelable:true})),
                  selectChat=t=>[...document.querySelectorAll('[data-room]')].find(e=>e.innerText.includes(t)).click()
                """);
        }
        async Task Create(string name,string label,bool art)
        {
            await expect("!!el('[data-create-person]:enabled')","chat manual creation available");
            await Js("tap('[data-create-person]')");
            await expect("!!el('.studio[open] [data-name]')","chat manual card editor");
            await Js($"typeWorld('.studio [data-name]','{name}');typeWorld('.studio [data-text]','私人资料勿展示');tap('.studio [data-save-person]')");
            await expect($"el('[data-card-title]')?.innerText==='{name}' && !!el('[data-open-chat]')","chat saved prototype");
            if(art)
            {
                await Js("tap('[data-add-look]')");
                await Js("typeWorld('[data-look-name]','合成立绘');addArt('drop')");
                await expect("el('.wardrobe .image-field img')?.naturalWidth>0","chat image uploaded");
                await Js("tap('[data-save-look]')");
                await expect("el('.hero img')?.naturalWidth>0 && !!el('[data-open-chat]')","chat image saved");
            }
            await Js("tap('[data-open-chat]')");
            await expect("!!el('.startChat[open] [data-chat-label]')","chat choose visible identity");
            if(art)
            {
                await Js("el('.startChat').close()");
                using var db=new Store(profile.Database);
                if(db.Worlds.Any() || db.ChatThreads.Any())throw new InvalidOperationException();
                await Js("tap('[data-open-chat]')");
                await expect("!!el('.startChat[open] [data-chat-art]')","chat cancel leaves no world");
                await Js("tap('[data-chat-art]')");
            }
            await Js($"typeWorld('[data-chat-label]','{label}')");
            await Js("tap('[data-confirm-chat]');tap('[data-confirm-chat]')");
            await expect($"titleChat()==='{label}' && !!input() && !el('main').innerText.includes('隐藏') && !el('main').innerText.includes('私人资料')","chat private title and hidden text");
        }
        window.Size=new(1366,768);
        await Helpers();
        if(restart)
        {
            await expect("titleChat()==='清霜' && input()?.value==='草稿甲' && messages()===7 && el('[data-shortcut]').innerText.startsWith('Enter')","chat cold restart, target, messages and shortcut");
            await Js("selectChat('阿舟')");
            await expect("input()?.value==='草稿乙' && messages()===2","chat second draft survives restart");
            var core=window.Web.CoreWebView2;
            bool drop=true,deny=false;
            int dropped=0,failedNegotiations=0,negotiations=0;
            void LosePoll(object? _,CoreWebView2WebResourceRequestedEventArgs e)
            {
                var path=new Uri(e.Request.Uri).AbsolutePath;
                if(path=="/changes/negotiate"){
                    if(!deny){negotiations++;return;}
                    failedNegotiations++;
                }
                else if(drop && path=="/changes" && e.Request.Method=="GET"){drop=false;dropped++;}
                else return;
                e.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
            }
            core.WebResourceRequested+=LosePoll;
            await Js("""
                const originalFetch=window.fetch;
                const states=[],sent=[],checked=[];
                new MutationObserver(()=>states.push(el('.shell').dataset.connection))
                  .observe(el('.shell'),{attributes:true,attributeFilter:['data-connection']});
                window.fetch=async (p,o)=>{
                  const r=await originalFetch(p,o);
                  if(p==='/api/chat/send'){sent.push(o.body);return new Response('{}',{status:507})}
                  if(p==='/api/chat/status')checked.push(o.body);
                  return r
                };
                writeChat('晚安');keyChat()
                """);
            await expect("el('[data-send-chat]')?.innerText.includes('核对发送') && !!el('[data-ready]')","chat lost receipt requires explicit reconciliation");
            await expect("states.includes('reconnecting') && states.at(-1)==='connected'","chat automatic reconnect observed after actual poll failure");
            await Js("tap('[data-send-chat]');tap('[data-send-chat]')");
            await expect("messages()===4 && el('.transcript').innerText.includes('明天慢慢说')","chat continued after restart");
            await expect("sent.length===1 && checked.length===1 && sent[0]===checked[0] && !input()?.value && !input()?.readOnly","chat HTTP 507 after commit checked once by identical read-only command");
            if(dropped!=1 || negotiations!=1)throw new InvalidOperationException();
            await Js("window.fetch=originalFetch");
            drop=deny=true;
            await notify();
            await expect("el('.shell').dataset.connection==='reconnecting' && !el('[data-ready]')","chat poll broken, reconnecting");
            for(int i=0;i<220 && failedNegotiations<4;i++)await Task.Delay(250);
            await expect("!!el('[data-reconnect]') && el('.shell').dataset.connection==='disconnected' && el('[data-send-chat]').disabled","chat automatic attempts exhausted, terminal reconnect control");
            if(dropped!=2 || failedNegotiations!=4)throw new InvalidOperationException();
            Console.WriteLine($"PASS chat real disconnect polls={dropped} rejected negotiations={failedNegotiations}");
            using var db=new Store(profile.Database);
            if(db.ChatThreads.Count()!=2 || db.ChatMessages.Count()!=11 || db.Charges(true).Any())
                throw new InvalidOperationException();
            Console.WriteLine("PASS chat persisted exactly once and zero online ledger rows");
            void AddLines(int first,int last)=>Writes.Run(profile,store=>{
                var thread=store.ChatThreads.Single(t=>t.Label=="阿舟");
                var scope=store.ConversationScopes.Find(thread.Id)!;
                for(int i=first;i<=last;i++)
                {
                    var key=Guid.NewGuid();
                    store.ChatMessages.Add(new(key,thread.Id,i,thread.UserId,DateTimeOffset.UtcNow,null));
                    store.ChatVersions.Add(new(key,1,i==93?new string('文',8000):"分页 "+i,"我",null,null,null));
                }
                store.Entry(scope).Property(s=>s.LastSequence).CurrentValue=last;
                return true;
            });
            AddLines(5,6);
            deny=false;
            await Js("const reconnect=el('[data-reconnect]');reconnect.click();reconnect.click()");
            await expect("!!el('[data-ready]') && messages()===6 && states.includes('connecting')","chat manual reconnect fetches missed changes");
            core.WebResourceRequested-=LosePoll;
            if(negotiations!=2)throw new InvalidOperationException();
            await Js("""
                const releases=[],snapshots=[];
                window.fetch=async (p,o)=>{
                  const r=await originalFetch(p,o);
                  if(p.startsWith('/api/chat/') && p.length===46 && releases.length<2){
                    snapshots.push(await r.clone().json());
                    await new Promise(resolve=>releases.push(resolve))
                  }
                  return r
                };
                selectChat('清霜')
                """);
            await expect("releases.length===1 && snapshots[0].room.label==='清霜'","chat suspend B response");
            await Js("selectChat('阿舟')");
            await expect("releases.length===2 && snapshots[1].room.label==='阿舟' && snapshots[1].items.length===6","chat suspend A response after A B A");
            AddLines(7,94);
            for(int i=0;i<5;i++)await notify();
            await Js("releases[1]()");
            await expect("messages()===40 && !!el('[data-older]') && el('.chat-scroll').scrollWidth<=el('.chat-scroll').clientWidth+1","chat long message and final page");
            await Js("window.fetch=originalFetch;releases[0]()");
            await expect("titleChat()==='阿舟' && !!el('[data-sequence=\"94\"]') && !input()?.value","chat latest wins over delayed B and old A");
            await Js("el('.chat-scroll').scrollTop=0;window.top55=el('[data-sequence=\"55\"]').getBoundingClientRect().top;tap('[data-older]')");
            await expect("messages()===80 && Math.abs(el('[data-sequence=\"55\"]').getBoundingClientRect().top-top55)<2","chat history prepend keeps viewport");
            await Js("el('.chat-scroll').scrollTop=0");
            await expect("!!el('.jump')","chat reading away from latest");
            await Js("selectChat('清霜')");
            await expect("titleChat()==='清霜'","chat read mark saved");
            await Js("selectChat('阿舟')");
            await expect("titleChat()==='阿舟'","chat fast reentry");
            using(var state=new Store(profile.Database))
            {
                var mark=state.ChatInputs.Single(i=>i.ConversationId==state.ChatThreads.Single(t=>t.Label=="阿舟").Id);
                if(mark.Anchor!=15 || mark.AlignEnd)throw new InvalidOperationException();
            }
            await expect("Math.abs(el('[data-sequence=\"15\"]').getBoundingClientRect().top-el('.chat-scroll').getBoundingClientRect().top)<2 && !!el('.jump')","chat earlier page restored");
            await Js("tap('.jump')");
            await expect("!!el('[data-sequence=\"94\"]') && !el('.jump')","chat jump to latest");
            AddLines(95,95);
            await notify();
            await expect("""
                el('[data-sequence="95"]').getBoundingClientRect().bottom<=el('.chat-scroll').getBoundingClientRect().bottom+1 &&
                el('.chat-scroll').scrollHeight-el('.chat-scroll').clientHeight-el('.chat-scroll').scrollTop<5
                ""","chat new independent hub notification after reconnect and visible last line");
            return;
        }
        await Js("tap('nav button:nth-child(2)')");
        await Create("隐藏姓名一","清霜",true);
        await expect("el('[data-portrait] img')?.naturalWidth>0 && !el('aside')","chat current portrait");
        await Js("writeChat('你好');keyChat(true,true);keyChat(false)");
        await expect("input().value==='你好' && messages()===0","chat IME and newline protected");
        await Js("""
            const sendFetch=window.fetch;
            window.fetch=async (p,o)=>{
              const r=await sendFetch(p,o);
              if(p==='/api/chat/send')await new Promise(resolve=>window.ack=resolve);
              return r
            };
            keyChat(true);keyChat(true)
            """);
        await expect("!!window.ack && !input().readOnly && input().value==='' && el('[data-send-chat]').disabled","chat request held with independent input");
        await Js("""
            input().focus();window.trusted=0;window.edits=0;
            input().addEventListener('keydown',e=>{if(e.isTrusted)trusted++});
            input().addEventListener('input',e=>{if(e.isTrusted)edits++})
            """);
        foreach(var ch in new[]{"a","b","c"})
        {
            var web=window.Web.CoreWebView2;
            await web.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",System.Text.Json.JsonSerializer.Serialize(new{type="keyDown",key=ch,text=ch}));
            await web.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",System.Text.Json.JsonSerializer.Serialize(new{type="keyUp",key=ch}));
        }
        await expect("trusted===3 && edits===3 && input().value==='abc' && input().selectionStart===3","chat trusted WebView keyboard while awaiting receipt");
        await Js("window.fetch=sendFetch;ack()");
        await expect("messages()===2 && el('.transcript').innerText.includes('方才')","chat shortcut only once");
        await expect("input().value==='abc' && input().selectionStart===3 && !el('[data-send-chat]').disabled","chat acknowledgement preserves next draft and caret");
        await Js("writeChat('今天的雨还没停。')");
        await Js("tap('[data-send-chat]')");
        await expect("!!el('[data-chat-stop]')","chat stop visible");
        await Js("tap('[data-chat-stop]')");
        await expect("!!el('[data-chat-retry]') && messages()===3","chat stop no partial commit");
        await Js("tap('[data-chat-retry]')");
        await expect("messages()===4 && !el('[data-chat-state]')","chat retry original input only");
        await Js("writeChat('草稿甲');tap('.new-chat')");
        await expect("!!el('[data-return]') || !!el('[data-create-person]')","chat return to gallery");
        await Js("el('[data-return]')?.click()");
        await Create("隐藏姓名二","阿舟",false);
        await Js("writeChat('明天见。')");
        await Js("tap('[data-send-chat]')");
        await expect("!!el('[data-chat-stop]')","chat second conversation in flight");
        await Js("writeChat('草稿乙');selectChat('清霜')");
        await expect("input()?.value==='草稿甲' && messages()===4","chat switch during stream");
        await Js("writeChat('下雨了。')");
        await Js("tap('[data-send-chat]')");
        await expect("!!el('[data-chat-partial]')","chat streaming fragment");
        await Js("writeChat('明天还要出门吗？')");
        await Js("tap('[data-send-chat]')");
        await expect("messages()===7 && !el('[data-chat-state]') && el('.transcript').innerText.includes('还没定下来')","chat interrupt and commit latest");
        await Js("selectChat('阿舟')");
        await expect("messages()===2 && input()?.value==='草稿乙' && !el('[data-portrait]')","chat switch isolated reply and draft");
        await Js("selectChat('清霜')");
        await expect("messages()===7 && input()?.value===''", "chat return to first person");
        await Js("tap('[data-shortcut]');writeChat('草稿甲')");
        await expect("el('[data-shortcut]').innerText.startsWith('Enter')","chat preference saved");
        foreach(var size in new Size[]{new(1920,1080),new(1366,768),new(1100,650),new(1058,709),new(930,500),new(720,480)})
        {
            window.Size=size;
            await Task.Delay(200);
            await expect("""
                ['main','.shell','.conversation','.compose','[data-chat]'].every(s=>el(s).scrollWidth<=el(s).clientWidth+1) &&
                input().clientHeight>24 && el('.chat-scroll').clientHeight>75 &&
                el('[data-send-chat]').getBoundingClientRect().bottom<=innerHeight &&
                el('[data-room-title]').clientWidth>36 &&
                el('.chat-scroll').scrollHeight-el('.chat-scroll').clientHeight-el('.chat-scroll').scrollTop<5
                ""","chat layout "+size.Width);
            Console.WriteLine($"chat window={window.Size} client={window.ClientSize} dpi={window.DeviceDpi} css="+await Js("[innerWidth,innerHeight,devicePixelRatio]"));
            await Capture(size.Width.ToString());
        }
        await Js("tap('[data-toggle-art]')");
        await expect("el('[data-portrait]').clientWidth>100","chat portrait drawer");
        await Js("tap('.chat-art .row button');tap('.chat-title .compact')");
        await expect("el('.chat-list').clientWidth>120","chat narrow list");
        await Js("selectChat('清霜')");
        window.Size=new(1366,768);
        window.Web.ZoomFactor=1.25;
        await Task.Delay(200);
        await expect("el('main').scrollWidth<=el('main').clientWidth+1 && input().clientWidth>160","chat 125 percent WebView");
        await Capture("zoom");
        window.Web.ZoomFactor=1;
        await window.ChatTray();
        await expect("input()?.value==='草稿甲' && messages()===7","chat tray resume");
        await Js("""
            const real=window.fetch;
            window.fetch=(p,o)=>p==='/api/chat/input'?Promise.reject(new TypeError()):real(p,o);
            writeChat('仅供甲核对')
            """);
        await expect("el('.compose')?.innerText.includes('重试保存')","chat failed draft visible");
        var original=window.Web;
        var locked=Directory.GetFiles(Path.Combine(profile.Root,"Recovery","Private"),"*.json",SearchOption.AllDirectories).Single();
        using(var held=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            await Js("writeChat('最后未保存')");
            for(int i=0;i<100 && !File.Exists(locked+".new");i++)await Task.Delay(20);
            if(!File.Exists(locked+".new"))throw new IOException();
            await window.RecoverBrowser();
            if(window.Web!=original || !window.Ready)throw new InvalidOperationException();
            await expect("input().value==='最后未保存'","chat locked journal keeps current browser and draft");
        }
        await window.RecoverBrowser();
        if(window.Web==original)throw new InvalidOperationException();
        await Helpers();
        await expect("input()?.value==='草稿甲' && messages()===7 && el('[data-chat-copy] textarea')?.value==='最后未保存'","chat browser replacement and unconfirmed copy");
        await Js("selectChat('阿舟')");
        await expect("input()?.value==='草稿乙' && !el('[data-chat-copy]')","chat recovery copy isolated");
        await Js("selectChat('清霜')");
        await expect("!!el('[data-chat-copy]') && input()?.value==='草稿甲'","chat recovery never auto-imported");
        await Js("tap('[data-chat-copy] summary');tap('[data-chat-copy] button')");
        await expect("!el('[data-chat-copy]')","chat recovery discarded explicitly");
    }
}
