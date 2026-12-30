using System.Text;
using System.Text.Json;
using DreamFlow.Core;

internal static partial class LegacyCold
{
    static void Boundaries(Profile p,Action<bool,string> check)
    {
        Recover(p);
        using var sink=new Counter();
        foreach(var online in Modes)
        {
            var path=Index(p,online);
            var parts=path+".parts";
            var prior=Load(path);
            var original=Charge(p,online);
            var ledger=new Billing(p,online:online);
            Charge Entry(Guid id)=>ledger.Capture().Entries.Single(c=>c.Id==id);
            void Expect(bool ok,string label)=>check(ok,"legacy "+Name(online)+" "+label);
            static bool Refused(Action action)
            {
                try {action();return false;}
                catch(CatalogError e){return e.Message.Contains("解除占用");}
            }

            // 只读提示不可被新一轮、同一批准或清空失败覆盖。解锁后允许明确清空。
            var first=FileStamp(path);
            var body=FileStamp(parts);
            using(var gate=File.Open(parts,FileMode.Open,FileAccess.Read,FileShare.None))
            using(var gateway=sink.Open(p,online))
            {
                var input=new TrialInput(Guid.Empty,"actor",prior.Target,"新请求","","ok",false,prior.Id);
                Expect(Refused(()=>gateway.Preview(input)) && Refused(()=>gateway.Start(prior.Id,true)) &&
                    Refused(()=>gateway.Clear(prior.Id)) && FileStamp(path)==first && gateway.Read().Turn!.Id==prior.Id,
                    "locked clear and replacement leave recovery entry intact");
                gate.Dispose();
                using(var held=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
                {
                    try {gateway.Clear(prior.Id);throw new Exception("index should remain locked");}
                    catch(IOException){ }
                }
                Expect(FileStamp(parts)==body && FileStamp(path)==first,"index deletion failure retains original frames");
                gateway.Clear(prior.Id);
                Expect(gateway.Read().Turn==null && !File.Exists(path) && !File.Exists(parts) &&
                    Entry(prior.Id)==original,"explicit clear after unlock preserves pending ledger");
            }
            using(var gateway=sink.Open(p,online))Expect(gateway.Read().Turn==null,"cleared entry stays gone");

            void Reset(TrialTurn t)
            {
                Write(path,t);
                Frame(parts,prior.Id,Encoding.UTF8.GetBytes("不能借用的片段"));
            }
            Reset(prior with {Reply="索引内的原文"});
            using(var hold=File.Open(parts,FileMode.Open,FileAccess.Read,FileShare.None))
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read().Turn is {State:"draft",Reply:"索引内的原文"} && Load(path).State=="draft",
                    "existing index body takes precedence");
            Reset(prior with {State="draft"});
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read().Turn is {State:"draft",Reply:""} && File.Exists(parts),
                    "empty terminal draft is not repaired from a late file");
            Reset(prior with {Started=DateTimeOffset.UtcNow.AddHours(-25)});
            using(var hold=File.Open(parts,FileMode.Open,FileAccess.Read,FileShare.None))
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read().Turn==null && !File.Exists(path),"expired index not prolonged by locked frames");

            Reset(prior);
            File.WriteAllText(path,JsonSerializer.Serialize(prior with {TaskId=Guid.NewGuid()}));
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read().Turn==null && Load(path).State=="running","modern task cannot attach to legacy charge");
            Reset(prior with {ProviderRevision=Guid.NewGuid()});
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read().Turn==null && !File.Exists(path),"provider revision mismatch ignored");
            foreach(string reason in new[]{"missing","expired","other id","bad UTF8","no full frame","empty"})
            {
                Reset(prior);
                switch(reason)
                {
                    case "missing": File.Delete(parts); break;
                    case "expired": File.SetLastWriteTimeUtc(parts,DateTime.UtcNow.AddHours(-25)); break;
                    case "other id": Frame(parts,Guid.NewGuid(),[65]); break;
                    case "bad UTF8": Frame(parts,prior.Id,[0xff]); break;
                    case "no full frame":
                        using(var writer=new BinaryWriter(File.Create(parts)))
                        {writer.Write(prior.Id.ToByteArray());writer.Write(5);writer.Write((byte)65);}
                        break;
                    case "empty": File.WriteAllBytes(parts,prior.Id.ToByteArray()); break;
                }
                using var gateway=sink.Open(p,online);
                Expect(gateway.Read().Turn is {State:"draft",Reply:""} view && Load(path)==view &&
                    !view.Notice.Contains("解除占用") && !File.Exists(parts) && Entry(prior.Id)==original,
                    reason+" closes as empty draft without waiting");
            }

            TrialTurn Reserve()
            {
                var next=prior with {Id=Guid.NewGuid(),State="reserved"};
                var quote=ledger.Preview(original.Details.Quote.Request with {Id=next.Id});
                ledger.Reserve(quote,true);
                return next;
            }
            var reserved=Reserve();
            Reset(reserved);
            ledger.Recover();
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read() is {Turn.State:"draft",Turn.Reply:"",BillingState:"released"} &&
                    Entry(reserved.Id).State=="released","reserved never sent, released without reading frames");

            var received=Reserve() with {State="received",Reply="旧版收件",Usage=new(25,7,2)};
            ledger.Dispatch(received.Id);
            Reset(received);
            ledger.Recover();
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read() is {Turn.State:"completed",Turn.Reply:"旧版收件",BillingState:"settled"} &&
                    Load(path).State=="completed","received metering settles independently");
            var settled=Entry(received.Id);
            Reset(received with {State="completed"});
            using(var gateway=sink.Open(p,online))
                Expect(gateway.Read().Turn is {State:"completed",Reply:"旧版收件"} && settled.Tokens==received.Usage &&
                    settled.Amount==settled.Details.Quote.Price.Cost(25,7,2),"completed index cannot re-settle");
            ledger.Recover();
            Expect(!File.Exists(path) && ledger.Capture().Entries.Length==3 && Entry(received.Id)==settled &&
                Entry(prior.Id)==original && ledger.Capture().Entries.All(c=>c.Details.Origin==null),
                "normal exit clears completed view, original charges intact");
        }
        using var db=new Store(p.Database);
        check(sink.Attempts==0 && !db.ModelCalls.Any() && !db.Messages.Any() && !db.ChatMessages.Any() &&
            !db.GroupPosts.Any(),"legacy boundaries no dispatch, synthetic task or formal story");
    }
}
