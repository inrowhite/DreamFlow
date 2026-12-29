using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow;

static partial class GroupSmoke
{
    // 只准备来源卡与设定。空间、分支、会话、消息全部由正式桌面入口创建。
    static void CrossSeed(Profile p)
    {
        var people=new People(p);
        var worlds=new Worlds(p);
        Guid World(string label)=>worlds.Apply(new(Key(),"create",Name:label,Background:"隐蔽背景")).WorldId;
        Guid Proto(string name)=>people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name,Text:"不可见资料"));
        void Card(Guid world,Guid source,string name)=>
            people.Apply(new(Key(),people.Read().Revision,"version",Id:source,WorldId:world,Name:name));
        Card(World("白塔城"),Proto("骑士原型"),"女骑士");
        Card(World("海州市"),Proto("医师原型"),"医生");
        var nine=World("九州仙途");
        var shen=Proto("清霜原型");
        Card(nine,shen,"沈清霜");
        Card(nine,shen,"沈清霜");
    }

    static async Task Cross(Shell window,Profile profile,bool restart,Func<string,string,Task> expect,
        Func<string,Task<string>> js,Func<string,Task> capture)
    {
        await js("""
            const findText=(s,t)=>many(s).find(e=>e.innerText.includes(t)),
              wizard=()=>el('.cross-group:modal'),nextStep=()=>tap('[data-cross-next]'),
              confirmCross=()=>tap('[data-cross-confirm]'),person=t=>findText('[data-member]',t).click(),
              listNow=()=>{if(!el('.chat-list').offsetWidth)tap('[aria-label=会话列表]')},
              actors=t=>many('[data-cross-person]').filter(e=>e.innerText.includes(t)),
              pickCross=t=>actors(t)[0].click(), panel=()=>el('.cross-life')?.innerText,
              original=window.fetch,counts={open:0,query:0,respond:0}
            window.fetch=async(p,o)=>{
              const r=await original(p,o)
              if(p==='/api/groups/cross-open' && r.ok){counts.open++;return new Response('{}',{status:507})}
              if(p==='/api/groups/cross-status')counts.query++
              if(p==='/api/groups/respond')counts.respond++
              return r
            }
            """);
        if(restart)
        {
            await expect("many('[data-room]').length===7 && !!input()","restart all seven conversations");
            await js("select('两座南门')");
            await expect("title()==='两座南门' && posts()===3 && input().value==='约定待核' && !!el('.chat-scroll.immersive') && clean()",
                "cold A, draft, immersive, no repeat");
            await capture("cold");
            await js("select('异乡见闻')");
            await expect("title()==='异乡见闻' && posts()===0 && panel().includes('远程')","cold B remote");
            await js("person('女骑士')");
            await expect("!!el('[data-member-private]')","cold B links private");
            await js("tap('[aria-label=关闭成员资料]');select('另一条路')");
            await expect("title()==='另一条路' && posts()===0 && panel().includes('独立参与者') && panel().includes('银甲')","cold C independent");
            await js("select('两个清霜')");
            await expect("title()==='两个清霜' && posts()===3 && el('.chat-scroll').innerText.includes('成年') && counts.respond===0","cold two periods no auto reply");
            await capture("periods-cold");
            return;
        }
        await js("tap('nav button:nth-child(4)')");
        await expect("!!el('[data-new-cross]')","empty cross entry");
        await js("tap('[data-new-cross]')");
        await expect("!!el('[data-cross-worlds]') && !!el('[data-cross-next]:disabled')","world and people guide");
        await capture("empty-cross");
        await js("tap('[aria-label=取消跨界建群]')");
        CrossSeed(profile);
        async Task Start(string path,string name)
        {
            await js("listNow()");
            await expect("el('[data-new-cross]').offsetWidth>0","visible cross entry "+name);
            await js("tap('[data-new-cross]')");
            await expect("!!el('[data-path=new]:enabled') && !!el('[data-cross-name]')","initial path "+name);
            if(path!="new")
            {
                await js($"tap('[data-path={path}]')");
                await expect($"!!el('[data-path={path}]:enabled') && !!el('[data-cross-branch]')","path loaded "+path);
            }
            if(path!="reuse")await js($"typeWorld('[data-cross-name]','{(path=="new"?"星桥":"暮色副本")}')");
            await expect("!!el('[data-cross-next]:enabled')","valid target "+name);
        }
        async Task Create(string path,string name,int n,bool periods=false)
        {
            if(!periods)
            {
                await Start(path,name);
                await js("nextStep()");
                await expect("!!el('[data-cross-mode]')","members step "+path);
                await js("tap('[data-cross-back]')");
                await expect("!!el('[data-cross-next]:enabled')","back "+path);
                await js("tap('[aria-label=取消跨界建群]')");
                using var check=new Store(profile.Database);
                if(check.GroupRooms.Count()!=n-1)throw new InvalidOperationException();
                Console.WriteLine("PASS cancel no extra group "+path);
            }
            await Start(path,name);
            if(n==2)await expect("wizard().innerText.includes('两座南门') && wizard().innerText.includes('私聊 · 女骑士')","sharing includes correct prior private");
            if(n<=3)await capture(path+"-start");
            await js("nextStep()");
            await expect("many('[data-cross-person]').length>=2","catalog "+name);
            if(periods)
            {
                await js("actors('沈清霜').forEach(b=>b.click())");
                await expect("many('[data-period]').length===2","two versions selected");
                await js("field('[data-period]',0,'少女');field('[data-period]',1,'成年')");
            }
            else
            {
                await js("pickCross('女骑士');pickCross('医生')");
                if(path=="copy")
                {
                    await js("typeWorld('[data-cross-mode]','independent');field('[data-cross-label]',many('[data-cross-label]').findIndex(e=>e.value==='女骑士'),'银甲')");
                    await expect("wizard().innerText.includes('独立参与者')","independent identity");
                }
                if(path=="reuse")await expect("el('[data-cross-mode]').disabled","identity locked on reuse");
            }
            await expect("!!el('[data-cross-next]:enabled') && many('[data-period]').length===2","selected "+name);
            if(n==1 || periods)await capture(path+"-members");
            await js("nextStep()");
            await expect("many('[data-cross-seat]').length===3","media step "+name);
            if(periods)
            {
                await expect("['少女','成年'].every(t=>many('[data-cross-seat] b').filter(e=>e.innerText.includes(t)).length===1)",
                    "periods disambiguated while editing motives and media");
                await capture("periods-media");
            }
            await js($"typeWorld('[data-cross-title]','{name}');typeWorld('[data-cross-origin]','偶然接通一条陌生的文字通道')");
            await js("""
                many('[data-cross-seat]').forEach((s,i)=>{
                  if(i)field('[data-medium]',i,/骑士|银甲/.test(s.innerText)?'传音玉佩':s.innerText.includes('医生')?'手机':
                    s.innerText.includes('少女')?'纸鹤':'传音符')
                })
                """);
            await expect("!!el('[data-cross-confirm]:enabled')","ready for preview "+name);
            await js("confirmCross()");
            await expect("many('.cross-group .review-pick').length===3 && wizard().innerText.includes('共用生活分支时钟')","review "+name);
            if(n==1)
            {
                var people=new People(profile);
                people.Apply(new(Key(),people.Read().Revision,"profile",Name:"我",Text:"作者备注"));
                await js("confirmCross()");
                await expect("!!el('[data-cross-refresh]') && counts.open===0","stale preview denied");
                await capture("conflict");
                await js("tap('[data-cross-refresh]')");
                await expect("!!el('[data-cross-next]:enabled') && el('[data-cross-name]').value==='星桥'","target retained");
                await js("nextStep()");
                await expect("many('[data-period]').length===2","retained members");
                await js("nextStep()");
                await expect("el('[data-cross-title]')?.value==='两座南门' && many('[data-medium]').some(e=>e.value==='传音玉佩')","retained author edits");
                await js("confirmCross()");
                await expect("many('.cross-group .review-pick').length===3","fresh preview");
            }
            await expect("wizard().scrollWidth<=wizard().clientWidth && el('[data-cross-confirm]').getBoundingClientRect().bottom<=innerHeight","confirmation fits "+name);
            await capture(path+"-review"+n);
            await js("confirmCross();confirmCross()");
            await expect($"el('[data-cross-confirm]:enabled')?.innerText==='核对建群结果' && counts.open==={n}","one open lost receipt "+name);
            await js("confirmCross()");
            await expect($"!wizard() && title()==='{name}' && !!input() && posts()===0 && counts.query==={n} && clean()","status only, clean room "+name);
        }
        async Task Talk(bool periods)
        {
            await js("write('你们好，我在南门等人。明天南门见？');key()");
            await expect($"posts()===1 && !!el('[data-invite-reply]:enabled') && counts.respond==={(periods?1:0)}","only local user line");
            await js("tap('[data-invite-reply]')");
            await expect("!!el('[data-start-reply]:enabled')","explicit simulated preview");
            await js("tap('[aria-label=核对本地模拟] summary')");
            await expect("el('dialog[open] details')?.innerText.includes('speakers') && !/不可见资料|隐蔽背景|作者备注|私人暗号/.test(el('dialog[open]').innerText)","wire common projection");
            if(!periods)
            {
                await expect("['手机','传音玉佩','白塔城','海州市'].every(t=>el('dialog[open] details').innerText.includes(t))","wire two sources and devices");
                await capture("wire");
            }
            await js("tap('[data-start-reply]')");
            await expect("posts()>=2","first simulated delivery");
            await Task.Delay(3100);
            await expect("posts()===3 && el('[data-group-state]').innerText.includes('2/2')","one round two replies");
        }
        async Task Visit(string name,bool existing=false)
        {
            await js($"person('{name}')");
            await expect(existing?"!!el('[data-member-private]')":"!!el('[data-start-private]')","member link "+name);
            if(!existing && name=="女骑士")await capture("member");
            await js(existing?"tap('[data-member-private]')":"tap('[data-start-private]')");
            await expect($"!!el('[data-return-group]') && title()?.includes('{name}') && !!input()","exact private "+name);
            if(name=="女骑士")
            {
                if(existing)await expect("input().value==='私人暗号'","shared private draft");
                else await js("write('私人暗号')");
            }
            await js("tap('[data-return-group]')");
            await expect("!!el('.group-space') && !!input() && !el('.conversation').innerText.includes('私人暗号')","private returns to clean group");
        }
        await Create("new","两座南门",1);
        await js("""
            const postCross=(endpoint,value)=>original('/api/groups/'+endpoint,{method:'POST',
              headers:{'Content-Type':'application/json'},body:JSON.stringify(value)})
            ;(async()=>{
              const spaces=await (await original('/api/groups/spaces')).json()
              const world=spaces[0].id,branch=spaces[0].branches[0].id,bad=crypto.randomUUID()
              const plan=await (await original('/api/groups/cross?path=reuse&world='+world+'&branch='+branch)).json()
              const seat=(source,environment)=>({pick:{source,label:'称呼',medium:'文字',showArt:false,motive:'测试动机'},
                intro:{period:'本期',understanding:'文字',attitude:'试探',stay:'旁听'},environment})
              const members=plan.people.filter(s=>s.existing).map(s=>seat(s.id,s.environment))
              const request={path:'reuse',worldId:world,branchId:branch,intent:crypto.randomUUID(),operationId:crypto.randomUUID(),
                stamp:plan.stamp,name:'',label:'验证',origin:'来历',rules:'',cover:null,mode:'remote',me:seat(plan.me.source,null),members}
              const variants=[{worldId:bad},{branchId:bad},{stamp:'old'},{mode:'independent'},{me:seat(bad,null)},
                {members:[members[0],seat(bad,members[1].environment)]},
                {members:[members[0],seat(members[1].pick.source,members[0].environment)]}]
              const responses=await Promise.all(variants.map(diff=>postCross('cross-preview',{...request,...diff})))
              window.deniedCross=await Promise.all(responses.map(async r=>r.status===400 && !/测试动机|隐蔽背景|不可见资料|作者备注/.test(await r.text())))
            })()
            """);
        await expect("window.deniedCross?.length===7 && deniedCross.every(Boolean)","seven forged HTTP sources denied without secrets");
        await Talk(false);
        await expect("['白塔城的南门','海州市的南门','玉佩','手机'].every(t=>el('.chat-scroll').innerText.includes(t))","different gates and media");
        await capture("ordinary");
        await js("tap('[data-group-display]')");
        await expect("many('.chat-scroll.immersive .action').length===2","immersive two marked actions");
        await capture("immersive");
        await js("write('约定待核')");
        await Visit("女骑士");
        await expect("input().value==='约定待核'","returned to group draft");
        await Create("reuse","异乡见闻",2);
        await Visit("女骑士",true);
        window.Size=new(720,480);
        await Create("copy","另一条路",3);
        await js("tap('[data-toggle-art]')");
        await expect("el('.group-space').offsetWidth>0 && panel().includes('银甲') && panel().includes('独立参与者')","narrow drawer copy");
        await capture("small");
        await js("el('.cross-life').scrollIntoView()");
        await capture("small-life");
        await js("tap('[aria-label=收起群空间]')");
        window.Size=new(1366,768);
        await Create("reuse","两个清霜",4,true);
        await Talk(true);
        await expect("['少女','成年','纸鹤','传音符'].every(t=>el('.chat-scroll').innerText.includes(t))","period markers in timeline");
        await capture("periods");
        await Visit("少女");
        await Visit("成年");
        await js("typeWorld('[aria-label=查找会话]','私人暗号')");
        await expect("many('[data-room]').length===0","search excludes private draft");
        await js("typeWorld('[aria-label=查找会话]','');listWorlds()");
        await expect("!!findText('[data-world]','星桥') || !!findText('.world-card','星桥')","space in world list");
        await js("(findText('[data-world]','星桥')||findText('.world-card','星桥')).click()");
        await expect("el('.world-detail')?.innerText.includes('两座南门') && el('.world-detail').innerText.includes('暮色副本')","world detail shared chats");
        await capture("world");
        await js("tap('nav button:nth-child(4)')");
        await expect("many('[data-room]').length===7 && !!input()","four groups and three privates");
    }
}
