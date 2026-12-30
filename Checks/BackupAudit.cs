using System.Security.Cryptography;
using System.Text.Json;
using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using static ChatContextChecks;

static class BackupAudit
{
    static string Hash(string file)
    {
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // 独立按磁盘内容对照清单，避免生成与校验遗漏同一种文件。
    static Profile Snapshot(Profile p,string name,Action<bool,string> check)
    {
        var copy=new Profile(Backup.Create(p));
        Backup.Verify(copy.Root);
        using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(copy.Root,"manifest.json")));
        var files=manifest.RootElement.GetProperty("Files").EnumerateArray()
            .ToDictionary(e=>e.GetProperty("Path").GetString()!);
        var expected=Directory.EnumerateFiles(Path.Combine(p.Root,"Resources"),"*",SearchOption.AllDirectories)
            .Prepend(p.Database).Select(f=>Path.GetRelativePath(p.Root,f)).ToHashSet();
        var complete=files.All(pair=>{
            var file=Path.Combine(copy.Root,pair.Key);
            return pair.Value.GetProperty("Hash").GetString()==Hash(file) &&
                pair.Value.GetProperty("Length").GetInt64()==new FileInfo(file).Length &&
                (file==copy.Database || Hash(file)==Hash(Path.Combine(p.Root,pair.Key)));
        });
        using var db=new Store(copy.Database);
        check(Path.GetDirectoryName(copy.Root)==Path.Combine(p.Root,"Backups") &&
            !copy.Root.EndsWith(".partial") && complete && expected.SetEquals(files.Keys) &&
            manifest.RootElement.GetProperty("Migrations").EnumerateArray().Select(x=>x.GetString())
                .SequenceEqual(db.Database.GetMigrations()) &&
            Directory.EnumerateDirectories(copy.Root).Select(Path.GetFileName).ToHashSet().SetEquals(["Database","Resources"]),
            "A28 "+name+" exact backup paths, lengths, hashes and migrations");
        return copy;
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"backup examples"));
        Store.Initialize(p);
        foreach(var dir in new[]{"Credentials","Receipts","Thumbnails","Recovery","Logs","Temp"})
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(p.Root,dir)).FullName,"sentinel"),"synthetic");
        var empty=Snapshot(p,"empty",check);
        using(var db=new Store(empty.Database))
            check(!db.Worlds.Any() && !db.ExampleBatches.Any() && !db.ModelCalls.Any(),"A28 no automatic material in empty backup");
        var examples=new Examples(p);
        ExamplePreview Apply(string action)
        {
            var now=examples.Preview();
            return examples.Execute(new(Key(),action,now.BatchId,now.Revision));
        }
        var first=Apply("import");
        var before=Snapshot(p,"pristine",check);
        var digest=Hash(before.Database);
        Apply("remove");
        var second=Apply("import");
        Backup.Verify(before.Root);
        using(var db=new Store(before.Database))
            check(first.BatchId!=second.BatchId && Hash(before.Database)==digest &&
                db.ExampleBatches.Single(b=>!b.Removed).Id==first.BatchId && !db.Worlds.Single().Archived &&
                db.ExampleReceipts.Single().Action=="import" && new Examples(before).Preview().CanRemove,
                "A25 removal and reimport leave the earlier backup and original batch independently usable");

        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var groups=new GroupChat(p,demo);
        var group=second.GroupId!.Value;
        var page=groups.Page(group);
        var post=groups.Send(new(Key(),group,Key(),page.Input.Revision,"请点灯",page.Room.Detail!.Stamp));
        groups.Edit(new(Key(),group,groups.Page(group).Input.Revision,"留稿",2,"group"));
        var used=Snapshot(p,"used",check);
        var view=new Examples(used).Preview();
        using(var db=new Store(used.Database))
            check(view.BatchId==second.BatchId && view.CanVisit && !view.CanRemove &&
                db.ExampleBatches.Single(b=>b.Removed).Id==first.BatchId &&
                db.ExampleReceipts.Count()==3 && db.GroupInputs.Find(group)?.Text=="留稿" &&
                db.GroupVersions.Find(post,1)?.Text=="请点灯" && !db.ModelCalls.Any(),
                "A25 two batches, author message, unsent draft and removal protection survive backup");
        await Faults(p,check);
        await Ledgers(parent,check);
    }

    static async Task Faults(Profile p,Action<bool,string> check)
    {
        using var pixels=new SKBitmap(16,16);
        pixels.Erase(SKColors.DarkViolet);
        using var data=pixels.Encode(SKEncodedImageFormat.Png,100);
        using var stream=new MemoryStream(data.ToArray());
        var image=await new Images(p).Import(stream);
        var file=Path.Combine(p.Root,Images.Relative(image.Hash));
        var backups=Path.Combine(p.Root,"Backups");
        var existing=Directory.GetDirectories(backups).ToHashSet();
        void Reject(string point,Action run,Func<Exception,bool> expected)
        {
            try {run();throw new InvalidOperationException("unexpected backup "+point);}
            catch(Exception e) when(expected(e))
            {
                check(existing.SetEquals(Directory.GetDirectories(backups)) && Hash(file)==image.Hash &&
                    !Directory.EnumerateFiles(Path.Combine(p.Root,"Temp"),"*.stage").Any(),
                    "A28 "+point+" leaves original and previous backups, no partial output");
            }
        }
        Reject("space",()=>Backup.Create(p,availableBytes:0),e=>e is BackupSpaceException);
        Reject("occupied",()=>{
            using var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None);
            Backup.Create(p);
        },e=>e is IOException);
        Reject("copy",()=>Backup.Create(p,step=>{if(step=="copy")throw new OperationCanceledException();}),
            e=>e is OperationCanceledException);
        Reject("verify",()=>Backup.Create(p,step=>{
            if(step=="verify")
            {
                var stage=Directory.GetDirectories(backups,"*.partial").Single();
                File.AppendAllText(Path.Combine(stage,Images.Relative(image.Hash)),"corrupt");
            }
        }),e=>e is InvalidDataException);
        var healthy=Snapshot(p,"retry",check);
        check((await new Images(healthy).Read(image.Id,false)).Bytes.SequenceEqual(data.ToArray()),
            "A10 backup retry contains independently readable original");
    }

    static async Task Ledgers(Profile parent,Action<bool,string> check)
    {
        using var s=new GroupOnlineChecks.Scene(parent,"backup",check);
        s.Say(s.A,"等我来");
        var unused=GroupOnlineChecks.Command(s.Ask(s.A));
        var old=Snapshot(s.Profile,"before spending",check);
        await s.Execute(s.Ask(s.A),"A27 backup reliable usage");
        s.Say(s.A,"再等一刻");
        s.Wire.Missing=true;
        await s.Execute(s.Ask(s.A),"A27 backup missing usage",pending:true);
        await ChatChecks.Wait(s.Demo,s.Chat.Send(ChatChecks.Say(s.Chat,s.Private,"私下问候")).TurnId!.Value);
        var full=Snapshot(s.Profile,"after spending",check);
        using(var db=new Store(full.Database))
            check(db.ModelCalls.Count(c=>c.Receipt!=null)==3 && db.Charges(false).Single().State=="settled" &&
                db.Charges(true).Count()==2 && !Directory.Exists(Path.Combine(full.Root,"Receipts")),
                "A27 task receipts in database, both ledgers and no separate receipt files");

        // 只在副本合并新版流水，不能把旧库当作额度重置入口。
        var restored=new Profile(Path.Combine(parent.Root,"backup-merge"));
        Directory.CreateDirectory(Path.GetDirectoryName(restored.Database)!);
        File.Copy(old.Database,restored.Database);
        var online=s.Live.Ledger.Capture();
        var demo=s.Demo.Ledger.Capture();
        for(int reopen=1;reopen<=2;reopen++)
        {
            Store.Initialize(restored);
            using var wire=new GroupOnlineChecks.Transport();
            using var remote=new ModelCallExecutor(restored,new OnlineCompletions(restored,(_,_)=>"fixture-key",wire),()=>s.Now);
            using var local=new ModelCallExecutor(restored,new MockCompletions());
            using var chat=new GroupChat(restored,local,online:remote);
            remote.Ledger.Merge(online);
            local.Ledger.Merge(demo);
            remote.Ledger.Recover();
            local.Ledger.Recover();
            chat.Recover();
            s.Refuse(()=>chat.Respond(unused),"A27 no reuse of pre-backup approval on reopen "+reopen);
            var journal=remote.Ledger.Capture();
            using var db=new Store(restored.Database);
            check(journal.Incomplete && local.Ledger.Capture().Incomplete &&
                journal.Entries.OrderBy(c=>c.Id).SequenceEqual(online.Entries.OrderBy(c=>c.Id)) &&
                local.Ledger.Capture().Entries.SequenceEqual(demo.Entries) &&
                journal.Entries.Single(c=>c.State=="pending") is {Amount:null,Tokens:null} &&
                remote.Ledger.Current()==s.Live.Ledger.Current() &&
                !db.ModelCalls.Any() && db.GroupPosts.Count()==1 && wire.Count==0 && s.Wire.Count==2,
                "A27 unpaired charges marked for review, amount and hold unchanged, no duplicate send "+reopen);
        }
        Backup.Verify(old.Root);
    }
}
