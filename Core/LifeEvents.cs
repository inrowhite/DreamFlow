using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LifeEventCommand(string Action,string? Kind=null,Guid[]? People=null,string? Story=null,
    string? Place=null,string? Text=null,bool Public=false,Guid? Id=null,Guid? Revision=null,
    Guid? Actor=null,Guid? Viewer=null,string? Outcome=null);
public record LifeFeeling(Guid Actor,string Feeling);
public record LifeEventItem(Guid Id,Guid Revision,string Kind,string State,string Story,string Place,
    string Text,Guid[] People,LifeFeeling[] Personal,bool Public,bool Conflict,string[] Scene,string[] Allowed,
    bool Notified,string Source);
public record LifeEventsView(LifeEventItem[] Items,int Pending);

public sealed partial class LifeService
{
    internal static string EventStamp(Store db,Guid branchId)=>CallPlan.Hash(
        db.Set<LifeOccurrence>().Where(e=>e.BranchId==branchId).OrderBy(e=>e.Id)
            .Select(e=>new{e.Id,e.Revision}).ToArray());

    internal static LifeDue[] Appointments(Store db,Guid branchId)=>
        db.Set<LifeOccurrence>().Where(e=>e.BranchId==branchId && e.State=="planned")
            .OrderBy(e=>e.StoryTicks).ThenBy(e=>e.Id).Select(e=>new LifeDue(e.Id,e.StoryTicks,e.Revision)).ToArray();

    internal static LifeEventsView Events(Store db,LifeScope scope,Guid? viewer)=>new EventBook(db,scope).View(viewer);

    internal static string EventAction(Store db,LifeScope scope,LifeEventCommand cmd,Guid? viewer)=>
        new EventBook(db,scope).Apply(cmd,viewer);

    // 社交决策只得到动机标识，不返回原文或感受。参与人显式同意本地分享且全体听众已知完整事实才可使用。
    internal static Guid? Shareable(Store db,LifeScope scope,Guid actor,Guid[] audience)
    {
        var members=scope.Actors.Append(scope.User).ToDictionary(i=>i.Id);
        if(!members.TryGetValue(actor,out var speaker) || speaker.Control!="agent" || audience.Length==0 ||
            audience.Any(id=>!members.TryGetValue(id,out var i) || i.EnvironmentId!=speaker.EnvironmentId))return null;
        var ids=audience.Append(actor).Distinct().ToArray();
        var now=scope.Clock.StoryTicks;
        var branch=scope.Branch.Id;
        var known=db.Set<LifeExperience>().Where(k=>k.BranchId==branch && k.Learned<=now);
        return db.Set<LifeOccurrence>().Where(e=>e.BranchId==branch && e.State=="occurred" && e.Public &&
            e.EnvironmentId==speaker.EnvironmentId && e.StoryTicks<=now && e.StoryTicks>=now-TimeSpan.TicksPerDay*7 &&
            known.Any(k=>k.EventId==e.Id && k.ActorId==actor && k.ToldBy==null) &&
            known.Count(k=>k.EventId==e.Id && ids.Contains(k.ActorId) && (k.ToldBy==null || k.Excerpt==e.Text))==ids.Length)
            .OrderByDescending(e=>e.StoryTicks).ThenByDescending(e=>e.UtcTicks).Select(e=>(Guid?)e.Id).FirstOrDefault();
    }

