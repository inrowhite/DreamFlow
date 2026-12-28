using System.Text.Json;
using DreamFlow.Core;
using static ChatContextChecks;

static partial class ChatQuality
{
    sealed partial class Stage
    {
        readonly ModelSpec? Tariff;
        decimal Estimate(int units)=>Tariff==null?Price(units):
            (units*Tariff.InputPrice!.Value+512*Tariff.OutputPrice!.Value)/1000000;
        internal ChatTarget TargetAt(int sequence)
        {
            var page=Chat.Page(Room,size:100);
            var line=page.Items.Single(x=>x.Sequence==sequence);
            return new(line.Id,line.Version,page.Room.History,page.Room.Last);
        }
        internal void Revise(int sequence,Guid? candidate=null)
        {
            var edit=new ChatRevision(Key(),Room,TargetAt(sequence),candidate);
            edit=edit with {Confirmation=Chat.Impact(edit).Confirmation};
            var before=Counts();
            Assert(Chat.Revise(edit).Committed && Chat.Revise(edit).Committed && before==Counts() &&
                Chat.RevisionStatus(edit).State=="committed","修订仅一次 #"+sequence);
        }
        internal Turn Prepare(string text,int[] keep,string reason="完整",bool stream=true,int rewrite=0,ChatProgress? retry=null,PrivateChat? service=null)
        {
            var name=$"{++turn:00} {reason}";
            int before=rewrite>0?rewrite-1:retry!=null?Last:Last+1;
            var prior=Past.Values.Where(l=>l.Sequence<before).OrderBy(l=>l.Sequence).ToArray();
            var lines=keep.Select(i=>Past[i]).ToArray();
            string input=before<=Last?Past[before].Text:text;
            var page=Chat.Page(Room,size:100);
            long revision=page.OnlineInput.Revision;
            var target=rewrite>0?TargetAt(rewrite):null;
            var counts=Counts();
            var sender=service??Chat;
            var preview=sender.Preview(new(Pick,text,revision,retry?.Id,stream,target));
            var quote=preview.Quote;
            var expected=Payload(Pick.Once!.Model,stream,[new("system",SystemText),
                ..lines.Select(l=>new ChatLine(l.Role,l.Text)),new("user",input)]);
            var omitted=prior.Length-keep.Length;
            var exclusions=new List<string>{"模拟、临时、草稿、非共同可知及未授权资料不发送。"};
            if(!ActorHistory || !HistoryEnabled)exclusions.Add("当前未启用历史。");
            if(omitted>0)exclusions.Add("超出容量或来源授权失效的历史不发送。");
            if(Available().Length>Chosen().Length)exclusions.Add("未勾选的档案片段不发送。");
            int units=Required(input)+Units(keep);
            bool east=Pick.Once.Provider==East.Provider;
            string host=east?"east":"west";
            var address=$"https://{host}.invalid/v1/chat/completions";
            var receiver=People.Read().Receivers.Single(r=>r.Id==Pick.Once.Provider);
            var snapshot=Chat.Options(Pick);
            Write(new {kind="预览",name,input,relation=Relation,actor=A.Name,alias=A.Alias,me=Me,reason,context=Context,
                enabled=HistoryEnabled && ActorHistory,required=Required(input),expected,keep=lines,
                excluded=prior.Where(l=>!keep.Contains(l.Sequence)),omitted,materials=Materials(),exclusions,units,estimate=Estimate(units),
                target=Pick.Once.Model,address,preview,ids=new {World,Branch,User,Subject,Room,Edition,receiver.Revision,
                    grant=snapshot.Grant?.Fragments,snapshot.Snapshot}});
            Assert(counts==Counts() && page.Room.Last==Last && preview.Expires==Now.AddMinutes(5) &&
                preview.Address==address && preview.Source=="本次指定" &&
                preview.Sequences.SequenceEqual(keep.Select(i=>(long)i)) &&
                preview.Versions.SequenceEqual(lines.Select(l=>l.Version)) && preview.Omitted==omitted &&
                preview.Materials.SequenceEqual(Materials()) && preview.Excluded.SequenceEqual(exclusions) &&
                JsonElement.DeepEquals(preview.Payload,expected),name+" 精确预览、角色、次序、版号、删选");
            Assert(quote.Request==new EstimateRequest(quote.Request.Id,Pick.Once.Provider,Pick.Once.Model,units,512,false) &&
                quote.Service==host && quote.ProviderRevision==receiver.Revision && quote.NeedsConfirmation &&
                quote.Estimate==Estimate(units) && quote.Price.Accounting=="CNY" &&
                quote.Price.Input==(Tariff?.InputPrice??2) && quote.Price.Output==(Tariff?.OutputPrice??6) &&
                quote.Price.Cache==Tariff?.CachePrice &&
                units+512<=Math.Min(Context,Pick.Once.Model=="second"?2048:8192),name+" 目标与独立字节、输出、报价");
            var command=new ChatSend(Key(),Room,before<=Last?page.Items.Single(i=>i.Sequence==before).Id:Key(),
                revision,text,retry?.Id,Mode:"online",Preview:preview.Id,Rewrite:target);
            Assert(sender.Send(command)==new ChatReceipt(null,quote.Estimate,quote.BudgetRevision,"CNY") &&
                counts==Counts(),name+" 普通批准不含费用");
            var cost=sender.ApproveCost(new(preview.Id,Estimate(units),quote.BudgetRevision));
            return new(command with {Cost=cost},preview,name,input,lines,before,prior.Length,Wire.Count);
        }

