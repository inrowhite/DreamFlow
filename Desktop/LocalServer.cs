using DreamFlow.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace DreamFlow;

sealed class Changes : Hub { }

sealed class LocalServer : IDisposable
{
    readonly WebApplication app;
    internal BranchClocks Clock { get; }
    readonly LifeService life;
    readonly object automationGate=new();
    bool automationBlocked;
    readonly System.Threading.Timer checkpoint;
#if !PORTABLE
    int onlineAttempts;
    internal int ClockTransportAttempts=>(TrialTest?.Calls??0)+Volatile.Read(ref onlineAttempts);
#endif
    internal async Task NotifyClock()
    {
        life.Wake();
        try { await app.Services.GetRequiredService<IHubContext<Changes>>().Clients.All.SendAsync("clock"); }
        catch (Exception) { /* 通知不决定提交结果，重开后从数据库刷新。 */ }
    }
    internal ClockView ChangeClock(ClockCommand command)
    {
        ClockView view;
        lock(automationGate)view=Clock.Apply(command);
        _=NotifyClock();
        return view;
    }
    internal LifeStatus AutomationStatus()=>life.Status();
    internal LifeView ReviewAutomation(Guid branch)=>life.Read(branch,"author");
    internal LifeStatus ChangeAutomation(LifeAutomationCommand command)
    {
        lock(automationGate)
        {
            if(automationBlocked && command.Action is "start" or "resume")
                throw new CatalogError("时钟挂起或应用正在退出，请重新核对。");
            return life.Automation(command);
        }
    }
    // 休眠或退出与作者开启使用同一把锁。即便时钟写入失败，旧代次也不能继续投递。
    internal void PowerChanged(bool suspend)
    {
        lock(automationGate)
        {
            if(suspend)
            {
                automationBlocked=true;
                life.SuspendAutomation();
                Clock.Suspend();
            }
            else
            {
                Clock.Resume();
                automationBlocked=false;
            }
        }
    }
    internal void StopClock()
    {
        lock(automationGate)
        {
            life.SuspendAutomation();
            Clock.Stop();
            automationBlocked=true;
        }
    }
    internal Task NotifyChat()=>app.Services.GetRequiredService<IHubContext<Changes>>().Clients.All.SendAsync("chat");
    readonly ModelCallExecutor simulationCalls;
#if !PORTABLE
    internal readonly ChatSmoke.TrialTransport? TrialTest;
    internal Action<string,Guid>? LifeStage;
#endif
    readonly ModelCallExecutor onlineCalls;
    readonly System.Threading.Timer expiry;
    readonly GroupChat group;
    readonly ModelGateway gateway;
    readonly ModelGateway online;
#if !PORTABLE
    sealed class SmokeResponse(Profile fixture,Action count) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            count();
            if(request.RequestUri?.Host=="group.invalid")return GroupSmoke.OnlineResponse(fixture,request,token);
            if(request.RequestUri?.Host=="chat.invalid")return PrivateReply(request,token);
            if (request.RequestUri?.Host!="api.deepseek.com") throw new InvalidOperationException();
            return Delayed(token);
        }
        async Task<HttpResponseMessage> PrivateReply(HttpRequestMessage request,CancellationToken token)
        {
            var body=await request.Content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(token);
            var lines=body.GetProperty("messages");
            if(lines.GetArrayLength()!=2 || lines[1].GetProperty("content").GetString()!="这药怎么卖？" ||
                !body.GetProperty("stream").GetBoolean() || request.Method!=HttpMethod.Post)throw new InvalidDataException();
            // 仅验收模式。保留测试地址和负载，不记录请求头。重复传输不得覆盖首笔证据。
            var second=File.Exists(Path.Combine(fixture.Root,"Temp","allow-regeneration"));
            await using(var file=new FileStream(Path.Combine(fixture.Root,"Temp",second?"regeneration-post.json":"chat-post.json"),FileMode.CreateNew))
                await System.Text.Json.JsonSerializer.SerializeAsync(file,new {address=request.RequestUri!.AbsoluteUri,body},cancellationToken:token);
            if(second)return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""
                data: {"choices":[{"delta":{"content":"一包三钱。"},"finish_reason":"stop"}]}
                data: {"choices":[],"usage":{"prompt_tokens":42,"completion_tokens":5}}
                data: [DONE]
                """)};
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""
                data: {"choices":[{"delta":{"content":"三钱一包。"},"finish_reason":"stop"}]}
                data: {"choices":[],"usage":{"prompt_tokens":42,"completion_tokens":5}}
                data: [DONE]
                """)};
        }
        static async Task<HttpResponseMessage> Delayed(CancellationToken token)
        {
            await Task.Delay(500,token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                """{"choices":[{"message":{"content":"OK"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":2}}""") };
        }
    }
