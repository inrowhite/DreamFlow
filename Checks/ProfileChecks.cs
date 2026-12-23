using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

static class ProfileChecks
{
    public static void Run(Profile parent,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(parent.Root,"archives"));
        Directory.CreateDirectory(Path.GetDirectoryName(p.Database)!);
        var legacy=Guid.NewGuid();
        var oldRevision=Guid.NewGuid();
        using(var db=new Store(p.Database))
        {
            db.GetService<IMigrator>().Migrate("20261223000009_Visuals");
            db.Database.ExecuteSqlInterpolated($"INSERT INTO CharacterCards VALUES ({legacy},NULL,NULL)");
            db.Database.ExecuteSqlInterpolated($"INSERT INTO CardRevisions VALUES ({oldRevision},{legacy},1,'旧稿',NULL)");
            db.Database.ExecuteSqlInterpolated($"INSERT INTO ProfileFragments VALUES ({Guid.NewGuid()},{oldRevision},'basic','旧简介','unclassified',1,NULL)");
        }
        try{Store.Initialize(p,s=>{if(s=="migration") throw new IOException();});throw new Exception();}
        catch(IOException)
        {
            using var old=new Store(p.Database);
            check(old.Database.GetAppliedMigrations().Count()==9 && old.Database.SqlQueryRaw<string>(
                "SELECT Text AS Value FROM ProfileFragments").Single()=="旧简介","profile migration failure retains ninth database");
        }
        Store.Initialize(p);
        var people=new People(p);
        var worlds=new Worlds(p);
        Roster Read()=>people.Read();
        PersonCommand Cmd(string action,Guid? id=null)=>new(Guid.NewGuid(),Read().Revision,action,id);
        CardText Latest(Guid card)=>Read().Revisions.First(r=>r.CardId==card);
        ProfileFragment[] Texts(Guid revision)=>Read().Fragments.Where(f=>f.RevisionId==revision).ToArray();
        void Reject(Action action,string label)
        {
            try{action();throw new Exception(label);}
            catch(CatalogError){check(true,label);}
        }
        check(Latest(legacy).Level=="normal" && Latest(legacy).Text=="旧简介" &&
            Texts(oldRevision).Single() is {LocalOnly:true,Visibility:"unclassified"},"legacy intro safe upgrade");
        var idea=people.Apply(Cmd("prototype") with {Text="外冷内热的女剑仙"});
        check(Latest(idea).Name=="未命名角色","idea without name");
        var start=Writes.Run(p,db=>Worlds.EnsureDefault(db,"life"));
        var world=start.WorldId;
        var branch=start.BranchId!.Value;
        var env=worlds.List().Single().Branches.Single().Environments.Single().Id;
        var provider=new ProviderRow(Guid.NewGuid(),Guid.NewGuid(),
            System.Text.Json.JsonSerializer.Serialize(new ProviderSpec("离线演练","https://example.com",[])),null);
        Writes.Run(p,db=>db.Providers.Add(provider).Entity.Id);
        var card=people.Apply(Cmd("version",idea) with {Name="沈清霜",WorldId=world});
        Guid Place(string name)=>people.Apply(Cmd("place",card) with {Name=name,BranchId=branch,EnvironmentId=env});
        var a=Place("沈清霜");
        var twin=Place("沈清霜");
        var lin=Place("林远");
        var bai=Place("白夜");
        var first=Latest(card);
        const string secret="宗门继承人，信物在雪山";
        FragmentInput[] inputs=[
            new(Texts(first.Id)[0].Id,"basic","剑修","public",provider.Id,provider.Revision),
            new(null,"basic",secret,"private"),
            new(null,"appearance","特殊血脉","author"),
            new(null,"personality","外冷内热","mixed"),
            new(null,"history",new string('雨',25000)),
            new(null,"belief","守约","public"),
            new(null,"speech",""),
            new(null,"life","晨练","unclassified")];
        var archive=new ProfileInput("core",inputs,true,true);
        var edit=Cmd("edit",card) with {Name="清霜",Archive=archive};
        Reject(()=>people.Apply(edit with {Archive=archive with {ConfirmKnowledge=false}}),"independent knowledge confirmation");
        Reject(()=>people.Apply(edit with {Archive=archive with {ConfirmService=false}}),"independent service confirmation");
        people.Apply(edit);
        check(people.Apply(edit)==card && Latest(card).Number==2,"idempotent profile edit");
        foreach(var level in new[]{"major","normal","extra"})
        {
            var before=Latest(card);
            var updated=Texts(before.Id).Select(f=>new FragmentInput(f.Id,f.Section,f.Text,f.Visibility,f.ProviderId,f.ProviderRevision)).ToArray();
            people.Apply(Cmd("edit",card) with {Name="清霜",Archive=new(level,updated)});
            var rows=Texts(Latest(card).Id);
            check(Latest(card).Level==level && rows.Select(f=>f.Text).SequenceEqual(inputs.Select(f=>f.Text)) &&
                rows.All(f=>f.SourceFragmentId!=null),"level retains seven sections "+level);
        }
        var latest=Latest(card);
        var apply=Cmd("apply",card) with {OtherId=latest.Id,Selected=[a]};
        Reject(()=>people.Apply(apply with {Selected=[a,Guid.NewGuid()]}),"batch rollback on absent instance");
        check(Read().Instances.Single(i=>i.Id==a).CardRevisionId==first.Id,"old profile pinned after failed batch");
        people.Apply(apply);
        check(Read().Instances.Single(i=>i.Id==twin).CardRevisionId==first.Id,"unselected sibling retains idea");
        var f=Texts(latest.Id).Single(x=>x.Text==secret);
        KnowledgeRequest Request(params Guid[] ids)=>new(Read().Revision,world,branch,a,ids);
        string[] See(KnowledgeRequest req)=>CharacterProfiles.Preview(p,req).Select(x=>x.Text).ToArray();
        check(See(Request(a)).SequenceEqual(["剑修",secret,"守约"]),"self excludes author mixed and unclassified");
        check(See(Request(twin)).SequenceEqual(["剑修","守约"]),"same name is not self");
        check(See(Request(a) with {ProviderId=provider.Id}).SequenceEqual(["剑修"]),"target authorization independent of knowledge");
        check(CharacterProfiles.Review(p,Request(bai)).Length==5,"author restricted reason audit");
        var stale=Request(a);
        var disclose=Cmd("disclose",a) with {BranchId=branch,FragmentId=f.Id,OtherId=lin,Text="宗门继承人",Mode="confirm"};
        Reject(()=>people.Apply(disclose with {Text="消息改写"}),"reject invented excerpt");
        people.Apply(disclose);
        Reject(()=>See(stale),"stale preview invalidated");
        check(See(Request(lin,a)).SequenceEqual(["剑修","宗门继承人","守约"]) &&
            See(Request(a,lin,bai)).SequenceEqual(["剑修","守约"]),"shared intersection and third-party isolation");
        var original=worlds.List().Single();
        var cloned=worlds.Apply(new(Guid.NewGuid(),"clone",world,original.Revision,"另一支",BranchId:branch,PeopleRevision:Read().Revision));
        Guid Copy(Guid id,Guid? b)=>Read().Instances.Single(i=>i.SourceInstanceId==id && i.BranchId==b).Id;
        var other=Copy(lin,cloned.BranchId);
        Reject(()=>See(Request(other)),"foreign branch viewer");
        Reject(()=>people.Apply(disclose with {Revision=Read().Revision,OperationId=Guid.NewGuid(),OtherId=other}),"foreign branch disclosure");
        var mapped=new KnowledgeRequest(Read().Revision,world,cloned.BranchId!.Value,Copy(a,cloned.BranchId),[other]);
        check(See(mapped).Contains("宗门继承人"),"branch maps subject and viewer");
        original=worlds.List().Single();
        var copied=worlds.Apply(new(Guid.NewGuid(),"copy",world,original.Revision,"另一界",IncludeBranches:true,PeopleRevision:Read().Revision));
        var dest=worlds.List().Single(w=>w.Id==copied.WorldId).Branches.Single(b=>b.SourceBranchId==branch);
        var remote=new KnowledgeRequest(Read().Revision,copied.WorldId,dest.Id,Copy(a,dest.Id),[Copy(lin,dest.Id)]);
        check(See(remote).Contains("宗门继承人") && See(remote with {ProviderId=provider.Id}).Length==0,
            "world maps fragment and strips service permission");
        Reject(()=>See(remote with {WorldId=world}),"cross world subject rejected");
        people.Apply(disclose with {Revision=Read().Revision,OperationId=Guid.NewGuid(),Text=""});
        check(!See(Request(lin)).Contains("宗门继承人") && See(mapped with {Revision=Read().Revision}).Contains("宗门继承人"),
            "revocation independent of copy");
        people.Apply(disclose with {Revision=Read().Revision,OperationId=Guid.NewGuid()});
        var changed=Texts(latest.Id).Select(x=>new FragmentInput(x.Id,x.Section,x.Id==f.Id?"全新秘密":x.Text,
            x.Visibility,x.ProviderId,x.ProviderRevision)).ToArray();
        people.Apply(Cmd("edit",card) with {Name="沈",Archive=new("core",changed,true)});
        check(See(Request(lin)).Contains("宗门继承人"),"editing leaves old grant pinned");
        people.Apply(Cmd("apply",card) with {OtherId=Latest(card).Id,Selected=[a]});
        check(See(Request(a)).Contains("全新秘密") && See(Request(lin)).SequenceEqual(["剑修","守约"]),"old grant never expands");
        Writes.Run(p,db=>db.Entry(db.Providers.Find(provider.Id)!).Property(i=>i.Revision).CurrentValue=Guid.NewGuid());
        check(See(Request(a) with {ProviderId=provider.Id}).Length==0,"changed provider invalidates access");
        using(var db=new Store(p.Database))
        {
            try{db.Database.ExecuteSqlRaw("UPDATE ProfileFragments SET Text='bad'");throw new Exception();}
            catch(Microsoft.Data.Sqlite.SqliteException e) when(e.SqliteErrorCode==19){check(true,"immutable archive");}
            try{db.Database.ExecuteSqlInterpolated($"INSERT INTO Disclosures(BranchId,SubjectId,ViewerId,FragmentId,Excerpt) VALUES({branch},{a},{lin},{f.Id},'宗门继承人')");throw new Exception();}
            catch(Microsoft.Data.Sqlite.SqliteException e) when(e.SqliteErrorCode==19){check(true,"reject stale direct disclosure");}
        }
        var parallel=Cmd("edit",card) with {Name="测试并发",Archive=new("major",
            Texts(Latest(card).Id).Select(x=>new FragmentInput(x.Id,x.Section,x.Text,x.Visibility)).ToArray())};
        int accepted=0;
        Parallel.For(0,2,n=>{
            try
            {
                people.Apply(parallel with {OperationId=Guid.NewGuid(),Name="测试并发"+n});
                Interlocked.Increment(ref accepted);
            }
            catch(CatalogError){}
        });
        check(accepted==1 && See(Request(a)).Contains("全新秘密"),"only one concurrent profile edit commits and instance stays pinned");
        Backup.Verify(Backup.Create(p));
        Store.Initialize(p);
        check(See(remote with {Revision=Read().Revision}).Contains("宗门继承人") && Read().Receivers.Length==1,"reopen copied permissions");
    }
}
