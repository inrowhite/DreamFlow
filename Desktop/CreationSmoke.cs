using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DreamFlow;

static class CreationSmoke
{
    public static async Task Run(Form window,WebView2 web,Func<string,string,Task> expect)
    {
        Task<string> Js(string script)=>web.ExecuteScriptAsync(script);
        async Task Capture(string stage)
        {
            if(Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is not string prefix) return;
            await Task.Delay(200);
            using var output=File.Open(prefix+".creation-"+stage+".png",FileMode.CreateNew);
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
        }
        async Task CheckAction(string selector,string stage)
        {
            await expect($$"""
                (()=>{const b=el('[data-actions] {{selector}}'),panel=el('.studio');
                  if(!b || !panel)return false;
                  const r=b.getBoundingClientRect(),p=panel.getBoundingClientRect();
                  return r.width>0 && r.height>0 && r.top>p.top && r.bottom<=p.bottom && r.right<=p.right &&
                    b.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)) &&
                    el('.helper').getBoundingClientRect().bottom<=el('[data-actions]').getBoundingClientRect().top+1
                })()
                ""","visible action "+stage);
        }
        async Task Send()
        {
            await expect("!!el('[data-proof]') && !el('[data-proof] [role=alert]')","creation preview ready");
            await Js("el('[data-cost]')?.click()");
            await expect("!!el('[data-start]:enabled')","explicit creative confirmation");
            await CheckAction("[data-start]","send preview");
            await Js("tap('[data-start]')");
        }
        async Task Layout(string name)
        {
            await Task.Delay(180);
            await expect("""
                ['.studio','.paper','.helper','.assistant','.assistant-head','[data-actions]'].every(s=>el(s).scrollWidth<=el(s).clientWidth+1) &&
                el('[data-formal]').getBoundingClientRect().bottom<innerHeight
                ""","creative layout "+name);
            await CheckAction(".primary",name);
            Console.WriteLine($"Layout {name} {window.Width}x{window.Height} dpi={window.DeviceDpi} zoom={web.ZoomFactor} css="+await Js("[innerWidth,innerHeight,devicePixelRatio]"));
            await Capture(name);
        }
        window.Size=new(1366,768);
        await Js("window.originalCards=document.querySelectorAll('[data-card]').length");
        await Js("tap('[data-ai-person]')");
        await expect("!!el('.studio[open] [data-idea]')","one line assistant");
        await Js("typeWorld('[data-idea]','一个外冷内热、背负灭门之仇的女剑仙。');addArt('drop')");
        await expect("el('.studio img')?.naturalWidth>0 && !!el('[data-paths]:enabled')","creative draft portrait");
        await expect("cancelArt() && !!el('.studio:modal [data-leave]:enabled')","cancel picker keeps creative draft open");
        await Layout("start");
        await Js("tap('[data-direct]')");
        await expect("el('[data-proof]')?.innerText.includes('生成角色档案') && !!el('[aria-label=返回修改]:enabled')","skip directions to preview a full draft");
        await Js("tap('[aria-label=返回修改]')");
        await expect("!!el('[data-paths]:enabled') && !el('[data-records]')","return from preview never starts a task");
        await Js("tap('[data-paths]')");
        await Send();
        await expect("document.querySelectorAll('[data-path]:enabled').length===3","three choices in one call");
        await Js("tap('[data-path=a]')");
        await expect("el('[data-fuse]:enabled')?.innerText.includes('选择此创作方向') && !el('[data-all]')","single direction separate from filling");
        await Js("tap('[data-path=c]')");
        await expect("!!el('[data-fuse]:enabled') && document.querySelectorAll('[data-path]:checked').length===2 && el('[data-fuse]').innerText.includes('融合')","two selected directions");
        await Js("el('.helper').scrollTop=el('.helper').scrollHeight");
        await CheckAction("[data-fuse]","long direction list");
        await Capture("directions");
        await Js("tap('[data-fuse]')");
        await expect("el('[data-focus-text]')?.value.includes('守渡人') && el('[data-focus-text]').value.includes('无名说书客')","direction fusion");
        await expect("!!el('[data-direct]:enabled')","ready to generate selected route");
        await expect("""
            el('[data-direct].primary')?.innerText.includes('生成角色档案') &&
            el('[data-paths].secondary')?.innerText.includes('细化') && !el('[data-section=basic] textarea').value &&
            el('.steps [aria-current=step]')?.innerText.includes('生成档案') && !el('[data-all]') && !el('[data-proof]')
            ""","direction does not fill fields or start generation");
        await Capture("selected");
        await Js("typeWorld('[data-focus-text]','我手改了渡口的结局');tap('[data-records]')");
        await expect("el('[data-record=Directions]')?.innerText.includes('已选用') && !el('[data-record=Directions]').innerText.includes('已填入')","history labels directions accurately");
        await Js("tap('[data-record=Directions]')");
        await expect("document.querySelectorAll('[data-path]:enabled').length===3 && el('.result').innerText.includes('制图师')","reopen all three original directions");
        await Js("tap('[data-path=b]')");
        await expect("el('[data-fuse]:enabled')?.innerText.includes('改选')","history permits a new selection");
        await Js("tap('[data-fuse]')");
        await expect("el('.choice[open] blockquote')?.innerText==='我手改了渡口的结局'","warn before replacing edited direction");
        await Capture("replace");
        await Js("tap('[data-cancel-choice]')");
        await expect("!el('.choice[open]') && el('[data-path=b]').checked","cancel retains selection");
        await Js("tap('[data-fuse]');tap('[data-confirm-choice]')");
        await expect("!!el('[data-leave]:enabled') && el('[data-focus-text]')?.value.includes('制图师') && el('[data-records]').innerText.includes('1') && !el('.pending') && !el('[data-section=basic] textarea').value","changed direction without another call or field writes");
        await Js("tap('[data-leave]')");
        await expect("!!el('[data-resume]') && !el('.studio')","keep direction draft");
        await Js("tap('[data-resume]')");
        await expect("!!el('[data-records]') && el('[data-focus-text]')?.value.includes('制图师') && !el('.pending')","reopen draft without resurfacing applied directions");
        await Js("tap('[data-records]')");
        await expect("el('[data-record=Directions]')?.innerText.includes('方向二')","history records latest selection");
        await Js("tap('[data-record=Directions]')");
        await expect("!!el('[data-path=c]:enabled')","old options remain selectable");
        await Js("tap('[data-path=a]')");
        await expect("!!el('[data-path=a]:checked') && !!el('[data-fuse]:enabled')","first historical option selected");
        await Js("tap('[data-path=c]')");
        await expect("el('[data-fuse]:enabled')?.innerText.includes('融合')","combine original directions again");
        await Js("tap('[data-fuse]');tap('[data-confirm-choice]')");
        await expect("el('[data-focus-text]')?.value.includes('守渡人') && el('[data-focus-text]').value.includes('无名说书客') && !!el('[data-scope]:enabled')","restore fused directions");
        await Js("tap('[data-scope]')");
        await expect("!!el('.scope')","scope opened");
        await Js("el('.helper').scrollTop=el('.helper').scrollHeight");
        window.Size=new(930,500);
        await Layout("scope");
        await CheckAction("[data-direct]","expanded scope");
        window.Size=new(1366,768);
        await Js("tap('[data-direct]')");
        await Send();
        await expect("document.querySelectorAll('[data-diff]').length===8 && !!el('[data-adopt=history]:enabled')","seven sections and name diff");
        await expect("el('[data-all]')?.innerText.includes('全部填入角色档案') && el('.steps [aria-current=step]')?.innerText.includes('预览填入')","fill only after draft generation");
        await Capture("review");
        await Js("tap('[data-adopt=history]')");
        await expect("!!el('[data-leave]:enabled') && el('[data-section=history] textarea').value.includes('旧渡口') && !el('[data-name]').value && !el('[data-adopt=history]')","accept only history");
        await expect("el('[data-section=history]').open && el('[data-section=history] textarea').getBoundingClientRect().top<innerHeight","reveal filled section on paper");
        await Js("el('[data-section=history]').open=true;typeWorld('[data-section=history] textarea','采纳后手改的经历')");
        await expect("el('[data-undo]:enabled')?.innerText.includes('对照')","later edit switches undo to comparison");
        await Js("tap('[data-undo]')");
        await expect("el('.choice[open] blockquote')?.innerText==='原为空白' && el('[data-section=history] textarea').value==='采纳后手改的经历'","comparison preserves later edit");
        await Js("tap('.choice[open] button');tap('[data-leave]')");
        await expect("!!el('[data-resume]') && !el('.studio')","leave with local manuscript");
        await Js("tap('[data-resume]')");
        await expect("!!el('[data-all]:enabled') && el('[data-section=history] textarea').value==='采纳后手改的经历' && el('.studio img')?.naturalWidth>0",
            "reopen persisted art draft and pending diff");
        await Js("el('[data-section=history]').open=true;el('[data-all]').scrollIntoView({block:'center'})");
        foreach(var size in new Size[]{new(1920,1080),new(1100,650),new(1058,709),new(930,500),new(720,480)})
        {
            window.Size=size;
            await Layout($"{size.Width}x{size.Height}");
        }
        window.Size=new(930,650);
        await Layout("narrow");
        window.Size=new(1100,500);
        await Layout("low");
        window.Size=new(1366,768);
        var zoom=web.ZoomFactor;
        try
        {
            web.ZoomFactor=1.25;
            await Layout("zoom125");
            Console.WriteLine("Creation zoom=1.25 web="+await Js("devicePixelRatio"));
            window.Size=new(720,480);
            await Layout("compact");
            await Js("tap('[data-toggle-assistant]')");
            await expect("el('.paper').clientHeight>0 && el('[data-section=history] textarea').value==='采纳后手改的经历'","compact switch to paper");
            await Js("tap('[data-toggle-assistant]')");
            await CheckAction("[data-all]","compact back to assistant");
            window.Size=new(1366,768);
        }
        finally {web.ZoomFactor=zoom;}
        await Js("tap('[data-all]')");
        await expect("!!el('[data-formal]:enabled') && el('[data-name]').value==='陆照微' && el('[data-section=history] textarea').value==='采纳后手改的经历'","all remaining preserve later edits");
        await expect("el('.steps [aria-current=step]')?.innerText.includes('保存角色') && el('[data-actions]').innerText.includes('已填入草稿') && !el('[data-all]')","review manuscript before explicit save");
        await expect("el('[data-filled]')?.innerText.includes('陆照微') && !!el('[data-undo]:enabled')","filled names intended draft");
        await Capture("filled");
        await Js("tap('[data-undo]')");
        // 撤回会先替换文字，再异步刷新任务。按钮解锁后才可实际发起放弃。
        await expect("!!el('.studio button.discard:enabled') && !el('[data-undo]') && !el('[data-name]').value && !el('[data-section=basic] textarea').value && el('[data-section=history] textarea').value==='采纳后手改的经历'","undo just the last batch");
        await Js("tap('.studio button.discard')");
        await expect("!!el('.studio [data-discard]:enabled')","discard confirmation ready");
        await Js("tap('.studio [data-discard]')");
        await expect("!el('.studio') && !el('[data-resume]') && document.querySelectorAll('[data-card]').length===originalCards","discard never creates prototype");
        await Js("tap('[data-card]')");
        await expect("!!el('[data-ai-edit]')","existing card AI entry");
        await Js("tap('[data-ai-edit]')");
        await expect("!!el('[data-write=history]') && el('[data-direct]').disabled","edit starts without allowing broad changes");
        // 首次读取仍是发送前的空快照，下一次推送或轮询才能看到刚才的任务。
        await Js("""
            window.creationFetch=window.fetch;window.delayedList=false;
            window.fetch=async(p,o)=>{
              const response=await creationFetch(p,o);
              if(typeof p==='string' && p.startsWith('/api/creation/') && p.endsWith('/results') &&
                  !window.delayedList && response.ok && (await response.clone().json()).length) {
                window.delayedList=true;window.fetch=creationFetch;
                return Response.json([]);
              }
              return response;
            }
            """);
        await Js("typeWorld('[data-idea]','补足渡口旧事');typeWorld('[data-section=history] textarea','不外发的旧背景');tap('[data-paths]')");
        await Send();
        await expect("!!el('[data-path=b]:enabled')","existing card direction exploration");
        await expect("window.delayedList && el('[data-records]').innerText.includes('1')","stale first snapshot still opens one task");
        await Js("tap('[data-path=b]')");
        await expect("!!el('[data-fuse]:enabled')","existing card direction chosen");
        await Js("tap('[data-fuse]')");
        await expect("el('[data-focus-text]')?.value.includes('制图师') && !!el('[data-choose-scope]:enabled') && el('[data-direct]').disabled && !el('[data-write][aria-pressed=true]')","chosen direction grants no edit scope");
        await Capture("choose-scope");
        await Js("tap('[data-choose-scope]')");
        await expect("el('[data-write=history]').getBoundingClientRect().bottom<innerHeight","navigate to edit scope");
        await Js("tap('[data-write=history]')");
        await expect("!!el('[data-direct]:enabled')","single section ready");
        await Js("tap('[data-direct]')");
        await expect("!!el('[data-not-shared]') && !el('[data-proof]').innerText.includes('不外发的旧背景')","warn about unsent prior facts");
        await Send();
        await expect("document.querySelectorAll('[data-diff]').length===1 && !!el('[data-adopt=history]:enabled')","limited change");
        await Js("""
            window.diffProbe={writes:0,results:0,suggestion:el('[data-diff=history] .proposed p').textContent,
              input:el('[data-section=history] textarea'),hold:true}
            window.diffFetch=window.fetch
            window.fetch=async(p,o)=>{
              const response=await diffFetch(p,o),d=diffProbe
              if(p==='/api/creation/draft' && response.ok){
                const sent=JSON.parse(o.body),draft=await response.clone().json()
                d.changed=draft.revision!==sent.revision
                d.saved=draft.content.archive.fragments.find(f=>f.section==='history')?.text===d.input.value
                d.writes++
              }
              if(typeof p==='string' && p.startsWith('/api/creation/') && p.endsWith('/results') && response.ok){
                const rows=await response.clone().json()
                const job=rows.find(j=>j.purpose==='ReviseCharacter' && !j.dismissed)
                const item=job?.items.find(i=>i.key==='history')
                if(item?.state==='conflict' && item.before===d.input.value){
                  d.complete=job.stage==='finished' && item.original==='不外发的旧背景' && item.after===d.suggestion
                  d.results++
                  if(d.hold)await new Promise(resolve=>(d.gates??=[]).push(resolve))
                }
              }
              return response
            }
            typeWorld('[data-section=history] textarea','后来手写的版本')
            """);
        try
        {
            await SmokeCheck.Expect(web,"S-03-save","history edit committed and conflict computed","""
                edited:diffProbe.input.value==='后来手写的版本',saved:diffProbe.saved===true,
                version:diffProbe.changed===true,complete:diffProbe.complete===true,held:!!diffProbe.gates?.length
                """);
            var blocked=await Js("!el('[data-adopt=history]:enabled') && !el('[data-all]:enabled')");
            Console.WriteLine("S-03 awaiting comparison blocks direct and bulk adoption="+blocked);
            await Js("diffProbe.hold=false;diffProbe.gates.forEach(release=>release())");
            await SmokeCheck.Expect(web,"S-03","conflict compares original current and suggested text","""
                original:!!el('[data-diff=history]')?.innerText.includes('不外发的旧背景'),
                current:!!el('[data-diff=history]')?.innerText.includes('后来手写的版本'),
                suggestion:!!diffProbe.suggestion && el('[data-diff=history] .proposed p')?.textContent===diffProbe.suggestion,
                noAdopt:!el('[data-adopt=history]'),input:el('[data-section=history] textarea')?.value==='后来手写的版本'
                """);
            await expect("!el('[data-all]') && el('[data-actions]').innerText.includes('冲突')","no bulk fill over conflict");
            await Js("el('[data-diff=history]').scrollIntoView({block:'center'})");
            await Capture("conflict");
            // Ctrl+S 会取消自动暂存计时器，仍应在同一笔结果中重算冲突。
            await Js("""
                diffProbe.results=0;diffProbe.changed=diffProbe.saved=diffProbe.complete=false
                typeWorld('[data-section=history] textarea','再次手写的版本')
                diffProbe.input.dispatchEvent(new KeyboardEvent('keydown',{key:'s',ctrlKey:true,bubbles:true,cancelable:true}))
                """);
            await SmokeCheck.Expect(web,"S-03-shortcut","shortcut save refreshes existing conflict","""
                written:diffProbe.writes===2,version:diffProbe.changed===true,saved:diffProbe.saved===true,
                refreshed:diffProbe.results>0,server:diffProbe.complete===true,
                current:!!el('[data-diff=history]')?.innerText.includes('再次手写的版本'),
                input:el('[data-section=history] textarea')?.value==='再次手写的版本',
                noAdopt:!el('[data-adopt=history]') && !el('[data-all]')
                """);
            if(blocked!="true")throw new InvalidOperationException("S-03 early adoption");
            Console.WriteLine("PASS pending comparison blocks old single and bulk actions");
        }
        finally
        {
            await Js("diffProbe.hold=false;diffProbe.gates?.forEach(release=>release());window.fetch=diffFetch");
        }
        await Js("tap('.studio button.discard')");
        await expect("!!el('.studio [data-discard]:enabled')","discard edit ready");
        await Js("tap('.studio [data-discard]')");
        await expect("!el('.studio') && !!el('[data-return]')","discard edit keeps formal card");
        await Js("tap('[data-return]');listWorlds()");
        await expect("!!el('[data-ai-world]')","world inspiration entry");
        await Js("tap('[data-ai-world]')");
        await expect("!!el('.studio[open] [data-idea]')","world assistant open");
        await Js("typeWorld('[data-idea]','一个灵气正在逐渐枯竭的修仙世界。');tap('[data-direct]')");
        await Send();
        await expect("document.querySelectorAll('[data-diff]').length===3 && !!el('[data-all]:enabled')","world draft three fields");
        await expect("el('[data-all]').innerText.includes('填入世界草稿') && !el('.steps').innerText.includes('方向')","world has no character direction stage");
        await Js("tap('[data-all]')");
        await expect("!!el('[data-formal]:enabled') && el('.studio textarea[data-background]').value.includes('灵脉') && !!el('[data-rules]').value","editable world advice");
        await Capture("world");
        await Js("typeWorld('.studio [data-name]','潮落九州 · 手改');tap('[data-formal]')");
        await expect("!el('.studio') && !el('[data-resume]') && el('.world-hero h2')?.innerText==='潮落九州 · 手改'","explicit world save keeps edits");
        await Js("peopleTab()");
        await expect("!!el('[data-card]') && el('aside textarea')?.value.endsWith('AB')","creation keeps workspace");
        await Js("tap('[data-ai-person]')");
        await expect("!!el('.studio[open] [data-idea]')","new idea-only manuscript");
        await Js("typeWorld('[data-idea]','守住社区小店的面包师');tap('[data-formal]')");
        await expect("el('.choice[open]')?.innerText.includes('未命名角色') && !el('[data-section=basic] textarea').value","unnamed idea waits for explicit confirmation");
        await Js("tap('[data-cancel-choice]')");
        await expect("!el('.choice[open]') && el('[data-idea]').value==='守住社区小店的面包师'","continue editing preserves idea");
        window.Size=new(720,480);
        await Js("typeWorld('.studio [data-name]','小麦');tap('[data-formal]')");
        await expect("""
            el('.choice[open] blockquote')?.innerText==='守住社区小店的面包师' &&
            el('[data-confirm-choice]').getBoundingClientRect().bottom<innerHeight &&
            el('.choice[open]').scrollWidth<=el('.choice[open]').clientWidth+1
            ""","named idea confirmation fits small window");
        await Capture("idea");
        await Js("tap('[data-confirm-choice]')");
        await expect("el('[data-card-title]')?.innerText==='小麦' && el('.bio')?.innerText.includes('未分类 · 仅本地') && el('.bio p').innerText==='守住社区小店的面包师'","confirmed idea becomes local basic text");
        window.Size=new(1366,768);
        await Js("tap('[data-return]')");
        await expect("!!el('[data-ai-person]') && document.querySelectorAll('[data-card]').length===originalCards+1","one idea creates only one prototype");
        await Js("tap('[data-ai-person]')");
        await expect("!!el('.studio[open] [data-idea]')","second character starts clean");
        await Js("""
            const tooLong=new DataTransfer(),mixedName='雪A🌙'.repeat(20);
            tooLong.setData('text/plain','额外');
            typeWorld('.studio [data-name]',mixedName);
            el('.studio [data-name]').dispatchEvent(new ClipboardEvent('paste',{clipboardData:tooLong,cancelable:true}));
            """);
        await expect("el('.studio [data-name]').value===mixedName && el('.paper [role=alert]')?.innerText.includes('超过 80')","over-limit paste preserves 80 UTF-16 units");
        await Js("typeWorld('[data-idea]','山中药师');typeWorld('.studio [data-name]','白芷');typeWorld('[data-section=history] textarea','师姐曾救过她。');tap('[data-direct]')");
        await Send();
        await expect("!!el('[data-adopt=history]:enabled') && el('[data-diff=history] del')?.innerText.includes('师姐') && el('.omitted')?.innerText.includes('未作为参考')","show omitted original and deletion");
        await Js("el('[data-diff=history]').scrollIntoView({block:'center'})");
        await Capture("omission");
        // 只替换测试页面查询到的建议，后端回执保持不动。刷新还原后再执行填入。
        await Js("""
            const queryReply=window.fetch;
            window.fetch=async(p,o)=>{
              const r=await queryReply(p,o);
              if(!String(p).endsWith('/results') || !r.ok)return r;
              const jobs=await r.json();
              jobs[0].items.find(i=>i.key==='history').after='江上依然落着雨。'.repeat(5000)+'A'.repeat(10000);
              return Response.json(jobs)
            };
            tap('[aria-label=刷新结果]')
            """);
        await expect("el('[data-diff=history] .proposed p').textContent.length===50000","synthetic long suggestion intact");
        window.Size=new(720,480);
        await Layout("long");
        await Js("window.fetch=queryReply;tap('[aria-label=刷新结果]')");
        await expect("el('[data-diff=history] .proposed p').textContent.includes('旧渡口')","original suggestion restored for adoption");
        window.Size=new(1366,768);
        await Js("tap('[data-adopt=history]')");
        await expect("el('[data-section=history] textarea').value.includes('旧渡口') && !!el('[data-undo]:enabled')","replace only selected paragraph");
        await Js("tap('[data-undo]')");
        await expect("!!el('[data-leave]:enabled') && !el('[data-undo]') && el('[data-section=history] textarea').value==='师姐曾救过她。' && el('[data-name]').value==='白芷'","recover omitted text with one undo");
        await Js("tap('[data-leave]')");
        await expect("!!el('[data-resume]') && !el('.studio')","keep restored manuscript");
        await Js("typeWorld('.search input','小麦')");
        await expect("!el('[data-resume]') && !!el('[data-card]')","search excludes unrelated drafts");
        await Js("typeWorld('.search input','白芷')");
        await expect("el('[data-resume]')?.innerText.includes('白芷') && !el('[data-card]')","search includes named draft");
        await Js("typeWorld('.search input','');tap('nav button:last-child')");
        await expect("!!el('[data-billing]')","billing navigation for draft");
        await Js("tap('[data-billing]')");
        await expect("document.querySelectorAll('[data-from-ledger]:enabled').length===1","ledger links only active draft");
        await Js("tap('[data-from-ledger]')");
        await expect("!!el('.studio[open] [data-job=CreateCharacter]') && el('.studio [data-name]').value==='白芷'","ledger opens corresponding task and draft");
        await expect("!!el('.studio button.discard:enabled') && el('[data-section=history] textarea')?.value==='师姐曾救过她。' && !el('[data-undo]')","resume restored text without volatile undo");
        await Js("tap('.studio button.discard')");
        await expect("!!el('.studio [data-discard]:enabled')","discard restored draft ready");
        await Js("tap('.studio [data-discard]')");
        await expect("!el('.studio') && !el('[data-resume]')","restored draft discarded");
        await Js("tap('nav button:last-child')");
        await expect("!!el('[data-billing]')","return to billing after discard");
        await Js("tap('[data-billing]')");
        await expect("!!el('[data-entry]') && !!el('.ledger .end:enabled') && !el('[data-from-ledger]')","ledger keeps charges without closed draft link");
        await Js("peopleTab()");
        await expect("document.querySelectorAll('[data-card]').length===originalCards+1","draft never adds formal character");
    }
}