        internal async Task<Guid> Say(string text,int[] keep,string reason="完整",string? response=null,bool stream=true,
            int rewrite=0,ChatProgress? retry=null)
        {
            var t=Prepare(text,keep,reason,stream,rewrite,retry);
            return await Deliver(t,response??$"占位回执 {turn:00}");
        }
        internal async Task<Guid> Deliver(Turn t,string reply,PrivateChat? service=null,string outcome="applied")
        {
            var stream=t.View.Payload.GetProperty("stream").GetBoolean();
            var command=t.Command;
            bool rewrite=command.Rewrite!=null;
            bool httpError=outcome=="http-error";
            bool missing=outcome=="failed" || httpError;
            bool queued=outcome=="released";
            var body=missing?"data: {\"choices\":[{\"delta\":{\"content\":\"未完 PART8\"}}]}\n":
                (stream?Wire.Sse:Wire.Json).Replace("三钱。",reply);
            Wire.Response=_=>Task.FromResult(httpError?
                new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest){Content=new StringContent("fixture-key 隐藏 MGT-41 青玉符")}:
                new HttpResponseMessage{Content=new StringContent(body)});
            var sender=service??Chat;
            var receipt=sender.Send(command);
            var id=receipt.TurnId!.Value;
            // 候选的任务已结束，轮次仍等待作者。普通消息还须走完正式提交。
            if(rewrite)
            {
                using var lookup=new Store(P.Database);
                await Live.Completion(lookup.ChatTurns.Find(id)!.TaskId!.Value).WaitAsync(TimeSpan.FromSeconds(15));
            }
            else await ChatChecks.Wait(Live,id);
            using var db=new Store(P.Database);
            var row=db.ChatTurns.Find(id)!;
            var call=db.ModelCalls.Single(c=>c.OperationId==id);
            var fee=db.Charges(true).Find(call.ChargeId)!;
            var permit=db.ChatPermits.Find(id)!;
            var origin=fee.Details.Origin!;
            var answer=db.ChatMessages.SingleOrDefault(m=>m.ResultId==call.ResultId);
            var source=db.ChatMessages.Find(command.MessageId)!;
            JsonElement? post=queued?null:JsonSerializer.Deserialize<JsonElement>(Wire.Body!);
            var address=queued?null:Wire.Address;
            var count=Wire.Count-t.Posts;
            var total=db.ChatMessages.Count(m=>m.ConversationId==Room);
            var official=outcome=="applied" && !rewrite;
            if(t.Before==Last+1)Past.Add(++Last,new(Last,"user",t.Input));
            if(official)Past.Add(++Last,new(Last,"assistant",reply));
            var page=Chat.Page(Room,size:100);
            Write(new {kind="终态",t.Label,t.Input,post,address,count,row.State,call.ResultState,fee=fee.State,
                meter=fee.Tokens,fee.Amount,attempt=row.Attempt,total,last=Last,history=page.Room.History,
                versions=page.Items.Select(i=>new {i.Sequence,i.Version,i.Text,i.Mode}),adopted=answer!=null,
                ids=new {turnId=id,taskId=call.Id,call.AttemptId,call.ResultId,call.ChargeId,command.OperationId,command.MessageId,
                    command.Preview,permit.Scope,permit.Selection,replyId=answer?.Id}});
            Assert(count==(queued?0:1) && (queued || address==t.View.Address &&
                JsonElement.DeepEquals(post!.Value,t.View.Payload) && Safe(string.Join("\n",post.Value.GetProperty("messages")
                    .EnumerateArray().Select(l=>l.GetProperty("content").GetString())))) &&
                sender.Status(command)==new ChatStatus("committed",id) && sender.Send(command)==receipt &&
                Wire.Count-t.Posts==count,t.Label+" 最终 POST 与预览一致，回执幂等");
            Assert(row.TaskId==call.Id && call.Stage=="finished" && call.OnlineChargeId==t.View.Quote.Request.Id &&
                origin.TaskId==call.Id && origin.OperationId==row.Id && origin.AttemptId==call.AttemptId &&
                origin.ResultId==call.ResultId && origin.Owner.Purpose==CallPurpose.OnlineChat &&
                origin.Owner.ObjectId==Room && origin.Owner.ObjectRevision==id &&
                permit.UserId==User && permit.ActorId==Subject && permit.BranchId==Branch &&
                permit.OperationId==command.OperationId && permit.ChargeId==fee.Id && permit.MessageId==source.Id &&
                source.SenderId==User && source.Sequence==t.Before && row.Sequence==t.Before && row.MessageId==source.Id &&
                db.ChatVersions.Find(source.Id,1)!.Text==t.Input && fee.Details.Quote==t.View.Quote &&
                db.ChatTurns.Count(x=>x.MessageId==source.Id)==row.Attempt+1 &&
                db.Charges(true).Count(c=>c.Id==call.OnlineChargeId)==1 &&
                !db.Charges(false).Any(c=>c.Id==fee.Id),t.Label+" 操作、任务、尝试、流水、来源及结果一一对应");
            Assert(queued?fee is {State:"released",Tokens:null} && call.Sent==null:
                missing?fee is {State:"pending",Tokens:null,Amount:null} &&
                    (httpError?page.Progress is {Text:""} && page.Progress.Notice.Contains("拒绝参数"):page.Progress?.Text=="未完 PART8"):
                fee.State=="settled" && fee.Tokens==new Meter(36,6,stream?10:null) &&
                    fee.Amount==(Tariff==null?0.000108m:Tariff.InputPrice*0.00005020m),
                t.Label+" 预留或结算");
            bool candidate=rewrite && outcome=="applied";
            Assert(total==Last && page.Room.Last==Last && (candidate?
                row.State=="waiting" && page.Progress?.Text==reply && call.ResultState=="candidate":
                queued?row.State is "stale" or "failed":row.State==(httpError?"failed":outcome)) &&
                (official?call.ResultState=="applied" && answer?.SenderId==Subject && answer.Sequence==Last &&
                    db.ChatVersions.Find(answer.Id,1) is {} v && v.Text==reply && v.CardRevisionId==Edition:
                    answer==null && call.ResultState!="applied"),t.Label+" 正式消息与候选次数");
            Assert(Directory.EnumerateFiles(Path.Combine(P.Root,"Logs"),"*",SearchOption.AllDirectories)
                .All(f=>Safe(File.ReadAllText(f))) && Safe(call.Receipt??"") &&
                Safe(JsonSerializer.Serialize(new {page,options=Chat.Options(Pick),list=Chat.List(),fees=Live.Ledger.Report()},
                new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping})),
                t.Label+" 参与者投影、提示和费用脱敏");
            return id;
        }
    }
}
