using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Web.WebView2.Core;

namespace DreamFlow;

static partial class GroupSmoke
{
    internal static int ArchiveLaunch()
    {
        var folder=Directory.CreateTempSubdirectory(Prefix);
        var result=Pair(folder,false,archive:true);
        if(result!=0)return result;
        var profile=new Profile(folder.FullName);
        using var db=new Store(profile.Database);
        var a=db.GroupRooms.Single(g=>g.Label=="听雨阁");
        var b=db.GroupRooms.Single(g=>g.Label=="同游");
        var cross=db.GroupRooms.Single(g=>g.Label=="两座南门");
        var priv=db.ChatThreads.Single(t=>t.Label=="沈清霜");
        if(db.WorldRevisions.Any(r=>r.Name=="待删除的测试世界") ||
            db.Worlds.Count()!=4 || db.Worlds.Count(w=>w.Archived)!=1 ||
            db.ChatThreads.Count()!=2 || db.GroupRooms.Count()!=3 || db.GroupPosts.Count(g=>g.ConversationId==a.Id)!=2 ||
            db.GroupPosts.Count(g=>g.ConversationId==b.Id)!=4 || db.GroupPosts.Count(g=>g.ConversationId==cross.Id)!=3 ||
            db.GroupInputs.Find(a.Id) is not {Text:"雨停再出发",Anchor:>0} || db.ChatInputs.Find(priv.Id)?.Text!="单独的私聊草稿" ||
            db.ChatMessages.Count()!=6 || db.GroupRounds.Single(x=>x.ConversationId==a.Id).State!="stopped" ||
            db.GroupDeliveries.Count()!=6 || db.ModelCalls.Count()!=6 || db.Charges(false).Count(c=>c.State=="settled")!=6 ||
            db.Charges(true).Any() || db.ArchiveStates.Any(x=>x.Archived && x.Kind!="world"))
            throw new InvalidOperationException("archive desktop audit");
        Backup.Verify(Backup.Create(profile));
        Console.WriteLine("PASS archive SQLite two private, three groups, interrupted prefix, six local charges, no online, backup verified");
        return 0;
    }

