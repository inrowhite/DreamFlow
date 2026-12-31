using DreamFlow.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal static class LegacyTopicChecks
{
    static Guid Key()=>Guid.NewGuid();

    public static async Task Run(Profile parent,Action<bool,string> check)
    {
        // 仅用于验证迁移的合成夹具。真实旧版原生库另由对应版本的独立进程创建。
        var p=new Profile(Path.Combine(parent.Root,"legacy-topic"));
        Store.Initialize(p);
        var examples=new Examples(p);
        var sample=examples.Execute(new(Key(),"import",null,examples.Preview().Revision));
        var branch=sample.BranchId!.Value;
        var group=sample.GroupId!.Value;
        using var simulation=new ModelCallExecutor(p,new MockCompletions());
        using var groups=new GroupChat(p,simulation);
        var details=groups.Page(group).Room.Detail!;
        var actor=details.Members.First(m=>!m.Mine).Id;
        var room=groups.OpenPrivate(new(Key(),group,actor,details.Stamp,"旧事件验证"));
        var clock=new BranchClocks(p);
        clock.Start();
        clock.Apply(clock.Read().Command(branch,"select",new("清晨","frozen","freeze","2032-01-01T08:00:00")));
        Guid Share(LifeService life,string text)
        {
            LifeView View()=>life.Read(branch,"author");
            life.Event(new(branch,View().Stamp,"author",new("simulate","daily",[actor],Text:text,Public:true)));
            var source=View().Events.Items.Single(e=>e.Text==text).Id;
            foreach(var listener in details.Members.Where(m=>m.Id!=actor))
            {
                var view=View();
                var item=view.Events.Items.Single(e=>e.Id==source);
                life.Event(new(branch,view.Stamp,"author",new("share",Id:source,Revision:item.Revision,
                    Actor:actor,Viewer:listener.Id,Text:text)));
            }
            return source;
        }
        Guid fact,operation;
        using(var life=new LifeService(p,simulation))
        {
            string Stamp()=>life.Read(branch,"author").Stamp;
            foreach(var id in new[]{room,group})
                life.Edit(new(branch,Stamp(),"policy",Policy:new(id,Pace:"instant",CooldownMinutes:0)));
            fact=Share(life,"湖边的白梅开了。");
            var preview=life.Preview(new(branch,Stamp(),"speak",actor,room));
            operation=preview.Id??throw new InvalidOperationException(preview.Notice);
            await life.Confirm(new(operation,true,true));
        }
        clock.Stop();
        LifeDelivery delivered;
        using(var db=new Store(p.Database))
        {
            delivered=db.Set<LifeDelivery>().Single();
            check(delivered.OperationId==operation && db.Set<LifeTopic>().Single().Topic==fact,
                "legacy topic synthetic control has one event delivery");
            await db.GetService<IMigrator>().MigrateAsync(LifeEventSchema.Id);
            check(db.Database.GetAppliedMigrations().Last()==LifeEventSchema.Id &&
                db.Set<LifeJob>().Single(j=>j.Id==operation).Source==fact,"legacy topic synthetic V26 source");
        }
        for(int i=0;i<3;i++)
        {
            Store.Initialize(p);
            clock=new BranchClocks(p);
            clock.Start();
            using var db=new Store(p.Database);
            var saved=db.Set<LifeTopic>().Single();
            var run=db.Set<LifeRun>().Single(r=>r.Id==operation);
            check(saved.Kind=="legacy" && saved.Topic==operation && saved.Round==1 &&
                run.LegacyEvent==fact && run.MaxLines==0 && db.Set<LifeDelivery>().Single()==delivered,
                $"legacy topic {i} original rows and separate origin");
            using var life=new LifeService(p,simulation);
            string Stamp()=>life.Read(branch,"author").Stamp;
            foreach(var id in new[]{room,group})
                check(life.Preview(new(branch,Stamp(),"speak",actor,id)).Id==null,
                    $"legacy topic {i} one event consumed across {(id==group?"group":"private")}");
            check(db.ModelCalls.Count()==1 && db.Charges(false).Count()==1 && !db.Charges(true).Any(),
                $"legacy topic {i} no extra dispatch or charge");
            if(i==2)
            {
                var fresh=Share(life,"山脚的集市今天开门了。");
                var preview=life.Preview(new(branch,Stamp(),"speak",actor,group));
                await life.Confirm(new(preview.Id??throw new InvalidOperationException(preview.Notice),true,true));
                check(db.Set<LifeTopic>().Count()==2 && db.Set<LifeTopic>().Any(t=>t.Topic==fresh &&
                    t.Kind=="event" && t.Round==1 && t.RoomId==group) && db.ModelCalls.Count()==2,
                    "legacy topic distinct new event still delivered");
            }
            clock.Stop();
        }
    }
}
