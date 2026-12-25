using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using static ChatContextChecks;
using static OnlineChatChecks;

static class OnlineEstimateChecks
{
    // 每百万输入 2 元、输出 6 元。故意不使用旧的零输入价模型。
    internal static Target Priced(Profile p,string name="priced")
    {
        var model=new ModelSpec("primary",8192,512,1,true,true,false,"priced","CNY",2,6,null,"");
        var provider=new ProviderRow(Key(),Key(),JsonSerializer.Serialize(new ProviderSpec(name,
            $"https://{name}.invalid/v1",[model,model with { ModelId="second",Context=2048 }])),Key());
        Writes.Run(p,db=>db.Providers.Add(provider).Entity.Id);
        return new(provider.Id,model.ModelId);
    }

    static decimal Amount(int input)=>(2m*input+6m*512)/1000000;
    static int SystemBytes(ChatPreview view)=>System.Text.Encoding.UTF8.GetBytes(
        view.Payload.GetProperty("messages")[0].GetProperty("content").GetString()!).Length;

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"estimate"));
        Store.Initialize(p);
        var wire=new Wire();
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(demo,online:live);
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room,Priced(p));
        var agents=new Agents(p);
        var actor=agents.Read().Items.Single(a=>a.Id=="actor");
        void Limit(int capacity,int output=512)=>agents.Edit(new(agents.Read().Revision,"save",
            actor with {Context=capacity,Output=output}));
        var budget=live.Ledger.Configure(new(Guid.Empty,"CNY",null,1,2,1,0));
        Allow(chat,choice);
        var bytes=64+SystemBytes(Draft(chat,choice,"a").View);
        foreach(var (text,count,title) in new[]{
            ("hello",5,"ASCII"),("你好",6,"Chinese"),(new string('汉',2000),6000,"long Chinese"),
            ("𠮷",4,"rare Han"),("🌙🦊😀",12,"emoji"),("a你🦊b",9,"mixed")})
        {
            var v=Draft(chat,choice,text).View;
            check(v.Quote.Request.Input==bytes+count && v.Quote.Request.Output==512 &&
                v.Quote.Estimate==Amount(bytes+count) && v.Payload.GetProperty("messages")[1].GetProperty("content").GetString()==text,
                "UTF8 input and nonzero price "+title);
        }
        check(Agents.Tokens("a你🦊b")==5,"simulation estimator remains separate");
        var lines=new ChatHistoryLine[]{new(3,false,"🌙"),new(2,true,"问"),new(1,true,"ok")};
        check(PrivateChat.Fit(lines,57).Select(x=>x.Sequence).SequenceEqual([1L,2L,3L]) &&
            PrivateChat.Fit(lines,56).Length==0,"three consecutive lines cost 3*16+4+3+2 exactly, no partial group");

        var smaller=choice with {Once=new(choice.Once!.Provider,"second")};
        var max=new string('x',2048-512-bytes);
        check(Draft(chat,smaller,max).View.Quote.Request.Input==1536,"smaller model exact input boundary");
        Reject(()=>Draft(chat,smaller,max+"x"),check,"smaller model overflow by one");
        Limit(bytes+5+512);
        check(Draft(chat,choice,"hello").View.Quote.Request.Input==bytes+5,"smaller agent exact boundary");
        Reject(()=>Draft(chat,choice,"hello!"),check,"smaller agent overflow by one");
        Limit(bytes+5+511);
        Reject(()=>Draft(chat,choice,"hello"),check,"output reservation prevents silent truncation");
        Limit(bytes+5+511,511);
        check(Draft(chat,choice,"hello").View.Quote.Request.Output==511,"smaller explicit output permits exact fit");
        Limit(8192);
        var people=new People(p);
        var roster=people.Read();
        var card=roster.Cards.Single(c=>c.WorldId!=null);
        var subject=roster.Instances.Single(i=>i.CardRevisionId!=null);
        var target=choice.Once!;
        var rev=roster.Receivers.Single(r=>r.Id==target.Provider).Revision;
        people.Apply(new(Key(),roster.Revision,"edit",card.Id,Name:"药商",Archive:new("core",[
            new(null,"basic","卖药","public",target.Provider,rev)],true,true)));
        people.Apply(new(Key(),people.Read().Revision,"apply",card.Id,
            OtherId:people.Read().Revisions.First(r=>r.CardId==card.Id).Id,Selected:[subject.Id]));
        Allow(chat,choice);
        bytes+=22; // 换行 + 对外自述 + 全角冒号 + 卖药
        var material=Draft(chat,choice,"a").View;
        check(material.Materials.Contains("对外自述：卖药") && material.Quote.Estimate==Amount(bytes+1),
            "confirmed material adds 22 bytes of input price");
        Limit(bytes+512);
        Reject(()=>Draft(chat,choice,"a"),check,"explicit material cannot fit, no hidden fallback");
        Limit(8192);
        var equal=Amount(bytes+2);
        budget=live.Ledger.Configure(budget with {Reminder=equal});
        check(!Draft(chat,choice,"a").View.Quote.NeedsConfirmation,"below positive input reminder");
        var exact=Draft(chat,choice,"ab");
        check(exact.View.Quote.Estimate==equal && !exact.View.Quote.NeedsConfirmation,"equal positive input reminder");
        var extra=Draft(chat,choice,"abc");
        check(extra.View.Quote.Estimate==equal+0.000002m && extra.View.Quote.NeedsConfirmation &&
            chat.Send(extra.Send).TurnId==null,"one input byte alone requires cost approval");
        chat.Withdraw(extra.Send);
        Reject(()=>chat.Send(extra.Send),check,"cancelled quote cannot send");
        foreach(var day in new[]{true,false})
        {
            budget=live.Ledger.Configure(budget with {Reminder=1,Daily=day?equal:1,Monthly=day?2:equal});
            using(var db=new Store(p.Database))live.Ledger.CheckOnline(db,Draft(chat,choice,"ab").View.Quote);
            var over=Draft(chat,choice,"abc");
            Reject(()=>chat.Send(over.Send),check,"one input byte alone exceeds "+(day?"daily":"monthly")+" limit");
        }
        using(var db=new Store(p.Database))
            check(!db.ChatTurns.Any() && !db.ModelCalls.Any() && !db.Charges(true).Any() && wire.Count==0,
                "cancel and hard limits leave no input, task, transport or reservation");
        live.Ledger.Configure(budget with {Daily=1,Monthly=2});
        var first=Draft(chat,choice,"ab");
        await ChatChecks.Wait(live,chat.Send(first.Send).TurnId!.Value);
        using(var db=new Store(p.Database))
        {
            var charge=db.Charges(true).Single();
            check(charge.Details.Quote==first.View.Quote && charge.Details.Quote.Estimate==equal &&
                charge.Amount==0.000108m && charge.Tokens==new Meter(36,6,10) && charge.State=="settled",
                "reservation uses preview and settlement uses actual 36*2+6*6");
        }
        // ab + 三钱。 + 两个消息头
        var full=bytes+2+2+9+32;
        Limit(full+512);
        var kept=Draft(chat,choice,"ab").View;
        check(kept.Sequences.SequenceEqual([1L,2L]) && kept.Quote.Request.Input==full &&
            kept.Quote.Estimate==equal+0.000086m,"full history fits and increases reservation by 43 input units");
        Limit(full+511);
        var cut=Draft(chat,choice,"ab");
        check(cut.View.Sequences.Length==0 && cut.View.Omitted==2 && cut.View.Quote.Estimate==equal,
            "one unit below history capacity drops whole group and lowers quote");
        wire.Response=_=>Task.FromResult(new HttpResponseMessage{Content=new StringContent(
            "data: {\"choices\":[{\"delta\":{\"content\":\"好\"},\"finish_reason\":\"stop\"}]}\ndata: [DONE]\n")});
        await ChatChecks.Wait(live,chat.Send(cut.Send).TurnId!.Value);
        using(var db=new Store(p.Database))
        {
            var held=db.Charges(true).Single(c=>c.State=="pending");
            check(held.Details.Quote==cut.View.Quote && held.Amount==null && held.Tokens==null && wire.Count==2,
                "reduced reservation retained with unknown usage and amount");
        }
    }
}
