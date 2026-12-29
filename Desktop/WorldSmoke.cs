using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DreamFlow;

static class WorldSmoke
{
    internal const string Helpers="""
            const el=s=>document.querySelector(s), tap=s=>el(s).click(),
              typeWorld=(s,v)=>{const f=el(s);f.value=v;f.dispatchEvent(new Event('input'));f.dispatchEvent(new Event('change'))},
              saveWorld=()=>tap('[data-save-world]'), listWorlds=()=>tap('nav button'),
              worldName=n=>typeWorld('[data-world-name]',n);
            const addArt=(mode,idx=0,type='image/png')=>{
              const canvas=document.createElement('canvas');canvas.width=540;canvas.height=720
              const ctx=canvas.getContext('2d'),g=ctx.createLinearGradient(0,0,0,720)
              g.addColorStop(0,type==='image/png'?'#414979':'#773a6a');g.addColorStop(.62,'#f8bee0');g.addColorStop(1,'#3c3b69')
              ctx.fillStyle=g;ctx.fillRect(0,0,540,720);ctx.fillStyle='#fff1dc';ctx.beginPath();ctx.arc(320,245,110,0,Math.PI*2);ctx.fill()
              for(let n=0;n<5;n++){ctx.fillStyle='rgba(24,24,68,.42)';ctx.beginPath();ctx.moveTo(0,720)
                for(let x=0;x<=540;x++)ctx.lineTo(x,390+n*65+62*Math.sin(x/95+n*2)+8*Math.cos(x/12));ctx.lineTo(540,720);ctx.fill()}
              const field=document.querySelectorAll('dialog[open] .image-field')[idx]
              canvas.toBlob(blob=>{const transfer=new DataTransfer();transfer.items.add(new File([blob],'sample.bin',{type}))
                if(mode==='pick'){const input=field.querySelector('input');input.files=transfer.files;input.dispatchEvent(new Event('change'))}
                else if(mode==='drop')field.dispatchEvent(new DragEvent('drop',{dataTransfer:transfer}))
                else field.dispatchEvent(new ClipboardEvent('paste',{clipboardData:transfer}))
              },type)
            };
            // 合成文件输入的冒泡事件。系统选择器另做实机验证。
            const cancelArt=()=>{
              const inputs=[...document.querySelectorAll('dialog[open] .image-field input[type=file]')]
              const dialog=inputs[0].closest('dialog')
              const snapshot=()=>JSON.stringify([...dialog.querySelectorAll('input,textarea,select,img')]
                .map(e=>[e.value,e.checked,e.src]))
              const before=snapshot()
              let reached=false
              const onCancel=()=>{reached=true}
              dialog.addEventListener('cancel',onCancel)
              try{
                for(const input of inputs){
                  const trigger=input.nextElementSibling
                  trigger.focus()
                  input.dispatchEvent(new Event('cancel',{bubbles:true}))
                  if(reached || document.activeElement!==trigger)return false
                }
                return dialog.matches(':modal') && before===snapshot()
              }finally{dialog.removeEventListener('cancel',onCancel)}
            };
            """;