    sealed class EventBook(Store db,LifeScope scope)
    {
        const long Hour=TimeSpan.TicksPerHour;
        const string Format="yyyy-MM-dd'T'HH:mm:ss";
        readonly Guid branch=scope.Branch.Id;
        readonly long now=scope.Clock.StoryTicks;
        readonly Dictionary<Guid,CharacterInstance> members=scope.Actors.Append(scope.User).ToDictionary(i=>i.Id);
        IQueryable<LifeOccurrence> Records=>db.Set<LifeOccurrence>().Where(e=>e.BranchId==branch);
        IQueryable<LifeExperience> Knowledge=>db.Set<LifeExperience>().Where(k=>k.BranchId==branch);
        static CatalogError Changed()=>new("事件、身份或授权已改变，请重新核对当前生活分支。");
        static string Date(long ticks)=>new DateTime(ticks).ToString(Format,CultureInfo.InvariantCulture);
        static string Field(string? value,int limit,bool required=false)
        {
            var text=value?.Trim()??"";
            if(text.Length>limit || required && text=="" || text.Any(c=>char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new CatalogError($"请填写有效内容，最多 {limit} 个字符。");
            return text;
        }

        long Future(string? value)
        {
            if(!DateTime.TryParseExact(value,[Format,"yyyy-MM-dd'T'HH:mm"],CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var time) || time.Ticks<=now || time.Ticks>DateTime.MaxValue.Ticks-Hour)
                throw new CatalogError("请选择未来的故事日期和时间，预留一小时。");
            return time.Ticks;
        }

        bool Together(CharacterInstance[] people,Guid environment)=>
            people.Length>0 && people.All(i=>i.EnvironmentId==environment && !Archives.Paused(db,i) &&
                LifeContact.Valid(db,scope.World,scope.Branch,i)) &&
            people.Skip(1).All(i=>LifeContact.Evaluate(db,branch,people[0],i).SameEnvironment);

        bool Related(Guid left,Guid right)=>db.InitialRelations.Any(r=>r.BranchId==branch &&
            (r.FromId==left && r.ToId==right || r.FromId==right && r.ToId==left));

        bool Occupied(Guid[] people,long start,Guid? except=null)
        {
            var minimum=start-Hour;
            var maximum=start+Hour;
            return Records.Any(e=>e.Id!=except && (e.State=="active" ||
                e.State=="planned" && e.StoryTicks>minimum && e.StoryTicks<maximum) &&
                Knowledge.Any(k=>k.EventId==e.Id && k.ToldBy==null && people.Contains(k.ActorId)));
        }

        // 只给一次性重大审批绑定运行代次和作息版本。普通约定可跨重启保留，但须重核参与资格。
        string Basis(LifeOccurrence e,CharacterInstance[] people)
        {
            bool review=e.State=="review";
            var ids=people.Select(i=>i.Id).ToArray();
            return CallPlan.Hash(new{
                e.Id,e.BranchId,e.UserId,e.EnvironmentId,e.Place,e.Text,e.Kind,e.Planned,e.Created,
                people=people.OrderBy(i=>i.Id).Select(i=>new{i.Id,i.EnvironmentId,i.CardRevisionId,i.Participation,
                    i.Control,i.Revision,i.AuthorizationRevision}),
                relations=db.InitialRelations.Where(r=>r.BranchId==branch && ids.Contains(r.FromId) && ids.Contains(r.ToId))
                    .OrderBy(r=>r.Id).ToArray(),
                approval=review?new{world=scope.World.Revision,branch=scope.Branch.Revision,scope.Branch.Generation,
                    clock=scope.Target.Revision,settings=db.Set<LifeSetting>().Find(branch)?.Revision,
                    epochs=db.ChatStates.Where(s=>ids.Contains(s.InstanceId)).OrderBy(s=>s.InstanceId).ToArray(),
                    cards=people.Where(i=>i.CardRevisionId!=null).OrderBy(i=>i.Id)
                        .Select(i=>Archives.Epoch(db,"card",db.CardRevisions.Find(i.CardRevisionId!.Value)!.CardId))
                        .ToArray()}:null
            });
        }

        bool Conflict(LifeOccurrence e,Guid[] ids)
        {
            if(ids.Any(id=>!members.ContainsKey(id)))return true;
            var people=ids.Select(id=>members[id]).ToArray();
            if(!Together(people,e.EnvironmentId) || people.Any(i=>i.Id!=scope.User.Id && i.Control!="agent") ||
                e.Basis!=Basis(e,people))return true;
            var when=e.State=="active"?e.StoryTicks:Math.Max(e.StoryTicks,now);
            if(Occupied(ids,when,e.Id))return true;
            foreach(var actor in people.Where(i=>i.Id!=scope.User.Id))
            {
                // 只检查安排可能切换的边界，覆盖临时安排、午夜和部分时段重叠。
                HashSet<long> points=[when];
                if(e.Kind=="activity")
                {
                    var day=new DateTime(when).Date.Ticks;
                    void Add(long tick)
                    {
                        if(tick>when && tick<when+Hour && tick<=DateTime.MaxValue.Ticks)points.Add(tick);
                    }
                    Add(day+TimeSpan.TicksPerDay);
                    foreach(var slot in Settings(db,branch).Slots.GetValueOrDefault(actor.Id)??[])
                    foreach(var minute in new[]{Minutes(slot.Start),Minutes(slot.End)})
                    {
                        var tick=day+minute*TimeSpan.TicksPerMinute;
                        Add(tick);
                        Add(tick+TimeSpan.TicksPerDay);
                    }
                }
                foreach(var tick in points)
                {
                    var current=Now(db,scope with {Clock=scope.Clock with {StoryTicks=tick}},actor.Id);
                    if(current.Busy>=2 || e.Kind=="activity" && current.Place!="" && current.Place!=e.Place)return true;
                }
            }
            return false;
        }

        // 先筛选身份和可见的时间，再分别投影事实、转述、个人感受和本人的活动过程。
        internal LifeEventsView View(Guid? viewer)
        {
            if(viewer is Guid id && !members.ContainsKey(id))throw Changed();
            var visible=Records.AsNoTracking().Where(e=>e.Created<=now && (e.State!="occurred" || e.StoryTicks<=now));
            if(viewer==scope.User.Id)
                visible=visible.Where(e=>e.Kind!="activity" || (scope.User.Participation=="local" &&
                    scope.User.EnvironmentId==e.EnvironmentId));
            if(viewer is Guid who)visible=visible.Where(e=>e.State!="review" && e.State!="declined" &&
                Knowledge.Any(k=>k.EventId==e.Id && k.ActorId==who &&
                    (k.Learned<=now || e.Kind=="activity" && e.State!="occurred" && k.ToldBy==null)));
            var rows=visible.OrderByDescending(e=>e.StoryTicks).ThenByDescending(e=>e.UtcTicks).ThenBy(e=>e.Id).ToArray();
            var ids=rows.Select(e=>e.Id).ToArray();
            var all=Knowledge.AsNoTracking().Where(k=>ids.Contains(k.EventId)).OrderBy(k=>k.ActorId).ToLookup(k=>k.EventId);
            var items=new List<LifeEventItem>();
            foreach(var row in rows)
            {
                var knowledge=all[row.Id].ToArray();
                if(viewer!=null && knowledge.Single(k=>k.ActorId==viewer) is {ToldBy:not null} hearsay)
                {
                    items.Add(new(row.Id,Guid.Empty,"heard","occurred",Date(hearsay.Learned!.Value),"",
                        hearsay.Excerpt,[],[],false,false,[],[],false,"retold"));
                    continue;
                }
                var participants=knowledge.Where(k=>k.ToldBy==null).ToArray();
                var people=participants.Select(k=>k.ActorId).ToArray();
                var review=row.State=="review";
                bool manage=viewer==null;
                bool mine=row.UserId==scope.User.Id && (manage || viewer==scope.User.Id);
                bool conflict=(review || row.State is "planned" or "active") && (manage || mine) && Conflict(row,people);
                var state=review && (conflict || now-row.Created>=TimeSpan.TicksPerDay) ? "expired" :
                    row.State=="planned" && row.StoryTicks<=now ? "due" : row.State;
                List<string> allowed=[];
                if(manage)
                {
                    if(state=="review")allowed.Add("approve");
                    if(review)allowed.Add("reject");
                    if(row.State is "planned" or "active")allowed.Add("cancel");
                    if(row.State=="planned")
                    {
                        allowed.Add("reschedule");
                        if(!row.Notified)allowed.Add("notify");
                    }
                    if(row.State=="occurred")
                    {
                        allowed.Add("feel");
                        if(row.Public)allowed.Add("share");
                    }
                }
                if(!conflict && (mine || manage && row.UserId==null))
                {
                    if(state=="due")
                    {
                        allowed.Add("summary");
                        if(mine)allowed.Add("enter");
                    }
                    if(state=="active" && mine)allowed.AddRange(["act","finish"]);
                }
                var personal=participants.Where(k=>k.Learned<=now && (manage || k.ActorId==viewer))
                    .Select(k=>new LifeFeeling(k.ActorId,k.Feeling)).ToArray();
                var scene=manage || mine && !conflict && scope.User.EnvironmentId==row.EnvironmentId
                    ? JsonSerializer.Deserialize<string[]>(row.Scene)!:[];
                var text=row.Kind=="activity" && row.State=="occurred"?ActivityText(row):row.Text;
                items.Add(new(row.Id,row.Revision,row.Kind,state,Date(row.StoryTicks),row.Place,text,
                    people,personal,row.Public,conflict,scene,[..allowed],row.Notified,row.Source));
            }
            return new(items.OrderByDescending(i=>i.Story,StringComparer.Ordinal).ToArray(),
                items.Count(i=>i.State is "review" or "due" or "active"));
        }

        // 只认独立按钮确认的日常动作。原始输入始终带“我”前缀，不能以相似文案伪造共同结果。
        static readonly Dictionary<string,string> Outcomes=new()
        {
            ["observe"]="一起观察了周围的景物",
            ["assist"]="一起整理了随身物品",
            ["rest"]="留出一段时间结伴休息"
        };
        static string ActivityText(LifeOccurrence row)
        {
            var choices=JsonSerializer.Deserialize<string[]>(row.Scene)!
                .Where(s=>s.StartsWith("共同记录 · ",StringComparison.Ordinal))
                .Select(s=>s["共同记录 · ".Length..]).Where(Outcomes.ContainsValue).Distinct().ToArray();
            var text=choices.Length>0?string.Join("，",choices):row.Source=="summary"
                ?"按约相聚，未记录额外决定":"本次相聚已结束，没有公开其他行动";
            return $"在「{row.Place}」参加了「{row.Text}」，本次活动已经结束。{text}。（本地模拟）";
        }

        internal string Apply(LifeEventCommand cmd,Guid? viewerId)
        {
            if(cmd==null)throw Changed();
            if(cmd.Outcome!=null && (cmd.Action!="act" || !Outcomes.ContainsKey(cmd.Outcome)))throw Changed();
            if(viewerId!=null && (viewerId!=scope.User.Id || cmd.Action is not ("enter" or "act" or "finish" or "summary")))
                throw Changed();
            if(cmd.Action is "simulate" or "choice" or "plan")return Create(cmd);
            if(cmd.Id is not Guid id || cmd.Revision is not Guid rev || cmd.Kind!=null || cmd.People!=null ||
                cmd.Place!=null || cmd.Public || cmd.Action!="reschedule" && cmd.Story!=null ||
                cmd.Action is not ("act" or "share" or "feel") && cmd.Text!=null ||
                cmd.Action is not ("share" or "feel") && cmd.Actor!=null || cmd.Action!="share" && cmd.Viewer!=null)
                throw Changed();
            var row=Records.SingleOrDefault(e=>e.Id==id && e.Revision==rev)??throw Changed();
            if(viewerId!=null && row.UserId!=viewerId || row.Created>now || row.State=="occurred" && row.StoryTicks>now)
                throw Changed();
            var people=Knowledge.Where(k=>k.EventId==id && k.ToldBy==null).OrderBy(k=>k.ActorId).ToArray();
            var ids=people.Select(k=>k.ActorId).ToArray();
            LifeOccurrence next=row with {Revision=Guid.NewGuid()};
            string result;
            switch(cmd.Action)
            {
                case "reject" when row.State=="review":
                    next=next with {State="declined"};
                    result="已拒绝，不计入经历。";
                    break;
                case "approve" when row.State=="review":
                    if(now-row.Created>=TimeSpan.TicksPerDay || Conflict(row,ids))throw Changed();
                    next=Occurred(next,"approved",people);
                    result="已批准这一项变化并记录共同事实。";
                    break;
                case "feel" when row.State=="occurred":
                    var personal=people.SingleOrDefault(k=>k.ActorId==cmd.Actor)??throw Changed();
                    if(!members.ContainsKey(personal.ActorId))throw Changed();
                    db.Entry(personal).CurrentValues.SetValues(personal with {Feeling=Field(cmd.Text,500,true)});
                    result="感受只保存在所选人物的经历中。";
                    break;
                case "share" when row.State=="occurred" && row.Public:
                    var text=Field(cmd.Text,1000,true);
                    if(cmd.Actor is not Guid speaker || cmd.Viewer is not Guid viewer || !ids.Contains(speaker) ||
                        !row.Text.Contains(text,StringComparison.Ordinal) || !members.TryGetValue(speaker,out var from) ||
                        !members.TryGetValue(viewer,out var to) || !Together([from,to],row.EnvironmentId) ||
                        Knowledge.Any(k=>k.EventId==id && k.ActorId==viewer))throw Changed();
                    db.Set<LifeExperience>().Add(new(branch,id,viewer,speaker,now,text,""));
                    result="已记录这段转述，未带入其他内容。";
                    break;
                case "cancel" when row.State is "planned" or "active":
                    next=next with {State="cancelled"};
                    result="活动已取消，不产生赴约经历。";
                    break;
                case "notify" when row.State=="planned" && !row.Notified:
                    next=next with {Notified=true};
                    result="已在参与者的本地活动卡标记提醒，不发送聊天消息。";
                    break;
                case "reschedule" when row.State=="planned":
                    var future=Future(cmd.Story);
                    var refreshed=Participants(ids,"activity",false);
                    if(refreshed[0].EnvironmentId!=row.EnvironmentId || Occupied(ids,future,row.Id))
                        throw new CatalogError("新时段仍有冲突，原约定已保留。");
                    next=next with {StoryTicks=future,Planned=future,Notified=false};
                    next=next with {Basis=Basis(next,refreshed)};
                    result="约定已改期，旧时段不会结算。";
                    break;
                case "enter" or "summary" or "act" or "finish" when row.Kind=="activity":
                    if(row.StoryTicks>now || Conflict(row,ids) || row.UserId!=scope.User.Id &&
                        (row.UserId!=null || cmd.Action!="summary"))throw Changed();
                    var scene=JsonSerializer.Deserialize<List<string>>(row.Scene)!;
                    switch(cmd.Action)
                    {
                        case "enter" when row.State=="planned":
                            scene.Add($"你来到「{row.Place}」。{row.Text}。可以写下自己的行动，离开窗口不会自动结束。");
                            next=next with {State="active",Source="immersive",StoryTicks=now,Scene=JsonSerializer.Serialize(scene)};
                            result="已进入活动，结束前不会结算。";
                            break;
                        case "act" when row.State=="active":
                            if(scene.Count>=99)throw new CatalogError("本次活动已达记录上限，请结束或取消。");
                            // 只在本地对本人显式的行动作日常回应，不推断未说出的选择，也不把这段过程交给其他模型。
                            var others=ids.Where(person=>person!=scope.User.Id).ToArray();
                            var listener=members[others[(scene.Count/2)%others.Length]];
                            var name=VisibleName(db,scope,listener.Id,scope.User.Id);
                            var reply=(scene.Count/2%3) switch {
                                0=>$"在{row.Place}稍作停留。接下来有什么打算？",
                                1=>"不急，我在这里等你。",
                                _=>"还有什么想一起做的事吗？"
                            };
                            var action=Field(cmd.Text,500,cmd.Outcome==null);
                            if(action.Length!=0)scene.Add("我 · "+action);
                            if(cmd.Outcome is string outcome)
                            {
                                scene.Add("共同记录 · "+Outcomes[outcome]);
                                reply=outcome switch{
                                    "observe"=>"我也停下来看看，你注意到了什么？",
                                    "assist"=>"我来收拾这一边，你先歇歇。",
                                    _=>"那就一起坐一会儿。"
                                };
                            }
                            scene.Add($"{name}（本地模拟） · {reply}");
                            next=next with {Scene=JsonSerializer.Serialize(scene)};
                            result="已记录本人的行动。";
                            break;
                        case "finish" when row.State=="active":
                            next=Occurred(next,"immersive",people);
                            result="本次活动已结束，个人行动不进入共享摘要。";
                            break;
                        case "summary" when row.State=="planned":
                            next=Occurred(next,"summary",people);
                            result="已生成本地活动摘要并结算。";
                            break;
                        default:throw Changed();
                    }
                    break;
                default:throw Changed();
            }
            db.Entry(row).CurrentValues.SetValues(next);
            return result;
        }

        LifeOccurrence Occurred(LifeOccurrence row,string source,LifeExperience[] people)
        {
            foreach(var k in people)
            {
                if(k.Learned!=null)throw Changed();
                db.Entry(k).CurrentValues.SetValues(k with {Learned=now});
            }
            return row with {State="occurred",Source=source,StoryTicks=now,UtcTicks=db.ClockTime.GetUtcNow().UtcTicks};
        }

        CharacterInstance[] Participants(Guid[] ids,string kind,bool choice)
        {
            if(ids.Length is <1 or >16 || ids.Distinct().Count()!=ids.Length || ids.Any(id=>!members.ContainsKey(id)))
                throw new CatalogError("请核对当前分支的参与者，最多选择 16 人。");
            var people=ids.Select(id=>members[id]).ToArray();
            if(people[0].EnvironmentId is not Guid env || !Together(people,env))
                throw new CatalogError("线下活动需要同一生活环境。远程、独立或旁观身份不能到场。");
            if(choice?people.Length!=1 || people[0].Control!="user":
                people.Any(i=>i.Control!="agent" && (kind!="activity" || i.Id!=scope.User.Id)))
                throw new CatalogError("不能代替本人或接管中的人物作决定。");
            return people;
        }

        string Create(LifeEventCommand cmd)
        {
            var plan=cmd.Action=="plan";
            var choice=cmd.Action=="choice";
            var kind=plan?"activity":cmd.Kind;
            if(cmd.People==null || cmd.Id!=null || cmd.Revision!=null || cmd.Actor!=null || cmd.Viewer!=null ||
                plan && cmd.Kind is not (null or "activity") || !plan && cmd.Story!=null)throw Changed();
            var ids=cmd.People;
            var major=kind is "romance" or "breakup" or "resign" or "move" or "death" or "leave" or "other";
            if(kind==null || choice && (!major || kind is "romance" or "breakup") ||
                !plan && !major && kind is not ("daily" or "meeting" or "weather" or "private") ||
                cmd.Public && kind is not ("daily" or "meeting" or "weather"))throw Changed();
            var people=Participants(ids,kind,choice);
            if(kind is "meeting" or "activity" ? ids.Length<2 :
                kind is "romance" or "breakup" or "private" ? ids.Length!=2 : ids.Length!=1)
                throw new CatalogError("参与人数与事件类型不符，请重新选择。");
            var when=plan?Future(cmd.Story):now;
            if(!choice && Occupied(ids,when))throw new CatalogError("参与者已有同一时段的活动，请先处理冲突。");
            var place=Field(cmd.Place,120,plan);
            var text=Field(cmd.Text,1000,major || plan || kind=="private");
            if(kind is "romance" or "breakup" or "private" && !Related(ids[0],ids[1]))
                throw new CatalogError("双方还没有已记录的关系，无法生成这类互动。");
            if(!plan && !choice)
            {
                var states=ids.Select(id=>Now(db,scope,id)).ToArray();
                if(kind!="weather" && states.Any(n=>n.Busy>=2))
                    return "有人正忙，这次没有新事件。";
                if(kind=="meeting")
                {
                    if(states[0].Place=="" || states.Any(s=>s.Place!=states[0].Place) ||
                        place!="" && place!=states[0].Place)throw new CatalogError("偶遇需要作息中的当前地点明确且一致。");
                    place=states[0].Place;
                }
                if(place=="" && kind is "daily" or "weather")place=states[0].Place;
                if(text=="")text=kind switch {
                    "weather"=>"天色渐暗，风里多了几分凉意。",
                    "meeting"=>Related(ids[0],ids[1])?"老相识碰面，彼此问候。":"途经同一处，偶然碰面。",
                    _=>"趁着片刻空闲，整理了手边的东西。"
                };
            }
            var id=Guid.NewGuid();
            var state=plan?"planned":major && !choice?"review":"occurred";
            var row=new LifeOccurrence(id,branch,Guid.NewGuid(),people[0].EnvironmentId!.Value,
                ids.Contains(scope.User.Id)?scope.User.Id:null,kind,state,choice?"explicit":plan?"appointment":"local",
                now,when,plan?when:null,db.ClockTime.GetUtcNow().UtcTicks,place,text,cmd.Public,false,"","[]");
            db.Set<LifeOccurrence>().Add(row with {Basis=Basis(row,people)});
            foreach(var person in people)
                db.Set<LifeExperience>().Add(new(branch,id,person.Id,null,state=="occurred"?now:null,"",""));
            return state switch {
                "planned"=>"已记下约定。到期后等待选择，不会自动赴约。",
                "review"=>"此项重大变化等待独立批准，尚未发生。",
                _=>"已记录本地事件，没有发送消息。"
            };
        }
    }
}
