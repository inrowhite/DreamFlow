using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using static ChatContextChecks;

static partial class GroupOnlineChecks
{
    static async Task Cross(Profile parent,Action<bool,string> check,List<object> trace)
    {
        using var s=new Scene(parent,"cross",check);
        var g=s.Groups;
        var people=s.People;
        var worlds=new Worlds(s.Profile);
        var west=worlds.Apply(new(Key(),"create",Name:"白塔城",Background:"WEST-HIDDEN")).WorldId;
        var east=worlds.Apply(new(Key(),"create",Name:"海州市",Rules:"EAST-HIDDEN")).WorldId;
        var proto=people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"女骑士",Text:"ORIGIN-HIDDEN"));
        Guid Card(Guid world,Guid source,string name)=>people.Apply(new(Key(),people.Read().Revision,
            "version",Id:source,WorldId:world,Name:name,Text:"BACKGROUND-HIDDEN"));
        var first=Card(west,proto,"女骑士");
        var second=Card(west,proto,"女骑士");
        var doctor=Card(east,people.Apply(new(Key(),people.Read().Revision,"prototype",Name:"医生")),"医生");
        Guid Open(CrossPlan plan,string path,Guid[] sources)
        {
            static CrossPick Pick(Guid? id,Guid? env,string label,string period)=>
                new(new(id,label,label=="女骑士"?"传音玉佩":"手机","MOTIVE-HIDDEN",false),env,
                    new(period,"仅能传递文字","STAY-HIDDEN","ATTITUDE-HIDDEN"));
            var seats=sources.Select((id,i)=>{
                var x=plan.People.Single(x=>x.Id==id);
                return Pick(id,x.Environment,x.Name,i==0?"见习":i==1?"成年":"实习");
            }).ToArray();
            var copy=path=="copy";
            var c=new CrossOpen(Key(),Key(),path,plan.WorldId,plan.BranchId,plan.Stamp,copy?"旧梦":"星桥",
                copy?"另一座城":"两座南门","文字接通","只交流",null,copy?"independent":plan.Mode,
                Pick(plan.Me.Source,null,"我","本人"),seats);
            return g.OpenCross(c with {Proof=g.PreviewCross(c)});
        }
        var id=Open(g.Cross("new"),"new",[first,second,doctor]);
        var roster=g.Page(id).Room.Detail!.Members;
        var young=roster.Single(x=>x.Period=="见习").Id;
        var old=roster.Single(x=>x.Period=="成年").Id;
        var other=roster.Single(x=>x.Label=="医生").Id;
        var user=roster.Single(x=>x.Mine).Id;
        CharacterInstance Subject()=>s.Read(db=>db.Instances.Find(young)!);
        var space=Subject().WorldId;
        var branch=Subject().BranchId;
        var origin=s.Read(db=>db.CardRevisions.Find(Subject().CardRevisionId)!.CardId);
        var revision=people.Read().Receivers.Single(r=>r.Id==s.Primary.Provider).Revision;
        people.Apply(new(Key(),people.Read().Revision,"edit",Id:origin,Name:"女骑士",Archive:new("normal",[
            new(null,"basic","CROSS-PUBLIC-HIDDEN","public",s.Primary.Provider,revision),
            new(null,"speech","COPY-GRANT/REMAINDER-HIDDEN","private",s.Primary.Provider,revision),
            new(null,"life","CROSS-LOCAL-HIDDEN","public")
        ],true,true)));
        var latest=people.Read().Revisions.First(r=>r.CardId==origin);
        people.Apply(new(Key(),people.Read().Revision,"apply",Id:origin,OtherId:latest.Id,Selected:[young]));
        var fragment=people.Read().Fragments.Single(f=>f.RevisionId==latest.Id && f.Visibility=="private");
        void Tell(Guid viewer,string text="COPY-GRANT")=>people.Apply(new(Key(),people.Read().Revision,
            "disclose",Id:young,OtherId:viewer,BranchId:branch,Mode:"confirm",FragmentId:fragment.Id,Text:text));
        var privateId=g.OpenPrivate(new(Key(),id,old,g.Page(id).Room.Detail!.Stamp,"成年骑士"));
        await ChatChecks.Wait(s.Demo,s.Chat.Send(ChatChecks.Say(s.Chat,privateId,"CROSS-PRIVATE-HIDDEN")).TurnId!.Value);
        Tell(user);
        Tell(other);
        s.Say(id,"约在哪一座南门？");
        var pre=s.Ask(id);
        check(!Json(pre).Contains("COPY-GRANT") && !Json(pre).Contains("HIDDEN") &&
            pre.Actors.Contains(old) && pre.Actors.Contains(young) && young!=old,
            "A23 same name, other period still lacks disclosure, remote public fact excluded");
        Tell(old);
        var enabled=s.Ask(id);
        s.Wire.Response=p=>Batch(p,3);
        await s.Execute(enabled,"A23 cross-world exact transport",inspect:p=>check(
            Json(p.Body).Contains("COPY-GRANT") && Json(p.Body).Contains("传音玉佩") && Json(p.Body).Contains("手机") &&
            Json(p.Body).Contains("白塔城") && Json(p.Body).Contains("海州市"),
            "only actual disclosure, both pinned environments and media"));
        check(g.Page(id).Items.Single(x=>x.SenderId==young).Origin!.Contains("见习") &&
            g.Page(id).Items.Single(x=>x.SenderId==old).Origin!.Contains("成年") &&
            !Json(g.Page(id)).Contains("HIDDEN"),"two distinct speaker IDs and visible periods");
        var saved=g.Options(id).Form.Members.Single(x=>x.Source==old);
        void Membership(bool include)
        {
            var form=g.Options(id).Form;
            g.Change(form with {OperationId=Key(),Members=include?[..form.Members,saved]:
                form.Members.Where(x=>x.Source!=old).ToArray()});
        }
        void Archive(string action)
        {
            var w=worlds.List().Single(w=>w.Id==space);
            worlds.Apply(new(Key(),action,space,w.Revision));
        }
        void Control(string mode)=>Writes.Run(s.Profile,db=>db.Database.ExecuteSqlInterpolated(
            $"UPDATE Instances SET Control={mode} WHERE Id={young}"));
        foreach(var scenario in new[]{"transport","copy","interrupt","stop","membership","identity","control","revoke","service","archive"})
        {
            s.Say(id,"请接话 "+scenario);
            var preview=s.Ask(id);
            var cmd=Command(preview);
            using var latch=new ManualResetEventSlim();
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int timeout=0;
            void Block()
            {
                entered.TrySetResult();
                if(!latch.Wait(Limit))Interlocked.Exchange(ref timeout,1);
            }
            if(scenario=="transport")s.Wire.Barrier=_=>{Block();return Task.CompletedTask;};
            else s.Gate=(stage,_)=>{if(stage=="committed-1")Block();};
            var sent=s.Execute(preview,"cross "+scenario,cmd);
            try
            {
                await Task.WhenAny(entered.Task,sent).WaitAsync(Limit);
                if(!entered.Task.IsCompleted){await sent;throw new Exception("barrier not reached "+scenario);}
                switch(scenario)
                {
                    case "copy":
                        var copy=Open(g.Cross("copy",space,branch),"copy",[young,old,other]);
                        check(g.Page(copy).Items.Length==0 && g.Page(copy).Room.Detail!.Round==null &&
                            g.Page(copy).Room.Detail!.Members.All(m=>m.PrivateId==null),"copy does not inherit active request or private room");
                        s.Say(copy,"副本请接话");
                        var cloned=s.Ask(copy,true);
                        check(!Json(cloned).Contains("COPY-GRANT") && cloned.Sequences.Length==0 &&
                            !cloned.Actors.Intersect(preview.Actors).Any(),"copy receives no prior service grant or history");
                        break;
                    case "transport":case "identity":
                        people.Apply(new(Key(),people.Read().Revision,"identity",Id:user,BranchId:branch,
                            Mode:scenario=="transport"?"independent":"remote"));
                        break;
                    case "interrupt":s.Say(id,"等等");break;
                    case "stop":g.Stop(new(id,cmd.OperationId));break;
                    case "membership":Membership(false);Membership(true);break;
                    case "control":Control("user");Control("agent");break;
                    case "revoke":Tell(old,"");Tell(old);break;
                    case "service":g.Revoke(id);break;
                    case "archive":
                        Archive("archive");
                        s.Refuse(()=>s.Say(id,"已经归档"),"archived target refuses posting");
                        Archive("restore");
                        break;
                }
            }
            finally
            {
                latch.Set();
                await sent.WaitAsync(Limit);
                s.Wire.Barrier=null;
                s.Gate=null;
            }
            var expected=scenario switch {"transport"=>0,"copy"=>3,_=>1};
            var state=scenario switch {"stop"=>"stopped","copy"=>"done",_=>"stale"};
            g.Recover();
            check(timeout==0 && s.Last(id).Delivered==expected && s.Last(id).State==state &&
                s.Read(db=>db.GroupDeliveries.Count(d=>d.RoundId==cmd.OperationId)==expected),
                "A29 after completion and recovery "+scenario+" prefix "+expected);
        }
        s.Save(trace,"cross-world permissions");
    }
}
