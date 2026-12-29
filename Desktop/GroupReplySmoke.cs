using DreamFlow.Core;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow;

static partial class GroupSmoke
{
    static int AuditReplies(Store db,Profile p,Guid room)
    {
        var history=db.GroupPosts.Where(x=>x.ConversationId==room).OrderBy(x=>x.Sequence).ToArray();
        var turns=db.GroupRounds.OrderBy(x=>x.Start).ToArray();
        if(turns.Length!=3 || turns[0].State!="stale" || turns[1].State!="empty" || turns[2].State!="done" ||
            db.GroupDeliveries.Count()!=4 || db.GroupVersions.Count()!=11 || history.Length!=11 ||
            db.GroupInputs.Find(room) is not {Text:"下次再聊",Anchor:>0} ||
            db.ChatInputs.Count(i=>i.Text=="私聊草稿" && i.Anchor==1)!=2 || db.ChatMessages.Count()!=4 ||
            db.GroupRevisions.Count(r=>r.ConversationId==room)!=5 || db.Instances.Count()!=4 ||
            db.ModelCalls.Count()!=5 || db.Charges(false).Count(c=>c.State=="settled")!=5 ||
            db.Charges(true).Any() || turns.Any(t=>db.ModelCalls.Find(t.TaskId)?.OperationId!=t.Id) ||
            db.GroupVersions.Find(history[0].Id,1)?.Text!="明天还在山门见吗？" ||
            db.GroupVersions.Find(history[3].Id,1)?.Text!="先等等，改走北门。")throw new InvalidOperationException();
        Backup.Verify(Backup.Create(p));
        Console.WriteLine("PASS SQL 11 posts four replies, three group calls, two private calls, five settlements, zero online");
        Console.WriteLine("PASS unchanged original post, private drafts and positions, final group anchor and backup");
        return 0;
    }

