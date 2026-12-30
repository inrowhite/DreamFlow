using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace DreamFlow;

static partial class GroupSmoke
{
    // 只由独立的合成桌面进程进入。所有操作经过页面，数据库只用来核对持久结果。
    static async Task Journey(Shell window,Profile profile,bool restart,Func<string,string,Task> expect,
        Func<string,Task<string>> js,Func<string,Task> capture,LocalServer server)
    {
        var args=Environment.GetCommandLineArgs();
        bool blank=args.Contains("--journey-smoke"), clean=args.Contains("--example-clean-smoke"),
            upgrade=args.Contains("--upgrade-child");
        Console.WriteLine($"Journey {args[^1]} restart={restart}, synthetic WebView2, isolated library {Path.GetFileName(profile.Root)}");
        void Check(bool condition,string stage)
        {
            if(!condition)throw new InvalidOperationException(stage);
            Console.WriteLine("PASS "+stage);
        }
        async Task Tap(string selector,string stage)
        {
            await expect($"!!el('{selector}:enabled')",stage);
            await js($"tap('{selector}')");
        }
        await js("""
            const tab=n=>tap('nav button:nth-child('+n+')'),
              openById=id=>many('[data-room]').find(e=>e.dataset.room===id).click(),
              selectedId=id=>el('[data-room][aria-current=true]')?.dataset.room===id,
              member=n=>many('[data-member]').find(e=>e.innerText.includes(n)).click(),
              contains=t=>el('.transcript')?.innerText.includes(t),
              ex=key=>el('[data-example='+key+']'),
              enterList=()=>{if(!el('.chat-list').offsetWidth)tap('[aria-label=会话列表]')},
              visibleButton=s=>{const b=el(s)?.getBoundingClientRect()
                return !!b && b.height>0 && b.bottom<=innerHeight && b.left>=0 && b.right<=innerWidth}
            """);
        await expect("!!el('[data-ready]')","workspace ready");
        if(upgrade)
        {
            using var db=new Store(profile.Database);
            Check(db.Database.GetAppliedMigrations().Count()==22 && db.ExampleBatches.Count()==(restart?1:0)
                && db.Assets.Count()==2 && db.ChatMessages.Count()==2 && db.GroupPosts.Count()==(restart?8:7)
                && db.Charges(true).Count()==2 && db.Charges(true).Count(c=>c.State=="pending")==1,
                "upgraded history, images, pending charge, no automatic example or resend");
            foreach(var asset in db.Assets)
                Check((await new Images(profile).Read(asset.Id,false)).Bytes.LongLength==asset.Bytes,"read original after upgrade");
        }
        if(restart)
        {
            using var db=new Store(profile.Database);
            Check(db.Database.GetAppliedMigrations().Count()==22 && db.Charges(true).Count()==(upgrade?2:0),"reopen schema and online ledger");
            await js("listWorlds()");
            await expect("!!el('[data-examples]:enabled')","examples discoverable on restart");
            if(blank)
            {
                await expect("many('.world-card').length===1","one default world in list");
                Check(db.Worlds.Count()==1 && db.Branches.Count()==1 && db.ChatChanges.Any() && db.Assets.Count()==2 &&
                    db.ChatTurns.Any(t=>t.State=="stopped") && !db.ExampleBatches.Any(),"retained edits, stop, two images and single life branch");
                await js("tab(4)");
                await expect("title()==='渡口商议' && posts()===2 && contains('不必客气')","cold group no replay");
                // 群的末条摘要也可能出现私聊对象的姓名。只点击持久会话 ID 对应的列表项。
                var personal=db.ChatThreads.Single().Id;
                await js($"openById('{personal}')");
                await expect($"selectedId('{personal}') && title()==='映雪' && posts()===5 && contains('轻轻') && contains('举手之劳') && !!el('[data-chat-retry]')","cold private retains revision and stop");
            }
            else
            {
                var batch=db.ExampleBatches.Single(b=>!b.Removed);
                await js("tap('[data-examples]')");
                await Tap("[data-example=visit]","cold batch has access path");
                await expect($"title()==='听雨阁' && el('[data-room][aria-current=true]')?.dataset.room==='{batch.GroupId}' && !!input()","same active batch and group ID");
                if(clean)
                    Check(db.ExampleBatches.Count()==2 && db.ExampleReceipts.Count()==3 &&
                        !db.GroupPosts.Any() && !db.ModelCalls.Any(),"new clean batch only, no messages or tasks");
                else
                {
                    await expect($"posts()==={(upgrade?1:2)} && contains('药箱')","protected author text on restart");
                    if(!upgrade)
                    {
                        var second=db.GroupRooms.Single(g=>g.Label=="同舟").Id;
                        var independent=db.GroupRooms.Single(g=>g.Label=="独立回声").Id;
                        var personal=db.ChatThreads.Single().Id;
                        await js($"openById('{second}')");
                        await expect($"selectedId('{second}') && title()==='同舟' && posts()===1 && contains('天亮')","cold second group");
                        await js($"openById('{independent}')");
                        await expect($"selectedId('{independent}') && !!input() && title()==='独立回声' && posts()===0","independent copy accessible");
                        await js($"openById('{personal}')");
                        await expect($"selectedId('{personal}') && title()==='沈清霜' && posts()===2 && contains('你好')","same private after restart");
                    }
                }
            }
            await capture("reopened");
            return;
        }

        var backupCount=Directory.GetDirectories(Path.Combine(profile.Root,"Backups")).Length;
        async Task BackupPage(string stage)
        {
            await js("tab(6)");
            await Tap("[data-storage]","storage settings "+stage);
            await expect("!!el('[data-backup]:enabled')","backup button "+stage);
            var previous=Directory.GetDirectories(Path.Combine(profile.Root,"Backups"));
            await js("tap('[data-backup]');tap('[data-backup]')");
            if(backupCount==(upgrade?1:0))
            {
                await expect("el('.settings').innerText.includes('空间不足')","insufficient space feedback");
                await Tap("[data-backup]","retry after space fault");
            }
            await expect("el('.settings').innerText.includes('已校验备份')","verified manual backup "+stage);
            var folders=Directory.GetDirectories(Path.Combine(profile.Root,"Backups"));
            Check(folders.Length==++backupCount,"one new complete backup "+stage);
            var latest=Path.GetFileName(folders.Except(previous).Single());
            await expect($"el('.settings').innerText.includes('已校验备份 {latest}')","exact new backup receipt "+stage);
            foreach(var folder in folders)Backup.Verify(folder);
            await capture(stage+"-backup");
        }
        async Task Send(string text,int count)
        {
            await expect("!!input() && !input().disabled && input().value===''","empty composer "+count);
            await js($"write('{text}')");
            await expect("!!el('[data-send-chat]:enabled')","enabled send "+text);
            await js("key()");
            await expect($"posts()==={count} && input().value==='' && contains('{text}')","single send "+text);
        }
        async Task Respond()
        {
            await Tap("[data-invite-reply]","explicit local simulation");
            await Tap("[data-start-reply]","approve local response");
            await expect("posts()===2 && contains('不必客气') && !el('[data-chat-stop]')","one requested local reply");
        }
        async Task Group(string name,string a,string b)
        {
            await js("enterList()");
            await Tap("[data-new-group]","second participant selection");
            await expect("many('[data-invite]').length>=2","group catalog loaded");
            await js($"for(const n of ['{a}','{b}'])many('[data-invite]').find(e=>e.innerText.includes(n)).click()");
            await Tap("[data-group-next]","confirm two distinct members");
            await expect("many('.new-group .pick').length===3","three group seats");
            await js($$"""
                typeWorld('[data-group-name]','{{name}}');typeWorld('[data-group-origin]','渡船到了，议定出发时间。')
                many('.new-group .pick').forEach((e,i)=>{
                  if(i)field('[data-group-label]',i,e.querySelector('strong').innerText)
                  field('[data-group-medium]',i,'传音玉佩');field('[data-group-motive]',i,'约定出发')
                })
                """);
            await Tap("[data-group-next]","review group");
            await Tap("[data-group-confirm]","confirm group");
            await expect($"title()==='{name}' && posts()===0 && !!input()","new group with empty history "+name);
        }

        if(blank)
        {
            await BackupPage("empty");
            await js("listWorlds()");
            await Tap("[data-begin-person]","begin with an idea");
            await expect("!!el('.studio[open] [data-idea]') && many('.studio [data-level]').length===4","shared four-level editor");
            await js("typeWorld('[data-idea]','外冷内热的女剑仙');typeWorld('.studio [data-name]','映雪');typeWorld('.studio [data-text]','雾港守渡人，替晚归的人留一盏灯。')");
            foreach(var level in new[]{"extra","normal","major","core"})
            {
                await js($"tap('.studio [data-level={level}]')");
                await expect($"el('.studio [data-level={level}]').ariaPressed==='true' && el('.studio [data-text]').value.includes('守渡人')","manual content survives "+level);
            }
            await capture("idea");
            await Tap(".studio [data-save-person]","save manually");
            await expect("el('[data-card-title]')?.innerText==='映雪'","manual prototype");
            var core=window.Web.CoreWebView2;
            foreach(var (name,color,count) in new[]{("灯下",SKColors.Teal,1),("白昼",SKColors.Orange,2)})
            {
                await Tap("[data-add-look]","add look "+name);
                await expect("!!el('.wardrobe dialog[open] input[type=file]')","image input "+name);
                string file=Path.Combine(profile.Root,"Temp",name+" source.png");
                using var bitmap=new SKBitmap(120,180);
                bitmap.Erase(color);
                using var png=bitmap.Encode(SKEncodedImageFormat.Png,100);
                File.WriteAllBytes(file,png.ToArray());
                await js($"typeWorld('[data-look-name]','{name}')");
                using var doc=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.getDocument","{}"));
                using var item=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.querySelector",
                    JsonSerializer.Serialize(new{nodeId=doc.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32(),
                        selector=".wardrobe dialog[open] input[type=file]"})));
                await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles",JsonSerializer.Serialize(new{
                    nodeId=item.RootElement.GetProperty("nodeId").GetInt32(),files=new[]{file}}));
                await expect("el('.wardrobe dialog[open] .image-field img')?.naturalWidth===120","file imported "+name);
                await Tap("[data-save-look]","save look "+name);
                await expect($"many('[data-switch]').length==={count} && el('[data-switch]').innerText.includes('{name}')","saved "+name);
                File.Move(file,file+".moved");
            }
            await js("many('[data-switch]')[1].click()");
            await Tap("[data-save-look]","switch after moving sources");
            await expect("el('[data-switch]')?.innerText.includes('灯下') && el('.hero img')?.naturalWidth===120","moved originals readable");
            await capture("looks");
            await Tap("[data-character-trial]","trial before creating world");
            await expect("!!el('[data-trial-input]')","isolated trial");
            await js("typeWorld('[data-trial-input]','试聊的雨')");
            await Tap("[data-trial-preview]","preview trial");
            await Tap("[data-trial-send]","start trial");
            await expect("el('[data-trial-part]')?.innerText.includes('屋檐') && !!el('[data-trial-formal]:enabled')","trial answered");
            using(var db=new Store(profile.Database))
                Check(!db.Worlds.Any() && !db.ChatThreads.Any() && !db.ChatMessages.Any(),"trial created no formal history");
            await js("tap('[data-trial-formal]')");
            await expect("!!el('.startChat[open] [data-chat-label]')","first chat identity");
            await js("typeWorld('[data-chat-label]','映雪')");
            await expect("!!el('[data-confirm-chat]:enabled')","first chat confirmation enabled");
            await js("tap('[data-confirm-chat]');tap('[data-confirm-chat]')");
            await expect("title()==='映雪' && posts()===0 && !!input()","one first chat without trial");
            await Send("你好",2);
            await Send("谢谢",4);
            await Tap("[data-sequence=\"2\"] [data-message-tools]","original reply");
            await Tap("[data-regenerate]","regenerate");
            await Tap("[data-compare]","compare new answer");
            await Tap("[data-adopt]","review impact");
            await Tap("[data-revision-confirm]","adopt explicitly");
            await expect("posts()===4 && contains('轻轻') && contains('举手之劳') && !el('[data-compare]')","replacement at original sequence");
            var gate=server.TrialTest!.Pause();
            try
            {
                await Send("明天再说",5);
                await Tap("[data-chat-stop]","stop next private reply");
                await expect("!!el('[data-chat-retry]') && posts()===5","stop keeps author text");
            }
            finally {gate.TrySetResult();}
            await capture("stopped");
            await js("tab(2)");
            await expect("!!el('[data-return]') || !!el('[data-create-person]')","return to gallery or recent prototype");
            await js("el('[data-return]')?.click()");
            await Tap("[data-create-person]","create second person");
            await expect("!!el('.studio[open] [data-name]')","manual card");
            await js("typeWorld('.studio [data-name]','摇光');typeWorld('.studio [data-text]','夜渡行船人')");
            await Tap(".studio [data-save-person]","save second person");
            await expect("el('[data-card-title]')?.innerText==='摇光'","second prototype");
            await js("tab(4)");
            await expect("title()==='映雪' && !!input()","return to stopped thread");
            await Group("渡口商议","摇光","映雪");
            await Send("谢谢",1);
            await Respond();
            await capture("group");
            await BackupPage("manual");
            await js("tab(4)");
            await expect("title()==='渡口商议' && posts()===2","resume group after backup");
            return;
        }

        await js("listWorlds()");
        await expect("!!el('[data-examples]:enabled')","optional entry");
        if(!upgrade)await expect("!!el('.world-empty') && !!el('[data-new-world]')","blank creation retained");
        await js("el('[data-examples]').focus();tap('[data-examples]')");
        await expect("!!ex('confirm') && ex('dialog').innerText.includes('听雨阁')","preview before writes");
        if(!clean && !upgrade)
        {
            window.WindowState=FormWindowState.Normal;
            window.Size=new(720,480);
            await expect("innerWidth<=720 && innerHeight<=480 && ex('dialog').scrollWidth<=ex('dialog').clientWidth+1 && visibleButton('[data-example=confirm]')","narrow preview and visible action");
            await capture("narrow");
            await js("ex('cancel').focus()");
            foreach(var key in new[]{"keyDown","keyUp"})
                await window.Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                    JsonSerializer.Serialize(new{type=key,key="Enter",code="Enter",windowsVirtualKeyCode=13,text=key=="keyDown"?"\r":""}));
            await expect("!el('dialog:modal') && document.activeElement===el('[data-examples]')","keyboard cancel and focus return");
            using(var db=new Store(profile.Database))
                Check(!db.Worlds.Any() && !db.ExampleBatches.Any() && !db.ChatThreads.Any() && !db.CharacterCards.Any(),"cancel wrote no objects");
            window.Size=new(1366,768);
            await js("tap('[data-examples]')");
            await expect("!!ex('confirm') && !ex('confirm').disabled","reopen preview");
        }
        await capture("preview");
        await js("""
            const realExampleFetch=window.fetch;let installs=0,lookups=0
            const dropReceipt=!!el('.world-empty')
            window.fetch=async(p,o)=>{
              const response=await realExampleFetch(p,o)
              if(p==='/api/examples' && o?.method==='POST' && response.ok && ++installs===1 && dropReceipt)
                throw new TypeError('fixture')
              if(p==='/api/examples/status')lookups++
              return response
            }
            ex('confirm').click();ex('confirm')?.click()
            """);
        if(!upgrade)
        {
            await expect("installs===1 && ex('refresh')?.innerText==='核对原操作'","lost response offers only status check");
            await js("ex('refresh').click()");
            await expect("lookups===1 && installs===1","one status query with no resubmission");
        }
        await expect("installs===1 && !!ex('visit') && !ex('visit').disabled","double confirmation resolved once");
        using(var db=new Store(profile.Database))
            Check(db.ExampleBatches.Count()==1 && db.ExampleReceipts.Count()==1 && db.GroupPosts.Count()==(upgrade?7:0) &&
                db.Charges(true).Count()==(upgrade?2:0) && db.Charges(false).Count()==(upgrade?1:0),"import has no hidden messages or charges");
        await capture("installed");
        if(clean)
        {
            await js("ex('cancel').click()");
            await BackupPage("before-remove");
            await js("listWorlds()");
            await Tap("[data-examples]","installed example entry");
            await Tap("[data-example=remove]","preview safe removal");
            await expect("ex('confirm')?.innerText.includes('确认移除') && !ex('blocked')","pure removal allowed");
            await capture("clean-impact");
            await js("ex('confirm').click()");
            await expect("!!ex('again') && !ex('again').disabled && installs===2","clean removal committed");
            await capture("removed");
            var folder=Directory.GetDirectories(Path.Combine(profile.Root,"Backups")).Single();
            Backup.Verify(folder);
            using(var db=new Store(profile.Database))
            using(var past=new Store(new Profile(folder).Database))
                Check(db.Worlds.Single().Archived && db.ExampleBatches.Single().Removed &&
                    !past.ExampleBatches.Single().Removed && !past.Worlds.Single().Archived,"prior backup intact and only live batch removed");
            await js("ex('again').click()");
            await Tap("[data-example=confirm]","confirm reimport");
            await expect("installs===3 && !!ex('visit') && !ex('visit').disabled","new batch and no stale receipt");
            await capture("reimport");
            return;
        }
        await js("ex('visit').click()");
        await expect("title()==='听雨阁' && posts()===0 && !!input() && many('[data-member]').length===4","four seats in new room");
        await Send("谢谢，药箱交给我。",1);
        Check(server.TrialTest!.Calls==0,"self send did not start a model");
        if(!upgrade)
        {
            await Respond();
            await capture("reply");
            await js("member('沈清霜')");
            await expect("!!el('[data-start-private]') && !el('.member-card').innerText.includes('引潮针')","member access without private facts");
            await js("tap('[data-start-private]')");
            await expect("title()==='沈清霜' && !!input() && !!el('[data-return-group]')","private via member");
            await Send("你好",2);
            await js("tap('[data-return-group]')");
            await expect("title()==='听雨阁' && posts()===2 && !contains('你好')","private separated from group");
            await Group("同舟","沈清霜","林远");
            await Send("天亮出发。",1);
            await js("member('沈清霜')");
            await Tap("[data-member-private]","second group reuses private identity");
            await expect("title()==='沈清霜' && posts()===2 && contains('你好')","existing private history");
            await js("tap('[data-return-group]')");
            await expect("title()==='同舟' && posts()===1","return to correct second room");
            using(var db=new Store(profile.Database))
            {
                var actor=db.ChatThreads.Single().ActorId;
                Check(db.ConversationMembers.Count(m=>m.InstanceId==actor)==3,"stable actor ID in private and two groups");
            }
            foreach(var (path,name,label) in new[]{("new","萤桥","桥下灯火"),("reuse","","夜航"),("copy","副本分支","独立回声")})
            {
                await js("enterList()");
                await Tap("[data-new-cross]","open cross "+path);
                await expect("!!el('[data-path=new]:enabled') && !!el('[data-cross-name]')","cross choices "+path);
                if(path!="new")
                {
                    await js($"tap('[data-path={path}]')");
                    await expect($"!!el('[data-path={path}]:enabled') && !!el('[data-cross-branch]')","existing space "+path);
                }
                if(path!="reuse")await js($"typeWorld('[data-cross-name]','{name}')");
                await Tap("[data-cross-next]","space selected "+path);
                string kind=path switch{"new"=>"世界人物","reuse"=>"沿用此实例",_=>"复制此实例"};
                await expect($"many('[data-cross-person]').filter(e=>e.innerText.includes('{kind}')).length>=2","cross catalog "+path);
                await js($"for(const n of ['沈清霜','林远'])many('[data-cross-person]').find(e=>e.innerText.includes(n)&&e.innerText.includes('{kind}')).click()");
                if(path=="copy")await js("typeWorld('[data-cross-mode]','independent')");
                await Tap("[data-cross-next]","two actors "+path);
                await expect("many('[data-cross-seat]').length===3","media "+path);
                await js($"typeWorld('[data-cross-title]','{label}');typeWorld('[data-cross-origin]','远处的灯回应了渡口的信号。')");
                await Tap("[data-cross-confirm]","preview "+path);
                await expect("many('.cross-group .review-pick').length===3","review participants "+path);
                await Tap("[data-cross-confirm]","approved "+path);
                await expect($"title()==='{label}' && posts()===0 && !!input()","separate room "+path);
            }
            await capture("copy");
            await js("listWorlds()");
            await expect("many('.world-card').some(e=>e.title==='九州仙途')","original world");
            await js("many('.world-card').find(e=>e.title==='九州仙途').click()");
            await Tap("[data-archive-world]","archive source");
            await Tap("[data-archive-confirm]","confirm archive");
            await Tap("[data-restore-world]","restore source");
            await Tap("[data-archive-confirm]","confirm restore");
            await expect("!!el('[data-archive-world]') && !el('dialog:modal')","source restored");
        }
        await js("listWorlds()");
        await Tap("[data-examples]","locate original example");
        await Tap("[data-example=remove]","review changed example");
        await expect("!!ex('blocked') && !el('[data-example=confirm]:enabled')","author changes block removal");
        await capture("protected");
        await Tap("[data-example=cancel]","keep all and close");
        await BackupPage(upgrade?"upgrade":"used");
        await window.ChatTray();
        await expect("!!el('[data-ready]')","tray restore ready");
        using(var db=new Store(profile.Database))
            Check(!db.ExampleBatches.Single().Removed && db.ExampleReceipts.Count()==1 &&
                db.Charges(true).Count()==(upgrade?2:0),"protected batch and online ledger unchanged");
    }
}
