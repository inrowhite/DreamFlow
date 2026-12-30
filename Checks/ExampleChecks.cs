using DreamFlow.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using System.Text.Json;

internal static class ExampleChecks
{
    static Guid Key()=>Guid.NewGuid();
    static ExampleCommand Confirm(ExamplePreview v)=>new(Key(),v.BatchId==null?"import":"remove",v.BatchId,v.Revision);
    static T Read<T>(Profile p,Func<Store,T> query){using var db=new Store(p.Database);return query(db);}
    static void Refuse(Action action)
    {
        try{action();throw new Exception("unexpected example mutation");}
        catch(CatalogError){ }
    }

    // 不比较名称代替标识。回滚后包括操作号、关联对象、草稿、费用和来源记录也应逐项一致。
    static string Snapshot(Profile p)=>Read(p,db=>CallPlan.Hash(new{
        batches=db.ExampleBatches.OrderBy(b=>b.Id).ToArray(), receipts=db.ExampleReceipts.OrderBy(r=>r.Id).ToArray(),
        worlds=db.Worlds.OrderBy(w=>w.Id).ToArray(), settings=db.Settings.OrderBy(s=>s.Id).ToArray(),
        versions=db.WorldRevisions.OrderBy(r=>r.Id).ToArray(),branches=db.Branches.OrderBy(b=>b.Id).ToArray(),
        environments=db.LifeEnvironments.OrderBy(e=>e.Id).ToArray(), cards=db.CharacterCards.OrderBy(c=>c.Id).ToArray(),
        fixedCards=db.CardRevisions.OrderBy(r=>r.Id).ToArray(), fragments=db.ProfileFragments.OrderBy(f=>f.Id).ToArray(),
        grants=db.Disclosures.OrderBy(d=>d.Id).ToArray(),actors=db.Instances.OrderBy(i=>i.Id).ToArray(),
        relations=db.InitialRelations.OrderBy(r=>r.Id).ToArray(),scopes=db.ConversationScopes.OrderBy(c=>c.Id).ToArray(),
        people=db.ConversationMembers.OrderBy(m=>m.Id).ToArray(),groups=db.GroupRooms.OrderBy(r=>r.Id).ToArray(),
        seats=db.GroupSeats.OrderBy(s=>s.MemberId).ToArray(),entries=db.GroupEntries.OrderBy(e=>e.RevisionId).ThenBy(e=>e.InstanceId).ToArray(),
        inputs=db.GroupInputs.OrderBy(i=>i.ConversationId).ToArray(),posts=db.GroupPosts.OrderBy(m=>m.Id).ToArray(),
        drafts=db.ChatInputs.OrderBy(d=>d.ConversationId).ToArray(),messages=db.ChatMessages.OrderBy(m=>m.Id).ToArray(),
        history=db.ArchiveStates.OrderBy(s=>s.Id).ToArray(),visuals=db.Visuals.OrderBy(v=>v.Id).ToArray(),
        assets=db.Assets.OrderBy(a=>a.Id).ToArray(),tasks=db.ModelCalls.OrderBy(c=>c.Id).ToArray(),
        local=db.Charges(false).OrderBy(c=>c.Id).ToArray(),online=db.Charges(true).OrderBy(c=>c.Id).ToArray()
    }));

