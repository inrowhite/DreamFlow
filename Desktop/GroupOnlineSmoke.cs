using DreamFlow.Core;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace DreamFlow;

static partial class GroupSmoke
{
    const string Endpoint="https://group.invalid/v1";
    const string Knight="我在白塔城的南门。";
    const string Replacement="（握紧玉佩）我守的是白塔城南门，不能擅离岗位。";
    const string Doctor="我在海州市南门，看来是两座城。";
    const string NextDraft="两城的明天";
    static int requests;

    internal static int OnlineLaunch()
    {
        var folder=Directory.CreateTempSubdirectory(Prefix);
        Console.WriteLine("Synthetic group fixture "+folder.Name);
        var result=Pair(folder,false,online:true);
        if(result!=0)return result;
        var p=new Profile(folder.FullName);
        using var db=new Store(p.Database);
        if(db.GroupRooms.Count()!=2 || db.GroupPosts.Count()!=9 || db.GroupVersions.Count()!=9 ||
            db.GroupDeliveries.Count()!=5 || db.ModelCalls.Count()!=5 || db.GroupRounds.Count()!=5 ||
            db.Charges(false).Count(c=>c.State=="settled")!=1 || db.Charges(true).Count(c=>c.State=="settled")!=3 ||
            db.Charges(true).Count(c=>c.State=="pending" && c.Amount==null && c.Usage==null)!=1 ||
            db.ChatThreads.Count()!=1 || db.ChatMessages.Any() || db.ChatInputs.Count(i=>i.Text=="私人草稿")!=1 ||
            db.GroupInputs.Count(i=>i.Text==NextDraft && i.Anchor>0)!=1 ||
            Directory.GetFiles(Path.Combine(p.Root,"Temp"),"group-http-*.json").Length!=4)
            throw new InvalidOperationException("Group smoke final accounting");
        Backup.Verify(Backup.Create(p));
        Console.WriteLine("PASS offline desktop 4 synthetic HTTP requests, 3 settled, 1 pending, 1 separate simulation, 5 deliveries, 1 adoption, backup verified");
        return 0;
    }

    // 仅供 verify=true 的内存处理器。拒绝其他入口，只记录最终请求负载和接收地址。
    internal static async Task<HttpResponseMessage> OnlineResponse(Profile fixture,HttpRequestMessage request,CancellationToken token)
    {
        if(!Environment.GetCommandLineArgs().Contains("--group-online-child") ||
            Path.GetFileName(fixture.Root)!=Environment.GetEnvironmentVariable(Variable) ||
            request.RequestUri?.AbsoluteUri!=Endpoint+"/chat/completions" || request.Method!=HttpMethod.Post ||
            request.Headers.Authorization is not {Scheme:"Bearer",Parameter:{Length:32}})
            throw new InvalidOperationException("unexpected synthetic request");
        var n=Interlocked.Increment(ref requests);
        var body=await request.Content!.ReadFromJsonAsync<JsonElement>(token);
        var messages=body.GetProperty("messages");
        var input=messages[messages.GetArrayLength()-1].GetProperty("content").GetString()!;
        using var info=JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
        var actors=info.RootElement.GetProperty("speakers").EnumerateArray().Select(v=>v.GetGuid()).ToArray();
        if(body.GetProperty("model").GetString()!="ensemble" || body.GetProperty("stream").GetBoolean() ||
            messages.EnumerateArray().Any(m=>new[]{"不可见资料","隐蔽动机","私人草稿",NextDraft,Knight,Doctor}.Any(
                m.GetProperty("content").GetString()!.Contains)))throw new InvalidOperationException("unexpected request context");
        var reply=new List<object>();
        void Line(Guid actor,string text)=>reply.Add(new {item=reply.Count+1,actor,text});
        if(n==1 && actors.Length==2 && input.Contains("下雨"))
        {
            Line(actors[0],"山门起雾了。");
            Line(actors[1],"旧轮不应出现。");
        }
        else if(n==2 && actors.Length==2 && input.Contains("等等"))Line(actors[0],"那就先等一等。");
        else if(n is 3 or 4 && input.Contains("南门") && actors.Length==(n==3?2:1))
        {
            Guid Id(string label)=>info.RootElement.GetProperty("roster").EnumerateArray()
                .Single(x=>x.GetProperty("label").GetString()==label).GetProperty("id").GetGuid();
            Line(Id("女骑士"),n==3?Knight:Replacement);
            if(n==3)Line(Id("医生"),Doctor);
        }
        else throw new InvalidOperationException("unexpected synthetic request order");
        await using(var file=File.Open(Path.Combine(fixture.Root,"Temp",$"group-http-{n}.json"),FileMode.CreateNew))
            await JsonSerializer.SerializeAsync(file,new {address=request.RequestUri.AbsoluteUri,body},cancellationToken:token);
        return new(){Content=JsonContent.Create(new {
            choices=new[]{new {message=new {content=JsonSerializer.Serialize(reply)},finish_reason="stop"}},
            usage=n==2?null:new {prompt_tokens=62,completion_tokens=12}})};
    }

