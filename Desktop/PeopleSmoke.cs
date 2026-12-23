using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DreamFlow;

static class PeopleSmoke
{
    public static async Task Run(Form window, WebView2 web, Func<string,string,Task> expect)
    {
        Task<string> Js(string script) => web.ExecuteScriptAsync(script);
        async Task Capture(string stage)
        {
            if (Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is not string prefix) return;
            await Task.Delay(220);
            using var file = File.Open(prefix+"."+stage+".png",FileMode.CreateNew);
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        window.Size = new(1366,768);
        await Js("""
            const peopleTab=()=>tap('nav button:nth-child(2)'), savePerson=()=>tap('[data-save-person]'),
              named=n=>typeWorld('.people dialog [data-name]',n), bio=t=>typeWorld('.people dialog [data-text]',t),
              optionFor=(s,t)=>typeWorld(s,[...el(s).options].find(o=>o.text.startsWith(t)).value),
              savedPerson=()=>!el('.people dialog[open]') && el('.people [role=status]')?.innerText==='已保存',
              userCard=t=>[...document.querySelectorAll('[data-user]')].find(c=>c.innerText.includes(t)),
              showUser=t=>userCard(t).querySelector('button').click();
            tap('aside .heading button');peopleTab()
            """);
        await expect("!!el('.people-empty')","empty character roster");
        await Js("tap('[data-create-person]')");
        await Js("""
            named('沈清霜');bio('剑修，喜听雨。');
            window.fetch=async(p,o)=>{const r=await beforeSave(p,o);if(p==='/api/people' && o?.method==='POST') throw new TypeError();return r};
            savePerson()
            """);
        await expect("el('.people dialog [role=alert]')?.innerText.includes('重试') && el('.people dialog [data-name]').value==='沈清霜'",
            "lost save preserves prototype");
        await Js("window.fetch=beforeSave;savePerson()");
        await expect("savedPerson() && el('[data-card-title]')?.innerText==='沈清霜'","prototype save replay");
        await Js("tap('[data-version]')");
        await Js("optionFor('[data-target]','九州仙途');named('清霜');savePerson()");
        await expect("savedPerson() && !!el('[data-place]')","world version");
        await Js("tap('[data-place]')");
        await Js("optionFor('[data-destination]','门下日常 · 生活')");
        await expect("!!el('[data-environment]')?.value","life environment");
        await Js("named('阿霜');bio('在听雨阁闭关。');savePerson()");
        await expect("savedPerson() && el('[data-instance]')?.innerText.includes('阿霜')","instance nickname");
        await Js("tap('[data-relation]')");
        await Js("optionFor('[data-peer]','我');bio('同门师姐');savePerson()");
        await expect("savedPerson() && el('.relation')?.innerText.includes('同门师姐')","initial relation");
        await Js("tap('[data-place]')");
        await Js("optionFor('[data-destination]','门下日常 · 生活')");
        await Js("named('阿霜');savePerson()");
        await expect("""
            savedPerson() && document.querySelectorAll('[data-instance]').length===2 &&
            new Set([...document.querySelectorAll('[data-instance] > small')].map(x=>x.innerText)).size===2
            ""","distinct same-name instance labels");
        await Js("tap('[data-edit-card]')");
        await Js("named('沈掌门');bio('剑修，继任掌门。');savePerson()");
        await expect("savedPerson() && !!el('[data-apply]') && el('.badge')?.innerText.includes('1')","pinned old draft");
        await Capture("people");
        await Js("tap('[data-apply]')");
        await expect("el('[data-save-person]')?.disabled && el('.people dialog').innerText.includes('喜听雨')","compare opt in");
        await Capture("compare");
        await Js("el('[data-select]').click()");
        await expect("el('[data-save-person]')?.disabled===false","selection enables apply");
        await Js("savePerson()");
        await expect("!el('.people dialog[open]') && el('.badge:not(.old)')?.innerText.includes('2') && !!el('.badge.old') && el('.relation')?.innerText.includes('同门师姐')",
            "apply keeps relationships");
        await Js("tap('[data-return]')");
        await expect("document.querySelectorAll('[data-card]').length===1","group by prototype");
        await Js("tap('[data-versions]')");
        await expect("el('[data-card]')?.innerText.includes('沈掌门')","version list");
        await Js("tap('nav button:last-child')");
        await Js("tap('[data-personal]')");
        await expect("document.querySelectorAll('[data-user]').length===5","one identity per life branch");
        await Js("tap('[data-profile]')");
        await Js("named('白夜');bio('旅人');savePerson()");
        await expect("savedPerson() && userCard('听雨阁')?.innerText.includes('白夜')","profile inheritance");
        await Js("showUser('听雨阁')");
        await Js("tap('[data-use-name]');typeWorld('[data-participation]','local')");
        await Js("named('小白');optionFor('[data-environment]','九州仙途');savePerson()");
        await expect("savedPerson() && userCard('听雨阁')?.innerText.includes('小白') && userCard('九州夜话')?.innerText.includes('白夜')",
            "local space identity");
        await Capture("identity");
        await Js("showUser('听雨阁')");
        await Js("tap('[data-reset]')");
        await Js("savePerson()");
        await expect("savedPerson() && userCard('听雨阁')?.innerText.includes('白夜')","restore profile");
        window.Size = new(930,650);
        await Task.Delay(200);
        await expect("el('main').scrollWidth<=el('main').clientWidth","narrow identity");
        await Js("peopleTab()");
        await Js("tap('.heading [aria-expanded]')");
        await expect("el('aside textarea')?.value.endsWith('AB') && !!el('[data-card]') && el('main').scrollWidth<=el('main').clientWidth",
            "narrow roster and unrelated draft");
    }
}