    static void Integrity(Profile p,string name,Action<bool,string> check)
    {
        Store.Initialize(p);
        check(Read(p,db=>db.Database.SqlQueryRaw<string>("PRAGMA integrity_check").ToArray().Single()=="ok" &&
            !db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").Any()),
            $"examples {name} SQLite integrity and foreign keys");
    }

    static void FailReceipt(Profile p,ExampleCommand cmd,Action<bool,string> check)
    {
        using var db=new Store(p.Database);
        db.Database.ExecuteSqlRaw("CREATE TRIGGER RejectExample BEFORE INSERT ON ExampleReceipts BEGIN SELECT RAISE(ABORT,'example-fault'); END");
        var before=Snapshot(p);
        try{new Examples(p).Execute(cmd);throw new Exception("missing failure");}
        catch(DbUpdateException e) when(e.InnerException is SqliteException s && s.Message.Contains("example-fault")){ }
        finally{db.Database.ExecuteSqlRaw("DROP TRIGGER RejectExample");}
        check(before==Snapshot(p) && new Examples(p).Status(cmd).ReceiptBatchId==null,
            $"examples rollback {cmd.Action} on receipt failure");
    }

    static void Manage(Profile p,string kind,Guid id,string action)
    {
        var api=new Archives(p);
        var view=api.Preview(new(kind,id,action));
        if(!view.Allowed || !api.Apply(new(kind,id,action,Key(),view.Token)).Applied)
            throw new Exception("archive refused "+string.Join(" ",view.Blockers));
    }

    static async Task Clean(Profile p,Action<bool,string> check)
    {
        Store.Initialize(p);
        var service=new Examples(p);
        var empty=Snapshot(p);
        var offer=service.Preview();
        var import=Confirm(offer);
        check(offer is {BatchId:null,Roles.Length:3,Conflicts.Length:0} && service.Status(import).ReceiptBatchId==null &&
            Snapshot(p)==empty,"examples preview, cancellation and receipt lookup have no writes");
        Refuse(()=>service.Execute(import with {OperationId=Guid.Empty}));
        Refuse(()=>service.Execute(import with {BatchId=Key()}));
        Refuse(()=>service.Execute(import with {Revision=new string('0',64)}));
        check(Snapshot(p)==empty,"examples reject absent operation, invented batch and stale preview");
        FailReceipt(p,import,check);
        // 同令牌与跨窗口不同令牌一起到达。第二种令牌可因确认过期被拒，但只能安装一套。
        var second=import with {OperationId=Key()};
        var commits=await Task.WhenAll(new[]{import,second,import,second}.Select(c=>Task.Run(()=>{
            try{return new Examples(p).Execute(c).ReceiptBatchId;}
            catch(CatalogError){return null;}
        })));
        if(service.Status(import).ReceiptBatchId==null)(import,second)=(second,import);
        var view=service.Status(import);
        check(commits.Count(x=>x!=null)==2 && commits.Where(x=>x!=null).All(x=>x==view.BatchId) &&
            service.Status(second).ReceiptBatchId==null && view is {CanVisit:true,CanRemove:true,WorldName:"九州仙途",
            GroupName:"听雨阁",BatchId:not null} && view.ReceiptBatchId==view.BatchId,
            "examples simultaneous confirmations converge on one batch");
        check(Read(p,db=>db.ExampleBatches.Count()==1 && db.ExampleReceipts.Count()==1 &&
            db.Worlds.Single().Id==view.WorldId && !db.Worlds.Single().IsSpace &&
            db.Branches.Single().Id==view.BranchId && db.Branches.Single().IsDefault &&
            db.LifeEnvironments.Count()==1 && db.Instances.Count()==4 &&
            db.Instances.Single(i=>i.CardRevisionId==null).Control=="user" &&
            db.CharacterCards.Count()==6 && db.CardRevisions.Count()==6 &&
            db.ProfileFragments.Count()==36 && db.ProfileFragments.All(f=>f.LocalOnly && f.ProviderId==null) &&
            db.InitialRelations.Count()==3 && !db.Disclosures.Any() &&
            db.GroupRooms.Single().Id==view.GroupId && db.GroupRevisions.Single().Number==0 &&
            db.GroupEntries.Count()==4 && db.GroupSeats.Count()==4 && db.ConversationMembers.Count()==4 &&
            db.ConversationScopes.Single().LastSequence==0 && db.GroupInputs.Single().Text=="" &&
            !db.ChatThreads.Any() && !db.GroupPosts.Any() && !db.GroupRounds.Any() && !db.ModelCalls.Any() &&
            !db.Charges(false).Any() && !db.Charges(true).Any() && !db.Providers.Any()),
            "examples ordinary life, three prototypes, three cards, four members and zero calls");
        var original=Snapshot(p);
        Refuse(()=>service.Execute(import with {Action="remove"}));
        Refuse(()=>service.Status(import with {Revision=new string('a',64)}));
        Refuse(()=>service.Execute(second));
        Refuse(()=>service.Execute(Confirm(view) with {Action="import"}));
        check(original==Snapshot(p),"examples operation digest and active batch checks");
        for(int n=1;n<=2;n++)
        {
            Store.Initialize(p);
            var recovered=new Examples(p);
            check(recovered.Status(import).ReceiptBatchId==view.BatchId && recovered.Execute(import).BatchId==view.BatchId &&
                recovered.Preview().Revision==view.Revision && Snapshot(p)==original,$"examples lost import response cold reopen {n}");
        }
        var removal=Confirm(view);
        FailReceipt(p,removal,check);
        var results=await Task.WhenAll(Task.Run(()=>service.Execute(removal)),Task.Run(()=>new Examples(p).Execute(removal)));
        var removed=results[0];
        check(results.All(v=>v.BatchId==null && v.ReceiptBatchId==view.BatchId) &&
            Read(p,db=>db.ExampleBatches.Single().Removed && db.ExampleReceipts.Count()==2 &&
                db.Worlds.Single().Archived && db.CharacterCards.Count()==6 && db.Instances.Count()==4 &&
                db.ArchiveStates.Count(s=>s.Kind=="card" && s.Archived)==3 &&
                db.GroupRooms.Count()==1 && !db.Charges(false).Any() && !db.Charges(true).Any()) &&
            new GroupChat(p).List().Single().Archived,"examples atomic removal archives originals and pauses world group");
        Refuse(()=>service.Execute(second));
        Refuse(()=>service.Execute(removal with {OperationId=Key()}));
        Store.Initialize(p);
        check(service.Execute(import).BatchId==null && service.Status(removal).ReceiptBatchId==view.BatchId &&
            service.Execute(removal).BatchId==null && removed.Conflicts.Length==3,"examples removal receipt, no resurrection after restart");
        var again=service.Execute(Confirm(removed));
        var snapshot=Snapshot(p);
        check(again.CanRemove && again.WorldId!=view.WorldId && again.BatchId!=view.BatchId && again.GroupId!=view.GroupId &&
            again.WorldName!=view.WorldName && service.Execute(import).ReceiptBatchId==view.BatchId &&
            service.Execute(removal).BatchId==again.BatchId && snapshot==Snapshot(p) &&
            Read(p,db=>db.CharacterCards.Count()==12 && db.Worlds.Count(w=>!w.Archived)==1 &&
                db.ExampleBatches.Count(b=>!b.Removed)==1 && db.ExampleReceipts.Count()==3),
            "examples independent second batch and old command replay");
        var stale=Confirm(again);
        Manage(p,"group",again.GroupId!.Value,"archive");
        check(!service.Preview().CanVisit && !service.Preview().CanRemove,"examples manual group archive respected");
        Manage(p,"group",again.GroupId.Value,"restore");
        Refuse(()=>service.Execute(stale));
        check(service.Preview().CanRemove && service.Preview().Revision!=again.Revision,"examples archive and restore invalidate prior removal");
        Manage(p,"group",again.GroupId.Value,"archive");
        Manage(p,"group",again.GroupId.Value,"delete");
        var missing=service.Preview();
        Refuse(()=>service.Execute(Confirm(missing)));
        check(missing.BatchId==again.BatchId && missing.GroupId==null && !missing.CanVisit && !missing.CanRemove &&
            service.Execute(import).GroupId==null && Read(p,db=>db.GroupRooms.Single().Id==view.GroupId),
            "examples provenance permits DF-113 single group deletion without replacement or repair");
        Integrity(p,"clean",check);
    }

    static void Existing(Profile p,Action<bool,string> check)
    {
        Store.Initialize(p);
        var people=new People(p);
        var worlds=new Worlds(p);
        var service=new Examples(p);
        var legacy=JsonSerializer.SerializeToElement(new{drafts=new Dictionary<string,object>{
            ["0/demo-1/life"]=new{text="旧示例随手记"},["3/demo-2/guest"]=new{text="另一条旧稿"}
        }});
        if(!new Workspace(0,legacy,Key()).Save(p))throw new Exception("workspace");
        var prior=Confirm(service.Preview());
        var other=worlds.Apply(new(Key(),"create",Name:"九州仙途",Background:"AUTHOR",IsMain:true)).WorldId;
        var card=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"林远",Text:"AUTHOR"));
        Refuse(()=>service.Execute(prior));
        var available=service.Preview();
        var view=service.Execute(Confirm(available));
        check(available.Conflicts.Length==2 && view.WorldName==available.WorldName && view.WorldName!="九州仙途" &&
            view.CanRemove && view.WorldId!=other && !Read(p,db=>db.ExampleBatches.Single().Manifest.Contains(card.ToString())),
            "examples same-name conflict shown, no claiming user or legacy objects");
        service.Execute(Confirm(view));
        check(Workspace.Read(p).State!.Value.GetRawText()==legacy.GetRawText() &&
            Read(p,db=>db.Worlds.Single(w=>!w.Archived).Id==other && db.Worlds.Find(other)!.IsMain &&
                db.WorldRevisions.Single(w=>w.WorldId==other).Background=="AUTHOR" && !Archives.Own(db,"card",card) &&
                db.ProfileFragments.Single(f=>db.CardRevisions.Any(r=>r.CardId==card && r.Id==f.RevisionId)).Text=="AUTHOR"),
            "examples retained same-name author text, original IDs and old demo notes");
        Integrity(p,"existing",check);
    }

    static void Protections(Profile p,Action<bool,string> check)
    {
        Store.Initialize(p);
        var service=new Examples(p);
        var view=service.Execute(Confirm(service.Preview()));
        var group=view.GroupId!.Value;
        var world=view.WorldId!.Value;
        var card=Read(p,db=>db.CharacterCards.First(c=>c.WorldId==world).Id);
        var proto=Read(p,db=>db.CharacterCards.Find(card)!.PrototypeId!.Value);
        foreach(var (kind,id) in new[]{("world",world),("card",card),("card",proto)})
        {
            var before=service.Preview();
            Manage(p,kind,id,"archive");
            var paused=service.Preview();
            Refuse(()=>service.Execute(Confirm(paused)));
            Manage(p,kind,id,"restore");
            Refuse(()=>service.Execute(Confirm(before)));
            check(before.CanRemove && !paused.CanRemove && paused.Archived.Length>0 &&
                paused.CanVisit==(id==proto) && service.Preview() is {CanRemove:true,CanVisit:true},
                "examples archive and restore respect access and expire confirmation "+(id==proto?"prototype":kind));
        }
        var clean=Confirm(service.Preview());
        var note=new DraftJournal(p);
        var draft=new DraftJournal(p,chat:group);
        static void Queue(DraftJournal journal,string content)
        {
            journal.Queue(content);
            if(!journal.Flush(TimeSpan.FromSeconds(5)))throw new Exception("example recovery copy was not flushed");
        }
        Queue(note,JsonSerializer.Serialize(new Dictionary<string,string>{[$"0/{world}/{view.BranchId}"]="ORIGINAL-NOTE"}));
        Refuse(()=>service.Execute(clean));
        check(!service.Preview().CanRemove && DraftJournal.Read(p).Single().Texts.Values.Single()=="ORIGINAL-NOTE",
            "examples unconfirmed note copy retained");
        Queue(note,"null");
        Queue(draft,"{\"group\":\"ORIGINAL-DRAFT\"}");
        Refuse(()=>service.Execute(clean));
        check(!service.Preview().CanRemove && DraftJournal.ChatCopies(p,group).Single().Texts.Values.Single()=="ORIGINAL-DRAFT",
            "examples unconfirmed group input retained");
        Queue(draft,"null");
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        var wire=new ChatContextChecks.Wire();
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>throw new Exception("unused"),wire));
        var trial=new CharacterTrials(demo,live);
        var key=new TrialKey(card,Read(p,db=>db.CardRevisions.Single(r=>r.CardId==card).Id),false);
        trial.Edit(new(key,trial.Page(key).Version,"TEMP-DRAFT"));
        Refuse(()=>service.Execute(clean));
        check(!service.Preview().CanRemove && trial.Page(key).Draft=="TEMP-DRAFT" && wire.Count==0,
            "examples temporary character input blocks removal and remains available");
        CharacterTrials.Cleanup(p,true);
        using var groups=new GroupChat(p);
        var original=service.Preview();
        var form=groups.Options(group).Form;
        groups.Change(form with {OperationId=Key(),Label="雨夜归舟"});
        Refuse(()=>service.Execute(Confirm(original)));
        check(original.CanRemove && service.Preview() is {CanVisit:true,GroupName:"雨夜归舟",CanRemove:false} &&
            service.Preview().GroupId==group,"examples renamed group keeps original address and custom name");
        Integrity(p,"protections",check);
    }

    static async Task Used(Profile p,Action<bool,string> check)
    {
        Store.Initialize(p);
        var service=new Examples(p);
        var view=service.Execute(Confirm(service.Preview()));
        var group=view.GroupId!.Value;
        var world=view.WorldId!.Value;
        var stale=Confirm(view);
        using var engine=new ModelCallExecutor(p,new MockCompletions());
        using var g=new GroupChat(p,engine){Interval=TimeSpan.Zero};
        var people=new People(p);
        var chat=new PrivateChat(engine);
        var me=g.Page(group).Room.Detail!.Members.Single(m=>m.Mine);
        var shen=g.Page(group).Room.Detail!.Members.Single(m=>m.Label=="沈清霜");
        var author=people.Read().Instances.Single(i=>i.Id==shen.Id);
        var version=people.Read().Revisions.Single(r=>r.Id==author.CardRevisionId);
        var first=Read(p,db=>db.CharacterCards.Single(c=>c.Id==version.CardId));
        var grant=people.Read().Fragments.Single(f=>f.RevisionId==version.Id && f.Visibility=="private");
        var workspace=Workspace.Read(p);
        var state=JsonSerializer.SerializeToElement(new{drafts=new Dictionary<string,object>{
            [$"0/{world}/{view.BranchId}"]=new{text="AUTHOR-NOTE"}}});
        if(!new Workspace(workspace.Revision,state,Key()).Save(p))throw new Exception("note");
        Refuse(()=>service.Execute(stale));
        check(!service.Preview().CanRemove && service.Preview().Blockers.Any(b=>b.Contains("随手记")),
            "examples workspace note alone blocks new and prior removal");
        people.Apply(new(Key(),people.Read().Revision,"disclose",Id:author.Id,BranchId:view.BranchId,
            OtherId:me.Id,Mode:"confirm",Text:"第二枚引潮针",FragmentId:grant.Id));
        var actual=g.Page(group);
        var thread=g.OpenPrivate(new(Key(),group,shen.Id,actual.Room.Detail!.Stamp,"小霜"));
        chat.Edit(new(Key(),thread,0,"PRIVATE-DRAFT",7));
        check(chat.Page(thread).Room.ActorId==shen.Id && g.Page(group).Room.Detail!.Members.Single(m=>m.Id==shen.Id).PrivateId==thread,
            "examples group to same instance private and back");
        actual=g.Page(group);
        g.Send(new(Key(),group,Key(),actual.Input.Revision,"明天谁先过河？",actual.Room.Detail!.Stamp));
        check(g.Page(group).Items is [{Mine:true}] && Read(p,db=>!db.Charges(false).Any() && !db.ModelCalls.Any()),
            "examples send as self is not a model invitation");
        var ask=g.PreviewRequest(new(group,Agents.Demo));
        var response=new GroupRespond(Key(),group,ask.InputId,ask.Proof,ask.ConfirmCost);
        g.Respond(response);
        await g.Completion(response.OperationId).WaitAsync(TimeSpan.FromSeconds(15));
        check(g.Page(group).Items.Length==4 && Read(p,db=>db.Charges(false).Single().State=="settled" && !db.Charges(true).Any()),
            "examples explicit local invitation, delivery and single simulation settlement");
        g.Edit(new(Key(),group,g.Page(group).Input.Revision,"GROUP-DRAFT",6,"group"));
        using var pixels=new SKBitmap(32,32);
        pixels.Erase(SKColors.Aquamarine);
        using var encoded=pixels.Encode(SKEncodedImageFormat.Png,100);
        var images=new Images(p);
        var asset=await images.Import(new MemoryStream(encoded.ToArray()));
        people.Apply(new(Key(),people.Read().Revision,"look",Id:first.Id,Outfit:new("青衣","",asset.Id,null,[asset.Id])));
        var external=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"旅人",Outfit:new("青衣","",asset.Id,null,[asset.Id])));
        people.Apply(new(Key(),people.Read().Revision,"version",Id:external,WorldId:world,Name:"旅人"));
        var other=Read(p,db=>db.CharacterCards.First(c=>c.WorldId==world && c.Id!=first.Id && c.PrototypeId!=external));
        static CrossPick Pick(Guid? id,Guid? place,string name)=>new(new(id,name,"玉佩","守渡",false),place,
            new(name,"传字","问路","先观望"));
        var plan=g.Cross("new");
        var chosen=plan.People.Where(x=>x.Id==first.Id || x.Id==other.Id).ToArray();
        var cross=new CrossOpen(Key(),Key(),"new",null,null,plan.Stamp,"另一渡口","归舟","问路","只传文字",null,
            plan.Mode,Pick(plan.Me.Source,null,"我"),chosen.Select(x=>Pick(x.Id,x.Environment,x.Name)).ToArray());
        var joined=g.OpenCross(cross with {Proof=g.PreviewCross(cross)});
        var source=g.Page(joined);
        var space=Read(p,db=>db.Worlds.Single(w=>w.IsSpace));
        var branch=Read(p,db=>db.GroupRooms.Find(joined)!.BranchId);
        var copy=g.Cross("copy",space.Id,branch);
        var duplicate=new CrossOpen(Key(),Key(),"copy",space.Id,branch,copy.Stamp,"副本","归舟副本","另行问路","只传文字",
            null,"independent",Pick(copy.Me.Source,null,"我"),copy.People.Where(x=>x.Existing).Select(x=>Pick(x.Id,x.Environment,x.Name)).ToArray());
        var independent=g.OpenCross(duplicate with {Proof=g.PreviewCross(duplicate)});
        var copied=g.Page(independent);
        var sourceIds=source.Room.Detail!.Members.Select(m=>m.Id).ToHashSet();
        check(!copied.Room.Detail!.Members.Any(m=>sourceIds.Contains(m.Id)) &&
            Read(p,db=>db.Visuals.Count(v=>v.Avatar==asset.Id)>=5 && db.Assets.Count()==1),
            "examples independent cross-world copy shares only image bytes, not actor IDs");
        var worlds=new Worlds(p);
        worlds.Apply(new(Key(),"edit",world,worlds.List().Single(w=>w.Id==world).Revision,"作者改名"));
        people.Apply(new(Key(),people.Read().Revision,"edit",Id:first.Id,Name:"清霜新稿",Text:"AUTHOR-CHANGE"));
        var before=Snapshot(p);
        var impact=service.Preview();
        var lines=string.Join(" ",impact.Blockers);
        check(!impact.CanRemove && impact.CanVisit && impact.WorldName=="作者改名" && impact.WorldId==world &&
            new[]{"世界设定","角色","知情","私聊","发言","随手记","图片","跨界","费用"}.All(lines.Contains) &&
            !JsonSerializer.Serialize(impact,GroupProtocol.Wire).Contains("第二枚引潮针"),
            "examples identify by original IDs and summarize multiple protections without secrets");
        Refuse(()=>service.Execute(Confirm(impact)));
        Refuse(()=>service.Execute(stale));
        Refuse(()=>service.Execute(Confirm(impact) with {Action="import"}));
        for(int n=1;n<=2;n++)
        {
            Store.Initialize(p);
            check(before==Snapshot(p) && service.Preview().BatchId==view.BatchId &&
                g.Page(group).Input.Text=="GROUP-DRAFT" && g.Page(group).Items.Length==4 &&
                chat.Page(thread).Input.Text=="PRIVATE-DRAFT" && g.Page(joined).Room.Id==joined &&
                g.Page(independent).Room.Id==independent && (await images.Read(asset.Id,false)).Bytes.SequenceEqual(encoded.ToArray()),
                $"examples retained histories, drafts, links, permissions, image and charges reopen {n}");
        }
        Integrity(p,"used",check);
    }

    internal static async Task Run(Profile root,Action<bool,string> check)
    {
        await Clean(new(Path.Combine(root.Root,"example-clean")),check);
        Existing(new(Path.Combine(root.Root,"example-existing")),check);
        Protections(new(Path.Combine(root.Root,"example-protections")),check);
        await Used(new(Path.Combine(root.Root,"example-used")),check);
    }
}
