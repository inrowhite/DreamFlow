using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Diagnostics;

internal static class PaceChecks
{
    static Guid Key()=>Guid.NewGuid();
    static readonly TimeSpan Timeout=TimeSpan.FromSeconds(18);

    sealed class Trace
    {
        readonly ConcurrentDictionary<(string,Guid),long> events=new();
        public Action<string,Guid>? Observe;
        public void Mark(string stage,Guid id)
        {
            events.TryAdd((stage,id),Stopwatch.GetTimestamp());
            Observe?.Invoke(stage,id);
        }
        public bool Saw(string stage,Guid id)=>events.ContainsKey((stage,id));
        public double Elapsed(Guid id,string start,string end)=>
            Stopwatch.GetElapsedTime(events[(start,id)],events[(end,id)]).TotalMilliseconds;
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"pace"));
        Store.Initialize(p);
        var examples=new Examples(p);
        var sample=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var branch=sample.BranchId!.Value;
        var group=sample.GroupId!.Value;
        var wire=new ChatContextChecks.Wire();
        using var simulation=new ModelCallExecutor(p,new MockCompletions());
        using var mockOnline=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        mockOnline.Ledger.Configure(new(Guid.Empty,"CNY",null,2,10,1,0));
        var events=new Trace();
        var chat=new PrivateChat(simulation,online:mockOnline){Checkpoint=events.Mark};
        using var groups=new GroupChat(p,simulation){Checkpoint=events.Mark};
        var details=groups.Page(group).Room.Detail!;
        var actor=details.Members.Single(m=>m.Label=="沈清霜").Id;
        var room=groups.OpenPrivate(new(Key(),group,actor,details.Stamp,"小霜"));
        var clock=new BranchClocks(p);
        clock.Start();
        using var life=new LifeService(p,simulation);
        string Stamp()=>life.Read(branch,"author").Stamp;
        void Policy(Guid id,string value)=>life.Edit(new(branch,Stamp(),"policy",
            Policy:new(id,Enabled:false,Quiet:true,Limit:0,Pace:value)));
        TimeSpan Pace(Guid id,bool following=false)
        {
            using var db=new Store(p.Database);
            using var snapshot=db.ReadSnapshot();
            return LifeService.Pace(db,branch,id,actor,following);
        }
        void Input(string text)
        {
            var page=groups.Page(group);
            groups.Send(new(Key(),group,Key(),page.Input.Revision,text,page.Room.Detail!.Stamp));
        }
        Guid Invite()
        {
            var ask=groups.PreviewRequest(new(group,Agents.Demo));
            var cmd=new GroupRespond(Key(),group,ask.InputId,ask.Proof,ask.ConfirmCost);
            groups.Respond(cmd);
            return cmd.OperationId;
        }
        Guid Say(string text)=>chat.Send(ChatChecks.Say(chat,room,text)).TurnId!.Value;
        check(Pace(room)==TimeSpan.Zero &&
            LifeService.GroupPace(p,group,actor,true,TimeSpan.FromSeconds(3))==TimeSpan.FromSeconds(3),
            "A17 no clock preserves private and group timing");
        clock.Apply(clock.Read().Command(branch,"select",new("渡口","frozen","freeze","2040-01-01T06:00:00")));
        var normal=Pace(room);
        check(normal.TotalMilliseconds is >=400 and <=1200 && Pace(group)==normal &&
            Pace(group,true)==normal+TimeSpan.FromMilliseconds(100),"A17 default mixed pace, follow-up is spaced");
        life.Edit(new(branch,Stamp(),"profile",actor,new(Initiative:2,ReplySpeed:2)));
        var fast=Pace(room);
        life.Edit(new(branch,Stamp(),"slots",actor,Slots:[new(Key(),"temporary","2040-01-01","06:00","06:30","值班","码头",2)]));
        var busy=Pace(room);
        life.Edit(new(branch,Stamp(),"profile",actor,new(Initiative:0,ReplySpeed:0)));
        var slow=Pace(room);
        check(fast<normal && busy>fast && slow>busy && slow.TotalMilliseconds<=1200 &&
            LifeService.GroupPace(p,group,actor,true,TimeSpan.Zero)==TimeSpan.Zero,
            "A17 schedule, initiative and reply speed affect mixed pace, zero interval still bypasses it");
        Policy(group,"instant");
        check(Pace(room)==slow && Pace(group)==TimeSpan.Zero && Pace(group,true)==TimeSpan.Zero,
            "A17 private and group policies independent");
        clock.Apply(clock.Read().Command(branch,"pause"));
        chat.Display(new(room,new(Muted:true)));
        groups.Display(new(group,new(Muted:true)));
        bool checkedPrefix=false;
        events.Observe=(stage,id)=>{
            if(stage=="streaming" && !checkedPrefix)
                checkedPrefix=chat.Page(room) is {Items.Length:1,Progress:{Id:var pending,State:"waiting",Text:""}} && pending==id;
        };
        var mixed=Say("你好");
        await ChatChecks.Wait(simulation,mixed);
        events.Observe=null;
        check(checkedPrefix,"A17 mixed private does not flash streaming text before delivery");
        var measured=events.Elapsed(mixed,"pacing-chat","before-chat");
        check(measured>=slow.TotalMilliseconds-30 && chat.Page(room).Items.Length==2,
            $"A17 paused and muted still permits explicit private reply, measured {measured:F0} ms");
        Input("明天哪里见？");
        var instantGroup=Invite();
        await groups.Completion(instantGroup).WaitAsync(Timeout);
        check(Enumerable.Range(1,3).All(n=>events.Saw("committed-"+n,instantGroup) && !events.Saw("pacing-"+n,instantGroup)) &&
            groups.Page(group).Items.Length==4,"A17 immediate group invitation skips all artificial waits even while muted");
        clock.Apply(clock.Read().Command(branch,"resume"));
        chat.Display(new(room,new()));
        groups.Display(new(group,new()));
        Policy(room,"instant");
        Policy(group,"mixed");
        var quick=Say("谢谢");
        await ChatChecks.Wait(simulation,quick);
        check(!events.Saw("pacing-chat",quick) && events.Saw("committed-chat",quick) && chat.Page(room).Items.Length==4,
            "A17 immediate private reply does not wait for schedule");

        // 在首条群回复送达后插话。收件已独立结算，只有后续未送达部分被丢弃。
        Input("明天到山门。");
        var reached=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var release=new ManualResetEventSlim())
        {
            events.Observe=(stage,id)=>{
                if(stage!="pacing-2")return;
                reached.TrySetResult(id);
                if(!release.Wait(Timeout))throw new TimeoutException();
            };
            var round=Invite();
            try
            {
                check(await reached.Task.WaitAsync(Timeout)==round && groups.Page(group).Items.Length==6,
                    "A17 mixed group exposes only delivered prefix");
                Input("先等等。");
            }
            finally {release.Set();}
            await groups.Completion(round).WaitAsync(Timeout);
            events.Observe=null;
            var elapsed=events.Elapsed(round,"pacing-1","committed-1");
            var rows=groups.Page(group);
            check(elapsed>=370 && rows.Items.Length==7 && rows.Items.Last().Text=="先等等。" &&
                rows.Room.Detail!.Round is {State:"stale",Delivered:1,Charge:"settled"} &&
                !events.Saw("committed-2",round),$"A17 interruption keeps one line and charge, first wait {elapsed:F0} ms");
        }

        Policy(room,"mixed");
        var choice=new ChatChoice(room,ChatContextChecks.Provider(p));
        ChatContextChecks.Allow(chat,choice);
        reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var release=new ManualResetEventSlim())
        {
            events.Observe=(stage,id)=>{
                if(stage!="pacing-chat")return;
                reached.TrySetResult(id);
                if(!release.Wait(Timeout))throw new TimeoutException();
            };
            var turn=chat.Send(OnlineChatChecks.Draft(chat,choice,"请问路程？",stream:false).Send).TurnId!.Value;
            try
            {
                if(await reached.Task.WaitAsync(Timeout)!=turn)throw new Exception("wrong turn");
                var page=chat.Page(room);
                check(page is {Items.Length:5,Progress:{State:"waiting",Text:""},Usage:{State:"settled",Tokens.Output:6}}
                    && wire.Count==1,"A17 synthetic HTTP receipt is settled before delivery, pending text is absent");
                chat.Revoke(room);
            }
            finally {release.Set();}
            await ChatChecks.Wait(mockOnline,turn);
            events.Observe=null;
            check(chat.Page(room) is {Items.Length:5,Progress.State:"stale",Usage.State:"settled"} && wire.Count==1,
                "A17 revoke during private wait prevents delivery, original simulated HTTP charge retained");
        }

        reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
        events.Observe=(stage,id)=>{if(stage=="pacing-chat")reached.TrySetResult(id);};
        var interrupted=Say("先问一件事。");
        if(await reached.Task.WaitAsync(Timeout)!=interrupted)throw new Exception("wrong interrupt target");
        var newer=Say("还是先聊别的吧。");
        await Task.WhenAll(ChatChecks.Wait(simulation,interrupted),ChatChecks.Wait(simulation,newer));
        events.Observe=null;
        using(var db=new Store(p.Database))
        {
            check(db.ChatTurns.Find(interrupted)!.State=="stale" && db.ChatTurns.Find(newer)!.State=="applied" &&
                chat.Page(room).Items.Length==8 && db.Charges(false).Count(c=>c.State=="settled")==6 &&
                db.Charges(true).Count(c=>c.State=="settled")==1 && !db.Set<LifeDelivery>().Any(),
                "A17 explicit interruption invalidates old private candidate without losing either receipt");
        }
        clock.Stop();
    }
}
