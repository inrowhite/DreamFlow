using System.Diagnostics;
using System.Text.Json;
using DreamFlow.Core;

namespace DreamFlow;

// 仅用于隔离私聊冒烟。以本次插话的输入事务和正式提交为界，不能用流式预览代替持久答复。
static class InterruptSmoke
{
    internal static async Task Verify(Profile profile,ChatThread before,Stopwatch clock,Func<string,string,Task> expect)
    {
        ChatTurn? original=null,latest=null;
        long inputAt=0;
        string? previous=null;
        while(true)
        {
            using(var db=new Store(profile.Database))
            {
                var turns=db.ChatTurns.Where(t=>t.ConversationId==before.Id && t.Number>before.Turn)
                    .OrderBy(t=>t.Number).ToArray();
                var elapsed=clock.ElapsedMilliseconds;
                var state=string.Join(",",turns.Select(t=>$"{t.Number}/{t.State}"));
                if(previous!=state)
                {
                    Console.WriteLine($"interrupt {elapsed}ms turns={state}");
                    previous=state;
                }
                if(latest==null && elapsed>=5000)throw new TimeoutException("interrupt input");
                if(turns.Length==2 && latest==null)
                {
                    original=turns[0];
                    latest=turns[1];
                    inputAt=elapsed;
                    if(original.State!="stale" || original.TaskId==null ||
                        latest.State is not ("waiting" or "applied"))throw new InvalidOperationException("interrupt window");
                }
                if(latest!=null)
                {
                    if(elapsed-inputAt>=10000)throw new TimeoutException("interrupt completion");
                    if(turns.Length!=2 || turns[0].Id!=original!.Id || turns[0].TaskId!=original.TaskId ||
                        turns[0].MessageId!=original.MessageId || turns[0].State!="stale" ||
                        turns[1].Id!=latest.Id || turns[1].MessageId!=latest.MessageId ||
                        turns[1].State is not ("waiting" or "applied"))
                        throw new InvalidOperationException("interrupt identity");
                    if(turns[1].State=="applied" && db.ModelCalls.Any(c=>c.Id==original.TaskId && c.Stage=="finished"))
                    {
                        Check(db,before,turns[0],false);
                        Check(db,before,turns[1],true);
                        var room=db.ChatThreads.Single(h=>h.Id==before.Id);
                        if(room.History!=before.History || room.Turn!=before.Turn+2 ||
                            db.ChatMessages.Count(m=>m.ConversationId==room.Id)!=7)
                            throw new InvalidOperationException("interrupt history");
                        break;
                    }
                }
            }
            await Task.Delay(100);
        }
        Console.WriteLine($"interrupt input={inputAt}ms committed={clock.ElapsedMilliseconds}ms");
        await expect("messages()===7 && !el('[data-chat-state]') && el('.transcript').innerText.includes('还没定下来')","chat interrupt and commit latest");
        Console.WriteLine($"interrupt visible={clock.ElapsedMilliseconds}ms");
    }

    static void Check(Store db,ChatThread room,ChatTurn turn,bool latest)
    {
        var call=db.ModelCalls.Single(c=>c.OperationId==turn.Id);
        var fee=db.Charges(false).Single(f=>f.Id==call.SimulationChargeId);
        var origin=fee.Details.Origin;
        var input=db.ChatMessages.Single(m=>m.Id==turn.MessageId);
        var answers=db.ChatMessages.Where(m=>m.ResultId==call.ResultId).ToArray();
        string Version(ChatMessage message)
        {
            var version=db.ChatVersions.Single(v=>v.MessageId==message.Id);
            return version.Number==1?version.Text:"";
        }
        Console.WriteLine($"interrupt turn={turn.Number} task={call.Stage}/{call.ResultState} answers={answers.Length} fee={fee.State}");
        if(turn.Mode!="demo" || turn.Number!=room.Turn+(latest?2:1) || turn.Attempt!=0 || turn.History!=room.History ||
            turn.TaskId!=call.Id || turn.Sequence!=(latest?6:5) || input.ConversationId!=room.Id ||
            input.Sequence!=turn.Sequence || input.Disabled || input.SenderId!=room.UserId || input.ResultId!=null ||
            Version(input)!=(latest?"明天还要出门吗？":"下雨了。") ||
            call.Stage!="finished" || call.Sent==null || call.Receipt==null || call.OnlineChargeId!=null ||
            origin==null || origin.TaskId!=call.Id || origin.OperationId!=turn.Id || origin.ResultId!=call.ResultId ||
            origin.AttemptId!=call.AttemptId || origin.Owner.ObjectId!=room.Id || origin.Owner.Purpose!=CallPurpose.LocalChat ||
            origin.Owner.ObjectRevision!=turn.Id || fee.Details.Quote.Request.Id!=fee.Id)
            throw new InvalidOperationException("interrupt input or receipt");
        using var receipt=JsonDocument.Parse(call.Receipt);
        if(receipt.RootElement.GetProperty("Outcome").GetString()!=fee.Outcome ||
            receipt.RootElement.GetProperty("Usage").Deserialize<Meter>()!=fee.Tokens ||
            (fee.Tokens==null ? fee.State!="pending" || fee.Amount!=null : fee.State!="settled" || fee.Amount is not >0))
            throw new InvalidOperationException("interrupt meter");
        if(latest)
        {
            var answer=answers.Single();
            if(call.ResultState!="applied" || fee.Tokens==null || fee.Outcome!="成功" ||
                answer.ConversationId!=room.Id || answer.SenderId!=room.ActorId || answer.Disabled ||
                answer.Sequence!=7 || Version(answer)!="明天的事我还没定下来，等我想一想。")
                throw new InvalidOperationException("interrupt latest reply");
        }
        else if(answers.Length!=0 || call.ResultState is not ("stale" or "draft"))
            throw new InvalidOperationException("interrupt stale reply");
    }
}
