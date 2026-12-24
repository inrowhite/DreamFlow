using System.Net;
using System.Text.Json;
using DreamFlow.Core;
using SkiaSharp;

static class CreationChecks
{
    static readonly string[] All=["name",..CharacterProfiles.Sections];
    internal static DraftEdit New(string level="normal") => new(Guid.NewGuid(),Guid.Empty,"person",null,null,
        new("","外冷内热的女剑仙",Archive:new(level,CharacterProfiles.Sections.Select(k=>new FragmentInput(null,k,"")).ToArray())));
    internal static CreationInput Input(DraftEdit d,params string[] keys) => new(d.Id,d.Revision,
        keys.Length==0?CallPurpose.CreateCharacter:CallPurpose.ReviseCharacter,"character",Agents.Demo,keys.Length==0?All:keys,[]);
    static DraftEdit Adopt(CreationStudio studio,DraftEdit d,Execution job,params string[] keys) =>
        studio.Decide(new(d.Id,d.Revision,job.ResultId,keys));
    static Execution Send(CreationStudio studio,CreationInput input) => studio.Start(new(studio.Preview(input).Id,true,true));

    internal sealed class Wire : HttpMessageHandler
    {
        public string Reply="""{"history":"雪夜同行","name":"越界改名","bad":"丢弃"}""";
        public string Finish="stop";
        public bool Reasoning;
        public int Count;
        public string Body="",Address="";
        public TaskCompletionSource? Gate;
        public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Mode="";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Count++;
            Body=await request.Content!.ReadAsStringAsync(token);
            Address=request.RequestUri!.AbsoluteUri;
            if(request.Headers.Authorization?.Parameter!="fixture-secret" || request.Method!=HttpMethod.Post)
                throw new Exception("unexpected transport");
            var gate=Gate;
            var reply=Reply;
            Started.TrySetResult();
            if(gate!=null) await gate.Task.WaitAsync(TimeSpan.FromSeconds(10),token);
            if(Mode=="timeout") throw new OperationCanceledException();
            object message=Reasoning?new {reasoning_content="internal-reasoning"}:new {content=reply};
            string json=JsonSerializer.Serialize(new {choices=new[]{new {message,finish_reason=Finish}},
                usage=new {prompt_tokens=50,completion_tokens=32}});
            return new(HttpStatusCode.OK){Content=new StringContent(json)};
        }
    }

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        void Reject(Action act,string name)
        {
            try {act();throw new Exception(name);}
            catch(CatalogError){check(true,name);}
        }
        var p=new Profile(Path.Combine(parent.Root,"creative"));
        Store.Initialize(p);
        using var wire=new Wire();
        using var demo=new ModelCallExecutor(p,new MockCompletions());
        using var live=new ModelCallExecutor(p,new OnlineCompletions(p,(_,_)=>"fixture-secret",wire));
        var studio=new CreationStudio(demo,live);
        var people=new People(p);
        var worlds=new Worlds(p);
        RecoveryChecks(p,studio,check);
        var extra=new FragmentInput(null,"history","第二段留在原处","author");
        var beforeFill=studio.Write(New() with {Content=new("沈清霜","只改背景",Archive:new("normal",
            [new(null,"basic","守渡人"),new(null,"history","师姐曾救过她。","private"),extra],true,true))});
        var replacement=Send(studio,Input(beforeFill,"history","name"));
        await replacement.Finished;
        var originalJob=studio.Results(beforeFill.Id).Single();
        check(originalJob.NotShared!.Contains("history"),"review retains keys omitted from reference");
        check(studio.Links().Contains(new DraftLink(beforeFill.Id,originalJob.TaskId,"person")),"active ledger link matches draft and task");
        var written=Adopt(studio,beforeFill,replacement,"history","name");
        var undo=new UndoFill(beforeFill.Id,written.Revision,replacement.ResultId,[new("history","师姐曾救过她。"),new("name","沈清霜")]);
        Reject(()=>studio.Undo(undo with {ResultId=Guid.NewGuid()}),"undo binds result");
        Reject(()=>studio.Undo(undo with {Items=[new("history","不同的文字")]}),"undo binds exact prior text and batch");
        Reject(()=>new CreationStudio(demo,live).Undo(undo),"undo not persisted between sessions");
        var restored=studio.Undo(undo);
        check(restored.Content.Name=="沈清霜" && restored.Content.Text("history")=="师姐曾救过她。" &&
            restored.Content.Archive is {ConfirmKnowledge:false,ConfirmService:false} restoredArchive &&
            restoredArchive.Fragments[1] is {Visibility:"unclassified",ProviderId:null} && restoredArchive.Fragments[2]==extra,
            "undo restores first text only without reviving permissions");
        check(studio.Results(beforeFill.Id).Single() is {Billing:"settled",Items.Length:0,Accepted.Length:2},
            "undo cannot reopen consumed result or billing");
        Reject(()=>studio.Undo(undo),"cannot undo twice");
        studio.Close(new(restored.Id,restored.Revision),false);
        check(!studio.Links().Any(l=>l.Id==restored.Id),"closed draft leaves no ledger link");
        static string Prompt(CreationPreview preview) =>
            preview.Payload.GetProperty("messages")[0].GetProperty("content").GetString()!;
        foreach(var level in new[]{"extra","normal","major","core"})
        {
            var d=studio.Write(New(level));
            var input=Input(d);
            var partialPrompt=Prompt(studio.Preview(Input(d,"history")));
            var speechPrompt=Prompt(studio.Preview(Input(d,"speech")));
            var ideasPrompt=Prompt(studio.Preview(input with {Purpose=CallPurpose.Directions,Keys=[]}));
            var preview=studio.Preview(input);
            var profilePrompt=Prompt(preview);
            check(profilePrompt.Contains("可见后果") && profilePrompt.Contains("长期目标") &&
                !profilePrompt.Contains("例外彼此相容"),"event and goal guidance "+level);
            check(profilePrompt.Contains("指定的双方放在同一场景")==(level=="core") &&
                profilePrompt.Contains("原目标完成后")==(level=="core") && !partialPrompt.Contains("belief 写清"),
                "independent goal and exact choice require writable core history and belief "+level);
            check(profilePrompt.Contains("每项仅一句短句")==(level=="extra") &&
                partialPrompt.Contains("现场动作")==(level=="extra") && !speechPrompt.Contains("现场动作") &&
                !ideasPrompt.Contains("现场动作") && !speechPrompt.Contains("同一场景") && !ideasPrompt.Contains("同一场景"),
                "one-scene extra stays compact and scoped to archive edits "+level);
            var job=studio.Start(new(preview.Id,true,true));
            await job.Finished;
            Reject(()=>studio.Start(new(preview.Id,true,true)),"single preview consumption "+level);
            var r=studio.Results(d.Id).Single();
            check(r.Items.Length==8 && r.Items.All(x=>x.State=="ready") && r.Billing=="settled" &&
                preview.Quote.Request.Output>512 && d.Content.Name=="" && people.Read().Cards.Length==0,"direct creation "+level);
            var updated=Adopt(studio,d,job,All);
            check(updated.Content.Archive!.Level==level && updated.Content.Archive.Fragments.All(f=>f.Visibility=="unclassified" &&
                f.ProviderId==null && f.Text.Length>0) && Adopt(studio,d,job,All).Revision==updated.Revision,"accept all without granting "+level);
            studio.Close(new(d.Id,updated.Revision),false);
        }
        var core=New("core");
        core=studio.Write(core with {Content=core.Content.Replace("belief","已有目标")});
        var coreFill=studio.Preview(Input(core) with {Blanks=true});
        check(coreFill.Keys.Contains("history") && !coreFill.Keys.Contains("belief") &&
            !Prompt(coreFill).Contains("belief 写清") && Prompt(coreFill).Contains("因此放弃了什么"),
            "core blank mode keeps existing beliefs out of the prompt instructions");
        studio.Close(new(core.Id,core.Revision),false);
        var draft=studio.Write(New());
        check(!Prompt(studio.Preview(Input(draft,"speech"))).Contains("实际行动和可见后果") &&
            Prompt(studio.Preview(Input(draft,"history"))).Contains("实际行动和可见后果"),
            "only writable history prompts for an event, never speech alone");
        var directionPreview=studio.Preview(Input(draft) with {Purpose=CallPurpose.Directions,Keys=[]});
        check(!Prompt(directionPreview).Contains("实际行动和可见后果"),"direction ideas stay open");
        var paths=studio.Start(new(directionPreview.Id,true,true));
        await paths.Finished;
        var choices=studio.Results(draft.Id).Single().Items;
        draft=Adopt(studio,draft,paths,"a","c");
        check(choices.Length==3 && draft.Content.Focus.Contains(choices[0].After) && draft.Content.Focus.Contains(choices[2].After) &&
            !draft.Content.Focus.Contains(choices[1].After),"one task three directions and selective fusion");
        var history=studio.Results(draft.Id).Single();
        check(history.Items.Select(i=>i.After).SequenceEqual(choices.Select(i=>i.After)) &&
            history.Items.All(i=>i.State=="ready") && history.Accepted.SequenceEqual(["a","c"]),
            "direction history retains all three original options after selection");
        CreationDecision Pick(DraftEdit d,Execution job,params string[] keys) =>
            new(d.Id,d.Revision,job.ResultId,keys,ReplaceDirection:true);
        var stalePick=Pick(draft,paths,"b");
        draft=studio.Write(draft with {Content=draft.Content with {Focus="手改方向"}});
        Reject(()=>studio.Decide(stalePick),"stale reselection cannot overwrite edits");
        Reject(()=>Adopt(studio,draft,paths,"b"),"replacing a direction requires explicit action");
        var replace=Pick(draft,paths,"b");
        draft=studio.Decide(replace);
        check(draft.Content.Focus==choices[1].After && studio.Decide(replace).Revision==draft.Revision,
            "reselection replay is idempotent");
        draft=studio.Decide(Pick(draft,paths,"a","b"));
        var again=new CreationStudio(demo,live).Results(draft.Id).Single();
        check(again.Accepted.SequenceEqual(["a","b"]) && again.Amount==history.Amount &&
            draft.Content.Focus==choices[0].After+"\n"+choices[1].After,"refusion uses original texts without another charge");
        draft=studio.Write(draft with {Content=draft.Content.Replace("basic","保留手稿") with {Idea="加一段旅途",Focus=draft.Content.Focus+"。重写结局"}});
        var blanks=studio.Preview(Input(draft) with {Blanks=true});
        check(!blanks.Keys.Contains("basic") && blanks.Payload.GetProperty("messages")[1].GetProperty("content").GetString()!.Contains("重写结局"),
            "follow-up uses edited selection and excludes written fields from blank mode");
        var fill=studio.Start(new(blanks.Id,true,true));
        await fill.Finished;
        var picked=Adopt(studio,draft,fill,"history");
        picked=studio.Write(picked with {Content=picked.Content.Replace("history","采用后手写")});
        Reject(()=>studio.Undo(new(picked.Id,picked.Revision,fill.ResultId,[new("history","")])),
            "newer manual edit cannot be undone with a substituted revision");
        var resumed=new CreationStudio(demo,live).Read(draft.Id);
        check(resumed.Content.Text("history")=="采用后手写" && Adopt(studio,draft,fill,"history").Revision==picked.Revision,
            "reopen and duplicate acceptance preserve later edits");
        var more=Adopt(studio,picked,fill,"personality","name");
        check(more.Content.Text("basic")=="保留手稿" && more.Content.Text("history")=="采用后手写","later group only");
        var remaining=studio.Preview(Input(more) with {Blanks=true});
        check(!remaining.Keys.Contains("history") && !Prompt(remaining).Contains("实际行动和可见后果"),
            "blank mode keeps written history out of the event guidance");
        var save=new DraftKey(more.Id,more.Revision);
        Reject(()=>studio.Close(save with {UseIdea=true},true),"idea cannot override a populated manuscript");
        var card=studio.Close(save,true);
        check(!File.Exists(CallJournal.FileName(p,paths.TaskId)) && !people.Read().Fragments.Any(f=>f.Text==more.Content.Idea),
            "formal save clears direction copy and never appends the prompt to filled sections");
        check(studio.Close(save,true)==card && people.Read().Cards.Length==1 && worlds.List().Length==0,"formal save replay creates one prototype only");
        var world=studio.Write(new(Guid.NewGuid(),Guid.Empty,"world",null,null,new("","灵气枯竭")));
        var init=new CreationInput(world.Id,world.Revision,CallPurpose.InitializeWorld,"world",Agents.Demo,["name","background","rules"],[]);
        var namePrompt=Prompt(studio.Preview(init with {Keys=["name"]}));
        var worldPreview=studio.Preview(init);
        check(Prompt(worldPreview).Contains("例外彼此相容") && !Prompt(worldPreview).Contains("实际行动和可见后果") &&
            !namePrompt.Contains("例外彼此相容"),"world constraints and exception guidance follow writable rules");
        var planWorld=studio.Start(new(worldPreview.Id,true,true));
        await planWorld.Finished;
        studio.Close(new(world.Id,world.Revision),false);
        check(worlds.List().Length==0 && people.Read().Cards.Length==1,"abandoned generated world has no effects");
        world=studio.Write(world with {Id=Guid.NewGuid(),Revision=Guid.Empty});
        var create=Send(studio,init with {Id=world.Id,Revision=world.Revision});
        await create.Finished;
        world=Adopt(studio,world,create,init.Keys);
        world=studio.Write(world with {Content=world.Content with {Name="潮汐志"}});
        var wid=studio.Close(new(world.Id,world.Revision),true);
        check(studio.Close(new(world.Id,world.Revision),true)==wid && worlds.List().Single() is {Branches.Length:0,Settings.Name:"潮汐志"} &&
            people.Read().Instances.Length==0,"world changes only after save, no implicit characters or branches");

        var bid=worlds.Apply(new(Guid.NewGuid(),"branch",wid,worlds.List().Single().Revision,Name:"原始",Purpose:"creation")).BranchId;
        var copy=people.Apply(new(Guid.NewGuid(),people.Read().Revision,"version",card,wid,Name:"同名"));
        var pin=people.Apply(new(Guid.NewGuid(),people.Read().Revision,"place",copy,BranchId:bid));
        var data=people.Read();
        var version=data.Revisions.First(r=>r.CardId==copy);
        var content=new Manuscript(version.Name,"补足背景",Archive:new(version.Level,data.Fragments.Where(f=>f.RevisionId==version.Id)
            .Select(f=>new FragmentInput(f.Id,f.Section,f.Text,f.Visibility,f.ProviderId,f.ProviderRevision)).ToArray()));
        var edit=studio.Write(new(Guid.NewGuid(),Guid.Empty,"person",copy,version.Id,content));
        var other=studio.Write(edit with {Id=Guid.NewGuid(),Revision=Guid.Empty});
        var secondWorld=worlds.Apply(new(Guid.NewGuid(),"create",Name:"另一个故事")).WorldId;
        Reject(()=>studio.Preview(Input(edit,"history") with {WorldId=secondWorld}),"world card cannot cross world to read another story");
        var revision=Send(studio,Input(edit,"history") with {WorldId=wid});
        await revision.Finished;
        Reject(()=>Adopt(studio,other,revision,"history"),"same name draft cannot steal suggestion");
        edit=Adopt(studio,edit,revision,"history");
        var rival=Send(studio,Input(other,"history"));
        await rival.Finished;
        var rivalText=other.Content.Text("history");
        other=Adopt(studio,other,rival,"history");
        studio.Close(new(edit.Id,edit.Revision),true);
        Reject(()=>studio.Undo(new(other.Id,other.Revision,rival.ResultId,[new("history",rivalText)])),
            "undo rechecks formal revision inside transaction");
        studio.Close(new(edit.Id,edit.Revision),true);
        Reject(()=>studio.Close(new(other.Id,other.Revision),true),"second draft cannot replace newer formal version");
        using(var db=new Store(p.Database))
            check(db.Instances.Find(pin)!.CardRevisionId==version.Id && db.CardRevisions.Count(r=>r.CardId==copy)==2 &&
                db.CardRevisions.Count(r=>r.CardId==card)==1,"editing one world card keeps prototype and pinned instance");

        var images=new Images(p);
        using var bitmap=new SKBitmap(16,16);
        bitmap.Erase(SKColors.Orchid);
        using var png=bitmap.Encode(SKEncodedImageFormat.Png,100);
        var image=await images.Import(new MemoryStream(png.ToArray()));
        var art=studio.Write(New() with {Content=New().Content with {Portrait=image.Id,Avatar=image.Id}});
        check(!images.Review().Contains(image.Id),"active image draft omitted from unused list");
        Reject(()=>images.RemoveUnused(image.Id),"cleanup rechecks reference after earlier unused scan");
        var pictureJob=Send(studio,Input(art,"name"));
        await pictureJob.Finished;
        art=Adopt(studio,art,pictureJob,"name");
        check(art.Content.Avatar==image.Id && !images.Review().Contains(image.Id),"acceptance preserves avatar and portrait");
        studio.Close(new(art.Id,art.Revision),false);
        check(images.Review().Contains(image.Id),"discard releases only draft reference");
        var art2=studio.Write(art with {Id=Guid.NewGuid(),Revision=Guid.Empty});
        var art3=studio.Write(art with {Id=Guid.NewGuid(),Revision=Guid.Empty});
        Reject(()=>studio.Close(new(art2.Id,art2.Revision),true),"portrait and name cannot silently discard the idea");
        studio.Close(new(art2.Id,art2.Revision,UseIdea:true),true);
        studio.Close(new(art3.Id,art3.Revision),false);
        Reject(()=>images.RemoveUnused(image.Id),"formal history protects shared picture after discard");
        foreach(string name in new[]{"","渡口学徒"})
        {
            var seed=studio.Write(New() with {Content=new(name,"  学徒\n帮人摆渡  ",Archive:new("extra",
                [new(null,"basic","","public",Guid.NewGuid(),Guid.NewGuid())]))});
            var key=new DraftKey(seed.Id,seed.Revision);
            Reject(()=>studio.Close(key,true),"empty archive requires idea confirmation "+name);
            check(studio.Read(seed.Id).Content.Idea==seed.Content.Idea,"return to intact idea draft "+name);
            var confirm=key with {UseIdea=true};
            var saved=studio.Close(confirm,true);
            var roster=people.Read();
            var rev=roster.Revisions.Single(r=>r.CardId==saved);
            var basic=roster.Fragments.Single(f=>f.RevisionId==rev.Id);
            check(studio.Close(confirm,true)==saved && rev.Name==(name==""?"未命名角色":name) &&
                basic is {Section:"basic",Visibility:"unclassified",LocalOnly:true,ProviderId:null,ProviderRevision:null} &&
                basic.Text==seed.Content.Idea,"idea save is local, verbatim and replayable "+name);
        }
        var shortLived=studio.Write(New());
        var temporary=Send(studio,Input(shortLived) with {Purpose=CallPurpose.Directions,Keys=[]});
        await temporary.Finished;
        shortLived=Adopt(studio,shortLived,temporary,"a");
        var file=CallJournal.FileName(p,temporary.TaskId);
        File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-25));
        check(studio.Results(shortLived.Id).Single() is {Items.Length:0,Accepted.Length:1} expired &&
            expired.Notice.Contains("过期"),"expired direction copy retains selection summary only");
        Reject(()=>studio.Decide(Pick(shortLived,temporary,"b")),"expired direction cannot replace current text");
        studio.Close(new(shortLived.Id,shortLived.Revision),false);
        check(!File.Exists(file),"discard cleans selected direction history");

        var target=ExecutorChecks.Provider(p,"creative");
        var receiver=Writes.Run(p,db=>{
            var row=db.Providers.Find(target.Provider)!;
            db.Entry(row).CurrentValues.SetValues(row with {Credential=Guid.NewGuid()});
            return row.Revision;
        });
        live.Ledger.Configure(new(Guid.Empty,"CNY",null,2,5,0,0));
        var raw=New().Content with {Name="不选姓名",Avatar=image.Id,Portrait=image.Id,Archive=new("major",[
            new(null,"basic","LOCAL","public"),new(null,"basic","MIXED","mixed",target.Provider,receiver),
            new(null,"basic","UNCLASSIFIED","unclassified",target.Provider,receiver),
            new(null,"basic","SECRET","private"),new(null,"personality","作者准许的反差","author",target.Provider,receiver),
            new(null,"history","未获授权的背景","author"),new(null,"life","起居随笔")],true,true)};
        var story=studio.Write(New() with {Content=raw});
        CreationInput Request() => Input(story,"history") with {Target=target,References=["basic","personality"],WorldId=wid};
        var preview1=studio.Preview(Request());
        Reject(()=>studio.Start(new(preview1.Id,false,true)),"online explicit approval required");
        Reject(()=>studio.Start(new(preview1.Id,true,false)),"above threshold confirmation required");
        var task=studio.Start(new(preview1.Id,true,true));
        await task.Finished;
        var json=JsonDocument.Parse(wire.Body).RootElement;
        string prompt=string.Join("",json.GetProperty("messages").EnumerateArray().Select(x=>x.GetProperty("content").GetString()));
        check(JsonElement.DeepEquals(preview1.Payload,json) && preview1.Quote.ProviderRevision==receiver &&
            wire.Address==preview1.Address+"/chat/completions" && json.GetProperty("model").GetString()==target.Model &&
            json.GetProperty("max_tokens").GetInt32()==preview1.Quote.Request.Output && wire.Count==1 && preview1.Omitted==4 && preview1.NotShared.SequenceEqual(["history"]),
            "JR-A3-004 final HTTP equals preview including address model parameters and every message");
        check(prompt.Contains("作者准许的反差") && prompt.Contains("潮汐志") &&
            !new[]{"SECRET","LOCAL","MIXED","UNCLASSIFIED","不选姓名","未获授权的背景","起居随笔","providerId","visibility","image",
                "fragment","fixture-secret",target.Provider.ToString(),receiver.ToString(),image.Id.ToString(),story.Id.ToString(),wid.ToString()}.Any(prompt.Contains),
            "HTTP contains only selected authorized author materials and world, no IDs images private data or audit metadata");
        check(studio.Results(story.Id).Single() is {Items.Length:1,Notice.Length:>0,Billing:"settled"},"unexpected fields isolated");
        Reject(()=>Adopt(studio,story,task,"name"),"program rejects out-of-scope acceptance");
        story=Adopt(studio,story,task,"history");
        check(story.Content.Name==raw.Name && story.Content.Text("history")=="雪夜同行" &&
            story.Content.Archive!.Fragments[5] is {Visibility:"unclassified",ProviderId:null},"authorized read grants no write or inherited authorization");

        var revoked=studio.Preview(Request());
        story=studio.Write(story with {Content=story.Content.Replace("personality","撤销授权")});
        Reject(()=>studio.Start(new(revoked.Id,true,true)),"revoked draft permission invalidates old approval");
        check(wire.Count==1,"revocation before dispatch sends nothing");
        story=studio.Write(story with {Content=raw});
        wire.Gate=new();wire.Started=new();
        var slow=Send(studio,Request());
        await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var release=wire.Gate;wire.Gate=null;
        wire.Reply="""{"history":"较新建议"}""";
        var fast=Send(studio,Request());
        await fast.Finished;
        story=Adopt(studio,story,fast,"history");
        release.SetResult();
        await slow.Finished;
        Reject(()=>Adopt(studio,story,slow,"history"),"out-of-order older result cannot overwrite group");
        check(studio.Results(story.Id).Single(x=>x.TaskId==slow.TaskId).Items.Single() is {State:"conflict",Original:"未获授权的背景",Before:"较新建议"},"same group conflict displayed");
        wire.Gate=new();wire.Started=new();
        wire.Reply="""{"history":"另一份建议"}""";
        var unrelated=Send(studio,Request());
        await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        story=studio.Write(story with {Content=story.Content.Replace("life","正在手写的日常") with {Name="手改姓名"}});
        wire.Gate.SetResult();await unrelated.Finished;
        story=Adopt(studio,story,unrelated,"history");
        check(story.Content.Name=="手改姓名" && story.Content.Text("life")=="正在手写的日常","untouched sections and unreferenced name survive late result");
        wire.Gate=new();wire.Started=new();
        var stale=Send(studio,Request());
        await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        story=studio.Write(story with {Content=story.Content.Replace("personality","已修改实际来源")});
        wire.Gate.SetResult();await stale.Finished;
        check(live.Store.Read(stale.TaskId) is {Task.ResultState:"stale",Charge.State:"settled"},"changed reference blocks candidate but keeps cost");
        wire.Gate=null;
        foreach(var invalid in new[]{"""{"history":""}""","""{"history":"A","history":"B"}""","""{"history":1}""","""{"name":"X"}""","not json","length","reasoning"})
        {
            wire.Reply=invalid=="length"?"""{"history":"部分"}""":invalid;
            wire.Finish=invalid=="length"?"length":"stop";
            wire.Reasoning=invalid=="reasoning";
            var bad=Send(studio,Request());await bad.Finished;
            check(live.Store.Read(bad.TaskId) is {Task.ResultState:"draft",Charge.State:"settled"} &&
                studio.Results(story.Id).Single(x=>x.TaskId==bad.TaskId).Notice!="" && studio.Read(story.Id).Revision==story.Revision,
                "invalid output preserves draft and usage "+invalid);
        }
        wire.Reasoning=false;wire.Mode="timeout";
        var timeout=Send(studio,Request());await timeout.Finished;
        check(live.Store.Read(timeout.TaskId).Charge.State=="pending","timeout remains pending");
        wire.Mode="";wire.Gate=new();wire.Started=new();
        var stop=Send(studio,Request());
        await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        studio.Stop(story.Id,stop.TaskId);await stop.Finished;
        check(live.Store.Read(stop.TaskId) is {Charge.State:"pending",Receipt.Outcome:"已取消"},"stop after dispatch never releases unknown usage");
        wire.Gate=null;wire.Reply="""{"history":"好建议"}""";
        var damaged=Send(studio,Request());await damaged.Finished;
        File.WriteAllText(CallJournal.FileName(p,damaged.TaskId),"damaged");
        Reject(()=>Adopt(studio,story,damaged,"history"),"corrupt temporary body blocked on group adoption");
        var discard=Send(studio,Request());await discard.Finished;
        var paid=live.Store.Read(discard.TaskId).Charge;
        studio.Decide(new(story.Id,story.Revision,discard.ResultId,[],true));
        check(live.Store.Read(discard.TaskId).Charge==paid && paid.Amount>0,"decline retains exact charge");
        var suggested=studio.Write(New() with {Content=New().Content with {Archive=new("normal",[
            new(null,"basic","允许使用的来源","author",target.Provider,receiver),new(null,"life","仅本地")],ConfirmService:true)}});
        var use=Input(suggested,"history") with {Target=target,References=["basic"]};
        var original=Send(studio,use);
        await original.Finished;
        var revokedDraft=studio.Write(suggested with {Content=suggested.Content.Replace("basic","仅本地")});
        suggested=studio.Write(suggested with {Revision=revokedDraft.Revision});
        Reject(()=>Adopt(studio,suggested,original,"history"),"regrant after revocation cannot resurrect old approval");
        async Task<Execution> VerifyPayload(CreationInput input,string reply)
        {
            wire.Reply=reply;
            var before=wire.Count;
            var preview=studio.Preview(input);
            var action=studio.Start(new(preview.Id,true,true));
            await action.Finished;
            check(wire.Count==before+1 && wire.Address==preview.Address+"/chat/completions" &&
                JsonElement.DeepEquals(preview.Payload,JsonDocument.Parse(wire.Body).RootElement) &&
                live.Store.Read(action.TaskId).Task.ResultState=="candidate","final HTTP and candidate "+input.Purpose);
            return action;
        }
        var options=await VerifyPayload(use with {Revision=suggested.Revision,Purpose=CallPurpose.Directions,Keys=[]},
            """{"a":"渡口","b":"药铺","c":"山门"}""");
        suggested=Adopt(studio,suggested,options,"a");
        var refine=await VerifyPayload(Input(suggested) with {Target=target,Purpose=CallPurpose.Directions,Keys=[]},
            """{"a":"春渡","b":"晚渡","c":"夜渡"}""");
        suggested=Adopt(studio,suggested,refine,"b");
        var count=wire.Count;
        suggested=studio.Decide(Pick(suggested,options,"c"));
        suggested=studio.Decide(Pick(suggested,refine,"a","c"));
        check(suggested.Content.Focus=="春渡\n夜渡" && wire.Count==count,"revisit two paid rounds without resending");
        await VerifyPayload(Input(suggested) with {Target=target},"""{"basic":"掌灯人"}""");
        Reject(()=>studio.Preview(Input(suggested)),"selected direction cannot change service without clearing");
        var granted=suggested.Content;
        suggested=studio.Write(suggested with {Content=suggested.Content.Replace("basic","收回服务授权")});
        Reject(()=>studio.Preview(Input(suggested) with {Target=target}),"refined direction rechecks all ancestral grants");
        suggested=studio.Write(suggested with {Content=granted});
        var disabled=studio.Results(suggested.Id).Single(j=>j.TaskId==refine.TaskId);
        check(disabled.Items.Length==3 && disabled.Items.All(i=>i.State=="readonly"),"revocation leaves read-only direction history");
        Reject(()=>studio.Decide(Pick(suggested,refine,"a")),"restoring a grant cannot revive a child direction");
        Reject(()=>studio.Decide(Pick(suggested,options,"b")),"restoring a grant cannot revive the original direction");
        var newWorld=studio.Write(new(Guid.NewGuid(),Guid.Empty,"world",null,null,new("","灵脉潮汐")));
        await VerifyPayload(init with {Id=newWorld.Id,Revision=newWorld.Revision,Target=target},
            """{"name":"灵脉潮汐","background":"九州潮落","rules":"潮落时现出石桥"}""");
        // 真正阻塞回包。第一笔等待期间修改姓名和背景，另一笔独立采纳日常。
        var concurrent=studio.Write(New());
        wire.Gate=new();wire.Started=new();
        wire.Reply="""{"name":"旧姓名","history":"旧经历","speech":"先问渡资"}""";
        var blocked=Send(studio,Input(concurrent,"name","history","speech") with {Target=target});
        await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var unblock=wire.Gate;wire.Gate=null;
        concurrent=studio.Write(concurrent with {Content=concurrent.Content.Replace("history","手写经历") with {Name="手写姓名"}});
        wire.Reply="""{"life":"晨起扫雪"}""";
        var independent=Send(studio,Input(concurrent,"life") with {Target=target});
        await independent.Finished;
        concurrent=Adopt(studio,concurrent,independent,"life");
        unblock.SetResult();await blocked.Finished;
        var diff=studio.Results(concurrent.Id).Single(j=>j.TaskId==blocked.TaskId).Items;
        check(diff.Count(i=>i.State=="conflict" && i.Key is "name" or "history")==2 &&
            diff.Single(i=>i.Key=="speech").State=="ready","in-flight manual changes conflict only on touched targets");
        Reject(()=>Adopt(studio,concurrent,blocked,"history","speech"),"mixed conflicted batch changes nothing");
        var unchanged=studio.Read(concurrent.Id);
        check(unchanged.Revision==concurrent.Revision && unchanged.Content.Text("speech")=="","conflicted batch is atomic");
        concurrent=Adopt(studio,concurrent,blocked,"speech");
        check(concurrent.Content.Name=="手写姓名" && concurrent.Content.Text("history")=="手写经历" &&
            concurrent.Content.Text("life")=="晨起扫雪" && concurrent.Content.Text("speech")=="先问渡资",
            "out-of-order independent task and hand edits both survive");
        var old=studio.Preview(Request());
        Writes.Run(p,db=>db.Entry(db.Providers.Find(target.Provider)!).Property(x=>x.Revision).CurrentValue=Guid.NewGuid());
        Reject(()=>studio.Start(new(old.Id,true,true)),"provider revision invalidates authorization");
        wire.Gate=new();wire.Started=new();
        story=studio.Write(story with {Content=New().Content with {Name="手写姓名"}});
        wire.Reply="""{"history":"迟到的回应"}""";
        var late=Send(studio,Request());
        await wire.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        studio.Close(new(story.Id,story.Revision,UseIdea:true),true);
        wire.Gate.SetResult();await late.Finished;
        check(live.Store.Read(late.TaskId) is {Task.ResultState:"stale",Charge.State:"settled"},"save before completion invalidates suggestion only");
        var budget=live.Ledger.Capture().Budget;
        live.Ledger.Configure(budget with {Daily=0});
        Reject(()=>Send(studio,Input(studio.Write(New()),"history") with {Target=target}),"budget blocks creative request");
    }

    static void RecoveryChecks(Profile p,CreationStudio studio,Action<bool,string> check)
    {
        var d=New();
        var copies=new DraftJournal(p,creation:true);
        var note=new DraftJournal(p);
        var limit=TimeSpan.FromSeconds(2);
        string Snapshot(string text)=>JsonSerializer.Serialize(new Dictionary<string,string>{
            ["id"]=d.Id.ToString(),["revision"]=d.Revision.ToString(),["kind"]=d.Kind,["灵感"]=text});
        note.Queue("""{"0//":"另一个窗口"}""");
        copies.Queue(Snapshot("首字"));
        copies.Queue(Snapshot("最后一次输入"));
        check(copies.Flush(limit) && note.Flush(limit) && DraftJournal.ReadCreation(p).Single().Texts.Single().Value=="最后一次输入"
            && DraftJournal.Read(p).Single().Texts.Single().Value=="另一个窗口","unsaved new creation and sidebar journals are isolated");
        d=studio.Write(d);
        copies.Queue(Snapshot("在途输入"));
        check(copies.Flush(limit),"flush creation independently of HTTP");
        d=studio.Write(d with {Content=d.Content with {Idea="较新稿件"}});
        var previous=DraftJournal.ReadCreation(p).Single();
        check(previous.DraftId==d.Id && previous.Newer && previous.Texts["灵感"]=="在途输入" &&
            studio.Read(d.Id).Content.Idea=="较新稿件","old recovery copy cannot overwrite a newer draft");
        var window=new DraftJournal(p,creation:true);
        window.Queue(Snapshot("重建窗口"));
        window.Queue("null");
        check(window.Flush(limit) && DraftJournal.ReadCreation(p).Single().Id==previous.Id,
            "new browser acknowledgement leaves previous recovery intact");
        studio.Close(new(d.Id,d.Revision),false);
        check(!DraftJournal.ReadCreation(p).Any() && !studio.List("person").Any() && !new People(p).Read().Cards.Any(),
            "discard never creates prototype or revives an unconfirmed edit");
        copies.Queue("null");
        note.Queue("null");
        check(copies.Flush(limit) && note.Flush(limit) && !DraftJournal.Read(p).Any(),"clear both journals after acknowledgement");
    }
}