#endif
    record TrialRead(TrialKey Key,Target? Target);
    record TrialCost(TrialKey Key,ChatCost Cost);
    record TrialCommand(Guid Id, bool Confirmed = false);
    readonly Profile profile;
    public Uri Home { get; }
    public const string Header = "X-DreamFlow-Session";
    public string Key { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

#if PORTABLE
    public LocalServer(Profile profile)
#else
    public LocalServer(Profile profile, bool verify = false, bool delayPage = false, bool standardSimulation = false)
#endif
    {
        this.profile = profile;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, WebRootPath = "wwwroot"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.Services.AddSignalR();
        app = builder.Build();
        app.Use(Protect);
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapHub<Changes>("/changes", o => o.Transports = HttpTransportType.LongPolling);
#if PORTABLE
        app.MapGet("/api/status", () => new { version = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(LocalServer).Assembly.Location).ProductVersion?.Split('+')[0], directory = profile.Root });
#else
        int slowStart = delayPage ? 1 : 0;
        app.MapGet("/api/status", async () =>
        {
            if (Interlocked.Exchange(ref slowStart, 0) == 1) await Task.Delay(8200);
            return new { version = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(LocalServer).Assembly.Location).ProductVersion?.Split('+')[0], directory = profile.Root };
        });
#endif
        app.MapGet("/api/recovery", () => DraftJournal.Read(profile).Concat(DraftJournal.ReadCreation(profile)));
        app.MapPost("/api/creation/recovery/{id:guid}/discard", (Guid id) =>
        {
            DraftJournal.Discard(profile,id,creation:true);
            return Results.Ok(new { removed=true });
        });
        app.MapPost("/api/recovery/{id:guid}/discard", (Guid id) =>
        {
            DraftJournal.Discard(profile, id);
            return Results.Ok(new { removed = true });
        });
        app.MapGet("/api/workspace", () => Workspace.Read(profile));
        Clock=new(profile);
        Clock.Start();
        app.MapGet("/api/clock",Clock.Read);
        app.MapPost("/api/clock",(ClockCommand command)=>ChangeClock(command));
        var worlds = new Worlds(profile);
        app.MapGet("/api/worlds", worlds.List);
        app.MapPost("/api/worlds", (WorldCommand command) => command.Action is "archive" or "restore"
            ? throw new CatalogError("请先查看归档或恢复影响。") : worlds.Apply(command));
        var examples=new Examples(profile);
        app.MapGet("/api/examples",examples.Preview);
        app.MapPost("/api/examples/status",(ExampleCommand command)=>examples.Status(command));
        app.MapPost("/api/examples",async (ExampleCommand command,IHubContext<Changes> events)=>{
            var result=examples.Execute(command);
            await events.Clients.All.SendAsync("archive");
            await events.Clients.All.SendAsync("chat");
            return result;
        });
        var archives=new Archives(profile);
        app.MapPost("/api/archive/preview",(ArchiveTarget target)=>archives.Preview(target));
        app.MapPost("/api/archive/status",(ArchiveCommand command)=>archives.Status(command));
        app.MapPost("/api/archive/apply",async (ArchiveCommand command,IHubContext<Changes> events)=>{
            var result=archives.Apply(command);
            await events.Clients.All.SendAsync("archive");
            await events.Clients.All.SendAsync("chat");
            return result;
        });
        var people = new People(profile);
        app.MapGet("/api/people", () => people.Read());
        app.MapGet("/api/identity", () => people.Read(true));
        app.MapPost("/api/people", async (PersonCommand command,IHubContext<Changes> hub) =>
        {
            var id=people.Apply(command);
            await hub.Clients.All.SendAsync("chat");
            return new {id};
        });
        app.MapPost("/api/people/preview", (KnowledgeRequest input) => CharacterProfiles.Preview(profile,input));
        app.MapPost("/api/people/review", (KnowledgeRequest input) => CharacterProfiles.Review(profile,input));
        var images = new Images(profile);
        app.MapPost("/api/images", async (HttpContext context) =>
        {
            var limit=context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly:false }) limit.MaxRequestBodySize=Images.Limit;
            if (context.Request.ContentLength is > Images.Limit) throw new CatalogError("单张图片不能超过 30 MB。");
            var asset=await images.Import(context.Request.Body,context.RequestAborted);
            return new { asset.Id };
        });
        app.MapGet("/api/images/{id:guid}", async (Guid id,bool? small,CancellationToken token) =>
        {
            var result=await images.Read(id,small==true,token);
            return Results.Bytes(result.Bytes,result.Type);
        });
        app.MapGet("/api/images/unused", images.Review);
        app.MapPost("/api/images/unused/{id:guid}/remove", (Guid id) =>
        {
            images.RemoveUnused(id);
            return new { removed=true };
        });
        var catalog = new ModelCatalog(profile, new WindowsCredentials(profile));
        BillingApi.Map(app, profile);
        var agents = new Agents(profile);
        var hub = app.Services.GetRequiredService<IHubContext<Changes>>();
        var vault=new WindowsCredentials(profile);
