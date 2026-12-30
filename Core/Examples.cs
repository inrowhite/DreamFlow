using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ExampleCommand(Guid OperationId,string Action,Guid? BatchId,string Revision);
public record ExampleRole(string Name,string Background,string Voice,string Goal);
public record ExamplePreview(string Revision,Guid? BatchId,Guid? WorldId,Guid? BranchId,Guid? GroupId,
    string Version,string WorldName,string GroupName,string Origin,ExampleRole[] Roles,string[] Conflicts,
    bool CanVisit,bool CanRemove,string[] Blockers,string[] Archived,Guid? ReceiptBatchId=null);

public sealed partial class Examples(Profile profile)
{
    const string Version="九州仙途 · 1";
    const string WorldTitle="九州仙途", GroupTitle="听雨阁";
    const string Origin="明晨潮水将漫过山门下的石桥。听雨阁只有一艘小舟，药箱和引路灯该由谁先送到对岸？";
    const string Rules="四人以传音玉佩互通短笺。只讨论各自愿意公开的打算，出发时间与分工由大家商量。";
    sealed record Material(ExampleRole Public,string Private,string Secret,string Note,string Relation);
    static readonly Material[] Cast=[
        new(new("沈清霜","守渡剑修，与林远同守山门。","话短，先问风险，再定去留。","想先试探水深，给同伴留条退路。"),
            "剑鞘里藏着第二枚引潮针，她不愿让师弟冒险。","渡钟的裂纹与她的剑谱同源。","清霜的剑穗打双结。",
            "看重林远的医术，担心他逞强。"),
        new(new("林远","药庐弟子，向白夜学过辨潮。","爱打比方，说到病人时会一项项数清。","想赶在涨潮前把退热药送到渔村。"),
            "他怕深水，上船前总要数三遍绳结。","药箱夹层的旧方出自渡口故人。","林远的药单用青墨。",
            "信得过白夜辨水色的本领。"),
        new(new("白夜","渡口修灯匠，常替沈清霜养护引路灯。","先反问半句，再拿潮声和风向作证。","想在雾起前点亮对岸的灯。"),
            "他正试制一盏不怕雨的纸灯。","灯芯上的暗纹藏着另一条渡线。","白夜不带火折子。",
            "佩服沈清霜的胆量，却不赞成她独自试水。")
    ];
    // 仅记录本批创建的标识。既有个人资料按分支规则继承，不认领昵称、图片或模型。
    sealed record RoleIds(Guid Prototype,Guid Card,Guid Instance);
    sealed record Ownership(Guid WorldRevision,Guid Environment,Guid User,RoleIds[] Roles,Guid[] Relations,
        Guid[] CardRevisions,Guid[] Fragments,Guid[] Members);

    static ExamplePreview Available(Store db)
    {
        // 世界名无需全库唯一。显式区分同名世界，群与人物通过新世界及批次定位。
        var worlds=db.WorldRevisions.Where(r=>r.Name.StartsWith(WorldTitle) &&
            !db.WorldRevisions.Any(n=>n.WorldId==r.WorldId && n.Number>r.Number))
            .OrderBy(r=>r.WorldId).Select(r=>new{r.Id,r.Name}).ToArray();
        var names=worlds.Select(w=>w.Name).ToHashSet();
        var name=WorldTitle;
        for(int n=2;names.Contains(name);n++)name=$"{WorldTitle} · 示例 {n}";
        var cast=Cast.Select(c=>c.Public.Name).ToArray();
        var cards=db.CardRevisions.Where(r=>cast.Contains(r.Name) &&
            !db.CardRevisions.Any(n=>n.CardId==r.CardId && n.Number>r.Number))
            .OrderBy(r=>r.CardId).Select(r=>new{r.Id,r.Name}).ToArray();
        var groups=db.GroupRevisions.Where(r=>r.Label==GroupTitle &&
            !db.GroupRevisions.Any(n=>n.ConversationId==r.ConversationId && n.Number>r.Number))
            .OrderBy(r=>r.Id).Select(r=>r.Id).ToArray();
        List<string> conflicts=[];
        if(name!=WorldTitle)conflicts.Add($"已有同名世界，新世界将命名为「{name}」。");
        if(cards.Length!=0)conflicts.Add($"已有同名人物 {string.Join("、",cards.Select(c=>c.Name).Distinct())}，将另建原型与世界版本。");
        if(groups.Length!=0)conflicts.Add($"已有同名群「{GroupTitle}」，请按所属世界区分。");
        // 已移除的批次不会消失。即使所有同名对象日后改名或删除，早期确认也不会再次有效。
        var prior=db.ExampleBatches.OrderBy(b=>b.Id).Select(b=>b.Id).ToArray();
        var stamp=CallPlan.Hash(new{Version,prior,worlds,cards,groups,name,people=People.Revision(db)});
        return new(stamp,null,null,null,null,Version,name,GroupTitle,Origin,Cast.Select(c=>c.Public).ToArray(),
            [..conflicts],false,false,[],[]);
    }

