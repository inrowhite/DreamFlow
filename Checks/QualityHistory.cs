using System.Text.Json;
using DreamFlow.Core;
using static ChatContextChecks;

static partial class ChatQuality
{
    static async Task History(Factory create)
    {
        using(var s=create("长历史"))
        {
            s.Allow();
            for(int i=1;i<=22;i++)
            {
                string text=i switch {1=>s.Q[0],12=>s.Q[1],_=>$"沿路记 {i:00}\n🌙"+new string('竹',48)};
                await s.Say(text,Span(1,2*i-2),"完整至第"+i+"轮");
            }
            var page=s.Chat.Page(s.Room);
            s.Assert(page.More && page.Items.Length==40 && page.Items[0].Sequence==5 &&
                s.Chat.Page(s.Room,5).Items.Select(x=>x.Sequence).SequenceEqual([1L,2,3,4]),"服务端历史跨越前端页界");
            string question=s.Q[2]+"\n🌙";
            int min=512+s.Required(question);
            int capacity=min+s.Units(Span(23,44));
            foreach(int delta in new[]{-1,0,1})
            {
                s.Configure(capacity+delta);
                s.Prepare(question,Span(delta<0?25:23,44),"巳时组容量 "+delta);
            }
            s.Configure(min-1);
            s.Deny(()=>s.Chat.Preview(new(s.Pick,question,22)),"必要内容超限一字节");
            try{s.Chat.Preview(new(s.Pick,question,22));throw new Exception();}
            catch(CatalogError e){s.Assert(e.Message.Contains("调整上下文"),"必要内容超限提示调整");}
            s.Configure(min);
            await s.Say(question,[],"仅容必要内容");
            s.Configure(min+s.Units(23,24)+s.Units(Span(25,46)));
            await s.Say(question,Span(23,46),"保留中段更正，淘汰早约");
            s.Configure(min+s.Units(45,46,47,48));
            await s.Say(question,Span(45,48),"两项来源均被裁去");
            s.Configure(1800);
            for(int i=0;i<4;i++)
            {
                var text="行路\n"+new string('竹',138)+i;
                // 直接固定只容一组的上下文，使滚动窗口必然连续淘汰。
                s.Configure(512+s.Required(text)+s.Units(49+2*i,50+2*i));
                await s.Say(text,[49+2*i,50+2*i],"滚动淘汰 "+i);
            }
            s.Configure();
            s.Allow(history:false);
            await s.Say(s.Q[2],[],"用户关闭历史");
            await s.Say(s.Q[2],[],"同范围用户关闭历史");
            s.Configure(history:false);s.Allow();
            await s.Say(s.Q[2],[],"演员关闭历史");
            await s.Say(s.Q[2],[],"同范围演员关闭历史");
            s.Configure();s.Allow();
            await s.Say(s.Q[2],[],"重授切断早期来源");
            await s.Say(s.Q[2],[67,68],"不越过授权断点");
        }
        using(var s=create("连续输入"))
        {
            s.Allow();

            var gated=new PrivateChat(s.Local,online:s.Live){Checkpoint=(phase,id)=>{
                if(phase=="before-chat")s.Chat.Stop(new(s.Room,id));
            }};
            await s.Deliver(s.Prepare(s.Q[3],[],service:gated),"停下 STOP-8",gated,"stopped");
            var failed=s.Prepare(s.Q[4],[1],"未完成尾轮");
            await s.Deliver(failed,"",outcome:"failed");
            var retry=s.Chat.Page(s.Room).Progress!;
            await s.Say("",[1],"重试复用第二条",retry:retry);
            var question=s.Q[2];
            int min=512+s.Required(question);
            s.Configure(min+s.Units(1,2,3)-1);
            s.Prepare(question,[],"连续输入缺一字节整组舍弃");
            s.Configure(min+s.Units(1,2,3));
            s.Prepare(question,[1,2,3],"连续输入整组恰好");
            s.Configure();
            await Interrupt(s);
            var page=s.Chat.Page(s.Room);
            var draft=s.Chat.Edit(new(Key(),s.Room,page.OnlineInput.Revision,"初稿 DRAFT-8",2,"online"));
            var prior=s.Prepare(draft.Text,Span(1,6),"旧输入");
            s.Chat.Edit(new(Key(),s.Room,draft.Revision,s.Q[7],2,"online"));
            s.Deny(()=>s.Chat.Send(prior.Command),"编辑使旧批准失效");
            await s.Say(s.Q[7],Span(1,6),"只发改后输入");
            s.Revise(2);
            s.Assert(s.Chat.Retired(s.Room,null).Single().Text==s.Q[4] &&
                s.Chat.Page(s.Room).Items.Any(i=>i.Sequence==3) && s.Chat.Page(s.Room).Room.History==1,
                "已停用与下游本地可见性");
            await s.Say(question,[1,4,5,7],"停用原问及下游旧回答");
            await s.Restart("停用历史",question,[1,4,5,7,9,10]);
            using var db=new Store(s.P.Database);
            s.Assert(db.Charges(true).Count(c=>c.State=="pending")==1 &&
                db.Charges(true).Single(c=>c.State=="pending").Tokens==null,"断流缺量重启后仍独立待核对");
        }
    }

    // 压住已结算旧轮的业务回调，在它返回前完成插话。单个 Wire 只保存最近一包，先冻结旧包。
    static async Task Interrupt(Stage s)
    {

        using var go=new ManualResetEventSlim();
        var hit=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gated=new PrivateChat(s.Local,online:s.Live){Checkpoint=(point,id)=>{
            if(point!="before-chat")return;
            hit.TrySetResult(id);
            if(!go.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException();
        }};
        var t=s.Prepare(s.Q[5],[1,2,3],"插话前",service:gated);
        s.Wire.Response=_=>Task.FromResult(new HttpResponseMessage{Content=new StringContent(Wire.Sse.Replace("三钱。","旧回答 INTERRUPT"))});
        var id=gated.Send(t.Command).TurnId!.Value;
        try
        {
            var observed=await hit.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var post=JsonSerializer.Deserialize<JsonElement>(s.Wire.Body!);
            s.Assert(observed==id && s.Wire.Count==t.Posts+1 && s.Wire.Address==t.View.Address &&
                JsonElement.DeepEquals(post,t.View.Payload),"插话前已投递一次，业务未提交");
            s.Past.Add(++s.Last,new(4,"user",s.Q[5]));
            await s.Say(s.Q[6],[1,2,3,4],"插话只提交最后一答");
        }
        finally{go.Set();}
        await ChatChecks.Wait(s.Live,id);
        using var db=new Store(s.P.Database);
        var task=db.ModelCalls.Single(x=>x.OperationId==id);
        var charge=db.Charges(true).Find(task.ChargeId)!;
        s.Assert(db.ChatTurns.Find(id)!.State=="stale" && task.ResultState=="stale" &&
            !db.ChatMessages.Any(m=>m.ResultId==task.ResultId) && s.Wire.Count==t.Posts+2 &&
            charge is {State:"settled",Amount:0.000108m} && charge.Details.Quote==t.View.Quote &&
            charge.Details.Origin?.AttemptId==task.AttemptId,"旧轮已结算且无迟到回答");
        s.Write(new {kind="插话旧轮",t.Label,t.Input,post=t.View.Payload,t.View.Address,state="stale",count=1,
            charge.Amount,ids=new {task.Id,task.AttemptId,task.ResultId,task.ChargeId}});
    }
}