#if PORTABLE
        simulationCalls=new(profile,new MockCompletions());
        onlineCalls=new(profile,new OnlineCompletions(profile,vault.Read));
#else
        if(verify && !standardSimulation)TrialTest=new();
        simulationCalls=new(profile,TrialTest is null?new MockCompletions():TrialTest);
        onlineCalls=new(profile,new OnlineCompletions(profile,vault.Read,verify ? new SmokeResponse(profile,()=>Interlocked.Increment(ref onlineAttempts)) : null));
#endif
        var trials=new CharacterTrials(simulationCalls,onlineCalls);
        expiry=new System.Threading.Timer(_=>{
            try {trials.Expire();}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            { /* 正文仍按绝对期限拒读，下轮重新清理。 */ }
        },null,TimeSpan.FromMinutes(1),TimeSpan.FromMinutes(1));
        var trial=app.MapGroup("/api/character-trial");
        trial.MapPost("/page",(TrialRead request)=>trials.Page(request.Key,request.Target));
        trial.MapPost("/input",(CharacterTrialInput input)=>trials.Edit(input));
        trial.MapPost("/preview",(TrialQuery input)=>trials.Preview(input));
        trial.MapPost("/cost",(TrialCost input)=>new {cost=trials.Approve(input.Key,input.Cost)});
        trial.MapPost("/send",(TrialSend input)=>trials.Send(input));
        trial.MapPost("/stop",(TrialSend input)=>trials.Stop(input));
        var chat=new PrivateChat(simulationCalls,NotifyChat,onlineCalls);
        chat.Recover();
        group=new GroupChat(profile,simulationCalls,NotifyChat,onlineCalls);
        life=new LifeService(profile,simulationCalls,onlineCalls,async ()=>{
            await hub.Clients.All.SendAsync("life");
            await NotifyChat();
        })
#if !PORTABLE
        {OnStage=(stage,id)=>LifeStage?.Invoke(stage,id)}