    static ExampleBatch Install(Store db,string name)
    {
        var world=Worlds.Execute(db,new(Guid.NewGuid(),"create",Name:name,
            Background:"九州东隅，山门与渔村隔潮相望。听雨阁是渡口的守望处。",
            Rules:"潮汐由渡钟报时，玉佩能传字，不能隔水运物。")).WorldId;
        db.SaveChanges();
        var branch=Worlds.EnsureDefault(db,"life",world).BranchId!.Value;
        db.SaveChanges();
        var env=db.LifeEnvironments.Single(e=>e.BranchId==branch);
        var me=db.Instances.Single(i=>i.BranchId==branch && i.CardRevisionId==null);
        List<RoleIds> roles=[];
        foreach(var material in Cast)
        {
            var role=material.Public;
            var archive=new ProfileInput("major",[
                new(null,"basic",role.Background,"public"),new(null,"history",material.Private,"private"),
                new(null,"history",material.Secret,"author"),new(null,"belief",role.Goal,"public"),
                new(null,"speech",role.Voice,"public"),new(null,"life",material.Note)
            ],ConfirmKnowledge:true);
            var proto=People.ChangeCard(db,new(Guid.NewGuid(),People.Revision(db),"prototype",Name:role.Name,Archive:archive));
            db.SaveChanges();
            var source=db.CardRevisions.Single(r=>r.CardId==proto);
            var fragments=db.ProfileFragments.Where(f=>f.RevisionId==source.Id).OrderBy(f=>f.Position)
                .Select(f=>f.Id).ToArray();
            var copy=archive with {Fragments=archive.Fragments.Select((f,n)=>f with {Id=fragments[n]}).ToArray()};
            var card=People.ChangeCard(db,new(Guid.NewGuid(),People.Revision(db),"version",Id:proto,
                WorldId:world,Name:role.Name,Archive:copy));
            db.SaveChanges();
            var person=People.ChangeCard(db,new(Guid.NewGuid(),People.Revision(db),"place",Id:card,
                BranchId:branch,EnvironmentId:env.Id));
            roles.Add(new(proto,card,person));
        }
        var relations=roles.Select((r,n)=>new InitialRelation(Guid.NewGuid(),branch,r.Instance,
            roles[(n+1)%roles.Count].Instance,"attitude",Cast[n].Relation,null)).ToArray();
        db.InitialRelations.AddRange(relations);
        People.Changed(db);
        db.SaveChanges();
        var plan=GroupChat.Plan(db,world,branch);
        var group=GroupChat.Open(db,new(Guid.NewGuid(),Guid.NewGuid(),world,branch,plan.Stamp,GroupTitle,
            Origin,Rules,null,new(me.Id,"我","传音玉佩","请三人商议渡河的次序。",false),
            roles.Select((r,n)=>new GroupPick(r.Instance,Cast[n].Public.Name,"传音玉佩",Cast[n].Public.Goal,false)).ToArray()));
        db.SaveChanges();
        db.ChangeTracker.Clear();
        var cards=roles.SelectMany(r=>new[]{r.Prototype,r.Card}).ToArray();
        var revisions=db.CardRevisions.Where(r=>cards.Contains(r.CardId)).Select(r=>r.Id).ToArray();
        var owned=new Ownership(env.SourceRevisionId,env.Id,me.Id,[..roles],relations.Select(r=>r.Id).ToArray(),
            revisions,db.ProfileFragments.Where(f=>revisions.Contains(f.RevisionId)).Select(f=>f.Id).ToArray(),
            db.ConversationMembers.Where(m=>m.ConversationId==group).Select(m=>m.Id).ToArray());
        var batch=new ExampleBatch(Guid.NewGuid(),Version,world,branch,group,JsonSerializer.Serialize(owned),"",false);
        batch=batch with {Baseline=JsonSerializer.Serialize(Fingerprints(db,batch,owned))};
        db.ExampleBatches.Add(batch);
        return batch;
    }

