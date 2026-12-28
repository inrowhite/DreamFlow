using System.Diagnostics;
using System.Text.Json;
using DreamFlow.Core;
using static ChatContextChecks;

static partial class ChatQuality
{
    record Snapshot(ChatChoice Pick,string Text,JsonElement Expected,Line[] Keep,int Omitted,ChatLineView[] Items,
        Charge[] Charges,DateTimeOffset Now,TrialKey? Trial,int Parts,DateTimeOffset? Deadline);
    sealed partial class Stage
    {
        internal void Rotate()
        {
            var catalog=new ModelCatalog(P,new SyntheticVault());
            var east=catalog.List().Single(x=>x.Id==East.Provider);
            catalog.Save(new(east.Id,east.Revision,east.Spec));
        }

        internal async Task Restart(string point,string input,int[] keep,TrialKey? trial=null,int parts=0,
            DateTimeOffset? deadline=null,bool clean=true)
        {
            var old=Chat.Page(Room,size:100);
            var selected=keep.Select(k=>Past[k]).ToArray();
            var expected=Payload(Pick.Once!.Model,true,[new("system",SystemText),
                ..selected.Select(l=>new ChatLine(l.Role,l.Text)),new("user",input)]);
            using(var db=new Store(P.Database))
            {
                var snap=new Snapshot(Pick,input,expected,selected,Past.Count-keep.Length,old.Items,
                    db.Charges(true).OrderBy(x=>x.Id).ToArray(),Now,trial,parts,deadline);
                File.WriteAllText(Path.Combine(P.Root,"b2.cold.json"),JsonSerializer.Serialize(snap,Json));
            }
            Local.Dispose();Live.Dispose();
            if(clean)CharacterTrials.Cleanup(P,true,Now);
            var info=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true};
            info.ArgumentList.Add(typeof(ChatQuality).Assembly.Location);
            info.ArgumentList.Add("--chat-quality-cold");
            info.Environment["DREAMFLOW_DATA"]=P.Root;
            using var child=Process.Start(info)!;
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert(child.ExitCode==0,"独立进程恢复 "+point);
            Write(new {kind="冷启动",point,input,expected,keep,parts,deadline,clean,exit=child.ExitCode});
            Local=new(P,new MockCompletions(),()=>Now);
            Live=new(P,new OnlineCompletions(P,(_,_)=>Credentials?"fixture-key":"",Wire),()=>Now);
            Chat=new(Local,online:Live);
        }
    }

    internal static void Cold()
    {
        var root=Environment.GetEnvironmentVariable("DREAMFLOW_DATA")??throw new ArgumentException();
        var dir=new DirectoryInfo(root);
        if(dir.Parent?.Parent?.FullName!=Path.TrimEndingDirectorySeparator(Path.GetTempPath()) ||
            !dir.Parent!.Name.StartsWith("DreamFlow-B2-",StringComparison.Ordinal))throw new ArgumentException("需要专项临时目录");
        var snap=JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(Path.Combine(root,"b2.cold.json")),Json)!;
        var p=new Profile(root);
        Store.Initialize(p);
        CharacterTrials.Cleanup(p,false,snap.Now);
        using var wire=new Wire();
        using var local=new ModelCallExecutor(p,new MockCompletions(),()=>snap.Now);
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),()=>snap.Now);
        local.Ledger.Recover();live.Ledger.Recover();
        var chat=new PrivateChat(local,online:live);
        chat.Recover();
        var page=chat.Page(snap.Pick.ConversationId,size:100);
        var view=chat.Preview(new(snap.Pick,snap.Text,page.OnlineInput.Revision));
        using var db=new Store(p.Database);
        if(!JsonElement.DeepEquals(view.Payload,snap.Expected) || view.Omitted!=snap.Omitted ||
            !snap.Keep.Select(l=>(long)l.Sequence).SequenceEqual(view.Sequences) ||
            !snap.Keep.Select(l=>l.Version).SequenceEqual(view.Versions) || !page.Items.SequenceEqual(snap.Items) ||
            !db.Charges(true).OrderBy(c=>c.Id).ToArray().SequenceEqual(snap.Charges) || wire.Count!=0)
            throw new Exception("冷启动的历史、账本或授权不符");
        if(snap.Trial is {} trial)
        {
            var trialPage=new CharacterTrials(local,live,()=>snap.Now).Page(trial,snap.Pick.Once);
            if(trialPage.Parts.Length!=snap.Parts || snap.Deadline!=null && trialPage.Expires!=snap.Deadline ||
                snap.Parts>0 && trialPage.Parts[0].Text!=Book.Scenes["B2-10"][0])throw new Exception("试聊恢复范围或期限错误");
        }
    }
}