    // 只预置两个空群、一个未发言的关联私聊和一个无效域名的合成配置。全部发言从窗口操作。
    static void SeedOnline(Profile profile)
    {
        using var groups=new GroupChat(profile);
        var worlds=new Worlds(profile);
        var people=new People(profile);
        Guid Card(Guid world,string label)
        {
            var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:label,Text:"不可见资料"));
            return people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,WorldId:world,Name:label,Text:"不可见资料"));
        }
        var main=worlds.Apply(new(Key(),"create",Name:"九州仙途")).WorldId;
        Card(main,"沈清霜");
        Card(main,"林远");
        var plan=groups.Plan(main,null);
        static GroupPick Pick(GroupCandidate c)=>new(c.Source,c.Name,"传音符","隐蔽动机",false);
        var a=groups.Open(new(Key(),Key(),main,null,plan.Stamp,"听雨阁","商量明天的行程","文字",null,
            Pick(plan.Me),plan.Candidates.Select(Pick).ToArray()));
        var knight=Card(worlds.Apply(new(Key(),"create",Name:"白塔城")).WorldId,"女骑士");
        var doctor=Card(worlds.Apply(new(Key(),"create",Name:"海州市")).WorldId,"医生");
        var cross=groups.Cross("new");
        static CrossPick Seat(Guid? id,Guid? env,string name,string medium)=>
            new(new(id,name,medium,"隐蔽动机",false),env,new(name,"仅能传递文字","隐蔽动机","不可见资料"));
        CrossPick Actor(Guid id,string medium)
        {
            var person=cross.People.Single(x=>x.Id==id);
            return Seat(id,person.Environment,person.Name,medium);
        }
        var draft=new CrossOpen(Key(),Key(),"new",null,null,cross.Stamp,"星桥","两座南门","文字通道偶然接通",
            "只交流文字",null,cross.Mode,Seat(cross.Me.Source,cross.Home,"我","文字"),
            [Actor(knight,"传音玉佩"),Actor(doctor,"手机")]);
        var b=groups.OpenCross(draft with {Proof=groups.PreviewCross(draft)});
        var room=groups.Page(b).Room.Detail!;
        groups.OpenPrivate(new(Key(),b,room.Members.Single(m=>m.Label=="女骑士").Id,room.Stamp,"骑士"));
        groups.Position(new(a,0,true));
        var vault=new WindowsCredentials(profile);
        var catalog=new ModelCatalog(profile,vault);
        var provider=catalog.Save(new(Guid.Empty,Guid.Empty,new("离线验收",Endpoint,[
            new("ensemble",16384,1024,1,false,true,true,"priced","CNY",1,6,null,"")])));
        var row=catalog.List().Single(p=>p.Id==provider);
        catalog.Bind(provider,row.Revision,vault.Protect(row.Spec.Address,Key().ToString("N")));
        new Billing(profile,online:true).Configure(new(Guid.Empty,"CNY",null,1,2,0,0));
        Console.WriteLine("PASS two empty synthetic groups, linked empty private chat, one isolated account, reminder 0");
    }
}
