using System.Diagnostics;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Web.WebView2.Core;
using SkiaSharp;

namespace DreamFlow;

static partial class GroupSmoke
{
    const string Variable="DREAMFLOW_GROUP_SMOKE";
    const string Prefix="DreamFlow-group-";
    static Guid Key()=>Guid.NewGuid();

    internal static Profile Child()
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        var name=Environment.GetEnvironmentVariable(Variable);
        if(name==null || !name.StartsWith(Prefix,StringComparison.Ordinal) ||
            name.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.')))throw new InvalidOperationException();
        var root=Path.Combine(Path.GetTempPath(),name);
#if DEBUG
        const string standard="DreamFlow.Dev";
#else
        const string standard="DreamFlow";
#endif
        var version=FileVersionInfo.GetVersionInfo(typeof(Program).Assembly.Location).ProductVersion;
        if(Profile.Current.Root!=Path.Combine(root,"Local AppData",standard))throw new InvalidOperationException();
        Environment.SetEnvironmentVariable("DREAMFLOW_DATA",root);
        if(Profile.Current.Root!=root)throw new InvalidOperationException();
        Console.WriteLine($"PASS default {standard}, explicit override, version {version}");
        return new(root);
    }

    internal static int Launch(bool replies)
    {
        var folder=Directory.CreateTempSubdirectory(Prefix);
        var initial=Pair(folder,false);
        return initial==0 && replies?Pair(folder,true):initial;
    }

    internal static int CrossLaunch()=>Pair(Directory.CreateTempSubdirectory(Prefix),false,true);

    internal static int JourneyLaunch(string journey)=>Pair(Directory.CreateTempSubdirectory(Prefix),false,journey:journey);