#endif
        ;
        EditRecovery.Map(app,profile);
        var living=app.MapGroup("/api/life");
        living.MapGet("/status",life.Status);
        living.MapPost("/automatic",(LifeAutomationCommand command)=>ChangeAutomation(command));
        living.MapGet("/{branchId:guid}",(Guid branchId,string? viewer)=>life.Read(branchId,viewer??"me"));
        living.MapPost("/edit",(LifeEdit edit)=>life.Edit(edit));
        living.MapPost("/event",(LifeEventEdit edit)=>life.Event(edit));
        living.MapPost("/preview",(LifeRequest request)=>life.Preview(request));
        living.MapPost("/confirm",(LifeApproval approval)=>life.ConfirmForPanel(approval));
        living.MapPost("/stop",(LifeStop stop)=>life.Stop(stop));
        group.Recover();
        var groups=app.MapGroup("/api/groups");
        groups.MapGet("/spaces",group.Spaces);
        groups.MapGet("/cross",(string path,Guid? world,Guid? branch)=>group.Cross(path,world,branch));
        groups.MapPost("/cross-preview",(CrossOpen cmd)=>new {proof=group.PreviewCross(cmd)});
        groups.MapPost("/cross-open",async (CrossOpen cmd)=>{
            var id=group.OpenCross(cmd);
            await NotifyChat();
            return new {id};
        });
        groups.MapPost("/cross-status",(CrossOpen cmd)=>group.CrossStatus(cmd));
        groups.MapPost("/private",async (MemberChat cmd)=>{
            var id=group.OpenPrivate(cmd);
            await NotifyChat();
            return new {id};
        });
        groups.MapPost("/{id:guid}/immersive/{value:bool}",(Guid id,bool value)=>group.Display(id,value));
        groups.MapGet("/worlds",group.Sources);
        groups.MapGet("/plan",(Guid world,Guid? branch)=>group.Plan(world,branch));
        groups.MapPost("/open",async (OpenGroup cmd)=>{
            var id=group.Open(cmd);
            await NotifyChat();
            return new {id};
        });
        groups.MapPost("/open-status",(OpenGroup cmd)=>group.OpenStatus(cmd));
        groups.MapGet("/{id:guid}",(Guid id,long? before,long? after)=>group.Page(id,before,after??0));
        groups.MapGet("/{id:guid}/member/{member:guid}",(Guid id,Guid member)=>group.ProfileFor(id,member));
        groups.MapGet("/{id:guid}/settings",(Guid id)=>group.Options(id));
        groups.MapPost("/change",async (GroupChange cmd)=>{
            var result=group.Change(cmd);
            await NotifyChat();
            return result;
        });
        groups.MapPost("/change-status",(GroupChange cmd)=>group.ChangeStatus(cmd));
        groups.MapGet("/{id:guid}/preview",(Guid id)=>group.Preview(id));
        groups.MapPost("/display",(ChatDisplayEdit edit)=>group.Display(edit));
        groups.MapPost("/preview",(GroupQuery query)=>group.PreviewRequest(query));
        groups.MapPost("/dismiss",(GroupDismiss cmd)=>group.Dismiss(cmd));
        groups.MapPost("/cost",(ChatCost input)=>new {id=group.ApproveCost(input)});
        groups.MapPost("/{id:guid}/revoke",(Guid id)=>group.Revoke(id));
        groups.MapGet("/{id:guid}/messages/{message:guid}",(Guid id,Guid message)=>group.Record(id,message));
        groups.MapGet("/{id:guid}/disabled",(Guid id)=>group.Disabled(id));
        groups.MapGet("/{id:guid}/candidate",(Guid id)=>new {item=group.Candidate(id)});
        groups.MapPost("/impact",(ChatRevision edit)=>group.Impact(edit));
        groups.MapPost("/revise",(ChatRevision edit)=>group.Revise(edit));
        groups.MapPost("/revision-status",(ChatRevision edit)=>group.RevisionStatus(edit));
        groups.MapPost("/discard",(GroupStop cmd)=>group.Discard(cmd));
        groups.MapPost("/respond",(GroupRespond cmd)=>group.Respond(cmd));
        groups.MapPost("/response-status",(GroupRespond cmd)=>group.ResponseStatus(cmd));
        groups.MapPost("/stop",(GroupStop cmd)=>group.Stop(cmd));
        groups.MapPost("/read",(ChatRead cmd)=>group.MarkRead(cmd));
        groups.MapPost("/position",(ChatPosition input)=>group.Position(input));
        groups.MapPost("/input",(ChatEdit input)=>group.Edit(input));
        groups.MapPost("/status",(GroupSend input)=>group.Status(input));
        groups.MapPost("/send",async Task<IResult> (GroupSend cmd)=>{
            Guid id;
            try { id=group.Send(cmd); }
            catch(CatalogError error){return Results.BadRequest(new {error=error.Message,code="chat_rejected"});}
            await NotifyChat();
            return Results.Ok(new {id});
        });
        groups.MapGet("/{id:guid}/copies",(Guid id)=>{
            group.Require(id);
            return DraftJournal.ChatCopies(profile,id);
        });
        groups.MapPost("/{id:guid}/copies/{copy:guid}/discard",(Guid id,Guid copy)=>{
            group.Require(id,true);
            DraftJournal.DiscardChat(profile,id,copy);
            return true;
        });
        var chats=app.MapGroup("/api/chat");
        chats.MapGet("/{id:guid}/messages/{message:guid}",(Guid id,Guid message)=>chat.Record(id,message));
        chats.MapPost("/impact",(ChatRevision input)=>chat.Impact(input));
        chats.MapPost("/revise",(ChatRevision input)=>chat.Revise(input));
        chats.MapPost("/revision-status",(ChatRevision input)=>chat.RevisionStatus(input));
        chats.MapPost("/options",(ChatChoice input)=>chat.Options(input));
        chats.MapPost("/model",(ChatPreference input)=>chat.SetModel(input));
        chats.MapPost("/authorize",(ChatGrant grant)=>chat.Authorize(grant));
        chats.MapPost("/revoke",(ChatChoice input)=>chat.Revoke(input.ConversationId));
        chats.MapPost("/cost",(ChatCost cost)=>new {cost=chat.ApproveCost(cost)});
        chats.MapPost("/preview",(ChatQuery query)=>chat.Preview(query));
        chats.MapGet("/list",group.Conversations);
        chats.MapPost("/shortcut",([Microsoft.AspNetCore.Mvc.FromBody] bool enter)=>chat.SetEnter(enter));
        chats.MapGet("/{id:guid}",(Guid id,long? before,long? after)=>chat.Page(id,before,after??0));
        chats.MapPost("/open",(OpenChat input)=>new {id=chat.Open(input)});
        chats.MapGet("/{id:guid}/copies",(Guid id)=>{chat.Require(id);return DraftJournal.ChatCopies(profile,id);});
        chats.MapPost("/{id:guid}/copies/{copy:guid}/discard",(Guid id,Guid copy)=>{
            chat.Require(id,true);
            DraftJournal.DiscardChat(profile,id,copy);
            return new {removed=true};
        });
        chats.MapPost("/input",(ChatEdit edit)=>chat.Edit(edit));
        chats.MapGet("/{id:guid}/retired",(Guid id,long? before)=>chat.Retired(id,before));
        chats.MapPost("/display",(ChatDisplayEdit edit)=>chat.Display(edit));
        chats.MapPost("/read",(ChatRead read)=>chat.MarkRead(read));
        chats.MapPost("/position",(ChatPosition position)=>chat.Position(position));
        chats.MapPost("/withdraw",(ChatSend command)=>chat.Withdraw(command));
        chats.MapPost("/status",(ChatSend command)=>chat.Status(command));
        chats.MapPost("/send",IResult (ChatSend send)=>{
            try { return Results.Ok(chat.Send(send)); }
            catch(CatalogError error)
            {
                if(chat.Status(send).State=="committed")throw;
                return Results.BadRequest(new {error=error.Message,code="chat_rejected"});
            }
        });
        chats.MapPost("/stop",IResult (ChatStop stop)=>{
            try
            {
                bool stopped=chat.Stop(stop);
                return Results.Ok(new {stopped,state=stopped?"stopped":"ended"});
            }
            catch(CatalogError) {return Results.BadRequest(new {stopped=false,state="forbidden",error="无法停止这个会话的回复。"});}
        });
        gateway = new ModelGateway(simulationCalls, () => hub.Clients.All.SendAsync("trial"));
        online=new ModelGateway(onlineCalls,
#if PORTABLE
            ()=>hub.Clients.All.SendAsync("onlineTrial"));
