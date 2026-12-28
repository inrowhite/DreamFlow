using DreamFlow.Core;
using System.Text.Json;
using static ChatContextChecks;

static partial class ChatQuality
{
    // 仅给内存 Wire 使用。两档为 3C 预算夹具，不查询实时价格。
    static Target FixtureTarget(Profile profile,ModelSpec model)
    {
        var row=new ProviderRow(Key(),Key(),JsonSerializer.Serialize(new ProviderSpec(
            "east","https://east.invalid/v1",[model])),Key());
        Writes.Run(profile,db=>db.Providers.Add(row).Entity.Id);
        return new(row.Id,model.ModelId);
    }

    internal static async Task LongChat(Action<bool,string> check)
    {
        using var trace=Environment.GetEnvironmentVariable("DREAMFLOW_QUALITY_TRACE") is {Length:>0} file?
            new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true}:null;
        Console.WriteLine("3C 仅内存传输 Core SHA256="+Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(PrivateChat).Assembly.Location))));
        check(Book.Version=="九州仙途/B2.1" && Book.Partner=="陆遥" &&
            Book.Actors[0].Name=="沈清霜" && Book.Actors[1].Name=="林远","3C 人物及台本");
        var root=Directory.CreateTempSubdirectory("DreamFlow-B2-");
        foreach(var option in new[]{false,true})
        foreach(int size in option?new[]{15,60,240,96,207}:new[]{15,60,240,96,207,0,-1,-2})
        {
            int rate=size is 60 or 207?2:1;
            decimal limit=option?(rate==1?0.039m:0.078m):(rate==1?0.244m:0.487m);
            var tariff=new ModelSpec("primary",8192,512,0.7m,true,true,false,"priced","CNY",rate,rate*4,rate*0.02m,"");
            using var s=new Stage(root.FullName,check,trace,option?3:8,(option?"协商":"长聊")+size,option?1:0,null,tariff,limit);
            s.Allow();
            var question=s.Q[2]+"\n🌙";
            int min=512+s.Required(question);
            decimal quotes=0;
            int[] Keep(string text,int capacity)
            {
                int left=capacity-512-s.Required(text);
                int first=s.Last+1;
                while(first>1)
                {
                    left-=s.Units(first-2,first-1);
                    if(left<0)break;
                    first-=2;
                }
                return Span(first,s.Last);
            }
            var stop=0;
            for(int i=1;i<=(option?4:25);i++)
            {
                var text=option?s.Q[i-1]:i switch {1=>s.Q[0],12=>s.Q[1],>=23=>question,_=>$"沿路记 {i:00}\n🌙"+new string('竹',48)};
                if(i==23)
                {
                    var boundary=min+s.Units(Span(23,44));
                    if(boundary>8192){stop=i;break;}
                    foreach(int delta in new[]{-1,0,1})
                    {
                        s.Configure(boundary+delta);
                        s.Prepare(text,Span(delta<0?25:23,44),"边界 "+delta);
                    }
                    s.Configure(min-1);
                    var rev=s.Chat.Page(s.Room).OnlineInput.Revision;
                    s.Deny(()=>s.Chat.Preview(new(s.Pick,text,rev)),"最小容量少一");
                    s.Assert(s.Wire.Count==22,"边界仅预览");
                }
                if(i>=23)
                {
                    int cap=min+(i==23?0:s.Units(Span(i==24?23:45,s.Last)));
                    if(cap>8192){stop=i;break;}
                    s.Configure(cap);
                }
                var keep=Keep(text,s.Context);
                var turn=s.Prepare(text,keep,$"第{i:00}轮");
                var amount=turn.View.Quote.Estimate;
                quotes+=amount;
                s.Assert(amount<=rate*0.009728m && quotes<=limit && turn.Posts==i-1,"逐笔和累计预留上界");
                // 变长的第 24 答转述了更正。另两组分别在 23 和 24 前制造容量不足。
                string reply=size switch {
                    0 when i==24=>"是巳时。",
                    0=>"🌙"+new string('记',(i*37)%75+1),
                    -1=>new string('记',180),
                    -2=>new string('记',i==23?300:124),
                    _=>new string('记',size/3)};
                await s.Deliver(turn,reply);
                var sent=turn.View.Payload.GetProperty("messages").EnumerateArray().Skip(1).SkipLast(1).ToArray();
                bool Has(string role,string word)=>sent.Any(m=>m.GetProperty("role").GetString()==role &&
                    m.GetProperty("content").GetString()!.Contains(word,StringComparison.Ordinal));
                if(i>=23)s.Assert(Has("user","巳时")==(i==24) && !Has("user","桥头") &&
                    Has("assistant","巳时")==(size==0 && i==25),"用户更正、地点及回答转述分列");
                s.Write(new {kind="预算",option,size,rate,i,capacity=s.Context,keep,bytes=Bytes(reply),amount,quotes,
                    userTime=Has("user","巳时"),echoTime=Has("assistant","巳时"),place=Has("user","桥头")});
            }
            var n=option?4:size switch {-1=>22,-2=>23,_=>25};
            using(var db=new Store(s.P.Database))
            {
                var bills=db.Charges(true).ToArray();
                var sum=bills.Sum(x=>x.Amount);
                s.Assert(stop==(size<0?n+1:0) && s.Wire.Count==n && db.ModelCalls.Count()==n &&
                    bills.Length==n && bills.All(x=>x.State=="settled") && db.ChatMessages.Count()==2*n &&
                    sum==n*rate*0.00005020m && sum<=limit,"停止位置、内存投递、收件和模拟结算");
                s.Write(new {kind="总计",size,option,n,stop,rate,limit,quotes,sum});
                Console.WriteLine($"3C {(option?"协商":"长聊")} {size} ×{rate} 笔数 {n} 停于 {stop} 预估 {quotes} 合成结算 {sum}");
            }
            if(!option && size>=0)
            {
                var page=s.Chat.Page(s.Room);
                s.Assert(page.More && page.Items.Length==40 && page.Items[0].Sequence==11 &&
                    s.Chat.Page(s.Room,11).Items.Length==10,"跨页历史 50 条仍在");
                await s.Restart("裁剪后冷启",question,Keep(question,s.Context));
            }
        }
        root.Delete(true);
    }
}
