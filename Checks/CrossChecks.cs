using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text;
using SkiaSharp;

static partial class GroupReplyChecks
{
    public static async Task Cross(Profile root,Action<bool,string> check)
    {
        var p=new Profile(Path.Combine(root.Root,"cross"));
        Store.Initialize(p);
        var people=new People(p);
        var worlds=new Worlds(p);
        var wire=new Wire{Output=GroupProtocol.Simulate};
        using var engine=new ModelCallExecutor(p,wire);
        var chat=new PrivateChat(engine);
        Action<string>? gate=null;
        using var g=new GroupChat(p,engine){Interval=TimeSpan.Zero,Checkpoint=(stage,_)=>gate?.Invoke(stage)};
        check(!g.Spaces().Any() && !g.Cross("new").Places.Any(),"empty catalog preview");
        void Reject(Action fn,string label)
        {
            try {fn();throw new Exception("accepted "+label);}
            catch(CatalogError ex){check(!ex.Message.Contains("SECRET"),label);}
        }
        T Read<T>(Func<Store,T> f){using var db=new Store(p.Database);return f(db);}
        int[] Rows()=>Read(db=>new[]{db.Worlds.Count(),db.Branches.Count(),db.LifeEnvironments.Count(),db.Instances.Count(),
            db.CharacterCards.Count(),db.CardRevisions.Count(),db.ProfileFragments.Count(),db.InitialRelations.Count(),db.Disclosures.Count(),
            db.ConversationScopes.Count(),db.ConversationMembers.Count(),db.GroupRooms.Count(),db.GroupSeats.Count(),db.GroupEntries.Count(),
            db.GroupRevisions.Count(),db.GroupIntroductions.Count(),db.GroupInputs.Count(),db.GroupOperations.Count(),
            db.GroupPosts.Count(),db.ModelCalls.Count(),db.Charges(false).Count(),db.Charges(true).Count()});
        var west=worlds.Apply(new(Key(),"create",Name:"白塔城",Rules:"WEST-SECRET")).WorldId;
        var east=worlds.Apply(new(Key(),"create",Name:"海州市",Background:"EAST-SECRET")).WorldId;
        var nine=worlds.Apply(new(Key(),"create",Name:"九州仙途")).WorldId;
        Guid Proto(string label)=>people.Apply(new(Key(),people.Read().Revision,"prototype",Name:label,Text:"ORIGINAL-SECRET"));
        Guid Version(Guid world,Guid proto,string name)=>people.Apply(new(Key(),people.Read().Revision,"version",Id:proto,WorldId:world,Name:name));
        var knight=Version(west,Proto("骑士"),"女骑士");
        var doctor=Version(east,Proto("医师"),"医生");
        using var bitmap=new SKBitmap(32,32);
        bitmap.Erase(SKColors.RoyalBlue);
        using var picture=bitmap.Encode(SKEncodedImageFormat.Png,100);
        var image=(await new Images(p).Import(new MemoryStream(picture.ToArray()))).Id;
        people.Apply(new(Key(),people.Read().Revision,"look",Id:knight,Outfit:new("蓝","",image,null,[image])));
        var shen=Proto("清霜");
        var girl=Version(nine,shen,"沈清霜");
        var adult=Version(nine,shen,"沈清霜");
        var third=Version(nine,Proto("白"),"白夜");
        Guid? space=null,branch=null;
        CrossPlan Plan(string path)=>path=="new"?g.Cross(path):g.Cross(path,space,branch);
        static CrossPick Pick(Guid? id,Guid? env,string name,string medium,string period)=>
            new(new(id,name,medium,"MOTIVE-SECRET",false),env,new(period,"只能传递文字","STAY-SECRET","ATTITUDE-SECRET"));
        CrossOpen Draft(string path,params Guid[] ids)
        {
            var plan=Plan(path);
            var members=ids.Select(id=>{
                var x=plan.People.Single(x=>x.Id==id);
                var seat=Pick(id,x.Environment,x.Name,id==knight?"传音玉佩":"手机",id==girl?"少女":id==adult?"成年":x.Name);
                return seat with {Pick=seat.Pick with {ShowArt=x.Avatar!=null}};
            }).ToArray();
            return new(Key(),Key(),path,plan.WorldId,plan.BranchId,plan.Stamp,path=="reuse"?"":path=="copy"?"另一条路":"望南",
                path,"意外相连","先介绍自己",null,path=="copy"?"independent":plan.Mode,
                Pick(plan.Me.Source,path=="copy"?null:plan.Home,"我","文字","本人"),members);
        }
        CrossOpen Preview(CrossOpen c)=>c with {Proof=g.PreviewCross(c)};
        Guid Actor(Guid group,string label)=>g.Page(group).Room.Detail!.Members.Single(m=>m.Label==label).Id;
        Guid Chat(Guid group,Guid actor,string name)=>g.OpenPrivate(new(Key(),group,actor,g.Page(group).Room.Detail!.Stamp,name));
        void WorldEdit(Guid id,string action,string name="")
        {
            var w=worlds.List().Single(w=>w.Id==id);
            worlds.Apply(new(Key(),action,id,w.Revision,Name:name));
        }
        void Identity(string mode,Guid? home=null)
        {
            var user=people.Read().Instances.Single(i=>i.BranchId==branch && i.CardRevisionId==null);
            people.Apply(new(Key(),people.Read().Revision,"identity",Id:user.Id,BranchId:branch,EnvironmentId:home,Mode:mode));
        }
        async Task<Guid> Open(string path,Guid[] ids,int[] expected)
        {
            var before=Rows();
            var c=Preview(Draft(path,ids));
            check(Rows().SequenceEqual(before) && g.CrossStatus(c).State=="unknown",path+" cancel/preview no writes");
            if(path=="new")WorldEdit(west,"edit","白塔城");
            else Identity("remote");
            Reject(()=>g.OpenCross(c),path+" changed dependency");
            c=Preview(Draft(path,ids));
            before=Rows();
            Writes.Run(p,db=>db.Database.ExecuteSqlRaw("CREATE TRIGGER FailCross BEFORE INSERT ON GroupIntroductions BEGIN SELECT RAISE(ABORT,'stop cross'); END"));
            try {g.OpenCross(c);throw new Exception("no failure");}
            catch(DbUpdateException e) when(e.InnerException is SqliteException sql && sql.Message.Contains("stop cross"))
            {check(Rows().SequenceEqual(before) && g.CrossStatus(c).State=="unknown",path+" rollback after room and members");}
            Writes.Run(p,db=>db.Database.ExecuteSqlRaw("DROP TRIGGER FailCross"));
            var result=await Task.WhenAll(Task.Run(()=>g.OpenCross(c)),Task.Run(()=>g.OpenCross(c)));
            var id=result[0];
            check(result[1]==id && g.CrossStatus(c)==new GroupResult("committed",id) && g.OpenCross(c)==id,
                path+" double submit, lost receipt and replay");
            var changed=c with {Origin="other"};
            Reject(()=>g.OpenCross(changed with {Proof=CallPlan.Hash(changed with {Proof=""})}),path+" duplicate operation different content");
            var delta=Rows().Zip(before,(n,b)=>n-b).ToArray();
            check(delta.SequenceEqual(expected.Concat(new[]{1,3,1,3,3,1,3,1,1,0,0,0,0})),path+" row delta "+Json(delta));
            return id;
        }

        var initial=Draft("new",knight,doctor);
        Reject(()=>g.PreviewCross(initial with {WorldId=west}),"new forged target");
        Reject(()=>g.PreviewCross(initial with {Mode="local"}),"identity missing environment");
        Reject(()=>g.PreviewCross(initial with {Members=[initial.Members[0] with {Environment=initial.Members[1].Environment},initial.Members[1]]}),"wrong source world");
        Reject(()=>g.PreviewCross(initial with {Members=[initial.Members[1],initial.Members[1]]}),"duplicate source");
        var a=await Open("new",[knight,doctor],[1,1,2,3,2,2,2,0,0]);
        var k=Actor(a,"女骑士");
        var d=Actor(a,"医生");
        var me=Actor(a,"我");
        CharacterInstance Instance(Guid id)=>Read(db=>db.Instances.Find(id)!);
        var life=Instance(k);
        space=life.WorldId;
        branch=life.BranchId;
        var clock=life.BranchId;
        var home=life.EnvironmentId;
        Reject(()=>g.Cross("reuse",east,clock),"ordinary as space");
        Reject(()=>g.Cross("copy",space,Key()),"unknown branch");
        Reject(()=>g.Plan(space.Value,clock),"ordinary plan on space");
        Reject(()=>g.PreviewCross(Draft("reuse",k,d) with {Mode="independent"}),"reuse cannot replace identity");
        Reject(()=>g.PreviewCross(Draft("reuse",k,d) with {Me=initial.Me}),"forged user");
        check(LifeContact.Check(p,clock,k,d)==new ContactResult(clock,false) &&
            !LifeContact.Check(p,clock,k,me).SameEnvironment,"A21 two south gates, shared clock, remote");
        check(Read(db=>!LifeContact.Evaluate(db,clock,Instance(me),Instance(me) with {Id=Key()}).SameEnvironment &&
            !LifeContact.Evaluate(db,clock,life with {EnvironmentId=Key()},Instance(d)).SameEnvironment),"two empty and forged environments fail closed");
        Say(g,a,"明天南门见？");
        check(wire.Requests.IsEmpty && Rows()[19]==0,"single post local");
        var obsolete=Ask(g,a);
        var preview=g.Preview(a);
        Reject(()=>g.Respond(obsolete),"later preview supersedes unused approval");
        var ask=new GroupRespond(Key(),a,preview.InputId,preview.Proof,preview.ConfirmCost);
        var state=people.Read();
        g.Respond(ask);
        await g.Completion(ask.OperationId).WaitAsync(Limit);
        var actual=JsonSerializer.Deserialize<CompletionRequest>(wire.Requests.Single(),GroupProtocol.Wire)!;
        var text=Encoding.UTF8.GetString(wire.Requests.Single());
        check(actual.Messages.SequenceEqual(preview.Messages) && !text.Contains("SECRET") &&
            new[]{"意外相连","传音玉佩","手机","白塔城","海州市","共用生活分支时钟","只能传递文字"}.All(text.Contains),
            "A6a wire matches, both media, no secrets");
        var lines=g.Page(a).Items;
        check(lines.Length==3 && lines.Single(m=>m.SenderId==k).Text.Contains("白塔城的南门") &&
            lines.Single(m=>m.SenderId==d).Text.Contains("海州市的南门") && g.Page(a).Room.Detail!.Round is {Charge:"settled",Delivered:2},
            "A6a one request two tentative replies");
        check(people.Read().Revision==state.Revision && people.Read().Instances.SequenceEqual(state.Instances) &&
            Rows()[7]==0 && Rows()[8]==0 && Rows()[20]==1,"messages do not mutate lives or agreements");
        if(Environment.GetEnvironmentVariable("DREAMFLOW_CROSS_TRACE") is string file)
        {
            using var output=File.Open(file,FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(output,new {actual.Messages,actual.Scenario,delivered=lines.Select(m=>new{m.Label,m.Origin,m.Text})},GroupProtocol.Wire);
        }
        var priv=Chat(a,k,"骑士");
        check(chat.Page(priv).Room.ActorId==k && Plan("reuse").People.Single(x=>x.Id==k).Shared.Length==2 &&
            Plan("reuse").People.Single(x=>x.Id==d).Shared.Length==1,"sharing preview exact instance");
        var b=await Open("reuse",[k,d],[0,0,0,0,0,0,0,0,0]);
        check(Chat(b,k,"骑士")==priv && g.Page(b).Items.Length==0,"same instance opens original chat");
        var old=g.Options(b).Form;
        g.Change(old with {OperationId=Key(),Members=old.Members.Select(m=>m.Source==k?m with {Label="守卫"}:m).ToArray()});
        check(Actor(a,"女骑士")==Actor(b,"守卫") && chat.Page(priv).Room.Label=="骑士","group label isolated");
        Identity("local",home);
        check(g.Page(a).Items.SequenceEqual(lines),"current identity cannot rewrite prior message sources");
        check(LifeContact.Check(p,clock,k,me).SameEnvironment && !LifeContact.Check(p,clock,d,me).SameEnvironment &&
            g.Page(a).Room.Detail!.Members.Single(m=>m.Mine).Residence==g.Page(b).Room.Detail!.Members.Single(m=>m.Mine).Residence &&
            chat.Options(new(priv)).Environment.Contains("同一"),"local identity shared across two groups and private");
        people.Apply(new(Key(),people.Read().Revision,"relation",Id:k,BranchId:clock,OtherId:d,Mode:"fact",Text:"RELATION-SECRET"));
        people.Apply(new(Key(),people.Read().Revision,"instance",Id:k,BranchId:clock,Name:"骑士",Text:"NOTE-SECRET"));
        void GrantCard(Guid actor)
        {
            var i=Instance(actor);
            var card=Read(db=>db.CardRevisions.Find(i.CardRevisionId)!.CardId);
            people.Apply(new(Key(),people.Read().Revision,"edit",Id:card,Name:"固定稿",Archive:new("normal",[
                new(null,"basic","PERIOD-SECRET","private",Guid.Empty,Guid.Empty),
                new(null,"speech","LOCAL-SECRET","public"),
                new(null,"history","ENV-SECRET","public",Guid.Empty,Guid.Empty)],true,true)));
            var latest=people.Read().Revisions.First(r=>r.CardId==card);
            people.Apply(new(Key(),people.Read().Revision,"apply",Id:card,OtherId:latest.Id,Selected:[actor]));
        }
        void Tell(Guid actor,Guid viewer,string excerpt)
        {
            var revision=Instance(actor).CardRevisionId;
            var f=people.Read().Fragments.Single(f=>f.RevisionId==revision && f.Visibility=="private");
            people.Apply(new(Key(),people.Read().Revision,"disclose",Id:actor,BranchId:clock,OtherId:viewer,Mode:"confirm",Text:excerpt,FragmentId:f.Id));
        }
        GrantCard(k);
        Tell(k,d,"PERIOD");
        var copy=await Open("copy",[k,d],[0,1,2,3,2,2,4,1,1]);
        var clone=Actor(copy,"骑士");
        var copyUser=Actor(copy,"我");
        var copyLife=Instance(clone);
        check(copyLife.SourceInstanceId==k && copyLife.EnvironmentId!=home && copyLife.Notes=="" && copyLife.CardRevisionId!=Instance(k).CardRevisionId &&
            Instance(copyUser).Participation=="independent" && !LifeContact.Check(p,copyLife.BranchId,clone,copyUser).SameEnvironment &&
            !LifeContact.Check(p,clock,k,clone).SameEnvironment,"independent source, identity, new branch and environment");
        check(Read(db=>db.InitialRelations.Single(r=>r.BranchId==copyLife.BranchId).FromId==clone &&
            db.Disclosures.Single(r=>r.BranchId==copyLife.BranchId).ViewerId==Actor(copy,"医生") &&
            db.ProfileFragments.Where(f=>f.RevisionId==copyLife.CardRevisionId).All(f=>f.LocalOnly && f.ProviderId==null) &&
            !db.ChatThreads.Any(t=>t.BranchId==copyLife.BranchId)) && !g.Page(copy).Items.Any(),"clone mapped both ends, no service grants/chats");
        check(Read(db=>db.Visuals.Any(v=>v.InstanceId==clone && v.Avatar==image && v.SourceId!=null) &&
            db.AlbumItems.Any(x=>x.AssetId==image && db.Visuals.Any(v=>v.Id==x.VisualId && v.InstanceId==clone))) &&
            g.Page(copy).Room.Detail!.Members.Single(m=>m.Id==clone).Avatar==image,"independent image slots, shared asset and group avatar");
        var copyPlan=g.Cross("reuse",space,copyLife.BranchId);
        var forged=Draft("reuse",k,d);
        Reject(()=>g.PreviewCross(forged with {Members=[forged.Members[0] with {Pick=forged.Members[0].Pick with {Source=clone}},forged.Members[1]]}),
            "cross-branch instance rejected");
        Reject(()=>g.PreviewCross(forged with {Stamp=copyPlan.Stamp}),"foreign plan rejected");
        Reject(()=>g.OpenPrivate(new(Key(),a,clone,g.Page(a).Room.Detail!.Stamp,"伪造")),"wrong member private");
        Reject(()=>chat.Open(new(Key(),people.Read().Revision,Read(db=>db.CardRevisions.Find(Instance(k).CardRevisionId)!.CardId),
            "错误",WorldId:space,BranchId:branch,InstanceId:k,EnvironmentId:copyLife.EnvironmentId)),"private wrong environment");
        Reject(()=>people.Apply(new(Key(),people.Read().Revision,"identity",Id:me,Mode:"local",BranchId:clock,EnvironmentId:copyLife.EnvironmentId)),"other branch environment");
        people.Apply(new(Key(),people.Read().Revision,"instance",Id:clone,BranchId:copyLife.BranchId,Name:"副本骑士"));
        Identity("independent");
        check(Instance(k).Alias=="骑士" && Instance(clone).Alias=="副本骑士" && Instance(copyUser).Revision!=Instance(me).Revision &&
            g.Page(copy).Room.Detail!.Members.All(m=>m.PrivateId==null) && Actor(a,"女骑士")==k,"bidirectional changes isolated");
        WorldEdit(west,"edit","白塔新城");
        WorldEdit(west,"archive");
        Say(g,b,"SIDE-SECRET");
        check(g.Page(a).Room.Detail!.Members.Single(m=>m.Id==k).Residence!.Contains("白塔城") &&
            Json(g.Preview(b)).Contains("白塔城") && g.Page(copy).Room.Last==0,"source edit and archive do not rebind");
        var extra=Draft("reuse",girl,adult,third);
        var periods=g.OpenCross(Preview(extra));
        var both=g.Page(periods).Room.Detail!.Members.Where(x=>x.Label=="沈清霜").ToArray();
        var young=both.Single(x=>x.Period=="少女").Id;
        var older=both.Single(x=>x.Period=="成年").Id;
        var white=Actor(periods,"白夜");
        check(young!=older && LifeContact.Check(p,clock,young,older).SameEnvironment && Instance(young).EnvironmentId!=home,
            "same prototype periods in added environment");
        var one=Chat(periods,young,"少女沈清霜");
        var two=Chat(periods,older,"成年沈清霜");
        check(one!=two && chat.Page(one).Room.ActorId==young && chat.Page(two).Room.ActorId==older,"distinct private rooms");
        await ChatChecks.Wait(engine,chat.Send(ChatChecks.Say(chat,one,"PRIVATE-SECRET")).TurnId!.Value);
        check(chat.Page(one).Items.Length==2 && chat.Page(two).Items.Length==0,"private canary only in one period");
        GrantCard(young);
        var secret="PERIOD-SECRET";
        Tell(young,me,secret);
        Tell(young,white,secret);
        Say(g,periods,"BEFORE-SECRET");
        check(!Json(g.Preview(periods)).Contains(secret),"other period unaware");
        Tell(young,older,secret);
        check(Json(g.Preview(periods)).Contains(secret),"explicit all-viewer grant");
        Tell(young,older,"");
        Tell(young,me,"");
        var form=g.Options(periods).Form;
        var removed=form.Members.Single(m=>m.Source==older);
        void Remove()=>g.Change(g.Options(periods).Form with {OperationId=Key(),Members=g.Options(periods).Form.Members.Where(m=>m.Source!=older).ToArray()});
        void Rejoin()=>g.Change(g.Options(periods).Form with {OperationId=Key(),Members=[..g.Options(periods).Form.Members,removed]});
        Remove();
        Say(g,periods,"AWAY-SECRET");
        Rejoin();
        Say(g,periods,"现在听得见吗");
        check(!Json(g.Readable(periods,older)).Contains("SECRET") && !Json(g.ProfileFor(periods,young)).Contains("SECRET")
            && !Json(g.Preview(periods)).Contains("SECRET"),"new interval, revoked, card and request clean");
        check(!Json(g.List()).Contains("PRIVATE-SECRET") && !Json(g.Page(a)).Contains("SIDE-SECRET") &&
            !Json(g.Page(periods).Room).Contains("SECRET"),"other summaries and room projection clean");
        var response=Ask(g,periods);
        g.Respond(response);
        await g.Completion(response.OperationId).WaitAsync(Limit);
        check(both.All(m=>g.Page(periods).Items.Any(x=>x.SenderId==m.Id)) &&
            !Encoding.UTF8.GetString(wire.Requests.Last()).Contains("SECRET"),"two same names speak, serialized isolation");
        foreach(var scenario in new[]{"transport","identity","remove","revoke","archive","control","interrupt","copy"})
        {
            Say(g,periods,"再问一次");
            var cmd=Ask(g,periods);
            var count=Rows();
            var calls=wire.Requests.Count;
            using var release=new ManualResetEventSlim();
            var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Block(){reached.TrySetResult();release.Wait(Limit);}
            if(scenario=="transport")wire.Transport=Block;
            else gate=stage=>{if(stage=="committed-1")Block();};
            g.Respond(cmd);
            await reached.Task.WaitAsync(Limit);
            try
            {
                if(scenario=="transport" || scenario=="identity")Identity("remote");
                if(scenario=="remove")Remove();
                if(scenario=="revoke")Tell(young,white,"");
                if(scenario=="archive"){WorldEdit(space.Value,"archive");Reject(()=>Say(g,a,"拒绝"),"archived write");
                    Reject(()=>g.Preview(periods),"archived preview");WorldEdit(space.Value,"restore");}
                if(scenario=="control")
                {
                    Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='user' WHERE Id={young}"));
                    Writes.Run(p,db=>db.Database.ExecuteSqlInterpolated($"UPDATE Instances SET Control='agent' WHERE Id={young}"));
                }
                if(scenario=="interrupt")Say(g,periods,"等一等");
                if(scenario=="copy")
                {
                    var fresh=g.OpenCross(Preview(Draft("copy",k,d) with {Name="另一份生活"}));
                    check(!g.Page(fresh).Items.Any() && g.Page(fresh).Room.Detail!.Round==null,
                        "new copy does not inherit pending deliveries");
                }
            }
            finally {release.Set();}
            await g.Completion(cmd.OperationId).WaitAsync(Limit);
            gate=null;
            wire.Transport=null;
            using var again=new GroupChat(p);
            again.Recover();
            var prefix=scenario switch {"transport"=>0,"copy"=>3,_=>1};
            var progress=again.Page(periods).Room.Detail!.Round!;
            var end=Rows();
            check(progress.Delivered==prefix && progress.State==(scenario=="copy"?"done":"stale") && progress.Charge=="settled" &&
                wire.Requests.Count==calls+1 && end[19]==count[19]+1 && end[20]==count[20]+1 && end[21]==0 &&
                end[18]==count[18]+prefix+(scenario=="interrupt"?1:0),scenario+" expected deliveries "+prefix+", one transport/charge after recovery");
            if(scenario=="remove")Rejoin();
        }
        var picked=Draft("reuse",k,d);
        var next=Preview(picked);
        var other=Chat(b,d,"医生");
        Reject(()=>g.OpenCross(next),"new private invalidates shared impact preview");
        var explicitSecond=g.OpenCross(Preview(Draft("reuse",k,d)));
        check(explicitSecond!=b && !g.Page(explicitSecond).Items.Any() && Actor(explicitSecond,"骑士")==k,
            "fresh intent identical roster allowed");
        var privateCount=chat.Page(other).Items.Length;
        using(var release=new ManualResetEventSlim())
        {
            var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.Transport=()=>{reached.TrySetResult();release.Wait(Limit);};
            var sent=chat.Send(ChatChecks.Say(chat,other,"原空间私聊"));
            await reached.Task.WaitAsync(Limit);
            try
            {
                WorldEdit(space.Value,"archive");
                Reject(()=>g.Cross("reuse",space,clock),"cannot reuse archived target");
                Reject(()=>chat.Send(ChatChecks.Say(chat,priv,"不能发")),"private blocked while archived");
                WorldEdit(space.Value,"restore");
            }
            finally {release.Set();}
            await ChatChecks.Wait(engine,sent.TurnId!.Value);
            wire.Transport=null;
        }
        check(chat.Page(other).Items.Length==privateCount+1,"restore never revives stale private reply");
        Store.Initialize(p);
        using var reopened=new GroupChat(p);
        check(reopened.Page(periods).Room.Detail!.Members.Single(m=>m.Id==older).PrivateId==two &&
            reopened.Page(periods).Room.Detail!.Members.Single(m=>m.Id==young).PrivateId==one &&
            reopened.Page(a).Items.SequenceEqual(lines) && !reopened.Page(copy).Items.Any(),"cold reopen retained instance mapping and history");
        Backup.Verify(Backup.Create(p));
        check(true,"cross verified backup integrity and foreign keys");
    }
}