    static CatalogError Changed()=>new("批次、人物或关联内容已变化，请重新核对示例。");
    static ExampleReceipt? Receipt(Store db,ExampleCommand cmd)
    {
        if(cmd.OperationId==Guid.Empty || cmd.Revision is not {Length:64} || cmd.Action is not ("import" or "remove"))
            throw Changed();
        var row=db.ExampleReceipts.Find(cmd.OperationId);
        if(row!=null && row.Digest!=CallPlan.Hash(cmd))throw new CatalogError("该操作号已用于另一份确认，请刷新后重新核对。");
        return row;
    }
    public ExamplePreview Preview()=>Read(null);
    public ExamplePreview Status(ExampleCommand command)=>Read(command);
    ExamplePreview Read(ExampleCommand? command)
    {
        ExamplePreview view;
        ExampleBatch? batch;
        using(var db=new Store(profile.Database))
        using(db.ReadSnapshot())
        {
            var receipt=command==null?null:Receipt(db,command);
            batch=db.ExampleBatches.SingleOrDefault(b=>!b.Removed);
            view=(batch==null?Available(db):Inspect(db,batch)) with {ReceiptBatchId=receipt?.BatchId};
        }
        if(batch!=null && RecoveryBlocker(batch) is {} reason)
            view=view with {CanRemove=false,Blockers=[..view.Blockers,reason]};
        return view;
    }

    public ExamplePreview Execute(ExampleCommand command)
    {
        // 临时文件单独核对，不持有数据库写锁。来源不可变，下方仍复核同一在用批次。
        string? recovery=null;
        if(command.Action=="remove" && command.BatchId is Guid id)
        {
            using var lookup=new Store(profile.Database);
            if(lookup.ExampleBatches.Find(id) is {Removed:false} installed)recovery=RecoveryBlocker(installed);
        }
        Writes.Run(profile,db=>{
            if(Receipt(db,command)!=null)return true;
            var current=db.ExampleBatches.SingleOrDefault(b=>!b.Removed);
            if(current?.Id!=command.BatchId)throw Changed();
            ExampleBatch batch;
            if(command.Action=="import" && current==null)
            {
                var offer=Available(db);
                if(offer.Revision!=command.Revision)throw Changed();
                batch=Install(db,offer.WorldName);
            }
            else if(command.Action=="remove" && current!=null)
            {
                var impact=Inspect(db,current);
                if(impact.Revision!=command.Revision)throw Changed();
                if(recovery!=null)throw new CatalogError(recovery);
                if(!impact.CanRemove)throw new CatalogError("此批示例包含改动或引用，已保留全部内容。请查看移除影响。");
                batch=current;
                // 只归档世界及独立的原型。世界版本和群随世界暂停，绝不逐个绕过永久删除确认。
                Worlds.Execute(db,new(Guid.NewGuid(),"archive",batch.WorldId,db.Worlds.Find(batch.WorldId)!.Revision));
                foreach(var role in Owned(batch).Roles)Archives.ArchiveCard(db,role.Prototype);
                People.Changed(db);
                db.Entry(batch).Property(b=>b.Removed).CurrentValue=true;
            }
            else throw Changed();
            db.ExampleReceipts.Add(new(command.OperationId,CallPlan.Hash(command),batch.Id,command.Action));
            return true;
        });
        // 回执与业务同一事务。回读发生在提交之后，迟到响应也只指向原操作号和当前实际状态。
        return Status(command);
    }
}
