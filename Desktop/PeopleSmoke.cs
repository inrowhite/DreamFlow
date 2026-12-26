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
              savedPerson=()=>!el('.people dialog[open]') && el('.people .tools [role=status]')?.innerText.startsWith('已保存'),
              userCard=t=>[...document.querySelectorAll('[data-user]')].find(c=>c.innerText.includes(t)),
              showUser=t=>userCard(t).querySelector('[data-identity]').click();
            tap('aside .heading button');peopleTab()
            """);
        await expect("!!el('.people-empty')","empty character roster");
        await Js("tap('[data-create-person]')");
        await Js("""
            named('沈清霜');bio('剑修，喜听雨。');
            window.fetch=async(p,o)=>{const r=await beforeSave(p,o);if(p==='/api/creation/save' && o?.method==='POST') throw new TypeError();return r};
            savePerson()
            """);
        await expect("el('.people dialog [role=alert]')?.innerText.includes('重试') && el('.people dialog [data-name]').value==='沈清霜'",
            "lost save preserves prototype");
        await Js("window.fetch=beforeSave;savePerson()");
        await expect("savedPerson() && el('[data-card-title]')?.innerText==='沈清霜' && el('.people .tools [role=status]')?.innerText.includes('角色原型')","prototype save replay");
        await Js("tap('[data-add-look]')");
        await Js("typeWorld('[data-look-name]','月下白衣');addArt('drop',0,'image/webp')");
        await expect("el('.wardrobe .image-field img')?.naturalWidth>0","WebP drop");
        await Js("addArt('paste',1,'image/jpeg')");
        await expect("document.querySelectorAll('.wardrobe .image-field img').length===2","JPEG clipboard");
        await Js("addArt('pick',2)");
        await expect("!!el('.wardrobe fieldset .actions img')","album picker");
        await Js("typeWorld('.wardrobe textarea','外观草稿')");
        await expect("cancelArt() && !!el('[data-save-look]:enabled')","cancel portrait, avatar and album pickers");
        await expect("""
            el('[data-look-name]')?.value==='月下白衣' && el('.wardrobe textarea').value==='外观草稿' &&
            document.querySelectorAll('.wardrobe dialog[open] img').length===3
            ""","unsaved outfit text and images remain editable");
        await Js("tap('[data-save-look]')");
        await expect("el('.hero img')?.naturalWidth===540 && el('.hero').clientHeight>=285 && !!el('[data-switch]')","portrait and outfit");
        await Js("tap('.hero')");
        await expect("el('.lightbox[open] img')?.naturalWidth===540","enlarge original");
        await Js("tap('.lightbox[open] [data-zoom]')");
        await expect("""
            (()=>{const pane=el('.lightbox[open] section'),img=el('.lightbox[open] img.zoom');
              return img?.clientWidth===540 && img.clientHeight===720 &&
                Math.abs(pane.scrollTop*2-(pane.scrollHeight-pane.clientHeight))<3})()
            ""","original size opens centered");
        // 让 WebView2 生成活动指针和捕获事件，不占用桌面鼠标。
        var position=System.Text.Json.JsonSerializer.Deserialize<int[]>(await Js("""
            const zoomPane=el('.lightbox[open] section'),startPan=zoomPane.scrollTop;
            [Math.round(innerWidth/2),Math.round(innerHeight/2)]
            """))!;
        async Task Pointer(string type,int dy,int buttons) =>
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                System.Text.Json.JsonSerializer.Serialize(new {type,x=position[0],y=position[1]+dy,button="left",buttons,clickCount=1}));
        await Pointer("mousePressed",0,1);
        await Pointer("mouseMoved",-28,1);
        await Pointer("mouseReleased",-28,0);
        await expect("!!el('.lightbox[open] img.zoom') && zoomPane.scrollTop>startPan+12","WebView pointer pans original without toggling fit");
        await Js("el('.lightbox[open]').close();tap('[data-add-look]')");
        await Js("typeWorld('[data-look-name]','冬装');addArt('drop')");
        await expect("el('.wardrobe .image-field img')?.naturalWidth>0","second portrait");
        await Js("tap('[data-save-look]')");
        await expect("document.querySelectorAll('[data-switch]').length===2 && el('[data-switch]').innerText.includes('冬装')","second outfit");
        await Js("document.querySelectorAll('[data-switch]')[1].click()");
        await expect("el('[data-try-on]')?.innerText.includes('尚未更换') && el('[data-switch]').innerText.includes('冬装')","try on does not change active look");
        await Js("tap('[data-cancel-look]')");
        await expect("!el('[data-try-on]') && el('.wardrobe .outfit')?.innerText.includes('冬装') && el('.wardrobe .actions')?.innerText.includes('第 2 版')","cancel try on without revision");
        await Js("document.querySelectorAll('[data-switch]')[1].click()");
        await Js("tap('[data-save-look]')");
        await expect("el('[data-switch]').innerText.includes('月下') && el('.wardrobe .outfit')?.innerText.includes('共 2 套') && el('.wardrobe .actions')?.innerText.includes('第 3 版')","switch outfit, count distinct from revision");
        await Capture("outfit");
        await Js("tap('[data-secrets]')");
        await expect("el('.guide-note')?.innerText.includes('世界版本') && !!el('[data-version]')","unplaced character explains missing world version");
        await Js("tap('[data-versions-panel]')");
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
        await Js("named('沈掌门');bio('剑修，继任掌门。');tap('[data-level=core]');tap('[data-secret]')");
        await expect("document.querySelectorAll('.editor details').length===7 && document.querySelectorAll('.levels button').length===4","four levels, seven groups");
        await Js("tap('[data-add-author]')");
        await Js("""
            typeWorld('[data-section=basic] .fragment:nth-of-type(2) textarea','宗门继承人，信物在雪山。');
            typeWorld('[data-section=basic] .fragment:nth-of-type(3) textarea','身负特殊血脉。');
            typeWorld('[data-section=speech] textarea','言简意赅');tap('[data-level=extra]');savePerson()
            """);
        await expect("!!el('[data-confirm-knowledge]')","visible knowledge confirmation");
        await expect("el('.wide [role=alert]')?.innerText.includes('知情') && el('[data-section=speech] textarea').value==='言简意赅'",
            "knowledge requires confirmation and retains input");
        await expect("document.activeElement===el('[data-confirm-knowledge]') && el('[data-confirm-knowledge]').getBoundingClientRect().bottom<innerHeight","missing consent in focus near submit");
        await Capture("archive");
        await Js("tap('[data-confirm-knowledge]')");
        await expect("!el('.wide [role=alert]')","corrected consent clears warning");
        await Js("savePerson()");
        await expect("savedPerson() && !!el('[data-apply]') && el('.notice')?.innerText.includes('仍使用第 1 版')","world changes surface pinned identities");
        await Capture("people");
        await Js("tap('[data-versions-panel]')");
        await expect("savedPerson() && !!el('[data-apply]') && el('.badge')?.innerText.includes('1')","pinned old draft");
        await Js("tap('[data-apply]')");
        await expect("el('[data-save-person]')?.disabled && el('.people dialog[open]').innerText.includes('喜听雨')","compare opt in");
        await Js("tap('[data-compare-all]')");
        await expect("el('[data-compare-all]')?.getAttribute('aria-pressed')==='true' && el('[data-save-person]').disabled","full comparison keeps targets unselected");
        await Capture("compare");
        await Js("el('[data-select]').click()");
        await expect("el('[data-save-person]')?.disabled===false","selection enables apply");
        await Js("savePerson()");
        await expect("!el('.people dialog[open]') && el('.badge:not(.old)')?.innerText.includes('2') && !!el('.badge.old') && el('.relation')?.innerText.includes('同门师姐')",
            "apply keeps relationships");
        await Js("el('.badge:not(.old)').closest('article').querySelector('[data-focus]').click()");
        await expect("!!el('[data-preview]') && el('.sheet').innerText.includes('言简意赅')","instance fixed profile");
        await Capture("instance");
        await Js("tap('[data-preview]')");
        await expect("el('[data-readable]')?.innerText.includes('继承人') && !el('[data-readable]').innerText.includes('言简意赅') && !el('[data-readable]').innerText.includes('血脉')","self sees private only");
        await Js("const others=()=>[...document.querySelectorAll('[data-participant]')].filter(x=>!x.checked);window.toldIdentity=others()[0].value;others()[0].click()");
        await expect("!el('[data-readable]').innerText.includes('继承人') && el('[data-readable]').innerText.includes('尚未核对')","switch clears preview");
        await Js("tap('[data-filter]')");
        await expect("el('[data-filter]:enabled') && !el('[data-readable]').innerText.includes('继承人') && el('[data-readable]').innerText.includes('已核对')","shared excludes private");
        await Js("tap('[data-close-preview]');tap('[data-secret-entry]')");
        await expect("!!el('[data-viewer]') && !el('[data-viewer]:checked') && el('[data-tell]').disabled && el('[data-ack]').disabled","secret entry never preselects a recipient");
        await Capture("secrets");
        await Js("""
            const selectRecipient=id=>[...document.querySelectorAll('[data-viewer]')].find(x=>x.value===id).click();
            selectRecipient(window.toldIdentity)
            """);
        await Js("typeWorld('[data-excerpt]','宗门雪山')");
        await expect("!!el('[data-ack]:disabled') && el('[data-tell]').disabled","non-contiguous excerpt refused");
        await Js("typeWorld('[data-excerpt]','宗门继承人')");
        await Js("tap('[data-ack]')");
        await Js("tap('[data-tell]')");
        await expect("!el('.access dialog[open]') && !!el('[data-preview]')","explicit disclosure");
        await Js("tap('[data-preview]')");
        await Js("others()[0].click()");
        await Js("tap('[data-filter]')");
        await expect("el('[data-readable]')?.innerText.includes('宗门继承人') && !el('[data-readable]').innerText.includes('雪山')","only shared excerpt");
        await Capture("knowledge");
        await Js("tap('[data-audit]')");
        await Js("tap('[data-filter]')");
        await expect("el('[data-reasons]')?.innerText.includes('只披露了部分原文') && !el('[data-readable]').innerText.includes('雪山')","author audit isolated");
        await Js("others()[0].click()");
        await expect("!el('[data-reasons]') && el('[data-readable]').innerText.includes('尚未核对')","third participant invalidates audit and readable output");
        await Js("tap('[data-filter]')");
        await expect("el('[data-readable]').innerText.includes('已核对') && !el('[data-readable]').innerText.includes('宗门继承人')","third participant lacks the grant");
        await Js("tap('[data-close-preview]')");
        await Js("tap('[data-disclose]')");
        await expect("!el('[data-viewer]:checked') && !!el('[data-viewer]')","reopen requires recipient selection");
        await Js("selectRecipient(window.toldIdentity)");
        await expect("el('[data-excerpt]').value==='宗门继承人' && !!el('[data-revoke]')","recipient reloads prior excerpt");
        await Js("tap('[data-revoke]')");
        await expect("el('[data-tell]').disabled && !el('[data-ack]').checked","revocation needs separate consent");
        await Js("tap('[data-ack]')");
        await Js("tap('[data-tell]')");
        await expect("!el('.access dialog[open]') && !!el('[data-preview]')","revoke grant");
        await Js("tap('[data-preview]')");
        await Js("others()[0].click()");
        await Js("tap('[data-filter]')");
        await expect("el('[data-readable]').innerText.includes('已核对') && !el('[data-readable]').innerText.includes('继承人')","revoked viewer no longer knows excerpt");
        await Js("tap('[data-close-preview]')");
        await Js("const choice=el('[data-instance-choice]');choice.selectedIndex=1-choice.selectedIndex;choice.dispatchEvent(new Event('change'))");
        await expect("!el('.sheet').innerText.includes('继承人') && !el('[data-reasons]')","instance switch drops private preview");
        window.Size = new(930,650);
        await Task.Delay(150);
        await expect("el('main').scrollWidth<=el('main').clientWidth && el('.hero').clientWidth>200","narrow instance");
        await Capture("narrow");
        window.Size = new(1366,768);
        await Js("tap('[data-return]')");
        await expect("document.querySelectorAll('[data-card]').length===1","group by prototype");
        await Js("tap('[data-versions]')");
        await expect("el('[data-card]')?.innerText.includes('沈掌门')","version list");
        await Capture("gallery");
        await Js("tap('[data-card]')");
        await expect("!!el('[data-secret-entry]')","world version carries secret entry");
        await Js("tap('[data-secret-entry]')");
        await expect("!!el('.guide-note') && document.querySelectorAll('[data-instance-secrets]').length===2","multiple branches require target choice");
        await Js("tap('[data-branch]')");
        await expect("!!el('[data-branch-name]') && el('.people dialog[open]').innerText.includes('不会自动切换后台')","new branch explains scope");
        await Js("typeWorld('[data-branch-name]','知情复核');savePerson()");
        await expect("el('[data-destination]')?.selectedOptions[0]?.text.includes('知情复核') && !!el('[data-save-person]:enabled')","creation branch ready for separate membership confirmation");
        await Js("named('清霜本人');savePerson()");
        await expect("!!el('.privacy[open]') && el('[data-excerpt]')?.value.includes('继承人') && !el('[data-viewer]') && el('[data-tell]').disabled","back to original secret without eligible viewers");
        await Js("tap('[data-item=author]')");
        await expect("el('[data-excerpt]')?.value.includes('血脉') && !!el('[data-viewer]') && !el('[data-viewer]:checked')","author-only secret permits explicit self disclosure without default grant");
        await Js("tap('[data-add-viewer]')");
        await expect("!!el('dialog[open] [data-member-card]') && !!el('[data-next-member]:disabled')","new participant requires explicit choice");
        await Js("optionFor('[data-member-card]','沈掌门')");
        await Js("tap('[data-next-member]')");
        await expect("el('[data-destination]:disabled')?.selectedOptions[0]?.text.includes('知情复核')","recipient joins only the selected branch");
        await Js("named('林远');savePerson()");
        await expect("""
            !!el('.privacy[open]') && el('[data-excerpt]')?.value.includes('血脉') &&
            document.querySelectorAll('[data-viewer]').length===2 && !el('[data-viewer]:checked') &&
            el('.privacy .recipients').innerText.includes('林远') && el('[data-tell]').disabled
            ""","new member returns to exact secret without authorizing");
        await Js("tap('[data-close-secret]');tap('[data-return]')");
        await Js("tap('nav button:last-child')");
        await Js("tap('[data-personal]')");
        await expect("document.querySelectorAll('[data-user]').length===5","one identity per life branch");
        await Js("tap('[data-profile]')");
        await Js("addArt('pick')");
        await expect("!!el('.people dialog[open] .image-field img')","global avatar");
        await Js("named('白夜');bio('旅人');savePerson()");
        await expect("savedPerson() && userCard('听雨阁')?.innerText.includes('白夜')","profile inheritance");
        await Js("showUser('听雨阁')");
        await Js("tap('[data-use-name]');typeWorld('[data-participation]','local')");
        await Js("tap('[data-inherit-avatar]')");
        await Js("addArt('paste',0,'image/jpeg')");
        await expect("!!el('.people dialog[open] .image-field img')","independent avatar");
        await expect("cancelArt() && !el('[data-inherit-avatar]').checked","cancel avatar picker preserves identity override");
        await Js("named('小白');optionFor('[data-environment]','九州仙途');savePerson()");
        await expect("savedPerson() && userCard('听雨阁')?.innerText.includes('小白') && userCard('九州夜话')?.innerText.includes('白夜')",
            "local space identity");
        await Capture("identity");
        await Js("showUser('听雨阁')");
        await Js("tap('[data-reset]')");
        await Js("savePerson()");
        await expect("savedPerson() && userCard('听雨阁')?.innerText.includes('白夜') && userCard('听雨阁').innerText.includes('继承头像')","restore profile");
        window.Size = new(930,650);
        await Task.Delay(200);
        await expect("el('main').scrollWidth<=el('main').clientWidth","narrow identity");
        await Js("peopleTab()");
        await Js("tap('.heading [aria-expanded]')");
        await expect("el('aside textarea')?.value.endsWith('AB') && !!el('[data-card]') && el('main').scrollWidth<=el('main').clientWidth",
            "narrow roster and unrelated draft");
    }
}