#else
            ()=>verify ? Task.CompletedTask : hub.Clients.All.SendAsync("onlineTrial"));
#endif
        var studio=new CreationStudio(simulationCalls,onlineCalls,()=>hub.Clients.All.SendAsync("creation"));
        var creation=app.MapGroup("/api/creation");
        creation.MapGet("/list/{kind}",(string kind)=>studio.List(kind));
        creation.MapGet("/links",studio.Links);
        creation.MapGet("/{id:guid}",(Guid id)=>studio.Read(id));
        creation.MapPost("/draft",(DraftEdit edit)=>studio.Write(edit));
        creation.MapPost("/preview",(CreationInput input)=>studio.Preview(input));
        creation.MapPost("/start",(CreationApproval approval)=>new {task=studio.Generate(approval)});
        creation.MapPost("/{id:guid}/stop/{task:guid}",(Guid id,Guid task)=>{
            studio.Stop(id,task);
            return new {stopping=true};
        });
        creation.MapGet("/{id:guid}/results",(Guid id)=>studio.Results(id));
        creation.MapPost("/decide",(CreationDecision decision)=>studio.Decide(decision));
        creation.MapPost("/undo",(UndoFill change)=>studio.Undo(change));
        creation.MapPost("/save",(DraftKey key)=>new {id=studio.Close(key,true)});
        creation.MapPost("/discard",(DraftKey key)=>new {id=studio.Close(key,false)});
        MapTrial("/api/online/trial",online);
        app.MapGet("/api/agents", agents.Read);
        app.MapPost("/api/agents", (AgentEdit edit) => agents.Edit(edit));
        MapTrial("/api/trial",gateway);
        void MapTrial(string path,ModelGateway active)
        {
            app.MapGet(path,active.Read);
            app.MapPost(path+"/preview",(TrialInput input)=>active.Preview(input));
            app.MapPost(path+"/start",(TrialCommand command)=>{
                active.Start(command.Id,command.Confirmed);
                return active.Read();
            });
            app.MapPost(path+"/stop",(TrialCommand command)=>{
                active.Stop(command.Id);
                return active.Read();
            });
            app.MapPost(path+"/clear",(TrialCommand command)=>{
                active.Clear(command.Id);
                return active.Read();
            });
        }
        app.MapGet("/api/providers", catalog.List);
        app.MapGet("/api/providers/presets", () => ProviderDirectory.Presets);
        app.MapPost("/api/providers", (ProviderChange change) => new { id = catalog.Save(change) });
        app.MapPost("/api/providers/delete", (ProviderChange change) =>
        {
            catalog.Delete(change.Id, change.Revision);
            return Results.Ok(new { removed = true });
        });
        app.MapPost("/api/providers/simulate", async (ProviderChange change, CancellationToken token) =>
        {
            var models = catalog.Models(change.Id, change.Revision);
            return new { message = await SimulatedProbe.Run(models, token) };
        });
        app.MapPost("/api/workspace", async (Workspace update, IHubContext<Changes> hub) =>
        {
            if (update.OperationId == Guid.Empty) return Results.BadRequest(new { error = "缺少保存标识。" });
            if (!update.Save(profile)) return Results.Conflict(new { error = "工作区已改变，请保留草稿并重新打开。" });
            // 数据已提交，通知异常不能改变保存结果。
            try
            {
#if !PORTABLE
                if (verify) throw new IOException("模拟通知失败");
#endif
                await hub.Clients.All.SendAsync("saved", update.Revision + 1);
            }
            catch (Exception) { /* 重连时按数据库修订恢复。 */ }
            return Results.Ok(new { revision = update.Revision + 1 });
        });
