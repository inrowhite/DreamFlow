using System.Text.Json;
using DreamFlow.Core;
using static ChatContextChecks;

static partial class ChatQuality
{
    static async Task Trials(Factory create)
    {
        using var s=create("临时与正式",2);
        var key=new TrialKey(s.Card,s.Edition,true);
        CharacterTrials Service()=>new(s.Local,s.Live,()=>s.Now);
        var trials=Service();
        CharacterTrialPreview Plan(string text)
        {
            var page=trials.Page(key,s.East);
            int posts=s.Wire.Count;
            var basic=page.Available.Single(m=>m.Text==s.Basic);
            var v=trials.Edit(new(key,page.Version,text));
            var result=trials.Preview(new(new(key,v,text),s.East,[basic.Key],true,true));
            s.Assert(s.Wire.Count==posts && page.Available.Select(m=>new Fact(m.Section,m.Text)).SequenceEqual(s.Available()),
                "试聊只列该服务公开片段");
            return result;
        }
        async Task<TrialSend> Trial(int index,bool previous=false)
        {
            var text=s.Q[index];
            var view=Plan(text);
            const string reply="试聊回复 T11";
            ChatLine[] lines=[new("system","你在临时试聊中只扮演这位人物。只说自己的话，不代写对方，不编造隐情。\n对外自述："+s.Basic),
                ..(previous?new ChatLine[]{new("user",s.Q[0]),new("assistant",reply)}:[]),new("user",text)];
            var q=view.Quote;
            var units=64+lines.Sum(l=>16+Bytes(l.Content));
            s.Assert(JsonElement.DeepEquals(view.Payload,Payload("primary",true,lines)) &&
                q.Request.Input==units && q.Estimate==Price(units),"试聊历史、当前输入、规则与估算");
            var posts=s.Wire.Count;
            var cost=trials.Approve(key,new(view.Id,q.Estimate,q.BudgetRevision));
            var cmd=new TrialSend(key,view.Id,cost);
            s.Wire.Response=_=>Task.FromResult(new HttpResponseMessage{Content=new StringContent(Wire.Sse.Replace("三钱。",reply))});
            trials.Send(cmd);trials.Send(cmd);
            using var lookup=new Store(s.P.Database);
            var task=lookup.ModelCalls.Single(c=>c.OperationId==view.Id);
            await s.Live.Completion(task.Id).WaitAsync(TimeSpan.FromSeconds(15));
            using var db=new Store(s.P.Database);
            var fee=db.Charges(true).Find(task.ChargeId)!;
            var post=JsonSerializer.Deserialize<JsonElement>(s.Wire.Body!);
            s.Assert(s.Wire.Count==posts+1 && s.Wire.Address==view.Address && view.Address=="https://east.invalid/v1/chat/completions" &&
                JsonElement.DeepEquals(post,view.Payload) && fee is {State:"settled",Amount:0.000108m} &&
                fee.Details.Origin is {} origin && origin.Owner.Purpose==CallPurpose.CharacterTrial &&
                origin.Owner.ObjectId==s.Card && origin.Owner.ObjectRevision==s.Edition && origin.AttemptId==task.AttemptId &&
                origin.ResultId==task.ResultId && trials.Page(key).Parts.Last() is {Reply:reply,State:"complete"} &&
                !db.ChatMessages.Any(m=>m.ResultId==task.ResultId) && db.ChatMessages.Count()==s.Last,
                "人物试聊投递、重放、结算、正式库隔离");
            s.Write(new {kind="人物试聊",text,units,view,lines,post,fee.State,fee.Amount,fee.Tokens,count=1,
                ids=new {key,task.Id,task.ResultId,task.AttemptId,feeId=fee.Id}});
            return cmd;
        }
        var initial=await Trial(0);
        using(var agent=new ModelGateway(s.Live))
        {
            const string rule="隔离试运行。仅使用提供的资料，不改变正式经历。\n职责：扮演沈清霜\n以角色口吻回应林远，只写自己的话。"+
                "\n世界：九州仙途 · 听雨阁\n人物：沈清霜与林远相约观日，卯时在山门会合。\n输出简体中文文本。";
            var posts=s.Wire.Count;
            var view=agent.Preview(new(Guid.Empty,"actor",s.East,s.Q[3],"","ok",true,Guid.Empty));
            var units=48+Bytes(rule)+Bytes(s.Q[3]);
            ChatLine[] expected=[new("system",rule),new("user",s.Q[3])];
            s.Assert(view.Messages.SequenceEqual(expected) && view.Omitted==0 && view.Quote.Request.Input==units &&
                view.Quote.Estimate==Price(units) && posts==s.Wire.Count,"设置页仅有独立模板和原示例");
            s.Wire.Response=_=>Task.FromResult(new HttpResponseMessage{Content=new StringContent(Wire.Sse.Replace("三钱。","设置回复 G11"))});
            agent.Start(view.Quote.Request.Id,true);
            await agent.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var post=JsonSerializer.Deserialize<JsonElement>(s.Wire.Body!);
            using var db=new Store(s.P.Database);
            var fee=db.Charges(true).Find(view.Quote.Request.Id)!;
            s.Assert(s.Wire.Count==posts+1 && s.Wire.Address==view.Address+"/chat/completions" &&
                JsonElement.DeepEquals(post,Payload("primary",true,expected)) && agent.Read().Turn?.Reply=="设置回复 G11" &&
                !db.ChatMessages.Any() && fee.Details.Origin?.Owner.Purpose==CallPurpose.Trial && fee.Amount==0.000108m,
                "设置页试聊和人物试聊互不读取，独立用途");
            s.Write(new {kind="设置试聊",text=s.Q[3],view,expected,post,units,fee.State,fee.Amount,fee.Tokens,count=1});
        }
        s.Deny(()=>s.Chat.Preview(new(s.Pick,s.Q[1],0)),"试聊不授正式权限");
        var demo=ChatChecks.Say(s.Chat,s.Room,"模拟专用 SIM10");
        await ChatChecks.Wait(s.Local,s.Chat.Send(demo).TurnId!.Value);
        s.Last=2;
        s.Chat.Edit(new(Key(),s.Room,1,"未发草稿 DEMO10",2));
        s.Allow();
        var formal=s.Prepare(s.Q[1],[],"模拟和试聊均不带入");
        s.Deny(()=>s.Chat.Send(formal.Command with {Cost=initial.Cost}),"试聊费用不能批准正式私聊");
        s.Deny(()=>s.Chat.Send(formal.Command with {Preview=initial.Preview}),"试聊预览不能批准正式私聊");
        await s.Deliver(formal,"原回复 V1");
        await Trial(2,true);
        var abandoned=await s.Say("",[],"放弃候选",response:"未采纳 C10",rewrite:4);
        s.Prepare(s.Q[4],[3,4],"候选待选仍只用旧版");
        void Decide(Guid turnId,bool adopt)
        {
            var target=s.TargetAt(4);
            using var db=new Store(s.P.Database);
            var before=new {posts=s.Wire.Count,calls=db.ModelCalls.Count(),charges=db.Charges(true).Count()};
            if(adopt)s.Revise(4,turnId);
            else s.Assert(s.Chat.Stop(new(s.Room,turnId)) && !s.Chat.Stop(new(s.Room,turnId)),"放弃候选只生效一次");
            var after=new {posts=s.Wire.Count,calls=db.ModelCalls.Count(),charges=db.Charges(true).Count()};
            var row=db.ChatTurns.Find(turnId)!;
            var regen=db.ChatRegenerations.Find(turnId)!;
            var call=db.ModelCalls.Find(row.TaskId!)!;
            var current=s.TargetAt(4);
            s.Assert(before.Equals(after) && target.MessageId==regen.MessageId && target.Version==regen.Version &&
                current.MessageId==target.MessageId && current.Version==(adopt?2:1) &&
                row.State==(adopt?"applied":"stopped") && call.ResultState==(adopt?"applied":"stale") &&
                db.ChatChanges.Count(c=>c.TurnId==turnId)==(adopt?1:0),"候选处置、版本及投递零增量");
            s.Write(new {kind="作者处置",action=adopt?"采纳":"放弃",row.State,call.ResultState,before,after,
                from=target.Version,to=current.Version,ids=new {turnId,taskId=call.Id,call.ResultId,target.MessageId}});
        }
        Decide(abandoned,false);
        await s.Say(s.Q[4],[3,4],"放弃后",response:"受旧答影响 D10");
        var adopted=await s.Say("",[],"采纳候选",response:"已采纳 V2",rewrite:4);
        Decide(adopted,true);
        s.Past[4]=new(4,"assistant","已采纳 V2",2);
        using(var db=new Store(s.P.Database))
        {
            s.Assert(db.ChatVersions.Count()==7 && db.ChatChanges.Single().TurnId==adopted &&
                db.ChatRegenerations.Count()==2 && db.ChatTurns.Find(abandoned)!.State=="stopped" &&
                db.ChatTurns.Find(adopted)!.State=="applied" && db.Charges(false).Count()==1 &&
                s.Chat.Page(s.Room).Input.Text=="未发草稿 DEMO10","唯一正式新版和草稿分离");
        }
        await s.Restart("候选采纳及正常退出试聊清理",s.Q[5],[3,4,5],key);
        trials=Service();
        s.Deny(()=>trials.Send(initial),"退出后旧试聊无权重发");
        await s.Say(s.Q[5],[3,4,5],"新版入选，下游旧答排除");
        await Trial(0);
        s.Now=Start.AddHours(24).AddMinutes(-1);
        await s.Restart("未执行退出清理",s.Q[5],[3,4,5,7,8],key,1,Start.AddHours(24),false);
        trials=Service();
        var expiry=Plan("到期前一分钟");
        s.Assert(expiry.Expires==Start.AddHours(24),"异常恢复未续期");
        s.Now=Start.AddHours(24);
        s.Deny(()=>trials.Approve(key,new(expiry.Id,expiry.Quote.Estimate,expiry.Quote.BudgetRevision)),"跨绝对期限拒绝批准");
        await s.Restart("满24小时",s.Q[5],[3,4,5,7,8],key,clean:false);
        s.Assert(!Directory.EnumerateFiles(Path.Combine(s.P.Root,"Temp"),"character-*.json*").Any(),"到期索引已清理");
    }
}
