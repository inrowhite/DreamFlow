using System.Security.Cryptography;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using static ChatContextChecks;

// 只运行已交付的 preview.3 核心，旧程序只生成合成库。恢复进程使用当前程序集。
static class Preview3Checks
{
    const string Original="22A3E41D7F72C05EC2C1938227B0BD2AD8F146D7F2684F2768558D6278BEEBFA";

    // 留样生成器会随第十五版 Core 运行。按原字段读入命令，避免绑定新版带 Rewrite 的构造器。
    internal static ChatSend Input(PrivateChat chat,Guid room,string text,ChatChoice? choice,out ChatPreview? view)
    {
        var page=chat.Page(room);
        long revision=choice==null?page.Input.Revision:page.OnlineInput.Revision;
        view=choice==null?null:chat.Preview(JsonSerializer.Deserialize<ChatQuery>(JsonSerializer.Serialize(
            new {Choice=choice,Text=text,Revision=revision,Stream=true}))!);
        return JsonSerializer.Deserialize<ChatSend>(JsonSerializer.Serialize(new {
            OperationId=Key(),ConversationId=room,MessageId=Key(),Revision=revision,Text=text,
            Mode=choice==null?null:"online",Preview=view?.Id}))!;
    }

    internal static async Task Archive(Profile p)
    {
        var wire=new Wire();
        using var local=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
        var chat=new PrivateChat(local,online:live);
        var room=ChatChecks.Create(p,chat);
        var choice=new ChatChoice(room,OnlineEstimateChecks.Priced(p));
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,1,2,0,0));
        Allow(chat,choice);
        await ChatChecks.Wait(local,chat.Send(Input(chat,room,"旧模拟",null,out _)).TurnId!.Value);
        chat.Edit(new(Key(),room,1,"旧模拟草稿",3));
        ChatSend Approved(string text)
        {
            var send=Input(chat,room,text,choice,out var view);
            return send with {Cost=chat.ApproveCost(new(view!.Id,view.Quote.Estimate,view.Quote.BudgetRevision))};
        }
        await ChatChecks.Wait(live,chat.Send(Approved("旧在线🌙")).TurnId!.Value);
        File.WriteAllText(Path.Combine(p.Root,"unused"),JsonSerializer.Serialize(Approved("旧批准")));
        Console.WriteLine("checkpoint");
        await new TaskCompletionSource().Task;
    }

    static string Saved(Store db)=>JsonSerializer.Serialize(new {
        inputs=db.ChatInputs.ToArray(),messages=db.ChatMessages.OrderBy(m=>m.Sequence).ToArray(),
        versions=db.ChatVersions.OrderBy(v=>v.MessageId).ToArray(),permits=db.ChatPermits.ToArray(),
        calls=db.ModelCalls.OrderBy(c=>c.Id).ToArray(),demo=db.Charges(false).ToArray(),online=db.Charges(true).ToArray()
    });

    // 只处理基线 Checks --crash 生成的四份合成样本，始终在新目录恢复。
    internal static async Task UpgradeFixtures(string samples,Action<bool,string> check)
    {
        var temp=Directory.CreateTempSubdirectory("DreamFlow-v15-");
        try
        {
            foreach(var name in new[]{"preview3-archive","online-chat-sent","online-chat-streaming","online-chat-finished"})
            {
                var p=new Profile(Path.Combine(temp.FullName,name));
                var original=Path.Combine(samples,name);
                foreach(var file in Directory.GetFiles(original,"*",SearchOption.AllDirectories))
                {
                    var dest=Path.Combine(p.Root,Path.GetRelativePath(original,file));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file,dest);
                }
                string saved;
                Guid room;
                using(var db=new Store(p.Database))
                {
                    check(db.Database.GetAppliedMigrations().Count()==15 && db.ChatPermits.Single().Proof.Contains("Estimate"),
                        "fix.1 baseline quote "+name);
                    saved=Saved(db);
                    room=db.ChatThreads.Single().Id;
                }
                Task Restart()=>CrashChecks.LaunchChild(p.Root,"recover");
                if(name=="preview3-archive")
                {
                    var unused=JsonSerializer.Deserialize<ChatSend>(File.ReadAllText(Path.Combine(p.Root,"unused")))!;
                    for(int i=0;i<2;i++)
                    {
                        await Restart();
                        using var demo=new ModelCallExecutor(p,new MockCompletions());
                        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",new Wire()));
                        var chat=new PrivateChat(demo,online:live);
                        using var db=new Store(p.Database);
                        check(db.Database.GetAppliedMigrations().Count()==22 && saved==Saved(db) &&
                            chat.Page(room) is {Items.Length:4,Input.Text:"旧模拟草稿",Usage.State:"settled"} &&
                            !File.Exists(Path.Combine(p.Root,"calls")),"archive unchanged after restart "+i);
                        Reject(()=>chat.Send(unused),check,"old unused approval rejected "+i);
                    }
                }
                else await ChatCrash.Verify(p,name[12..],Restart,check,true);
            }
        }
        finally {temp.Delete(true);}
    }

    internal static async Task Run(string original,Action<bool,string> check)
    {
        var binary=File.ReadAllBytes(original);
        if(Convert.ToHexString(SHA256.HashData(binary))!=Original)throw new InvalidDataException("请指定原 preview.3 包内的 Core.dll。");
        var temp=Directory.CreateTempSubdirectory("DreamFlow-compat-");
        try
        {
            var dir=temp.CreateSubdirectory("producer");
            var current=new DirectoryInfo(AppContext.BaseDirectory);
            foreach(var file in current.EnumerateFiles("*",SearchOption.AllDirectories))
            {
                var dest=Path.Combine(dir.FullName,Path.GetRelativePath(current.FullName,file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if(file.Name=="Core.dll")File.WriteAllBytes(dest,binary);
                else file.CopyTo(dest);
            }
            var producer=Path.Combine(dir.FullName,"Checks.dll");
            foreach(var stage in new[]{"archive","sent","streaming","append-failed","received","accounted","revoked","corrupt"})
            {
                var p=new Profile(Path.Combine(temp.FullName,stage));
                var mode=stage switch {"archive"=>"preview3-archive","revoked" or "corrupt"=>"online-chat-finished",
                    _=>"online-chat-"+stage};
                await CrashChecks.LaunchChild(p.Root,mode,producer);
                Task Restart()=>CrashChecks.LaunchChild(p.Root,"recover");
                using var demo=new ModelCallExecutor(p,new MockCompletions());
                var wire=new Wire();
                using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire));
                var chat=new PrivateChat(demo,online:live);
                using var before=new Store(p.Database);
                var permit=before.ChatPermits.Single();
                var room=permit.ConversationId;
                var originalQuote=before.Charges(true).Single().Snapshot;
                check(!permit.Proof.Contains("Estimate") && before.Charges(true).Single().Details.Quote.Request.Input<600,
                    "preview.3 original binary and quote "+stage);
                if(stage=="archive")
                {
                    var saved=Saved(before);
                    var unused=JsonSerializer.Deserialize<ChatSend>(File.ReadAllText(Path.Combine(p.Root,"unused")))!;
                    for(int n=1;n<=2;n++)
                    {
                        await Restart();
                        Reject(()=>chat.Send(unused),check,"unused preview.3 cost and send rejected "+n);
                        Reject(()=>chat.Send(unused with {Cost=null}),check,"unused preview.3 send rejected "+n);
                        using var db=new Store(p.Database);
                        var page=chat.Page(room);
                        check(Saved(db)==saved && page.Input.Text=="旧模拟草稿" && page.Items.Length==4 &&
                            page.Items[0].Text=="旧模拟" && page.Items[2].Text=="旧在线🌙" && page.Items.Last().Text=="三钱。" &&
                            page.Usage is {Amount:0.000108m,State:"settled"} && wire.Count==0 &&
                            !File.Exists(Path.Combine(p.Root,"calls")),"old archive, draft, price and usage unchanged "+n);
                    }
                    var next=OnlineChatChecks.Draft(chat,new(room,new(permit.Provider,"primary")),"新预览").View;
                    check(next.Quote.Request.Input>600 && next.Sequences.SequenceEqual([3L,4L]),
                        "new estimates apply to reauthorized use of eligible old online history only");
                }
                else if(stage is "revoked" or "corrupt")
                {
                    if(stage=="revoked")chat.Revoke(room);
                    else File.AppendAllText(CallJournal.FileName(p,before.ModelCalls.Single().Id),"broken");
                    for(int n=1;n<=2;n++)
                    {
                        await Restart();
                        using var db=new Store(p.Database);
                        check(db.ChatMessages.Count()==1 && db.ModelCalls.Single().ResultState!="applied" &&
                            db.Charges(true).Single().Snapshot==originalQuote && db.Charges(true).Single().Amount==0.00078125m &&
                            chat.Page(room).Progress is {Text:"",Notice.Length:>0} && !File.Exists(Path.Combine(p.Root,"calls")),
                            "old candidate protected "+stage+" "+n);
                    }
                }
                else
                {
                    await ChatCrash.Verify(p,stage,Restart,check,true);
                    using var db=new Store(p.Database);
                    var page=chat.Page(room);
                    check(db.Charges(true).Single().Snapshot==originalQuote &&
                        (stage is "streaming" or "append-failed"?page.Progress is {Text:"片段",State:"failed"}:
                            stage=="sent"?page.Progress is {Text:"",State:"failed",Charge:"pending"}:page.Items.Last().Text=="片段完成"),
                        "original quote and participant recovery "+stage);
                }
            }
        }
        finally { temp.Delete(true); }
    }
}
