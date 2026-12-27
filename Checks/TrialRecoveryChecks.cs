using DreamFlow.Core;
using static ChatContextChecks;

static class TrialRecoveryChecks
{
    static FileStream Hold(string path)=>File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);

    internal static async Task Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"trial-locks"));
        Store.Initialize(p);
        var temp=Path.Combine(p.Root,"Temp");
        var bad=Path.Combine(temp,"character-000.json");
        File.WriteAllText(bad,"{bad");
        using(Hold(bad))
        {
            bool TryCleanup(bool exit)
            {
                try {CharacterTrials.Cleanup(p,exit);return true;}
                catch(IOException e)
                {
                    Console.WriteLine($"FAIL cleanup exit={exit} {e.GetType().Name} 0x{e.HResult:X8}");
                    return false;
                }
            }
            var start=TryCleanup(false);
            var quit=TryCleanup(true);
            check(start && quit,"locked invalid index cannot block startup or full exit");
        }
        CharacterTrials.Cleanup(p,false);
        check(!File.Exists(bad),"unlocked bad index removed on restart");

        File.WriteAllText(bad,"broken");
        File.SetAttributes(bad,FileAttributes.ReadOnly);
        try
        {
            CharacterTrials.Cleanup(p,false);
            check(File.Exists(bad),"read-only invalid index does not prevent startup");
        }
        finally {File.SetAttributes(bad,FileAttributes.Normal);}
        CharacterTrials.Cleanup(p,false);
        check(!File.Exists(bad),"delete denied file retried after write access returns");

        var wire=new Wire();
        var now=DateTimeOffset.Now;
        using var demo=new ModelCallExecutor(p,new MockCompletions(),()=>now);
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-key",wire),()=>now);
        var service=new CharacterTrials(demo,live,()=>now);
        var people=new People(p);
        var target=Provider(p);
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,10,30,10,0));
        TrialKey Card(string name,bool online=false)
        {
            var id=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:name));
            return new(id,people.Read().Revisions.Single(r=>r.CardId==id).Id,online);
        }
        string Index(TrialKey key)=>Path.Combine(temp,$"character-{key.Card:N}-{key.Revision:N}-{(key.Online?1:0)}.json");
        var a=Card("甲",true);
        var b=Card("乙");
        var other=Card("丙");
        var chat=new PrivateChat(demo,online:live);
        var room=chat.Open(new(Key(),people.Read().Revision,other.Card,"旅人"));
        var draft=service.Edit(new(a,0,"合成问句"));
        var preview=service.Preview(new(new(a,draft,"合成问句"),target,[],false,true));
        service.Send(new(a,preview.Id));
        using var db=new Store(p.Database);
        var job=db.ModelCalls.Single();
        await live.Completion(job.Id).WaitAsync(TimeSpan.FromSeconds(10));
        var parts=CallJournal.FileName(p,job.Id);
        var first=service.Page(a);
        check(first.Parts is [{State:"complete",Reply:"三钱。"}],"real indexed candidate and body before lock");
        service.Edit(new(a,first.Version,"草稿甲"));
        service.Edit(new(b,0,"草稿乙"));
        var residue=Index(b)+".new";
        var end=Path.Combine(temp,"character-zzz.json");
        void Restart()
        {
            CharacterTrials.Cleanup(p,false,now);
            new Billing(p,()=>now).Recover();
            new Billing(p,()=>now,true).Recover();
            service=new(demo,live,()=>now);
        }
        void Candidate()
        {
            using var read=new Store(p.Database);
            check(File.Exists(parts) && read.ModelCalls.Single().ResultState=="candidate" &&
                read.Charges(true).Single().State=="settled" && wire.Count==1,"incomplete scan preserves candidate, body and single charge");
        }
        File.WriteAllText(residue,"incomplete");
        using(Hold(Index(a)))
        using(Hold(Index(b)))
        using(Hold(residue))
        {
            foreach(var path in new[]{bad,end})
            {
                File.WriteAllText(path,"bad");
                Restart();
                check(!File.Exists(path),"damaged sibling cleaned during partial scan "+Path.GetFileName(path));
            }
            File.WriteAllText(end,"{bad");
            File.WriteAllText(bad,"{bad");
            using(Hold(end))
            {
                Restart();
                check(!File.Exists(bad) && File.Exists(end),"blocked last entry does not suppress earlier cleanup");
            }
            Reject(()=>service.Page(b),check,"unreadable draft cannot appear empty");
            Reject(()=>service.Edit(new(b,0,"覆盖")),check,"cannot overwrite locked draft");
            Reject(()=>service.Page(a),check,"unavailable reply index cannot appear empty");
            service.Expire();
            Candidate();
            service.Edit(new(other,0,"草稿丙"));
            check(service.Page(other).Draft=="草稿丙" && chat.Page(room).Items.Length==0,
                "both ledgers recover, unrelated trial and formal chat usable");
        }
        service.Expire();
        check(!File.Exists(end) && !File.Exists(residue) && service.Page(a) is {Draft:"草稿甲",Parts:[{Reply:"三钱。"}]} &&
            service.Page(b).Draft=="草稿乙","unlock restores exact reply and drafts and removes partial index");
        using(Hold(parts))
        {
            Restart();
            Candidate();
            check(service.Page(a).Parts.Single().Reply=="","busy body never returned as complete");
        }
        check(service.Page(a).Parts.Single().Reply=="三钱。","released body readable again");
        var deadline=first.Expires;
        using(Hold(Index(b)))
        {
            now=deadline;
            using(Hold(parts))
            {
                service.Expire();
                Reject(()=>service.Page(b),check,"expired locked index unavailable");
                check(service.Page(a).Parts.Length==0 && !File.Exists(Index(a)) && File.Exists(parts),
                    "expire accessible index despite locked fragment and sibling");
            }
        }
        Restart();
        check(!File.Exists(Index(b)) && !File.Exists(parts) && service.Page(b).Draft=="",
            "physical expiry after unlock keeps absolute boundary");
        // 所有索引都已消失时，后台仍需重试上次无法删除的唯一分片。
        var v=service.Edit(new(a,0,"再问"));
        var last=service.Preview(new(new(a,v,"再问"),target,[],false,true));
        service.Send(new(a,last.Id));
        var next=db.ModelCalls.Single(c=>c.OperationId==last.Id);
        await live.Completion(next.Id).WaitAsync(TimeSpan.FromSeconds(10));
        var tail=CallJournal.FileName(p,next.Id);
        now=service.Page(a).Expires;
        using(Hold(tail))
        {
            service.Expire();
            check(!Directory.EnumerateFiles(temp,"character-*.json*").Any() && File.Exists(tail),
                "only locked parts remain after timer expires last index");
        }
        service.Expire();
        check(!File.Exists(tail),"timer retries orphan parts without any remaining index");
        service.Edit(new(b,0,"退出应清理"));
        using(Hold(Index(b)))
        {
            CharacterTrials.Cleanup(p,true,now);
            Restart();
            Reject(()=>service.Page(b),check,"closed locked index cannot be reused");
        }
        Restart();
        check(!File.Exists(Index(b)) && service.Page(b).Draft=="","normal exit intent survives lock and next startup");
        // 使用真正中断的两本账恢复路径，锁定同库另一份临时文件。
        var crash=new Profile(Path.Combine(parent.Root,"locked-pending"));
        await CrashChecks.LaunchChild(crash.Root,RevisionCrash.Stage);
        var blocked=Path.Combine(crash.Root,"Temp","character-incomplete.json.new");
        File.WriteAllText(blocked,"{");
        using(Hold(blocked))
        {
            for(int i=1;i<=2;i++)
            {
                await CrashChecks.LaunchChild(crash.Root,"recover");
                using var audit=new Store(crash.Database);
                check(audit.ModelCalls.Count()==3 && audit.Charges(true).Count(c=>c.State=="settled")==2 &&
                    audit.Charges(true).Single(c=>c.State=="pending").Tokens==null &&
                    !File.Exists(Path.Combine(crash.Root,"calls")),"locked residue, interrupted trial stays pending, no redispatch "+i);
            }
        }
        CharacterTrials.Cleanup(crash,false);
        check(!File.Exists(blocked),"released partial index removed after two recoveries");
        using var final=new Store(p.Database);
        check(final.ModelCalls.Count()==2 && wire.Count==2 && final.Charges(true).Count(c=>c.State=="settled")==2 &&
            !final.Charges(false).Any(),"no request or fee from recovery and cleanup");
    }
}
