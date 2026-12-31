using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

static class ChatSmoke
{
    // 仅由隔离冒烟宿主使用。拦住下一次本机模拟传输，仍由原执行器生成、结算并持久化。
    internal sealed class TrialTransport : ICompletions
    {
        TaskCompletionSource? next,afterFirst;
        public TaskCompletionSource PauseAfterFirst()
        {
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(Interlocked.CompareExchange(ref afterFirst,gate,null)!=null)throw new InvalidOperationException();
            return gate;
        }
        public int Calls;
        internal int? LifeLines;
        public TaskCompletionSource Pause()
        {
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(Interlocked.CompareExchange(ref next,gate,null)!=null)throw new InvalidOperationException();
            return gate;
        }
        public async IAsyncEnumerable<Completion> Read(CompletionRequest plan,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if(Interlocked.Exchange(ref next,null) is {} gate)
                await gate.Task.WaitAsync(TimeSpan.FromSeconds(15),token);
            if(plan.Scenario=="life/speak" && LifeLines is int count)
            {
                LifeLines=null;
                var lines=Enumerable.Range(1,count).Select(i=>$"候选{Calls}号第{i}条").ToArray();
                yield return new(System.Text.Json.JsonSerializer.Serialize(new{lines},GroupProtocol.Wire),new(20,12,0),true);
                yield break;
            }
            var pause=Interlocked.Exchange(ref afterFirst,null);
            await foreach(var part in new MockCompletions().Read(plan,token))
            {
                yield return part;
                if(pause==null)continue;
                await pause.Task.WaitAsync(TimeSpan.FromSeconds(15),token);
                pause=null;
            }
        }
    }