    static int Pair(DirectoryInfo folder,bool replies,bool cross=false,bool online=false,bool archive=false,string? journey=null)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        for(int pass=0;pass<(journey=="--exit-smoke"?3:2);pass++)
        {
            var restart=pass!=0;
            var exe=Environment.ProcessPath!;
            var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
            if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(typeof(Program).Assembly.Location);
            info.Environment.Remove("DREAMFLOW_DATA");
            info.Environment["LOCALAPPDATA"]=Path.Combine(folder.FullName,"Local AppData");
            info.Environment[Variable]=folder.Name;
            info.ArgumentList.Add("--group-child");
            if(journey!=null)
            {
                info.ArgumentList.Add("--journey-child");
                info.ArgumentList.Add(journey);
            }
            if(archive)info.ArgumentList.Add("--archive-child");
            if(online)info.ArgumentList.Add("--group-online-child");
            if(cross)info.ArgumentList.Add("--cross-child");
            if(replies)info.ArgumentList.Add("--group-response");
            if(restart)info.ArgumentList.Add("--restart");
            if(pass==2)info.ArgumentList.Add("--second-restart");
            using var child=Process.Start(info)!;
            var output=child.StandardOutput.ReadToEndAsync();
            var errors=child.StandardError.ReadToEndAsync();
            child.WaitForExit();
            Console.Write(output.GetAwaiter().GetResult());
            Console.Error.Write(errors.GetAwaiter().GetResult());
            if(child.ExitCode!=0)return child.ExitCode;
            Console.WriteLine($"PASS group desktop process exited restart={restart}");
        }
        if(journey=="--exit-smoke")
        {
            var dir=Path.Combine(folder.FullName,"Recovery","Editors");
            if(!Directory.Exists(dir) || Directory.EnumerateFiles(dir).Any())throw new InvalidOperationException("unused edit copy");
            Console.WriteLine("PASS exit no residual file after explicit discard and system menu exit");
        }
        if(online || archive || journey!=null)return 0;
        var profile=new Profile(folder.FullName);
        using var db=new Store(profile.Database);
        if(cross)
        {
            if(db.GroupRooms.Count()!=4 || db.ChatThreads.Count()!=3 || db.GroupRounds.Count()!=2 ||
                db.GroupDeliveries.Count()!=4 || db.Charges(false).Count()!=2 || db.Charges(true).Any())throw new InvalidOperationException();
            Backup.Verify(Backup.Create(profile));
            Console.WriteLine("PASS four groups, three private, two simulated charges, four deliveries, backup verified");
            return 0;
        }
        var group=db.GroupRooms.Single(g=>g.Label=="听雨阁");
        var second=db.GroupRooms.Single(g=>g.Label=="同游");
        if(replies)return AuditReplies(db,profile,group.Id);
        var message=db.GroupPosts.Single();
        if(message.ConversationId!=group.Id || message.Sequence!=1 || message.SenderId!=group.UserId ||
            db.GroupVersions.Single().Text!="明天还在山门见吗？" || db.GroupRooms.Count()!=2 ||
            db.GroupSeats.Count()!=6 || db.GroupInputs.Find(group.Id) is not {Anchor:1,Text:"后续草稿"} ||
            db.GroupInputs.Find(second.Id)!.Text!="" || db.ChatThreads.Count()!=2 || db.ChatMessages.Count()!=4 ||
            db.ChatInputs.Count(i=>i.Text=="私聊草稿" && i.Anchor==1)!=2 ||
            db.Instances.Count()!=3 || db.ModelCalls.Count()!=2 || db.Charges(false).Count()!=2 ||
            db.ChatTurns.Count()!=2 || db.Charges(true).Any() || db.ChatPermits.Any())throw new InvalidOperationException();
        Backup.Verify(Backup.Create(profile));
        Console.WriteLine("PASS SQLite groups=2 seats=6 instances=3 posts=1 versions=1 anchor=1 private=2 privateLines=4 drafts=3");
        Console.WriteLine("PASS SQLite group delta tasks=0 turns=0 permits=0 reservations=0 charges=0 online=0 backup integrity=ok fk=ok");
        return 0;
    }

    // 只为复验准备已存在的两段私聊，群和群消息全部从 WebView2 创建。
    static async Task Seed(Profile profile)
    {
        using var bitmap=new SKBitmap(480,240);
        using(var canvas=new SKCanvas(bitmap))
        {
            using var paint=new SKPaint{IsAntialias=true};
            using var sky=SKShader.CreateLinearGradient(new(0,0),new(0,225),
                [new(69,62,126),new(235,167,181)],SKShaderTileMode.Clamp);
            paint.Shader=sky;
            canvas.DrawRect(0,0,480,240,paint);
            paint.Shader=null;
            paint.Color=new(255,229,197);
            canvas.DrawCircle(326,85,42,paint);
            for(int i=0;i<4;i++)
            {
                paint.Color=new(34,35,68,104);
                using var path=new SKPathBuilder();
                path.MoveTo(0,240);
                for(int x=0;x<=480;x++)path.LineTo(x,(float)(119+i*28+28*Math.Sin(x/46d+i)+9*Math.Cos(x/13d)));
                path.LineTo(480,240);
                path.Close();
                using var ridge=path.Detach();
                canvas.DrawPath(ridge,paint);
            }
        }
        using var bytes=bitmap.Encode(SKEncodedImageFormat.Png,100);
        var asset=await new Images(profile).Import(new MemoryStream(bytes.ToArray()));
        var world=new Worlds(profile).Apply(new(Key(),"create",Name:"九州仙途",Cover:new(asset.Id)));
        var people=new People(profile);
        using var demo=new ModelCallExecutor(profile,new MockCompletions());
        var chat=new PrivateChat(demo);
        foreach(var name in new[]{"沈清霜","林远"})
        {
            var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name,Text:"不可见资料"));
            var card=people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,Name:name,WorldId:world.WorldId,
                Archive:new("normal",[new(null,"basic","山门弟子","public"),new(null,"history","不可见资料","private")],true)));
            var id=chat.Open(new(Key(),people.Read().Revision,card,name,WorldId:world.WorldId));
            var turn=chat.Send(new(Key(),id,Key(),0,"私聊原文")).TurnId!.Value;
            var clock=Stopwatch.StartNew();
            while(true)
            {
                using var db=new Store(profile.Database);
                if(db.ChatTurns.Find(turn) is {State:"applied",TaskId:Guid task} &&
                    db.ModelCalls.Find(task)?.Stage=="finished" && chat.Page(id).Items.Length==2)break;
                if(clock.Elapsed>TimeSpan.FromSeconds(15))throw new TimeoutException();
                await Task.Delay(50);
            }
            chat.Edit(new(Key(),id,1,"私聊草稿",3));
            chat.Position(new(id,1,true));
        }
        Console.WriteLine("PASS fixture two private chats with two local simulations, zero online");
    }

    internal static async Task Run(Shell window,Func<string,string,Task> expect,Profile profile,bool restart,LocalServer server)
    {
        window.Size=new(1366,768);
        var core=window.Web.CoreWebView2;
        Console.WriteLine("WebView2 "+core.Environment.BrowserVersionString);
        Task<string> Js(string script)=>window.Web.ExecuteScriptAsync(script);
        async Task Capture(string name)
        {
            if(Environment.GetEnvironmentVariable("DREAMFLOW_PREVIEW") is not string prefix)return;
            await Task.Delay(200);
            using var file=File.Open(prefix+"."+name+".png",FileMode.CreateNew);
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        await Js(WorldSmoke.Helpers);
        await Js("""
            const many=s=>[...document.querySelectorAll(s)],field=(s,i,v)=>{const f=many(s)[i];f.value=v;f.dispatchEvent(new Event('input'))},
              input=()=>el('[data-chat-input]'), write=t=>typeWorld('[data-chat-input]',t),
              key=(ctrl=true,ime=false)=>input().dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',ctrlKey:ctrl,isComposing:ime,bubbles:true,cancelable:true})),
              title=()=>el('[data-room-title]')?.innerText, posts=()=>many('[data-chat-message]').length,
              select=t=>many('[data-room]').find(e=>e.innerText.includes(t)).click(),
              clean=()=>!/(私聊原文|私聊草稿|不可见资料|隐蔽动机|作者备注)/.test(el('.conversation').innerText+el('.group-space').innerText)
            """);
#if !PORTABLE
        if(Environment.GetCommandLineArgs().Contains("--automatic-smoke"))
        {
            await window.VerifyAutomatic(restart,Js,Capture);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--exit-smoke"))
        {
            await window.VerifyExit(Environment.GetCommandLineArgs().Contains("--second-restart")?2:restart?1:0,Js,Capture);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--reconnect-smoke"))
        {
            await window.VerifyReconnect(restart,Js,Capture);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--social-smoke"))
        {
            await window.VerifySocial(restart,Js,Capture);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--life-smoke"))
        {
            await window.VerifyLife(restart,Js,Capture);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--clock-smoke"))
        {
            await window.VerifyClock(restart,Js,Capture);
            return;
        }
#endif
        if(Environment.GetCommandLineArgs().Contains("--journey-child"))
        {
            await Journey(window,profile,restart,expect,Js,Capture,server);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--archive-child"))
        {
            await Archive(window,profile,restart,expect,Js,Capture,server);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--group-online-child"))
        {
            await Online(window,profile,restart,expect,Js,Capture,server);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--cross-child"))
        {
            await Cross(window,profile,restart,expect,Js,Capture);
            return;
        }
        if(Environment.GetCommandLineArgs().Contains("--group-response"))
        {
            await Replies(window,profile,restart,expect,Js,Capture,server);
            return;
        }
        if(restart)
        {
            await expect("title()==='听雨阁' && posts()===1 && input()?.value==='后续草稿' && clean()","cold group, one post and independent draft");
            await expect("el('[data-chat-message]').innerText==='明天还在山门见吗？' && many('[data-member]').length===3","exact cold text and members");
            await Capture("cold");
            await Js("select('同游')");
            await expect("title()==='同游' && posts()===0 && input()?.value==='' && clean()","second group empty on restart");
            await Js("select('听雨阁')");
            await expect("title()==='听雨阁' && posts()===1 && input()?.value==='后续草稿'","return to first group");
            return;
        }
        await Js("tap('nav button:nth-child(4)')");
        await expect("!!el('[data-new-group]')","empty chat entry");
        await Js("tap('[data-new-group]')");
        await expect("!!el('[data-group-worlds]')","empty group offers world creation");
        await Capture("empty");
        await Js("tap('[data-group-worlds]')");
        await expect("!!el('.world-empty')","open existing empty world flow");
        await Seed(profile);
        await Js("tap('nav button:nth-child(4)')");
        await expect("many('[data-room]').length===2 && input()?.value==='私聊草稿'","two preexisting private chats");
        await Js("tap('[data-new-group]')");
        await expect("many('[data-invite]').length===2 && el('.new-group').innerText.includes('沿用实例')","confirm actual instance origins");
        await Js("tap('[data-invite]');tap('[aria-label=取消建群]')");
        using(var db=new Store(profile.Database))
            if(db.GroupRooms.Any() || db.GroupSeats.Any() || db.Instances.Count()!=3)throw new InvalidOperationException();
        Console.WriteLine("PASS cancelled group left zero seats");
        await Js("""
            const real=window.fetch, attempts={open:0,send:0};
            window.fetch=async(p,o)=>{
              const r=await real(p,o)
              if(p==='/api/groups/open' && r.ok && ++attempts.open===1)return new Response('{}',{status:507})
              if(p==='/api/groups/send' && r.ok && ++attempts.send===1){
                await new Promise(resolve=>window.releaseGroup=resolve)
                return new Response('{}',{status:507})
              }
              return r
            }
            """);
        async Task Create(string name,bool first)
        {
            var label=first?"A":"B";
            await Js("tap('[data-new-group]')");
            await expect("many('[data-invite]').length===2","select two "+label);
            await Js("many('[data-invite]').forEach(f=>f.click())");
            await expect("!!el('[data-group-next]:enabled')","selection ready "+label);
            if(first)await Capture("pick");
            await Js("tap('[data-group-next]')");
            await expect("!!el('[data-group-name]')","edit "+label);
            await Js($$"""
                typeWorld('[data-group-name]','{{name}}');typeWorld('[data-group-origin]','商量明天的行程')
                tap('.new-group input[type=checkbox]')
                many('.pick').forEach((e,i)=>{
                  if(i)field('[data-group-label]',i,e.querySelector('strong').innerText)
                  field('[data-group-medium]',i,'传音玉佩')
                  field('[data-group-motive]',i,'隐蔽动机')
                })
                """);
            await expect("!!el('[data-group-next]:enabled')","confirmed labels and media "+label);
            await Js("tap('[data-group-next]')");
            await expect("!!el('[data-group-confirm]:enabled') && many('.review-pick').length===3","review "+label);
            if(first)
            {
                await Capture("review");
                var editor=new People(profile);
                editor.Apply(new(Key(),editor.Read().Revision,"profile",Name:"我",Text:"作者备注"));
                await Js("tap('[data-group-confirm]')");
                await expect("!!el('[data-group-recheck]') && attempts.open===0","changed preview rejected before opening");
                using(var db=new Store(profile.Database))
                    if(db.GroupRooms.Any() || db.GroupSeats.Any() || db.GroupOperations.Any())throw new InvalidOperationException();
                await Js("tap('[data-group-recheck]')");
                await expect("many('[data-invite][aria-pressed=true]').length===2 && !!el('[data-group-next]:enabled')","rechecked original member selection");
                await Js("tap('[data-group-next]')");
                await expect("el('[data-group-name]')?.value==='听雨阁' && many('[data-group-motive]').every(e=>e.value==='隐蔽动机') && !!el('[data-group-next]:enabled')","failed confirmation retained author form");
                await Capture("edit");
                await Js("tap('[data-group-next]')");
                await expect("!!el('[data-group-confirm]:enabled')","return from edit to confirmation");
            }
            await Js("tap('[data-group-confirm]');tap('[data-group-confirm]')");
            if(first)
            {
                await expect("el('[data-group-confirm]:enabled')?.innerText==='核对建群' && attempts.open===1","lost open receipt");
                await Js("tap('[data-group-confirm]')");
            }
            await expect($"title()==='{name}' && posts()===0 && !!input() && clean() && !!el('.chat-scroll.left')","opened "+label);
            await expect("el('.group-cover img')?.naturalWidth>0 && !el('[data-mode]') && !el('[data-message-tools]')","cover and local-only actions "+label);
        }
        await Create("听雨阁",true);
        await expect("!!el('[data-room][aria-current=true]') && many('[data-room]').length===3","both kinds ready for direct HTTP checks");
        await Js("""
            const current=el('[data-room][aria-current=true]').dataset.room
            const privateRoom=many('[data-room]').find(e=>e.innerText.includes('私聊')).dataset.room
            const post=(path,data)=>real('/api/'+path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)})
            ;(async()=>{
              const page=await (await real('/api/groups/'+current)).json()
              const fake={operationId:crypto.randomUUID(),conversationId:current,messageId:crypto.randomUUID(),
                text:'不可代发',revision:0,mode:'group',stamp:page.room.detail.stamp,senderId:page.room.detail.members[1].id}
              const responses=await Promise.all([
                post('groups/send',fake),real('/api/chat/'+current),real('/api/chat/'+current+'/copies'),
                real('/api/groups/'+privateRoom),real('/api/groups/'+privateRoom+'/copies'),
                post('chat/revoke',{conversationId:current}),
                post('character-trial/page',{key:{card:current,revision:current,online:false}})
              ])
              window.denied=responses.map(r=>r.status)
            })()
            """);
        await expect("window.denied?.length===7","direct HTTP responses");
        Console.WriteLine("HTTP statuses "+await Js("window.denied"));
        await expect("denied.every(status=>status===400)","HTTP forged sender, wrong details and copies, revocation and trial rejected");
        await Js("write('明天还在山门见吗？');key(true,true);key(false)");
        await expect("!attempts.send && input().value==='明天还在山门见吗？'","composition and newline do not send");
        await Js("key();key()");
        await expect("!!window.releaseGroup && el('[data-send-chat]').disabled","group submission held after commit");
        await Js("write('后续草稿');releaseGroup()");
        await expect("el('[data-send-chat]:enabled')?.innerText.includes('核对发送') && input().value==='后续草稿'","next input preserved on lost receipt");
        await Js("tap('[data-send-chat]')");
        await expect("attempts.send===1 && posts()===1 && input().value==='后续草稿' && el('.send-bar').innerText.includes('草稿已保存')","reconciled once with saved next draft");
        await Capture("conversation");
        await Js("many('[data-member]')[1].click()");
        await expect("el('.member-card:modal')?.innerText.includes('山门弟子') && clean()","permitted member fragment only");
        await Capture("member");
        await Js("tap('[aria-label=关闭成员资料]')");
        await expect("posts()===1 && input().value==='后续草稿'","close member retains input");
        await Js("many('[data-member]')[1].click();");
        await expect("!!el('[data-member-private]')","existing private available");
        await Js("tap('[data-member-private]')");
        await expect("!!el('[data-mode]') && posts()===2 && input().value==='私聊草稿' && el('.transcript').innerText.includes('私聊原文')","private intact through member link");
        await Js("tap('[data-return-group]')");
        await expect("title()==='听雨阁' && input().value==='后续草稿' && posts()===1","back to group");
        await Create("同游",false);
        await Js("tap('.room-filter button:last-child')");
        await expect("many('[data-room]').length===2 && clean() && attempts.open===2","filter groups and distinct second intent");
        await Js("select('听雨阁')");
        await expect("title()==='听雨阁' && posts()===1 && input().value==='后续草稿'","return before reconnect");
        bool drop=true;
        void Lose(object? _,CoreWebView2WebResourceRequestedEventArgs e)
        {
            if(!drop || new Uri(e.Request.Uri).AbsolutePath!="/changes" || e.Request.Method!="GET")return;
            drop=false;
            e.Response=core.Environment.CreateWebResourceResponse(null,503,"Unavailable","");
        }
        await Js("""
            const connections=[];
            new MutationObserver(()=>connections.push(el('.shell').dataset.connection))
              .observe(el('.shell'),{attributes:true,attributeFilter:['data-connection']})
            """);
        core.WebResourceRequested+=Lose;
        await server.NotifyChat();
        await expect("connections.includes('reconnecting') && connections.at(-1)==='connected'","group automatic reconnect after 503");
        core.WebResourceRequested-=Lose;
        await server.NotifyChat();
        await server.NotifyChat();
        await expect("posts()===1 && input().value==='后续草稿' && attempts.send===1","no repeat after duplicate notifications");
        window.WindowState=FormWindowState.Normal;
        window.Size=new(720,480);
        await expect("innerWidth<=720 && innerHeight<=480 && el('[data-send-chat]').getBoundingClientRect().right<=innerWidth && el('.chat-scroll').clientHeight>40","minimum size send and transcript");
        await Capture("small");
        await Js("tap('[data-toggle-art]')");
        await expect("el('.group-space.opened')?.offsetWidth>0 && many('[data-member]').length===3","small group drawer");
        await Capture("drawer");
        await Js("tap('[aria-label=收起群空间]')");
    }
}