    static async Task Replies(Shell window,Profile p,bool restart,Func<string,string,Task> expect,
        Func<string,Task<string>> js,Func<string,Task> capture,LocalServer server)
    {
        if(restart)
        {
            await expect("title()==='听雨阁' && posts()===11 && input()?.value==='下次再聊' && clean()","rounds restored without replay");
            await expect("many('[data-member]').length===4 && el('[data-group-state]')?.innerText.includes('3/3') && many('.speech:not(.mine)').length===4","cold member and delivery counts");
            await capture("round-cold");
            await js("select('同游')");
            await expect("title()==='同游' && posts()===0 && many('[data-member]').length===3","second group still independent");
            await js("select('听雨阁')");
            await expect("title()==='听雨阁' && posts()===11 && input()?.value==='下次再聊'","return after cold switch");
            return;
        }
        await expect("title()==='听雨阁' && posts()===1 && input()?.value==='后续草稿' && clean()","previous one post with draft");
        using(var db=new Store(p.Database))
            if(db.GroupRounds.Any() || db.ModelCalls.Count()!=2 || db.ChatMessages.Count()!=4 || db.GroupVersions.Single().Text!="明天还在山门见吗？")
                throw new InvalidOperationException();
        Console.WriteLine("PASS no automatic responses to existing history");
        var people=new People(p);
        people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"白夜",Text:"不可见资料"));
        await js("""
            const real=window.fetch, count={change:0,respond:0},mod=()=>el('.group-settings:modal'),
              chooseModel=()=>{const f=el('[data-group-model]');f.value='demo';f.dispatchEvent(new Event('change'))},
              clickBy=(s,t)=>many(s).find(e=>e.innerText.includes(t)).click()
            window.fetch=async(p,o)=>{
              const r=await real(p,o)
              if(p==='/api/groups/change' && r.ok && ++count.change===1)return new Response('{}',{status:507})
              if(p==='/api/groups/respond' && r.ok && ++count.respond===2)return new Response('{}',{status:507})
              return r
            }
            const current=el('[data-room][aria-current=true]').dataset.room,
              privateId=many('[data-room]').find(e=>e.innerText.includes('私聊')).dataset.room,
              post=(path,data)=>real('/api/'+path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)})
            ;(async()=>{
              const settings=await (await real('/api/groups/'+current+'/settings')).json()
              const form={...settings.form,operationId:crypto.randomUUID()}
              const responses=await Promise.all([
                real('/api/groups/'+privateId+'/settings'),real('/api/groups/'+privateId+'/preview'),
                post('groups/change',{...form,stamp:'obsolete'}),
                post('groups/change',{...form,members:form.members.slice(1)}),
                post('groups/stop',{conversationId:privateId,roundId:crypto.randomUUID()}),
                post('groups/respond',{conversationId:current,inputId:crypto.randomUUID(),operationId:crypto.randomUUID(),proof:'invalid'}),
                post('groups/respond',{conversationId:current,senderId:form.members[1].source,inputId:crypto.randomUUID(),operationId:crypto.randomUUID(),proof:'invalid'})
              ])
              window.denials=await Promise.all(responses.map(async r=>r.status===400 && !/隐蔽动机|不可见资料|后续草稿|私聊原文/.test(await r.text())))
            })()
            """);
        await expect("window.denials?.length===7 && denials.every(Boolean)","seven wrong HTTP commands return 400 without protected data");
        async Task Open(int n)
        {
            await js("tap('[data-group-settings]')");
            await expect($"!!mod() && many('[data-edit-member]').length==={n}","settings roster "+n);
        }
        async Task Save(int n,int revision)
        {
            await js("tap('[data-review-edit]')");
            await expect("!!el('[data-save-group]:enabled')","membership impact review");
            if(revision==2)await capture("join");
            await js("tap('[data-save-group]')");
            if(revision==1)
            {
                await expect("el('[data-save-group]:enabled')?.innerText==='核对保存结果'","lost change response read back");
                await js("tap('[data-save-group]')");
            }
            await expect($"!mod() && many('[data-member]').length==={n} && count.change==={revision} && !!input()","applied settings "+revision);
        }
        async Task Send(string message,int n)
        {
            await js($"write('{message}');key()");
            await expect($"posts()==={n} && !!el('[data-invite-reply]:enabled') && input()?.value===''","committed user line "+n);
        }
        async Task Respond(int n)
        {
            await js("tap('[data-invite-reply]')");
            await expect("!!el('[data-start-reply]:enabled') && !/隐蔽动机|不可见资料|私聊原文/.test(el('[aria-label=核对本地模拟]').innerText)","common response preview");
            if(n==1)
            {
                await capture("preview");
                await js("tap('[aria-label=核对本地模拟] summary')");
                await expect("!!el('[aria-label=核对本地模拟] details[open]') && el('[aria-label=核对本地模拟]').innerText.includes('speakers')","actual serialized simulated messages");
                await capture("wire");
            }
            if(n==3)await expect("!/(离群暗号|旧日约定|改走北门|私聊原文)/.test(el('[aria-label=核对本地模拟]').textContent)","rejoin request excludes old intervals");
            await js("tap('[data-start-reply]')");
            if(n==2)
            {
                await expect("el('[data-start-reply]:enabled')?.innerText==='核对回应'","response acknowledgement lost");
                await js("tap('[data-start-reply]')");
            }
            await expect($"count.respond==={n} && !el('[aria-label=核对本地模拟]:modal')","one explicit request "+n);
        }
        await Open(3);
        await js("chooseModel();field('[data-edit-label]',1,'同行者');typeWorld('.group-settings textarea','商量出发时辰')");
        await capture("settings");
        await Save(3,1);
        await expect("el('.group-space').innerText.includes('商量出发时辰') && el('.group-space').innerText.includes('会话指定')","effective target and origin visible");
        await Send("明天从山门出发，几点合适？",2);
        await Respond(1);
        await expect("posts()===3 && el('[data-group-state]')?.innerText.includes('1/3') && !!el('[data-chat-stop]')","first delivery interruptible");
        await js("write('先等等，改走北门。');key()");
        await expect("posts()===4 && el('[data-group-state]')?.innerText.includes('失效')","interruption invalidates only remainder");
        await capture("interruption");
        await Open(3);
        await js("clickBy('[data-add-member]','白夜')");
        await expect("many('[data-edit-member]').length===4","new member form");
        await js("field('[data-edit-motive]',3,'隐蔽动机')");
        await Save(4,2);
        await Send("旧日约定暂缓，不用回复。",5);
        await Respond(2);
        await expect("el('[data-group-state]')?.innerText.includes('无人回应') && posts()===5","empty batch has no fake message");
        await Open(4);
        await js("many('[data-edit-member]').find(m=>m.querySelector('[data-edit-label]').value==='白夜').querySelector('[data-remove-member]').click()");
        await Save(3,3);
        await Send("离群暗号仅在场者可见。",6);
        await Open(3);
        await js("clickBy('[data-add-member]','白夜')");
        await expect("many('[data-edit-member]').length===4","same instance rejoining");
        await js("field('[data-edit-motive]',3,'隐蔽动机')");
        await Save(4,4);
        await Send("明天去山门再商量。",7);
        await Respond(3);
        await expect("posts()===8 && !!el('[data-chat-stop]')","first new delivery");
        await js("write('下次再聊');select('同游')");
        await expect("title()==='同游' && posts()===0 && input()?.value===''","fast switch isolated");
        await server.NotifyChat();
        await server.NotifyChat();
        await js("select('听雨阁')");
        await expect("title()==='听雨阁' && input()?.value==='下次再聊'","return keeps following draft");
        // 等待后端完成提交，再用原有窗口等待核对 DOM。轮询不推进送达。
        var clock=Stopwatch.StartNew();
        while(true)
        {
            using var db=new Store(p.Database);
            if(db.GroupRounds.Any(r=>r.State=="done") && db.GroupDeliveries.Count()==4)break;
            if(clock.Elapsed>TimeSpan.FromSeconds(12))throw new TimeoutException();
            await Task.Delay(80);
        }
        await expect("posts()===10 && el('[data-group-state]')?.innerText.includes('3/3') && clean()","complete once after duplicate signals");
        await capture("multiple");
        await js("many('[data-member]').find(m=>m.innerText.includes('同行者')).click()");
        await expect("!!el('[data-member-private]')","same private actor link");
        await js("tap('[data-member-private]')");
        await expect("posts()===2 && input()?.value==='私聊草稿'","private history and draft unaffected");
        await js("tap('[data-return-group]')");
        await expect("title()==='听雨阁' && posts()===10 && input()?.value==='下次再聊'","private return keeps group");
        await Send("今天先到这里。",11);
        await js("write('下次再聊')");
        await expect("input()?.value==='下次再聊' && el('.send-bar').innerText.includes('草稿已保存') && count.respond===3","no reply from manual user send");
        window.Size=new(720,480);
        await expect("el('.chat-scroll').clientHeight>40 && el('[data-send-chat]').getBoundingClientRect().right<=innerWidth","narrow group and controls");
        await capture("round-small");
    }
}