    // 只准备已存在的两段私聊、两个共享成员的群和一处独立跨界空间。
    // 群内留一段已打断的本地回应，后续归档、恢复、拒删与新发言均通过 WebView2。
    static async Task SeedArchive(Profile profile)
    {
        await Seed(profile);
        var people=new People(profile);
        var worlds=new Worlds(profile);
        using var demo=new ModelCallExecutor(profile,new MockCompletions());
        Action? stop=null;
        using var g=new GroupChat(profile,demo,notify:()=>{stop?.Invoke();return Task.CompletedTask;});
        var world=worlds.List().Single(w=>w.Settings.Name=="九州仙途");
        var branch=people.Read().Instances.First().BranchId;
        var plan=g.Plan(world.Id,branch);
        GroupPick Pick(GroupCandidate p)=>new(p.Source,p.Name,"传音玉佩","同行",false);
        Guid Open(string name)=>g.Open(new(Key(),Key(),world.Id,branch,plan.Stamp,name,"商量行程","仅传文字",
            plan.Cover,Pick(plan.Me),plan.Candidates.Select(Pick).ToArray()));
        var first=Open("听雨阁");
        Open("同游");
        Guid Person(string city,string name)
        {
            var source=worlds.Apply(new(Key(),"create",Name:city)).WorldId;
            var root=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name));
            return people.Apply(new(Key(),people.Read().Revision,"version",Id:root,WorldId:source,Name:name));
        }
        var knight=Person("白塔城","女骑士");
        var doctor=Person("海州市","医生");
        var cross=g.Cross("new");
        CrossPick Seat(Guid? id,Guid? home,string name)=>new(new(id,name,id==knight?"传音玉佩":"手机","偶遇",false),
            home,new("现在","文字","相识","陌生"));
        var open=new CrossOpen(Key(),Key(),"new",null,null,cross.Stamp,"星桥","两座南门","意外接通","仅传文字",null,
            cross.Mode,Seat(cross.Me.Source,null,"我"),cross.People.Where(c=>c.Id==knight || c.Id==doctor)
                .Select(c=>Seat(c.Id,c.Environment,c.Name)).ToArray());
        g.OpenCross(open with {Proof=g.PreviewCross(open)});
        g.Send(new(Key(),first,Key(),0,"明天山门见？",g.Page(first).Room.Detail!.Stamp));
        var ask=g.Preview(first);
        var turn=new GroupRespond(Key(),first,ask.InputId,ask.Proof,ask.ConfirmCost);
        var prefix=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stop=()=>{
            if(g.Page(first).Room.Detail!.Round is not {State:"sending",Delivered:1})return;
            stop=null;
            g.Stop(new(first,turn.OperationId));
            prefix.TrySetResult();
        };
        g.Respond(turn);
        await prefix.Task.WaitAsync(TimeSpan.FromSeconds(25));
        if(g.Page(first).Room.Detail!.Round is not {State:"stopped",Delivered:1,Total:3})throw new InvalidOperationException();
        g.Display(new(first,new(true,true,false,true)));
        g.Position(new(first,2,true));
        Console.WriteLine("PASS seed interrupted after first delivery, original prefix and one local reservation");
    }

    static async Task Archive(Shell window,Profile profile,bool restart,Func<string,string,Task> expect,
        Func<string,Task<string>> js,Func<string,Task> capture,LocalServer server)
    {
        Console.WriteLine("WebView2 synthetic controls, Ctrl+Enter, local model only, SQLite, no live service");
        await js("""
            const navChat=()=>tap('nav button:nth-child(4)'), navPeople=()=>tap('nav button:nth-child(2)'),
              roomNamed=name=>many('[data-room]').find(r=>r.querySelector('b')?.innerText===name),
              cardNamed=name=>many('[data-card]').find(r=>r.title===name),
              worldNamed=name=>many('.world-card').find(r=>r.title===name),
              arch=()=>el('[data-archive-dialog][open]'),
              confirmed=()=>arch()?.querySelector('[data-archive-confirm]:enabled'),
              confirmArchive=()=>confirmed().click(), cancelArchive=()=>arch().querySelector('[data-archive-cancel]').click(),
              readOnly=()=>!!el('[data-archive-reason]') && !input(),
              hasTitle=name=>title()===name,
              mention=(text)=>el('.transcript')?.innerText.includes(text),
              archiveFetch=window.fetch, http=(path,body)=>archiveFetch('/api/'+path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)})
            """);
        if(restart)
        {
            await expect("hasTitle('听雨阁') && posts()===2 && input()?.value==='雨停再出发' && mention('明天山门见')",
                "cold group, prefix and draft intact");
            await expect("!!roomNamed('听雨阁')?.querySelector('[aria-label=已置顶]') && !!roomNamed('听雨阁').querySelector('[aria-label=免打扰]') && el('[data-group-display]')?.getAttribute('aria-pressed')==='true'",
                "cold pinned, muted and immersive preferences");
            await capture("archive-cold");
            await js("roomNamed('沈清霜').click()");
            await expect("hasTitle('沈清霜') && posts()===4 && input()?.value==='单独的私聊草稿'","cold private original, new turn and unsent draft");
            await js("roomNamed('两座南门').click()");
            await expect("hasTitle('两座南门') && posts()===3 && mention('玉佩') && mention('手机')","cold independent cross-world history");
            await js("listWorlds()");
            await expect("!!worldNamed('九州仙途') && !worldNamed('待删除的测试世界') && !worldNamed('白塔城')","cold active world list");
            await js("tap('[data-archived-world]')");
            await expect("!!worldNamed('白塔城') && !worldNamed('待删除的测试世界') && many('.world-card').length===1",
                "cold archived source remains, deleted test world absent in both lists");
            return;
        }
        async Task Review(string kind,string action,string name)
        {
            if(kind=="room")
            {
                await expect("!!el('[data-chat-settings]:enabled')","chat settings available "+name);
                await js("tap('[data-chat-settings]')");
            }
            await expect($"!!el('[data-{action}-{kind}]:enabled')",action+" available "+name);
            await js($"tap('[data-{action}-{kind}]')");
            await expect($"arch()?.querySelector('h3')?.innerText==='{name}'",action+" exact target "+name);
        }
        async Task Commit(string label)
        {
            await expect("!!confirmed()","reviewed "+label);
            await js("confirmArchive()");
            await expect("!arch()","completed "+label);
        }
        async Task Select(string name)
        {
            await expect($"!!roomNamed('{name}')","find "+name);
            await js($"roomNamed('{name}').click()");
            await expect($"hasTitle('{name}') && !!input()","writable "+name);
        }
        async Task Invite(string question)
        {
            await js($"write('{question}');key()");
            await expect("posts()===1 && !!el('[data-invite-reply]:enabled')","one user message, explicit invitation");
            await js("tap('[data-invite-reply]')");
            await expect("!!el('[data-start-reply]:enabled')","review local actor");
            await js("tap('[data-start-reply]')");
        }
        await expect("!!el('[data-new-world]')","empty library, create a disposable world");
        await js("tap('[data-new-world]')");
        await expect("!!el('[data-world-name]')","first world editor");
        await js("worldName('待删除的测试世界')");
        await expect("!!el('[data-save-world]:enabled')","world name accepted");
        await js("saveWorld()");
        await Review("world","archive","待删除的测试世界");
        await js("cancelArchive()");
        await expect("!arch() && !!el('[data-edit-world]')","cancel leaves world writable");
        await js("""
            const receipts={apply:0,status:0};
            window.fetch=async(p,o)=>{
              const response=await archiveFetch(p,o)
              if(p==='/api/archive/apply' && response.ok && ++receipts.apply===1)return new Response('{}',{status:507})
              if(p==='/api/archive/status' && response.ok)receipts.status++
              return response
            }
            """);
        await Review("world","archive","待删除的测试世界");
        await js("confirmArchive()");
        await expect("!!arch()?.querySelector('[data-archive-status]:enabled') && receipts.apply===1","lost archive receipt offers lookup");
        await js("tap('[data-archive-status]')");
        await expect("!arch() && receipts.status===1 && receipts.apply===1 && !!el('[data-restore-world]')","status lookup without second archive");
        await Review("world","restore","待删除的测试世界");
        await Commit("restore first world");
        await Review("world","archive","待删除的测试世界");
        await Commit("archive before deletion");
        await Review("world","delete","待删除的测试世界");
        await expect("!!el('[data-delete-check]') && !confirmed()","permanent deletion requires checkbox");
        await js("tap('[data-delete-check]');cancelArchive()");
        await expect("!arch() && !!el('[data-restore-world]')","deletion cancellation leaves archived object");
        await Review("world","delete","待删除的测试世界");
        await expect("!!el('[data-delete-check]:not(:checked)') && !confirmed()","old deletion confirmation not reused");
        await js("tap('[data-delete-check]')");
        await capture("archive-delete");
        await Commit("delete empty world");
        await expect("!!el('[data-new-world]') && !el('.world-card')","empty library after safe deletion");
        // 初始化用例的投递和同步 Dispose 必须位于线程池，避免窗口线程等待自己的交付回调。
        await Task.Run(()=>SeedArchive(profile));
        await js("navChat()");
        await expect("many('[data-room]').length===5 && hasTitle('听雨阁') && posts()===2 && !!input()","two linked groups, two private and one cross-world");
        await js("write('雨停再出发')");
        await Review("room","archive","听雨阁");
        await capture("archive-impact");
        await Commit("archive one linked group");
        await expect("readOnly() && !roomNamed('听雨阁') && !!roomNamed('同游') && !!roomNamed('沈清霜') && posts()===2",
            "pinned room hidden, archived history readable, other conversations still active");
        await js("typeWorld('.chat-search input','听雨阁')");
        await expect("many('[data-room]').length===0","active search excludes archived room");
        await js("tap('[data-archived-room]')");
        await expect("many('[data-room]').length===1 && !!roomNamed('听雨阁') && !el('[data-unread]')","archived search only, no unread badges");
        await capture("archive-readonly");
        await js("""
            const stored=roomNamed('听雨阁').dataset.room
            ;(async()=>{
              const r=await archiveFetch('/api/groups/'+stored),page=await r.json(),
                fake={operationId:crypto.randomUUID(),conversationId:stored,messageId:crypto.randomUUID(),
                  text:'绕过界面',revision:page.input.revision,mode:'group',stamp:page.room.detail.stamp}
              const tried=await Promise.all([http('groups/send',fake),http('groups/preview',{conversationId:stored}),
                http('archive/preview',{kind:'private',id:stored,action:'restore'}),
                http('archive/apply',{kind:'group',id:stored,action:'restore',operationId:crypto.randomUUID(),token:'A'.repeat(64)})])
              window.probes=[r.status,page.input.text,page.input.anchor,page.room.ownArchived,...tried.map(x=>x.status)]
            })()
            """);
        await expect("window.probes?.length===8 && probes[0]===200 && probes[1]==='雨停再出发' && probes[2]>0 && probes[3] && probes.slice(4).every(s=>s===400)",
            "direct API archived history and anchor, blocked send, invitation, wrong kind and forged restore");
        await js("typeWorld('.chat-search input','');tap('.room-filter button')");
        await Select("同游");
        await Invite("明天出发吗？");
        await expect("posts()===2 || posts()===3 || posts()===4","other group starts responding");
        await expect("posts()>=3","other group second speaker");
        await expect("posts()===4 && many('.speech:not(.mine)').length===3","other group full response");
        await Select("沈清霜");
        await js("write('我仍可以和你说话吗？');key()");
        await expect("posts()===4 && input()?.value===''","private independent response");
        await js("write('单独的私聊草稿')");
        await Review("room","archive","沈清霜");
        await Commit("archive private");
        await expect("readOnly() && !roomNamed('沈清霜') && posts()===4","private archived independently");
        await js("tap('[data-archived-room]')");
        await expect("many('[data-room]').length===2 && !!roomNamed('听雨阁')","find two archived conversations");
        await js("roomNamed('听雨阁').click()");
        await expect("hasTitle('听雨阁') && readOnly() && posts()===2","reopen archived group without sending");
        await Review("room","restore","听雨阁");
        await Commit("restore one group");
        await expect("!!roomNamed('听雨阁') && !roomNamed('沈清霜') && input()?.value==='雨停再出发' && posts()===2 && clean()",
            "restored group draft and prefix without resuming interrupted response");
        await js("many('[data-member]').find(m=>m.innerText.includes('沈清霜')).click()");
        await expect("!!el('[data-member-private]')","existing personal connection");
        await js("tap('[data-member-private]')");
        await expect("hasTitle('沈清霜') && readOnly() && posts()===4","member link to original archived thread");
        await js("listWorlds()");
        await expect("!!worldNamed('九州仙途')","world selector refreshed");
        await js("worldNamed('九州仙途').click()");
        await Review("world","archive","九州仙途");
        await expect("arch().innerText.includes('听雨阁') && arch().innerText.includes('同游') && arch().innerText.includes('沈清霜')",
            "world scope includes both groups and private thread");
        await capture("archive-world");
        await Commit("archive ordinary source");
        await Review("world","restore","九州仙途");
        await Commit("restore ordinary source");
        await js("listWorlds()");
        await expect("!!worldNamed('白塔城')","source world available");
        await js("worldNamed('白塔城').click()");
        await Review("world","archive","白塔城");
        await Commit("archive source of cross-world copy");
        await js("navChat()");
        await expect("!!roomNamed('同游') && !roomNamed('沈清霜')","world restore leaves manually archived private thread alone");
        await Select("两座南门");
        await Invite("南门见？");
        await expect("posts()>=2","cross-world first reply");
        await expect("posts()===3 && mention('玉佩') && mention('手机')","cross-world copy still speaks by jade and phone");
        await capture("archive-cross");
        await js("navPeople()");
        await expect("!!el('[data-versions]')","ordinary character catalog");
        await js("tap('[data-versions]')");
        await expect("!!cardNamed('沈清霜')","world-specific character card");
        await js("cardNamed('沈清霜').click()");
        await Review("card","archive","沈清霜");
        await Commit("archive one world version");
        await Review("card","delete","沈清霜");
        await expect("!!arch()?.querySelector('[data-archive-blocked]') && !confirmed()","dependent instance and history block destructive deletion");
        await capture("archive-dependency");
        await js("cancelArchive();tap('[data-return]')");
        await expect("!cardNamed('沈清霜') && !!el('[data-archived-card]')","active catalog hides archived version");
        await js("tap('[data-archived-card]')");
        await expect("!!cardNamed('沈清霜')","archived card filter");
        await js("cardNamed('沈清霜').click()");
        await Review("card","restore","沈清霜");
        await Commit("restore specific world version");
        await expect("!!el('[data-open-chat]:enabled') && !!el('[data-archive-card]')","character opens private lookup");
        await js("tap('[data-open-chat]')");
        await expect("el('[data-existing-private]')?.innerText.includes('已归档')","card finds existing archived thread");
        await js("tap('[data-existing-private]')");
        await expect("hasTitle('沈清霜') && readOnly() && posts()===4","same private from character card");
        window.Size=new(720,480);
        await expect("innerWidth<=720 && innerHeight<=480 && el('[data-chat-settings]')?.getBoundingClientRect().right<=innerWidth",
            "actual compact viewport and reachable chat settings");
        await Review("room","restore","沈清霜");
        await expect("confirmed()?.getBoundingClientRect().bottom<=innerHeight && confirmed()?.getBoundingClientRect().right<=innerWidth",
            "compact restore button in viewport");
        await capture("archive-narrow");
        await Commit("restore original private");
        await expect("input()?.value==='单独的私聊草稿' && posts()===4","private draft and exact messages restored");
        window.Size=new(1366,768);
        await expect("innerWidth>1100","restore actual wide viewport");
        await Select("听雨阁");
        await ArchiveReconnect(window,js,expect,server);
        await capture("archive-restored");
    }

    static async Task ArchiveReconnect(Shell window,Func<string,Task<string>> js,Func<string,string,Task> expect,LocalServer server)
    {
        var core=window.Web.CoreWebView2;
        bool drop=true;
        void Lose(object? _,CoreWebView2WebResourceRequestedEventArgs e)
        {
            if(!drop || new Uri(e.Request.Uri).AbsolutePath!="/changes" || e.Request.Method!="GET")return;
            drop=false;
            e.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
        }
        await js("""
            const linkStates=[];
            new MutationObserver(()=>linkStates.push(el('.shell').dataset.connection))
              .observe(el('.shell'),{attributes:true,attributeFilter:['data-connection']})
            """);
        core.WebResourceRequested+=Lose;
        try
        {
            await server.NotifyChat();
            await expect("linkStates.includes('reconnecting') && linkStates.at(-1)==='connected'","restored group reconnects after 503");
        }
        finally {core.WebResourceRequested-=Lose;}
        await server.NotifyChat();
        await expect("hasTitle('听雨阁') && posts()===2 && input()?.value==='雨停再出发' && clean()",
            "reconnect preserves interrupted prefix without regenerating");
    }
}
