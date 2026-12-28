using DreamFlow.Core;
using static ChatContextChecks;

static partial class ChatQuality
{
    sealed class SyntheticVault:ICredentials
    {
        public bool Available(Guid id,string address)=>address is "https://east.invalid/v1" or "https://west.invalid/v1";
        public void Remove(Guid id)=>throw new InvalidOperationException();
    }

    static async Task Identities(Factory create)
    {
        using(var s=create("目标与固定稿"))
        {
            var agents=new Agents(s.P);
            var actor=agents.Read().Items.Single(x=>x.Id=="actor");
            var defaults=new ChatChoice(s.Room);
            void Expect(string source,Target target)
            {
                var current=s.Chat.Options(source=="本次指定"?s.Pick:defaults);
                s.Assert(current.Source==source && current.Target==target && current.Problem==null,source);
            }
            void Set(string level,Target t)=>s.Chat.SetModel(new(defaults,s.Chat.Options(defaults).Snapshot,level,t));
            agents.Edit(new(agents.Read().Revision,"global",actor with {DefaultTarget=s.West}));
            Expect("全局默认",s.West);
            agents.Edit(new(agents.Read().Revision,"save",actor with {DefaultTarget=s.East}));
            Expect("Agent 默认",s.East);
            Set("世界职责",s.West);Expect("世界职责",s.West);
            Set("会话默认",s.East);Expect("会话默认",s.East);
            Set("人物实例",s.West);Expect("人物实例",s.West);
            Expect("本次指定",s.East);
            var absent=new ChatChoice(s.Room,new(s.East.Provider,"absent"));
            s.Deny(()=>s.Chat.Preview(new(absent,s.Q[0],0)),"指定模型缺失不回退");
            s.Deny(()=>s.Chat.Preview(new(s.Pick,s.Q[0],0)),"有凭据无资料授权");
            s.Allow();
            s.Credentials=false;
            s.Deny(()=>s.Chat.Preview(new(s.Pick,s.Q[0],0)),"有资料授权无凭据");
            s.Credentials=true;
            var first=s.Prepare(s.Q[1],[]);
            s.Deny(()=>s.Chat.Send(first.Command with {Preview=null}),"费用不能代替发送授权");
            s.Deny(()=>s.Chat.Send(first.Command with {Cost=Key()}),"伪造费用令牌");
            await s.Deliver(first,"只在旧稿 R1");
            var unchanged=s.Prepare(s.Q[0],[1,2],"未应用稿");
            s.People.Apply(new(Key(),s.People.Read().Revision,"edit",s.Proto,Name:"改名 PROTO-9",Text:"原型另稿"));
            var draft=s.NewDraft("我改守东门 V2。");
            await s.Deliver(unchanged,"仍是旧稿 R1");
            var stale=s.Prepare(s.Q[0],Span(1,4),"应用前");
            s.Apply(draft,"我改守东门 V2。");
            s.Deny(()=>s.Chat.Send(stale.Command),"应用后拒绝旧稿批准");
            s.Allow();
            await s.Say(s.Q[0],[],"新版新许可");
            s.Pick=new(s.Room,new(s.East.Provider,"second"));
            await s.Say(s.Q[0],[5,6],"同服务换模型延续");
            var old=s.Prepare(s.Q[0],Span(5,8),"换服务前");
            s.Pick=new(s.Room,s.West);
            s.Deny(()=>s.Chat.Preview(new(s.Pick,s.Q[0],4)),"换服务须重授");
            s.Allow();
            s.Deny(()=>s.Chat.Send(old.Command),"换服务拒绝旧批准");
            await s.Say(s.Q[0],[],"另一服务专属片段");
            var prior=s.Prepare(s.Q[0],[9,10],"改称呼前");
            s.Identity("陆舟");
            s.Deny(()=>s.Chat.Send(prior.Command),"用户身份已变");
            s.Allow();
            await s.Say(s.Q[0],[],"用户身份变化");
            var room=s.Chat.Open(new(Key(),s.People.Read().Revision,s.Card,s.A.Alias,WorldId:s.World,BranchId:s.Branch,
                InstanceId:s.Subject));
            s.Assert(room==s.Room && s.Chat.Page(room).Items.Length==12 && s.Chat.Page(room).Room.Edition==2,
                "原两实例改稿、改名、换模型、服务后仍为同一会话");
            s.Rotate();
            s.Assert(s.Chat.Options(new(room,s.East)).Available.Length==0,"服务配置修订使原片段许可失效");
        }
        using(var s=create("同名独立人生"))
        {
            s.Allow();
            await s.Say(s.Q[1],[],"原实例专属");
            var original=s.Room;
            var subjects=new HashSet<Guid>{s.Subject};
            foreach(string variant in new[]{"同分支","新分支","新世界"})
            {
                var worlds=new Worlds(s.P);
                if(variant=="新分支")
                {
                    var world=worlds.List().Single();
                    s.Branch=worlds.Apply(new(Key(),"branch",world.Id,world.Revision,Name:"新人生",Purpose:"life")).BranchId!.Value;
                }
                if(variant=="新世界")
                {
                    s.World=worlds.Apply(new(Key(),"create",Name:"另一九州")).WorldId;
                    s.Card=s.People.Apply(new(Key(),s.People.Read().Revision,"version",s.Proto,s.World,Name:"异界 MGT-99",
                        Archive:s.Archive(s.Basic)));
                }
                var room=s.Chat.Open(new(Key(),s.People.Read().Revision,s.Card,s.A.Alias,WorldId:s.World,
                    BranchId:variant=="新世界"?null:s.Branch,Independent:true));
                s.Pick=new(room,s.East);
                s.Last=0;s.Past.Clear();
                using var db=new Store(s.P.Database);
                var row=db.ChatThreads.Find(room)!;
                s.Subject=row.ActorId;s.Branch=row.BranchId;s.User=row.UserId;
                s.Edition=db.Instances.Find(s.Subject)!.CardRevisionId!.Value;
                if(variant!="同分支")s.Identity(Book.Partner);
                s.Assert(subjects.Add(s.Subject) && room!=original && s.Chat.Options(s.Pick).Grant==null &&
                    s.Chat.Page(room).Items.Length==0 && db.Branches.Find(s.Branch)!.WorldId==s.World,
                    variant+" 无授权无历史");
                s.Allow();
                await s.Say(s.Q[0],[],variant,variant+"独立 I09");
            }
            s.Assert(s.Chat.Page(original).Items.First().Text==s.Q[1] && s.Chat.List().Length==4,"同名四会话隔离");
        }
    }
}
