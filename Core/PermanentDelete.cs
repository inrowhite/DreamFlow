using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

internal static partial class PermanentDelete
{
    internal static void GuardGroup(Store db,Guid operationId,Guid? intent=null)
    {
        // 旧库升级验证会在迁移前用原表生成样本。
        if(!db.HasArchives)return;
        if(db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM DeletedGroupOperations WHERE Id={operationId} OR Intent={intent}
            """).Any())throw new CatalogError("对应群聊已永久删除，请使用新的建群操作。");
    }

    static string[] Preferences(string kind,Guid id)=>kind switch {
        "world"=>[$"chat.world.{id:N}",$"life.director.{id:N}"],
        "private"=>[$"chat.display.{id:N}",$"chat.read.{id:N}",$"chat.online.input.{id:N}",
            $"chat.room.{id:N}",$"chat.access.{id:N}"],
        "group"=>[$"group.display.{id:N}",$"group.read.{id:N}",$"group.immersive.{id}",
            $"group.revoked.{id:N}",$"group.fence.{id:N}",$"group.target.{id:N}"],
        _=>[]
    };
    static IQueryable<Setting> OwnedSettings(Store db,string kind,Guid id)
    {
        var keys=Preferences(kind,id);
        var room=kind is "group" or "private";
        string last=id.ToString();
        return db.Settings.Where(s=>keys.Contains(s.Id) || room && s.Id=="chat.last" && s.Value==last);
    }

    static CatalogError Changed()=>new("删除范围或引用已变化，请重新核对。");

    // 调用方已在同一写事务内重新执行 Inspect，核验归档状态、权限与原确认摘要。
    internal static void Execute(Store db,string kind,Guid id)
    {
        if(db.Database.CurrentTransaction==null || id==Guid.Empty)throw Changed();
        var connection=(SqliteConnection)db.Database.GetDbConnection();
        bool allowed=true;
        connection.CreateFunction<string,string?,bool>("verify_permanent_delete",(owner,key)=>
            allowed && owner==kind && Guid.TryParse(key,out var value) && value==id);
        void One(FormattableString sql)
        {
            if(db.Database.ExecuteSqlInterpolated(sql)!=1)throw Changed();
        }
        try
        {
            OwnedSettings(db,kind,id).ExecuteDelete();
            if(kind is "world" or "card")
            {
                var owned=kind=="world"?db.Visuals.Where(v=>v.WorldId==id):db.Visuals.Where(v=>v.CardId==id);
                db.AlbumItems.Where(a=>owned.Any(v=>v.Id==a.VisualId)).ExecuteDelete();
                owned.ExecuteDelete();
            }
            switch(kind)
            {
                case "world":
                    if(db.HasClocks)db.BranchClocks.Where(c=>c.WorldId==id).ExecuteDelete();
                    // 只允许没有人物和经历的空分支。先删本人空身份和环境，绝不顺带删其他分支。
                    db.Instances.Where(i=>i.WorldId==id && i.CardRevisionId==null).ExecuteDelete();
                    db.LifeEnvironments.Where(e=>db.Branches.Any(b=>b.WorldId==id && b.Id==e.BranchId)).ExecuteDelete();
                    db.Branches.Where(b=>b.WorldId==id).ExecuteDelete();
                    db.WorldRevisions.Where(r=>r.WorldId==id).ExecuteDelete();
                    One($"DELETE FROM Worlds WHERE Id={id} AND Archived=1");
                    break;
                case "card":
                    db.ProfileFragments.Where(f=>db.CardRevisions.Any(r=>r.CardId==id && r.Id==f.RevisionId)).ExecuteDelete();
                    db.CardRevisions.Where(r=>r.CardId==id).ExecuteDelete();
                    One($"DELETE FROM CharacterCards WHERE Id={id}");
                    break;
                case "private":
                    One($"DELETE FROM ChatInputs WHERE ConversationId={id}");
                    One($"DELETE FROM ChatThreads WHERE Id={id} AND Kind='private'");
                    break;
                case "group":
                    // 将每笔原回执完整迁入独立审计表，封存建群意图，原操作重放不能复建空群。
                    var retained=db.Database.ExecuteSqlInterpolated($"""
                        INSERT INTO DeletedGroupOperations
                        SELECT o.*,r.Intent FROM GroupOperations o JOIN GroupRooms r ON r.Id=o.ConversationId
                        WHERE o.ConversationId={id}
                        """);
                    if(retained==0 || db.GroupOperations.Where(o=>o.ConversationId==id).ExecuteDelete()!=retained)
                        throw Changed();
                    One($"DELETE FROM GroupInputs WHERE ConversationId={id}");
                    db.GroupIntroductions.Where(i=>i.RevisionId==id).ExecuteDelete();
                    db.GroupEntries.Where(e=>e.RevisionId==id).ExecuteDelete();
                    One($"DELETE FROM GroupRevisions WHERE ConversationId={id} AND Id={id} AND Number=0");
                    db.GroupSeats.Where(s=>db.ConversationMembers.Any(m=>m.ConversationId==id && m.Id==s.MemberId)).ExecuteDelete();
                    One($"DELETE FROM GroupRooms WHERE Id={id}");
                    break;
                default: throw Changed();
            }
            if(kind is "private" or "group")
            {
                db.ConversationMembers.Where(m=>m.ConversationId==id).ExecuteDelete();
                One($"DELETE FROM ConversationScopes WHERE Id={id} AND LastSequence=0");
            }
        }
        finally { allowed=false; }
    }
}