    public static async Task Run(Shell window,Func<string,string,Task> expect,Profile profile,bool restart,LocalServer server)
    {
        Task<string> Js(string script)=>window.Web.ExecuteScriptAsync(script);
        async Task Capture(string name)
        {
            if(Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is not string prefix)return;
            await Task.Delay(180);
            using var output=File.Open(prefix+".chat-"+name+".png",FileMode.CreateNew);
            await window.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        async Task Overlap(bool lost)
        {
            var transport=server.TrialTest??throw new InvalidOperationException();
            var start=transport.Calls;
            var label=lost?"lost":"normal";
            var next=lost?"试聊草稿":"谢谢";
            var reply=lost?"举手之劳":"明天的事";
            await Js("tap('[data-trial-preview]')");
            await expect("!!el('[data-trial-send]:enabled')","trial overlap preview "+label);
            var gate=transport.Pause();
            try
            {
                await Js("""
                    window.overlap={posts:0,writes:0,reads:0,dialog:el('.character-trial:modal')}
                    window.fetch=async(p,o)=>{
                      const r=overlap, response=await trialFetch(p,o)
                      if(!p.startsWith('/api/character-trial/') || !response.ok)return response
                      const data=await response.clone().json()
                      if(p.endsWith('/send')){ r.posts++;r.op=JSON.parse(o.body).preview }
                      if(p.endsWith('/page')){
                        const part=data.parts.at(-1)
                        if(part?.operation===r.op && part.state==='waiting' && ++r.reads===2){
                          r.before=data.version
                          await new Promise(resolve=>r.release=resolve)
                        }else if(r.saved===data.version && data.draft===r.next)r.reconciled=true
                      }
                      if(p.endsWith('/input')){
                        r.writes++;r.saved=data;r.next=JSON.parse(o.body).text
                        if(r.lost)throw new TypeError('fixture')
                      }
                      return response
                    }
                    """ + $"\noverlap.lost={lost.ToString().ToLowerInvariant()};tap('[data-trial-send]')");
                await expect("!!overlap.release && !!el('[data-trial-input]:read-write') && !!el('[data-trial-part]:last-of-type')",
                    "trial in-flight waiting snapshot and editable input "+label);
                await Js($"typeWorld('[data-trial-input]','{next}')");
                await expect("overlap.writes===1 && overlap.saved===overlap.before+1 && (!overlap.lost || overlap.reconciled) && !el('.character-trial footer small')",
                    "trial next draft committed before releasing poll "+label);
                await Capture("overlap-"+label+"-waiting");
                gate.SetResult();
                var op=Guid.Parse((await Js("overlap.op")).Trim('"'));
                using var db=new Store(profile.Database);
                for(int i=0;!db.ModelCalls.Any(c=>c.OperationId==op && c.Stage=="finished");i++)
                {
                    if(i==100)throw new TimeoutException("trial completion");
                    await Task.Delay(50);
                }
                await Js("overlap.release()");
                await expect($$"""
                    overlap.dialog===el('.character-trial:modal') && !!el('[data-trial-preview]:enabled') &&
                    [...document.querySelectorAll('[data-trial-part]')].at(-1)?.innerText.includes('{{reply}}') &&
                    el('[data-trial-input]').value==='{{next}}' && overlap.posts===1 && overlap.writes===1
                    ""","trial same dialog completed with intact next draft "+label);
                await Capture("overlap-"+label+"-done");
                await Js("tap('[data-trial-preview]')");
                await expect($"el('[data-trial-payload]')?.innerText.includes('{next}') && overlap.writes===1 && overlap.posts===1",
                    "trial next preview uses confirmed version without rewriting "+label);
                await Js("tap('.character-trial footer button:first-child')");
                var total=lost?3:2;
                if(transport.Calls!=start+1 || db.ModelCalls.Count()!=total ||
                    db.Charges(false).Count(c=>c.State=="settled")!=total || db.Charges(true).Any() ||
                    await Js("document.querySelectorAll('[data-trial-part]').length")!=total.ToString())
                    throw new InvalidOperationException("trial overlap counts");
                Console.WriteLine($"PASS trial overlap {label} one transport, one message and one settled mock charge");
            }
            finally
            {
                gate.TrySetResult();
                await Js("window.fetch=trialFetch;window.overlap?.release?.();delete window.overlap");
            }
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
            if(art)
            {
                window.Size=new(720,480);
                await Js("tap('[data-character-trial]')");
                await expect("!!el('.character-trial:modal [data-trial-input]') && !el('.character-trial').innerText.includes('隐藏姓名')","character trial from prototype, no management name");
                await Js("""
                    const trialFetch=window.fetch
                    let lostDraft=0,lostSend=0,trialPosts=0
                    window.fetch=async(p,o)=>{
                      const response=await trialFetch(p,o)
                      if(p==='/api/character-trial/send')trialPosts++
                      if(p==='/api/character-trial/input' && response.ok && ++lostDraft===1 ||
                         p==='/api/character-trial/send' && response.ok && ++lostSend===1)
                        throw new TypeError('fixture')
                      return response
                    }
                    typeWorld('[data-trial-input]','试聊的雨')
                    """);
                await expect("!!el('[data-trial-preview]:enabled')","trial input enables preview");
                await Js("tap('[data-trial-preview]')");
                await expect("el('[data-trial-payload]')?.innerText.includes('试聊的雨') && !el('[data-trial-payload]').innerText.includes('私人资料')","trial preview isolated at 720");
                await expect("lostDraft===1","trial lost input response reconciled with one write");
                await Capture("trial-preview");
                // 测试库在业务保存索引后拒绝任务预留。清除故障前先核对无流水、无重发。
                using(var db=new Store(profile.Database))
                {
                    db.Database.ExecuteSqlRaw("CREATE TRIGGER RefuseTrial BEFORE INSERT ON ModelCalls BEGIN SELECT RAISE(ABORT,'fixture'); END;");
                    try
                    {
                        await Js("tap('[data-trial-send]')");
                        await expect("!!el('[data-trial-check]:enabled')","trial reservation fault requires read-only check");
                        await Js("tap('[data-trial-check]')");
                        await expect("el('[data-trial-input]')?.value==='试聊的雨' && el('.character-trial').innerText.includes('已回滚') && trialPosts===1",
                            "trial rollback restores original draft and leaves send manual");
                        if(db.ModelCalls.Any() || db.Charges(false).Any() || db.Charges(true).Any())throw new InvalidOperationException();
                        Console.WriteLine("PASS rejected trial has no model call or reservation");
                        await Capture("trial-rollback");
                    }
                    finally {db.Database.ExecuteSqlRaw("DROP TRIGGER RefuseTrial");}
                }
                await Js("tap('[data-trial-preview]')");
                await expect("!!el('[data-trial-send]:enabled')","trial can preview again after confirmed rollback");
                await Js("tap('[data-trial-send]');tap('[data-trial-send]')");
                await expect("lostSend===1 && !!el('[data-trial-check]:enabled')","trial lost accepted send remains uncertain");
                await Js("tap('[data-trial-check]')");
                await expect("el('[data-trial-part]')?.innerText.includes('屋檐') && !!el('[data-trial-preview]')","trial one local answer");
                await expect("trialPosts===2 && lostDraft===1 && document.querySelectorAll('[data-trial-part]').length===1",
                    "trial reconciliation no duplicate POST, message or draft");
                using(var db=new Store(profile.Database))
                    if(db.ModelCalls.Count()!=1 || db.Charges(false).Count()!=1 || db.Charges(true).Any())throw new InvalidOperationException();
                await Js("window.fetch=trialFetch;typeWorld('[data-trial-input]','明天')");
                await Overlap(false);
                await Overlap(true);
                await Js("tap('[data-trial-online]')");
                await expect("!!el('.character-trial select') && !el('[data-trial-input]').value && !el('[data-trial-part]')","trial separate empty online mode");
                await Js("tap('[data-trial-demo]')");
                await expect("el('[data-trial-input]')?.value==='试聊草稿'","trial per-mode draft");
                await Js("tap('[data-trial-close]')");
                await expect("!el('.character-trial:modal')","trial closes after input recovery");
                var index=Directory.EnumerateFiles(Path.Combine(profile.Root,"Temp"),"character-*.json").Single(f=>!f.EndsWith("locked.json"));
                using(File.Open(index,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    await Js("tap('[data-character-trial]')");
                    await expect("!!el('[data-trial-check]') && el('.character-trial').innerText.includes('解除文件占用') && !el('[data-trial-input]')",
                        "busy trial explains recovery without offering blank overwrite");
                    await Capture("trial-busy");
                }
                await Js("tap('[data-trial-check]')");
                await expect("el('[data-trial-input]')?.value==='试聊草稿' && el('[data-trial-part]')?.innerText.includes('屋檐')",
                    "unlock restores draft and completed response");
                await window.ChatTray();
                await Task.Delay(500);
                await expect("el('.character-trial:modal [data-trial-input]')?.value==='试聊草稿' && !!el('[data-trial-part]') && !!el('[data-trial-formal]:enabled')","tray retains character trial");
                await Capture("trial");
                await Js("tap('[data-trial-formal]')");
                window.Size=new(1366,768);
            }
            else await Js("tap('[data-open-chat]')");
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
            if(Directory.EnumerateFiles(Path.Combine(profile.Root,"Temp"),"character-*").Any())throw new InvalidOperationException();
            Console.WriteLine("PASS full exit removed character trial");
            await expect("titleChat()==='清霜' && input()?.value==='草稿甲' && messages()===9 && el('.transcript').innerText.includes('三钱一包') && el('[data-shortcut]').innerText.startsWith('Enter')","chat cold restart, target, messages and shortcut");
            await expect("!!el('.chat-scroll.immersive.left') && !!el('.threads [aria-label=已置顶]') && !!el('.threads [aria-label=免打扰]')","chat layout, pin and silent mode cold restart");
            await Js("selectChat('阿舟')");
            await expect("input()?.value==='草稿乙' && messages()===2","chat second draft survives restart");
            var core=window.Web.CoreWebView2;
            bool drop=true,deny=false;
            int dropped=0,failedNegotiations=0,negotiations=0;
            var fourthDenial=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var retryClock=new System.Diagnostics.Stopwatch();
            void LosePoll(object? _,CoreWebView2WebResourceRequestedEventArgs e)
            {
                var path=new Uri(e.Request.Uri).AbsolutePath;
                if(path=="/changes/negotiate"){
                    if(!deny){negotiations++;return;}
                    failedNegotiations++;
                    Console.WriteLine($"chat rejected negotiation {failedNegotiations} at {retryClock.ElapsedMilliseconds} ms");
                    if(failedNegotiations==4) fourthDenial.TrySetResult();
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
            retryClock.Start();
            drop=deny=true;
            await server.NotifyChat();
            await expect("el('.shell').dataset.connection==='reconnecting' && !el('[data-ready]')","chat poll broken, reconnecting");
            // 等实际第四次拒绝，避免把隐藏窗口计时器的调度误差当作终态。窗口保留全程超时保护。
            await fourthDenial.Task;
            await expect("!!el('[data-reconnect]') && el('.shell').dataset.connection==='disconnected' && el('[data-send-chat]').disabled","chat automatic attempts exhausted, terminal reconnect control");
            if(dropped!=2 || failedNegotiations!=4)throw new InvalidOperationException();
            Console.WriteLine($"PASS chat real disconnect polls={dropped} rejected negotiations={failedNegotiations}");
            using var db=new Store(profile.Database);
            if(db.ChatThreads.Count()!=2 || db.ChatMessages.Count()!=13 || db.Charges(true).Single().State!="settled")
                throw new InvalidOperationException();
            Console.WriteLine("PASS chat persisted exactly once and one isolated online ledger row");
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
            for(int i=0;i<5;i++)await server.NotifyChat();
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
            await Js("tap('[data-older]')");
            await expect("""
                !!el('[data-sequence="3"]') && !!el('[data-sequence="15"]') && !el('[data-sequence="94"]')
                ""","load first page while reading earlier history");
            await Js("""tap('[data-sequence="3"] [data-message-tools]')""");
            await expect("!!el('[data-delete-message]:enabled')","edit earlier page");
            await Js("tap('[data-delete-message]')");
            await expect("!!el('[data-revision-confirm]:enabled')","actual downstream impact on loaded pages");
            await Js("tap('[data-revision-confirm]')");
            await expect("""
                !el('[data-sequence="3"]') && !!el('[data-sequence="15"]') && !!el('.jump') &&
                Math.abs(el('[data-sequence="15"]').getBoundingClientRect().top-el('.chat-scroll').getBoundingClientRect().top)<2
                ""","history changed, old page purged and visible anchor preserved");
            await Js("tap('.jump')");
            await expect("!!el('[data-sequence=\"94\"]') && !el('.jump')","chat jump to latest");
            AddLines(95,95);
            await server.NotifyChat();
            await expect("""
                el('[data-sequence="95"]').getBoundingClientRect().bottom<=el('.chat-scroll').getBoundingClientRect().bottom+1 &&
                el('.chat-scroll').scrollHeight-el('.chat-scroll').clientHeight-el('.chat-scroll').scrollTop<5
                ""","chat new independent hub notification after reconnect and visible last line");
            await Js("selectChat('清霜')");
            await expect("messages()===9 && input()?.value==='草稿甲'","original chat after pagination");
            window.Size=new(930,500);
            await Js("""tap('[data-sequence="3"] [data-message-tools]')""");
            await expect("!!el('[data-delete-message]:enabled') && !el('[data-regenerate]')","user message never has regeneration");
            await Js("tap('[data-delete-message]')");
            await expect("!!el('[data-revision-confirm]:enabled')","deletion impact");
            await Js("tap('[data-revision-confirm]')");
            await expect("""
                messages()===8 && !el('[data-sequence="3"]') && !!el('[data-sequence="4"]') && input().value==='草稿甲'
                ""","delete middle input keeps following messages and draft");
            await Js("tap('[data-chat-settings]')");
            await expect("!!el('[data-retired]')","retired records control");
            await Js("tap('[data-retired]')");
            await expect("el('.retired')?.innerText.includes('今天的雨')","read-only retired history");
            await Capture("retired");
            await Js("tap('[aria-label=关闭会话设置]');tap('[data-mode]')");
            await expect("el('[data-chat-model]')?.options.length===3 && input()?.value==='在线下一条'","online draft independent after deletion");
            await Js("tap('[data-request]');const livePicker=el('[data-chat-model]');livePicker.selectedIndex=2;livePicker.dispatchEvent(new Event('change'));tap('[data-use-model]')");
            await expect("el('[data-request]')?.innerText.includes('counter') && !!el('[data-estimate]')","reuse current provider grant, fresh quote");
            await Js("""
                tap('[data-request-close]');tap('[data-sequence="9"] [data-message-tools]')
                """);
            await expect("!!el('[data-regenerate]:enabled')","online regenerate available after authorized input");
            await Js("tap('[data-regenerate]')");
            await expect("""
                !!el('.request-sheet:modal [data-chat-preview]') && el('[data-chat-preview]').innerText.includes('这药怎么卖') &&
                !/一包|在线下一条|草稿甲/.test(el('[data-chat-preview]').innerText)
                ""","regeneration previews only original input without previous reply or drafts");
            var payload=System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
                await Js("JSON.parse(el('[data-chat-preview] pre').innerText)"));
            await Js("tap('[data-request-close]');tap('[data-send-chat]')");
            await expect("!!el('[data-confirm-cost]') && input()?.value==='在线下一条'","online regeneration preserves draft during separate fee review");
            File.WriteAllText(Path.Combine(profile.Root,"Temp","allow-regeneration"),"fixture");
            await Js("tap('[data-confirm-cost]');tap('[data-confirm-cost]')");
            await expect("!!el('[data-compare]') && messages()===8 && input()?.value==='在线下一条'","online candidate remains unadopted");
            var post=System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
                File.ReadAllText(Path.Combine(profile.Root,"Temp","regeneration-post.json")));
            if(!System.Text.Json.JsonElement.DeepEquals(payload,post.GetProperty("body")))throw new InvalidOperationException();
            Console.WriteLine("PASS exact regeneration POST");
            window.Size=new(720,480);
            await Js("tap('[data-compare]')");
            await expect("el('[data-alternative]')?.innerText.includes('一包三钱') && !!el('[data-discard]:enabled')","online comparison at minimum");
            await Capture("paid-candidate");
            await Js("tap('[data-discard]')");
            await expect("!el('[data-compare]') && !el('[data-chat-partial]') && el('.transcript').innerText.includes('三钱一包')","discard paid candidate, retain original");
            using var paid=new Store(profile.Database);
            if(paid.Charges(true).Count(c=>c.State=="settled")!=2)throw new InvalidOperationException();
            Console.WriteLine("PASS exactly two settled online charges including discarded regeneration");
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
        window.Size=new(720,480);
        await expect("""
            input().clientHeight>24 && el('.chat-scroll').clientHeight>75 &&
            el('[data-chat-retry]').getBoundingClientRect().bottom<=el('.chat-scroll').getBoundingClientRect().bottom+1 &&
            el('[data-chat-retry]').getBoundingClientRect().top>=el('.chat-scroll').getBoundingClientRect().top-1
            ""","retry action in message viewport");
        await Capture("narrow-retry");
        window.Size=new(1366,768);
        await Js("tap('[data-chat-retry]')");
        await expect("messages()===4 && !el('[data-chat-state]')","chat retry original input only");
        window.Size=new(720,480);
        await Js("""tap('[data-sequence="2"] [data-message-tools]')""");
        await expect("!!el('[data-regenerate]:enabled')","message controls on existing response");
        var simulation=server.TrialTest??throw new InvalidOperationException();
        int calls=simulation.Calls,charges,onlineCharges,tasks;
        using(var before=new Store(profile.Database))
        {
            charges=before.Charges(false).Count();
            onlineCharges=before.Charges(true).Count();
            tasks=before.ModelCalls.Count();
        }
        const string alternative="（轻轻点头）我听到了。让我再想一想。";
        var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(alternative)));
        string CandidateStatus()
        {
            using var state=new Store(profile.Database);
            var regen=state.ChatRegenerations.SingleOrDefault();
            var turn=regen==null?null:state.ChatTurns.Find(regen.TurnId);
            var call=turn?.TaskId is Guid task?state.ModelCalls.Find(task):null;
            using var receipt=System.Text.Json.JsonDocument.Parse(call?.Receipt??"{}");
            var root=receipt.RootElement;
            bool complete=root.TryGetProperty("BodyHash",out var hash) && hash.GetString()==digest;
            return $"request={turn!=null} stage={call?.Stage} result={call?.ResultState} full={complete} "+
                $"saved={(root.TryGetProperty("SavedChars",out var saved)?saved.ToString():"-")} "+
                $"charge={(call==null?"-":state.Charges(false).Find(call.ChargeId)?.State)} "+
                $"messages={state.ChatMessages.Count()} calls={simulation.Calls-calls} "+
                $"history={(turn==null?null:state.ChatThreads.Find(turn.ConversationId)?.History)} "+
                $"versions={(regen==null?0:state.ChatVersions.Count(v=>v.MessageId==regen.MessageId))} "+
                $"tasksDelta={state.ModelCalls.Count()-tasks} chargesDelta={state.Charges(false).Count()-charges} "+
                $"onlineDelta={state.Charges(true).Count()-onlineCharges}";
        }
        void VerifyCandidate(bool adopted)
        {
            using var state=new Store(profile.Database);
            var regen=state.ChatRegenerations.Single();
            var turn=state.ChatTurns.Find(regen.TurnId)!;
            var call=state.ModelCalls.Find(turn.TaskId)!;
            using var receipt=System.Text.Json.JsonDocument.Parse(call.Receipt!);
            if(simulation.Calls!=calls+1 || state.ModelCalls.Count()!=tasks+1 || state.Charges(false).Count()!=charges+1 ||
                state.Charges(true).Count()!=onlineCharges || state.Charges(false).Find(call.ChargeId)?.State!="settled" ||
                call.Stage!="finished" || call.ResultState!=(adopted?"applied":"candidate") ||
                receipt.RootElement.GetProperty("BodyHash").GetString()!=digest ||
                state.ChatMessages.Count(m=>m.ConversationId==turn.ConversationId)!=4 ||
                state.ChatThreads.Find(turn.ConversationId)!.History!=(adopted?1:0) ||
                state.ChatVersions.Count(v=>v.MessageId==regen.MessageId)!=(adopted?2:1))
                throw new InvalidOperationException(CandidateStatus());
            Console.WriteLine("journal-verified "+CandidateStatus());
            Console.WriteLine("PASS regeneration full receipt and one settlement "+(adopted?"after adoption":"before adoption"));
        }
        // 只观察隔离页面。脚本动作必须显式成功，不能把 WebView 返回的 null 当成已点击。
        async Task ActionOnce(string action)
        {
            var value=await Js("(()=>{try{"+action+";return true}catch(e){return {error:e.name}}})()");
            if(value!="true")
            {
                Console.Error.WriteLine("candidate action "+value);
                throw new InvalidOperationException("candidate action");
            }
        }
        async Task FailureEvidence()
        {
            try {Console.Error.WriteLine("FAIL candidate "+await Js("window.regenProbe?.snapshot()"));}
            catch(Exception e){Console.Error.WriteLine("snapshot "+e.GetType().Name);}
            try {Console.Error.WriteLine(CandidateStatus());}
            catch(Exception e){Console.Error.WriteLine("status "+e.GetType().Name);}
            try
            {
                var prefix=Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW")??Path.Combine(profile.Root,"Temp","smoke");
                using var output=File.Open(prefix+".comparison.failure.png",FileMode.CreateNew);
                await window.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
            }
            catch(Exception e){Console.Error.WriteLine("capture "+e.GetType().Name);}
        }
        var pause=simulation.PauseAfterFirst();
        try
        {
            using var script=new StreamReader(typeof(ChatSmoke).Assembly.GetManifestResourceStream("DreamFlow.RegenerationProbe.js")!);
            if(await Js(script.ReadToEnd())!="true")throw new InvalidOperationException("regeneration probe installation");
            await ActionOnce("tap('[data-regenerate]')");
            await SmokeCheck.Expect(window.Web,"journal-start","regeneration first frame through live page",
                """read:regenProbe.read,original:messages()===4,partial:el('[data-chat-partial]')?.innerText==='（轻轻'""",
                CandidateStatus,details:"regenProbe.snapshot()");
            // 发起第二次 GET 后立即放行，保留查询与后续帧的交错。
            await ActionOnce("regenProbe.query()");
            pause.SetResult();
            await SmokeCheck.Expect(window.Web,"journal-candidate","candidate leaves current response in place",
                """
                refreshed:regenProbe.refreshed,returned:regenProbe.candidate,compare:!!el('[data-compare]'),
                four:messages()===4,original:el('.transcript').innerText.includes('方才'),
                full:el('[data-chat-partial]')?.innerText==='（轻轻点头）我听到了。让我再想一想。'
                """,CandidateStatus,details:"regenProbe.snapshot()");
            await ActionOnce("regenProbe.stopPages()");
            VerifyCandidate(false);
            await ActionOnce("regenProbe.compare()");
            await SmokeCheck.Expect(window.Web,"journal-compare","candidate comparison usable at 720",
                """
                clicked:details.clicks===1,dialog:!!el('dialog[aria-label="消息与版本"][open]'),
                sent:details.started===1,returned:details.returned===1,target:details.matched && details.pageMatches,
                current:details.version,idle:!details.busy,unlocked:details.locked===false,
                present:!!el('[data-adopt]'),enabled:!!el('[data-adopt]:enabled'),
                text:el('[data-alternative]')?.innerText.includes('轻轻')===true,
                full:el('[data-alternative]')?.innerText==='（轻轻点头）我听到了。让我再想一想。',
                bottom:!!details.box && details.box[3]<innerHeight,
                bounds:!!details.box && details.box[0]>=0 && details.box[1]>=0 && details.box[2]<=innerWidth
                """,CandidateStatus,details:"regenProbe.snapshot()");
            await ActionOnce("regenProbe.stopVersions()");
            await Capture("candidate");
            await ActionOnce("tap('[data-adopt]')");
            await expect("!!el('[data-impact]') && !!el('[data-revision-confirm]')","grouped impact before adoption");
            await Capture("impact");
            await ActionOnce("tap('[aria-label=关闭版本]');tap('[data-compare]')");
            await expect("!!el('[data-adopt]:enabled') && !el('[data-impact]') && messages()===4","cancel impact preserves original and candidate");
            await ActionOnce("tap('[data-adopt]')");
            await expect("!!el('[data-revision-confirm]:enabled')","impact recomputed");
            await ActionOnce("tap('[data-revision-confirm]');tap('[data-revision-confirm]')");
            await expect("messages()===4 && !el('[data-compare]') && el('.transcript').innerText.includes('轻轻') && !el('.transcript').innerText.includes('方才')","adopt once at same sequence");
            VerifyCandidate(true);
            await ActionOnce("""tap('[data-sequence="2"] [data-message-tools]')""");
            await expect("el('dialog[aria-label=消息与版本]')?.innerText.includes('方才') && el('dialog[aria-label=消息与版本]')?.innerText.includes('第 2 版')","read authorized original");
            await ActionOnce("if(regenProbe.errors.length)throw Error()");
        }
        catch(Exception e)
        {
            Console.Error.WriteLine("comparison step "+e.GetType().Name);
            await FailureEvidence();
            throw;
        }
        finally
        {
            pause.TrySetResult();
            await ActionOnce("window.regenProbe?.dispose()");
        }
        await Js("tap('[aria-label=关闭版本]');tap('[data-chat-settings]')");
        await expect("!!el('[data-pin]')","chat display control");
        await Js("tap('[data-align-left]');tap('[data-immersive]');tap('[data-pin]');tap('[data-mute]');tap('[data-apply-display]')");
        await expect("!!el('.chat-scroll.immersive.left .action') && getComputedStyle(el('.speech.mine')).flexDirection==='row' && !!el('.threads [aria-label=已置顶]')","immersive action, left layout, pin applied");
        await Capture("immersive");
        window.Size=new(1366,768);
        await Js("writeChat('草稿甲');tap('.new-chat')");
        await expect("!!el('[data-return]') || !!el('[data-create-person]')","chat return to gallery");
        await Js("el('[data-return]')?.click()");
        await Create("隐藏姓名二","阿舟",false);
        await Js("writeChat('明天见。')");
        await Js("tap('[data-send-chat]')");
        await expect("!!el('[data-chat-stop]')","chat second conversation in flight");
        await Js("writeChat('草稿乙');selectChat('清霜')");
        await expect("input()?.value==='草稿甲' && messages()===4","chat switch during stream");
        ChatThread interruptRoom;
        using(var state=new Store(profile.Database))
            interruptRoom=state.ChatThreads.Single(t=>t.Label=="清霜");
        await Js("writeChat('下雨了。')");
        await Js("tap('[data-send-chat]')");
        await expect("!!el('[data-chat-partial]')","chat streaming fragment");
        await Js("writeChat('明天还要出门吗？')");
        var interruptClock=System.Diagnostics.Stopwatch.StartNew();
        await Js("tap('[data-send-chat]')");
        try { await InterruptSmoke.Verify(profile,interruptRoom,interruptClock,expect); }
        catch(Exception error)
        {
            Console.Error.WriteLine($"FAIL interrupt {interruptClock.ElapsedMilliseconds}ms {error.GetType().Name}");
            await Capture("interrupt-failure");
            throw;
        }
        await expect("!!el('[data-unread]')","off-screen reply is unread");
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
            Console.WriteLine($"chat window={window.Size} client={window.ClientSize} dpi={window.DeviceDpi} zoom={window.Web.ZoomFactor} css="+await Js("[innerWidth,innerHeight,devicePixelRatio]"));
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
        await Js("tap('[data-mode]')");
        await expect("el('[data-request]')?.innerText.includes('尚未选择')","online empty configuration");
        await expect("el('[data-ledger]')?.innerText.includes('在线账本')","online ledger shortcut");
        await Capture("no-model");
        var vault=new WindowsCredentials(profile);
        var catalog=new ModelCatalog(profile,vault);
        var provider=catalog.Save(new(Guid.Empty,Guid.Empty,new("离线验收","https://chat.invalid/v1",[
            new("merchant",8192,512,1,true,false,true,"priced","CNY",1,6,null,""),
            new("counter",8192,512,1,true,false,true,"priced","CNY",2,6,null,"")])));
        var row=catalog.List().Single(p=>p.Id==provider);
        catalog.Bind(provider,row.Revision,vault.Protect(row.Spec.Address,Guid.NewGuid().ToString("N")));
        await Js("tap('[data-mode]')");
        await expect("input()?.value==='草稿甲'","demo draft isolated");
        await expect("el('[data-ledger]')?.innerText.includes('模拟账本')","demo ledger shortcut");
        await Js("tap('[data-mode]');");
        await expect("el('[data-chat-model]')?.options.length===3","online model available");
        await Js("tap('[data-request]');const picker=el('[data-chat-model]');picker.selectedIndex=1;picker.dispatchEvent(new Event('change'));tap('[data-use-model]')");
        await expect("!!el('[data-chat-allow]:enabled')","review target before enabling");
        await Capture("scope");
        await Js("tap('[data-chat-allow]')");
        await expect("!el('.request-sheet[open]') && el('[data-request]').innerText.includes('已授权')","limited scope confirmed");
        await Js("writeChat('这药怎么卖？')");
        await expect("!!el('[data-estimate]')","preview token and price");
        await Js("tap('[data-request]')");
        await expect("el('[data-chat-preview]')?.innerText.includes('这药怎么卖') && !/草稿甲|私人资料|隐藏/.test(el('.request-sheet').innerText)","private request details, no demo draft");
        await Js("el('[data-chat-preview]').scrollIntoView()");
        await Capture("preview");
        await Js("tap('[data-request-close]')");
        // 保留首次和最终判断帧，避免调整窗口时误读上个尺寸。仅记录几何和布尔值。
        async Task PreviewLayout(string label)
        {
            var client=window.ClientSize;
            var scale=(window.DeviceDpi/96.0*window.Web.ZoomFactor).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await Js("window.previewFrames={count:0}");
            try
            {
                await expect($$"""
                    (()=>{
                      const estimate=el('[data-estimate]'), compose=el('.compose'), messages=el('.chat-scroll')
                      const rect=s=>el(s).getBoundingClientRect(), price=estimate?.getBoundingClientRect()
                      const bottom=rect('[data-send-chat]').bottom, delta=compose.scrollWidth-compose.clientWidth
                      const visible=!!price && price.width>0 && price.height>0 && price.top>=0 && price.bottom<=innerHeight &&
                        estimate.contains(document.elementFromPoint(price.x+price.width/2,price.y+price.height/2))
                      // CSS 视口与物理客户区分别取整，允许各自一个像素的量化误差。
                      const sized=Math.abs(devicePixelRatio-{{scale}})<0.001 &&
                        Math.abs(innerWidth*devicePixelRatio-{{client.Width}})<=1+devicePixelRatio &&
                        Math.abs(innerHeight*devicePixelRatio-{{client.Height}})<=1+devicePixelRatio
                      const frame={css:[innerWidth,innerHeight,devicePixelRatio],sized,estimate:!!estimate,visible,
                        width:[compose.scrollWidth,compose.clientWidth,delta],fits:delta<=1,bottom,inside:bottom<=innerHeight,
                        messages:messages.clientHeight,tall:messages.clientHeight>65,title:rect('.chat-title').height,
                        request:rect('.request-line').height,compose:rect('.compose').height,wrap:rect('.input-wrap').height,
                        input:input().clientHeight,focused:document.activeElement===input(),priceFits:estimate?.scrollWidth<=estimate?.clientWidth}
                      previewFrames.first??=frame
                      previewFrames.last=frame
                      previewFrames.count++
                      return sized && frame.estimate && visible && frame.priceFits && frame.fits && frame.inside && frame.tall
                    })()
                    """,label);
            }
            finally
            {
                Console.WriteLine($"preview window={window.Size} client={client} dpi={window.DeviceDpi} zoom={window.Web.ZoomFactor} "+
                    await Js("previewFrames"));
            }
        }
        foreach(var size in new Size[]{new(1920,1080),new(1366,768),new(1100,650),new(1058,709),new(930,500),new(720,480)})
        {
            window.Size=size;
            await PreviewLayout("online preview fits "+size.Width);
            await Capture("online-"+size.Width);
        }
        window.Size=new(1366,768);
        window.Web.ZoomFactor=1.25;
        await PreviewLayout("online enlarged preview after restoring window");
        await expect("el('.chat-scroll').scrollHeight-el('.chat-scroll').clientHeight-el('.chat-scroll').scrollTop<5","online zoom follows last message");
        await expect("el('.compose').scrollWidth<=el('.compose').clientWidth+1 && input().clientWidth>160","online preview 125% zoom");
        await Capture("online-zoom");
        window.Web.ZoomFactor=1;
        window.Size=new(720,480);
        await Js("""
            input().focus()
            writeChat('第一行\n第二行\n第三行\n第四行')
            """);
        await PreviewLayout("online multiline after shrinking again");
        await expect("input().scrollHeight>input().clientHeight && el('.chat-scroll').scrollHeight-el('.chat-scroll').clientHeight-el('.chat-scroll').scrollTop<5","multiline scroll and last message anchor");
        await Capture("multiline");
        await Js("el('.chat-scroll').scrollTop=0");
        await expect("!!el('.compose .jump')","reading history unpins chat");
        window.Size=new(930,500);
        await PreviewLayout("online resize while reading history");
        await expect("!!el('.compose .jump') && el('.chat-scroll').scrollTop<5","resize preserves history reading");
        await Js("tap('.compose .jump')");
        await expect("!el('.compose .jump')","return to latest message");
        window.Size=new(720,480);
        await Js("writeChat('这药怎么卖？')");
        await expect("!!el('[data-send-chat]:enabled') && !!el('[data-estimate]')","quote restored after multiline");
        await Js("""
            const modelLabel=el('[data-request] b'), shortLabel=modelLabel.textContent
            modelLabel.textContent+='-long-model-name'.repeat(5)
            """);
        await expect("""
            modelLabel.clientWidth>0 && modelLabel.scrollWidth>modelLabel.clientWidth &&
            el('[data-estimate]').scrollWidth<=el('[data-estimate]').clientWidth &&
            el('.compose').scrollWidth<=el('.compose').clientWidth+1
            ""","long model label leaves full quote visible");
        await Capture("long-model");
        await Js("modelLabel.textContent=shortLabel;tap('[data-request]')");
        await expect("!!el('.request-sheet:modal [data-chat-preview]')","request details reachable at minimum size");
        await Js("tap('[data-request-close]')");
        await Js("tap('[data-send-chat]')");
        await expect("el('[data-send-result]')?.innerText.includes('预算不足') && input()?.value==='这药怎么卖？'","online zero budget refusal");
        await Capture("budget");
        var ledger=new Billing(profile,online:true);
        ledger.Configure(new(Guid.Empty,"CNY",null,1,2,0,0));
        await Js("tap('[data-request]');tap('[data-recheck]')");
        await expect("!!el('[data-estimate]')","fresh quote after budget change");
        await Js("tap('[data-request-close]');tap('[data-send-chat]')");
        await expect("!!el('[data-cancel-cost]')","online extra cost is a separate decision");
        await Capture("cost");
        await Js("tap('[data-cancel-cost]')");
        await expect("input()?.value==='这药怎么卖？' && !!el('[data-estimate]')","cost cancellation retains input");
        await PreviewLayout("minimum preview after cost cancellation");
        window.Size=new(1366,768);
        // 后端已经先后完成两个请求，前端先收到 B，再收到 A。与服务端构建逆序是两个不同的窗口。
        await Js("""
            const previewFetch=window.fetch, deferredPreviews=[], delivered=[];
            let currentPreview;
            window.fetch=async (p,o)=>{
              const r=await previewFetch(p,o);
              if(p!=='/api/chat/preview' || !r.ok)return r;
              const data=await r.json(), text=JSON.parse(o.body).text;
              if(text==='延迟的旧报价' || text==='延迟的错误'){
                await new Promise(resume=>deferredPreviews.push({resume,data}));
                delivered.push(text);
                return {ok:text!=='延迟的错误',json:async()=>text==='延迟的错误'?{error:'旧请求错误'}:data}
              }
              if(text==='这药怎么卖？')currentPreview=data;
              return {ok:true,json:async()=>data}
            };
            writeChat('延迟的旧报价')
            """);
        await expect("deferredPreviews.length===1","server completed A before delivery");
        await Js("writeChat('延迟的错误')");
        await expect("deferredPreviews.length===2","second response held for stale error");
        await Js("writeChat('');tap('[data-request]');picker.selectedIndex=2;picker.dispatchEvent(new Event('change'))");
        await expect("!!el('[data-use-model]:enabled')","apply new model after old previews");
        await Js("tap('[data-use-model]')");
        await expect("el('[data-request]')?.innerText.includes('counter') && !!el('[data-chat-relation]')","B model selected");
        await Js("const relation=el('[data-chat-relation]');relation.value='初识';relation.dispatchEvent(new Event('change'))");
        await expect("!!el('[data-chat-allow]:enabled')","scope change enabled");
        await Js("tap('[data-chat-allow]')");
        await expect("!el('.request-sheet[open]') && el('[data-request]').innerText.includes('已授权')","B new scope authorized");
        await Js("writeChat('这药怎么卖？')");
        await expect("currentPreview?.payload.model==='counter' && !!el('[data-estimate]') && !!el('[data-send-chat]:enabled')","B delivered before A");
        await Js("deferredPreviews.forEach(x=>x.resume());tap('[data-request]')");
        await expect("""
            delivered.length===2 && input().value==='这药怎么卖？' && el('[data-request]').innerText.includes('counter') &&
            el('[data-estimate]')?.innerText.includes(String(currentPreview.quote.estimate)) &&
            deferredPreviews.every(x=>x.data.id!==currentPreview.id && x.data.quote.estimate!==currentPreview.quote.estimate) &&
            el('[data-chat-preview]')?.innerText.includes('双方关系：初识') && !el('.request-sheet [role=alert]') &&
            JSON.stringify(JSON.parse(el('[data-chat-preview] pre').innerText))===JSON.stringify(currentPreview.payload)
            ""","delayed A and old error preserve B text, model, materials, price and parameters");
        await Capture("reverse");
        await Js("window.fetch=previewFetch;tap('[data-request-close]');tap('[data-send-chat]')");
        await expect("!!el('[data-confirm-cost]')","new expense review");
        await Js("""

            const onlineFetch=window.fetch,attempts=[],queries=[];
            window.fetch=async(p,o)=>{
              const r=await onlineFetch(p,o);
              if(p==='/api/chat/send'){attempts.push(o.body);return new Response('{}',{status:500})}
              if(p==='/api/chat/status')queries.push(o.body);
              return r
            };
            tap('[data-confirm-cost]');tap('[data-confirm-cost]')
            """);
        await expect("el('[data-send-chat]').innerText.includes('核对发送') && messages()===9 && el('.transcript').innerText.includes('三钱一包')","online lost 500 after one real local commit");
        await Js("writeChat('在线下一条');tap('[data-send-chat]')");
        await expect("attempts.length===1 && queries.length===1 && attempts[0]===queries[0] && input().value==='在线下一条' && el('[data-live-usage]')?.innerText.includes('42 入 / 5 出')","online status only, next draft and meter");
        await expect("JSON.parse(attempts[0]).preview===currentPreview.id","send uses B preview id");
        var expected=System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(await Js("currentPreview"));
        var actual=System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
            File.ReadAllText(Path.Combine(profile.Root,"Temp","chat-post.json")));
        if(actual.GetProperty("address").GetString()!="https://chat.invalid/v1/chat/completions" ||
            !System.Text.Json.JsonElement.DeepEquals(expected.GetProperty("payload"),actual.GetProperty("body")))
            throw new InvalidDataException();
        Console.WriteLine("PASS B exact private POST URI and full payload on memory transport");
        await Capture("settled");
        await Js("window.fetch=onlineFetch;tap('[data-mode]')");
        await expect("input()?.value==='草稿甲'","local text restored after preview");
    }
}