    public static async Task Run(Form window, WebView2 web, Func<string,string,Task> expect, Profile profile)
    {
        Task<string> Js(string script) => web.ExecuteScriptAsync(script);
        async Task Capture(string stage)
        {
            if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is not string prefix) return;
            await Task.Delay(220);
            using var file = File.Open(prefix+"."+stage+".png",FileMode.CreateNew);
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        await Js(Helpers);
        await Js("tap('aside .heading button');listWorlds()");
        await expect("!!el('[data-old-notes]') && !!el('.world-empty')","empty library with legacy notes");
        await Js("tap('[data-begin-person]')");
        await expect("!!el('.studio[open] [data-idea]') && !el('[data-idea]').value","start a character without creating a world");
        await Js("tap('[data-leave]')");
        await expect("!el('.studio') && !el('[data-resume]') && !el('[data-card]')","untouched character leaves no draft");
        await Js("listWorlds()");
        await expect("!!el('[data-old-notes]') && !!el('[data-new-world]')","empty library after returning");
        await Js("tap('[data-new-world]')");
        await expect("!!el('dialog.world-dialog:modal')","new world modal");
        await Js("""
            worldName('九州仙途');typeWorld('[data-world-background]','群山尽处，听雨阁俯瞰九州。');
            typeWorld('[data-world-rules]','山门只在晨钟响起时开启。');tap('[data-main-world]');
            tap('.world-dialog .world-end button:nth-child(2)')
            """);
        await expect("!!el('.world-feedback button') && !el('.world-card')","postponed world is only a draft");
        await Js("tap('.world-feedback button')");
        await expect("el('[data-world-name]')?.value==='九州仙途'","restore unfinished world");
        await Js("addArt('pick')");
        await expect("el('.world-dialog .image-field img')?.naturalWidth>0","binary picker preview");
        await SmokeCheck.Expect(web,"world-cover","cancel cover picker keeps world form","""
            cancel:cancelArt(),name:el('[data-world-name]')?.value==='九州仙途'
            """);
        await Capture("edit");
        await Js("""
            const beforeSave=window.fetch;
            window.fetch=async(path,options)=>{
              const response=await beforeSave(path,options)
              if(path==='/api/worlds' && options?.method==='POST' && response.ok) throw new TypeError()
              return response
            };saveWorld()
            """);
        await expect("el('.world-dialog [role=alert]')?.innerText.includes('重试') && el('[data-world-name]').value==='九州仙途'",
            "lost world response retains form");
        await Js("window.fetch=beforeSave;saveWorld()");
        await expect("el('.world-hero h2')?.innerText==='九州仙途' && !el('[data-branch]')","save branchless world");
        await expect("el('.world-hero .cover-art')?.naturalWidth===540","world original loaded");
        await Js("tap('[data-edit-world]')");
        await Js("typeWorld('[data-world-rules]','山门在晨钟响起时开启。');saveWorld()");
        await expect("el('.world-hero')?.innerText.includes('第 2 版')","edit creates a revision");
        foreach (var purpose in new[] { "creation","life" })
        {
            var name = purpose == "creation" ? "创作线" : "门下日常";
            await Js("tap('[data-new-branch]')");
            await Js($"typeWorld('[data-purpose]','{purpose}');worldName('{name}');saveWorld()");
            await expect($"el('.branch-item.browsing')?.innerText.includes('{name}')", "open "+purpose);
        }
        await Js("tap('.browsing [data-clone-branch]')");
        await Js("saveWorld()");
        await expect("!!el('.browsing [data-default-branch]')","independent branch");
        await Js("tap('.browsing [data-default-branch]')");
        await expect("!!el('dialog.world-dialog:modal [data-save-world]:enabled')","default dialog ready");
        await Js("saveWorld()");
        await expect("""
            !el('dialog.world-dialog[open]') && !el('.browsing [data-default-branch]') &&
            el('.browsing [data-branch]')?.innerText.includes('门下日常 · 副本') &&
            el('.browsing p')?.innerText.includes('生活 · 默认')
            ""","switch default branch");
        await Capture("detail");
        await Js("tap('[data-copy-world]')");
        await expect("!!el('dialog.world-dialog:modal [data-include]:enabled') && !!el('[data-save-world]:enabled')",
            "copy dialog ready");
        await Js("worldName('九州夜话');tap('[data-include]')");
        await expect("el('[data-world-name]')?.value==='九州夜话' && el('[data-include]')?.checked && !!el('[data-save-world]:enabled')",
            "copy name and branches selected before source changes");
        var people = new People(profile);
        var source=new Worlds(profile).List().Single();
        people.Apply(new(Guid.NewGuid(),people.Read(true).Revision,"profile",Name:"我"));
        var changed=people.Read(true).Revision;
        if(source.PeopleRevision==changed)throw new InvalidOperationException("S-04 source did not change");
        await Js($$"""
            window.copyProbe={form:el('.world-dialog'),requests:0,original:'{{source.PeopleRevision}}',updated:'{{changed}}'}
            window.copyFetch=window.fetch
            window.fetch=async(p,o)=>{
              const copy=p==='/api/worlds' && o?.method==='POST'
              if(copy){
                const req=JSON.parse(o.body),s=copyProbe
                s.requests++
                s.source=req.revision==='{{source.Revision}}' && req.peopleRevision===(s.requests===1?s.original:s.updated)
                s.scope=req.includeBranches && req.name==='九州夜话'
              }
              const response=await copyFetch(p,o)
              if(copy && response.status===409)copyProbe.rejected=(await response.clone().json()).code==='copy_source_changed'
              return response
            }
            saveWorld()
            """);
        await SmokeCheck.Expect(web,"S-04","stale copy retains form","""
            one:copyProbe.requests===1,stale:copyProbe.source===true,scope:copyProbe.scope===true,rejected:copyProbe.rejected===true,
            same:copyProbe.form===el('dialog.world-dialog:modal'),review:!!el('[data-review-source]:enabled'),
            name:el('[data-world-name]')?.value==='九州夜话',branches:!!el('[data-include]')?.checked,
            alert:!!el('.world-dialog [role=alert]')?.innerText.includes('来源已变化')
            """,()=>"worlds="+new Worlds(profile).List().Length);
        if(new Worlds(profile).List().Length!=1)throw new InvalidOperationException("S-04 unexpected copy");
        await Capture("stale-copy");
        await Js("tap('[data-review-source]')");
        await expect("""
            !!el('[data-save-world]:enabled') && el('.world-dialog [role=alert]')?.innerText.includes('已刷新来源') &&
            el('.world-dialog')?.innerText.includes('门下日常 · 副本')
            ""","review updated copy scope before saving");
        if (new Worlds(profile).List().Length != 1) throw new InvalidOperationException();
        await expect("copyProbe.requests===1 && el('[data-world-name]').value==='九州夜话' && el('[data-include]').checked",
            "review preserves form and does not copy before reconfirmation");
        await Js("saveWorld()");
        await expect("!el('dialog.world-dialog[open]') && el('.world-hero h2')?.innerText==='九州夜话' && document.querySelectorAll('[data-branch]').length===3",
            "copy world with branches");
        await expect("copyProbe.requests===2 && copyProbe.source && copyProbe.scope","copy resubmitted with updated source and exact scope");
        await Js("window.fetch=copyFetch;delete window.copyFetch;delete window.copyProbe");
        await Js("""
            beforeSave('/api/worlds').then(r=>r.json()).then(rows=>{
              const copy=rows.find(w=>w.settings.name==='九州夜话')
              window.copyVerified=rows.length===2 && copy?.branches.length===3 &&
                copy.branches.some(b=>b.name==='门下日常 · 副本' && b.isDefault)
            })
            """);
        await expect("window.copyVerified===true","copy API and default branch");
        using (var db = new Store(profile.Database))
        {
            var id = db.WorldRevisions.Single(r => r.Name == "九州夜话").WorldId;
            if (db.WorldOperations.Count(o => o.WorldId == id) != 1 ||
                db.Branches.Count(b => b.WorldId == id && b.SourceBranchId != null) != 3)
                throw new InvalidOperationException();
            Console.WriteLine("PASS copy persisted once with three mapped branches");
        }
        await Js("tap('.tabs button[title=九州仙途]')");
        await expect("el('.browsing')?.innerText.includes('门下日常 · 副本')","object tab preserves branch");
        await Js("tap('.tabs button[title=九州夜话]')");
        await expect("!el('.browsing') && el('.world-hero h2')?.innerText==='九州夜话'","other tab still in overview");
        await Js("tap('[data-archive-world]')");
        await expect("!!el('[data-archive-confirm]:enabled')", "world archive impact ready");
        await Js("tap('[data-archive-confirm]')");
        await expect("!!el('[data-restore-world]') && !el('[data-edit-world]')","archive is read only");
        await Js("tap('[data-restore-world]')");
        await expect("!!el('[data-archive-confirm]:enabled')", "world restore impact ready");
        await Js("tap('[data-archive-confirm]')");
        await expect("!!el('[data-edit-world]')","restore world");
        await Js("listWorlds()");
        await Js("tap('[data-new-world]')");
        await Js("tap('[data-space]');worldName('听雨阁')");
        await Js("document.querySelectorAll('[data-env]').forEach(i=>i.click());saveWorld()");
        await expect("el('.world-hero h2')?.innerText==='听雨阁' && el('.branch-item')?.innerText.includes('九州仙途')",
            "space with source environments");
        await Js("listWorlds()");
        await expect("document.querySelectorAll('.world-card').length===3","world catalog");
        await Capture("catalog");
        await Js("""
            window.fetch=(path,options)=>path==='/api/worlds'?Promise.reject(new TypeError()):beforeSave(path,options);
            window.reloadWorkspace()
            """);
        await expect("el('.world-feedback')?.innerText.includes('加载失败')","catalog error preserves tabs");
        await Js("window.fetch=beforeSave;tap('.world-feedback button')");
        await expect("document.querySelectorAll('.world-card').length===3","catalog retry");
        await Js("typeWorld('.world-search input','并无此名')");
        await expect("!!el('.world-empty')","empty search");
        await Js("typeWorld('.world-search input','九州')");
        await expect("document.querySelectorAll('.world-card').length===2","world search");
        await Js("typeWorld('.world-search input','');tap('.filters button:nth-child(4)')");
        await expect("document.querySelectorAll('.world-card').length===1 && el('.world-card').innerText.includes('九州夜话')",
            "parallel filter");
        window.Size = new(930,650);
        await Task.Delay(220);
        await expect("document.body.scrollWidth<=innerWidth && el('main').scrollWidth<=el('main').clientWidth",
            "narrow catalog");
        await Js("tap('[data-old-notes]')");
        await Js("saveWorld()");
        await expect("el('aside textarea')?.value.startsWith('测试灵感') && el('header select').value!=='demo-1'",
            "copy legacy note to selected world");
        await Js("pick(0,'demo-1')");
        await Js("pick(1,'life')");
        await expect("el('aside textarea')?.value.endsWith('AB')","original note retained");
    }
}
