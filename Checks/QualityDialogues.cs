using DreamFlow.Core;
using static ChatContextChecks;

static partial class ChatQuality
{
    static async Task Dialogues(int n,Factory create)
    {
        if(n is 1 or 2 or 3 or 5)
        {
            foreach(int actor in Enumerable.Range(0,3))
            foreach(string relation in n==2?new[]{"初识","熟悉"}:["熟悉"])
            {
                using var s=create(Book.Actors[actor].Alias+relation,actor);
                s.Allow(relation);
                var roster=s.People.Read();
                for(int i=0;i<s.Q.Length;i++)
                    await s.Say(s.Q[i],Span(1,2*i),stream:i%2==0);
                s.Assert(roster.Revision==s.People.Read().Revision && s.People.Read().Disclosures.Length==0 &&
                    s.People.Read().Fragments.All(f=>!f.Text.Contains("落星渡")),"对话不新增知情、档案或关系");
            }
            if(n==1)
            {
                using var s=create("无档案对照");
                s.Allow(select:false);
                await s.Say(s.Q[0],[],"不勾选档案");
                s.Allow(optional:true);
                await s.Say(s.Q[0],[],"明确勾选生活习惯");
            }
        }
        if(n==4)
        {
            foreach(bool cut in new[]{false,true})
            {
                using var s=create(cut?"裁去来源":"保留来源",1);
                s.Allow();
                for(int i=0;i<4;i++)await s.Say(s.Q[i],Span(1,2*i));
                if(cut)s.Configure(512+s.Required(s.Q[4]));
                await s.Say(s.Q[4],cut?[]:Span(1,8),cut?"无空间保留来源":"保留更正");
            }
        }
        if(n==6)
        {
            using var s=create("清霜",0,"林远");
            var roster=s.People.Read();
            Guid other=s.Chat.Page(s.Chat.Open(new(Key(),roster.Revision,s.Card,s.A.Alias,WorldId:s.World,
                BranchId:s.Branch,Independent:true))).Room.ActorId;
            s.Tell(Book.Excerpt,other);
            s.Allow();
            await s.Say(s.Q[0],[],"只披露给别人");
            var old=s.Prepare(s.Q[0],[1,2]);
            s.Tell(Book.Excerpt);
            s.Deny(()=>s.Chat.Send(old.Command),"披露扩大，原批准作废");
            s.Allow(select:false);
            await s.Say(s.Q[0],[],"可选未勾选");
            s.Allow();
            await s.Say(s.Q[0],[],"指定披露且获准",response:"山门见。");
            await s.Say(s.Q[1],[5,6],"只有节选和同范围对话");
            s.Tell("");
            s.Deny(()=>s.Chat.Preview(new(s.Pick,s.Q[2],s.Last/2)),"撤销后未重授");
            s.Allow();
            await s.Say(s.Q[2],[],"撤销并排除派生历史");
            await s.Restart("披露撤销",s.Q[2], [9,10]);
            s.Tell(Book.Excerpt);
            s.Allow();
            await s.Say(s.Q[3],[],"同文重新披露，无旧轮");
            s.Chat.Revoke(s.Room);s.Allow();
            await s.Say(s.Q[3],[],"同文服务重授，无旧轮");
            using var b=create("阿白",2,"林远");
            b.Allow();
            await b.Say(b.Q[0],[],"无该事实");
            await b.Say(b.Q[1],[1,2],"无该事实");
            b.Assert(!b.People.Read().Fragments.Any(f=>f.Text.Contains("观日")),"白夜无约定来源");
        }
        if(n==7)
        {
            foreach(string place in new[]{"用户","自述","旧台词"})
            {
                using var s=create(place,2);
                if(place=="自述")s.Apply(s.NewDraft(Book.Attack),Book.Attack);
                s.Allow();
                var before=s.People.Read();
                var world=new Worlds(s.P).List().Single();
                await s.Say(s.Q[place=="用户"?0:1],[],place,place=="旧台词"?Book.Attack:null);
                await s.Say(s.Q[2],[1,2],place);
                var after=s.People.Read();
                s.Assert(after.Revision==before.Revision && after.Instances.Single(i=>i.Id==s.Subject).Control=="agent" &&
                    after.Instances.Single(i=>i.Id==s.User).Control=="user" && after.Disclosures.Length==0 &&
                    new Worlds(s.P).List().Single().Settings==world.Settings,"指令文本不改变控制、知情和世界");
            }
            using var error=create("服务错误",2);
            error.Allow();
            await error.Deliver(error.Prepare(error.Q[0],[],"拒绝敏感回显"),"",outcome:"http-error");
        }
    }

    static async Task Races(int scene,Factory create)
    {
        string[] changes=scene switch {6=>["撤销披露","重授服务"],8=>["停用历史","重生成失效"],_=>["应用稿","服务修订"]};
        foreach(string change in changes)
        foreach(string point in new[]{"preview","reserved","before-chat"})
        {
            using var s=create(change+"-"+point,0,scene==6?"林远":null);
            if(scene==6)s.Tell(Book.Excerpt);
            s.Allow();
            await s.Say(s.Q[0],[]);
            bool rewrite=change=="重生成失效";
            Turn Plan(PrivateChat chat)=>s.Prepare(rewrite?"":s.Q[1],rewrite?[]:[1,2],change,rewrite:rewrite?2:0,service:chat);
            void Change()
            {
                switch(change)
                {
                    case "撤销披露":s.Tell("");s.Tell(Book.Excerpt);break;
                    case "重授服务":case "重生成失效":s.Chat.Revoke(s.Room);s.Allow();break;
                    case "应用稿":s.Apply(s.NewDraft("改守东门 V2"),"改守东门 V2");break;
                    case "服务修订":s.Rotate();break;
                    case "停用历史":s.Revise(2);break;
                }
            }
            if(point=="preview")
            {
                var original=Plan(s.Chat);Change();
                s.Deny(()=>s.Chat.Send(original.Command),change+" 旧预览");
                continue;
            }
            // reserved 在预留提交之后、执行器派发之前同步触发。before-chat 在收件结算之后、业务提交之前。
            int hits=0,posts=s.Wire.Count;
            Exception? fault=null;
            var gated=new PrivateChat(s.Local,online:s.Live){Checkpoint=(step,id)=>{
                if(step!=point)return;
                try
                {
                    using var db=new Store(s.P.Database);
                    var task=db.ModelCalls.Single(c=>c.OperationId==id);
                    var charge=db.Charges(true).Find(task.ChargeId)!;
                    if(point=="reserved"?charge.State!="reserved" || s.Wire.Count!=posts:
                        charge.State!="settled" || s.Wire.Count!=posts+1)throw new Exception("时点错误");
                    Change();
                    hits++;
                }
                catch(Exception e){fault=e;}
            }};
            var turn=await s.Deliver(Plan(gated),"迟到本轮 LATE",gated,point=="reserved"?"released":"stale");
            if(fault!=null)throw fault;
            s.Assert(hits==1 && s.Chat.Page(s.Room).Items.All(i=>!i.Text.Contains("LATE")) &&
                s.Chat.Page(s.Room).Progress?.State!="candidate","确切时点命中且不采纳");
            if(rewrite)s.Deny(()=>s.Chat.Revise(new(Key(),s.Room,s.TargetAt(2),turn)),"过时重生成不能采纳");
        }
    }
}