#if PORTABLE
        app.MapPost("/api/backup", () => new { name = Path.GetFileName(Backup.Create(profile)) });
#else
        int failBackup = verify ? 1 : 0;
        app.MapPost("/api/backup", () =>
        {
            long? available = Interlocked.Exchange(ref failBackup, 0) == 1 ? 0 : null;
            return new { name = Path.GetFileName(Backup.Create(profile, availableBytes: available)) };
        });
        if (verify)
            app.MapGet("/api/fault", (HttpContext ctx) => Task.FromException(new Exception(ctx.Request.QueryString.Value)));
#endif
        app.StartAsync().GetAwaiter().GetResult();
        Home = new Uri(app.Urls.Single());
        checkpoint=new System.Threading.Timer(_=>{
            try { Clock.Checkpoint(); }
            catch(Exception)
            {
                try { File.AppendAllText(Path.Combine(profile.Root,"Logs","service.log"),$"{DateTimeOffset.UtcNow:O} checkpoint_failed\n"); }
                catch(Exception) { }
            }
        },null,TimeSpan.FromSeconds(30),TimeSpan.FromSeconds(30));
    }

    async Task Protect(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        string origin = request.Headers.Origin.ToString();
        string expected = $"127.0.0.1:{context.Connection.LocalPort}";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy =
            "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        if (request.Host.Value != expected || request.Headers[Header].ToString() != Key ||
            ((origin.Length != 0 || request.Method != "GET") && origin != $"http://{expected}") ||
            request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site")
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsJsonAsync(new { error = "会话无效，请重新打开应用。" });
            return;
        }
        try
        {
            await next(context);
            if(HttpMethods.IsPost(request.Method) && context.Response.StatusCode<300 &&
                request.Path.Value?.TrimEnd('/').ToLowerInvariant() is string path &&
                (path is "/api/people" or "/api/worlds" or "/api/examples" or "/api/archive/apply" or
                    "/api/agents" or "/api/providers" or "/api/providers/delete" or "/api/creation/decide" or
                    "/api/billing/settings" or "/api/billing/simulate" or "/api/billing/reconcile" or
                    "/api/chat/model" or "/api/chat/revoke" or "/api/chat/authorize" or "/api/chat/open" or
                    "/api/chat/send" or "/api/chat/revise" or "/api/chat/withdraw" or
                    "/api/groups/cross-open" or "/api/groups/open" or "/api/groups/private" or
                    "/api/groups/change" or "/api/groups/send" or "/api/groups/revise" ||
                    path.StartsWith("/api/groups/") && path.EndsWith("/revoke")))
            {
                // 这些写入不经过生活面板。重新核对当前授权，不将编辑行为解释为新授权。
                life.Wake();
                if(path is "/api/agents" or "/api/providers" or "/api/providers/delete" ||
                    path.StartsWith("/api/billing/") || path.StartsWith("/api/chat/"))
                {
                    try { await app.Services.GetRequiredService<IHubContext<Changes>>().Clients.All.SendAsync("life"); }
                    catch(Exception) { /* 提交已完成，重连后重新读取。 */ }
                }
            }
        }
        catch (InvalidDataException) when (request.Path=="/api/backup" && !context.Response.HasStarted)
        {
            context.Response.StatusCode=409;
            await context.Response.WriteAsJsonAsync(new { error="备份校验失败，请检查原图和数据库完整性。原资料已保留。" });
        }
        catch (CopySourceChanged error) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsJsonAsync(new { error = error.Message, code = "copy_source_changed" });
        }
        catch (CatalogError error) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new { error = error.Message });
        }
        catch (Exception error) when (BackupSpaceException.Matches(error) && !context.Response.HasStarted)
        {
            context.Response.StatusCode = 507;
            await context.Response.WriteAsJsonAsync(new { error = new BackupSpaceException().Message });
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception)
        {
            try
            {
                await File.AppendAllTextAsync(Path.Combine(profile.Root, "Logs", "service.log"),
                    $"{DateTimeOffset.UtcNow:O} request_failed\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (context.Response.HasStarted) { context.Abort(); return; }
            context.Response.StatusCode = 500;
            await context.Response.WriteAsJsonAsync(new { error = "本机操作失败，请检查磁盘空间和目录权限后重试。" });
        }
    }

#if !PORTABLE
    public async Task Verify(string previous)
    {
        using var client = new HttpClient { BaseAddress = Home };
        using var fault = new HttpRequestMessage(HttpMethod.Get, "/api/fault?sample=private-marker");
        fault.Headers.Add(Header, Key);
        using var response = await client.SendAsync(fault);
        var report = await File.ReadAllTextAsync(Path.Combine(profile.Root, "Logs", "service.log"))
            + await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode != 500 || report.Contains("private-marker") || report.Contains(Key))
            throw new InvalidOperationException("redaction");
        foreach (var path in new[] { "/api/status", "/changes/negotiate?negotiateVersion=1" })
        foreach (var mode in new[] { "missing", "expired", "host", "origin", "valid" })
        {
            using var req = new HttpRequestMessage(path.Contains('?') ? HttpMethod.Post : HttpMethod.Get, path);
            if (mode != "missing") req.Headers.Add(Header, mode == "expired" ? previous : Key);
            if (mode == "host") req.Headers.Host = "invalid.local";
            req.Headers.Add("Origin", mode == "origin" ? "https://invalid.local" : Home.GetLeftPart(UriPartial.Authority));
            using var res = await client.SendAsync(req);
            if ((int)res.StatusCode != (mode == "valid" ? 200 : 403))
                throw new InvalidOperationException(mode);
        }
    }

#endif
    public void Dispose()
    {
        checkpoint.DisposeAsync().AsTask().GetAwaiter().GetResult();
        // 时钟保存失败也必须先停止所有执行器并回收在途请求。
        Exception? error=null;
        try { StopClock(); }
        catch(Exception failure) { error=failure; }
        expiry.DisposeAsync().AsTask().GetAwaiter().GetResult();
        life.Dispose();
        group.BeginShutdown();
        simulationCalls.Dispose();
        onlineCalls.Dispose();
        group.Dispose();
        gateway.Dispose();
        online.Dispose();
        app.StopAsync().GetAwaiter().GetResult();
        app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        CharacterTrials.Cleanup(profile,true);
        if(error!=null)throw new IOException("退出时未能保存时钟。",error);
    }
}
