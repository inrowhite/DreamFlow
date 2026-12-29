using Microsoft.EntityFrameworkCore.Migrations;

namespace DreamFlow.Core;

internal static partial class PermanentDelete
{
    // 第 21 版。只有复核成功的同一笔短事务能登记此连接的精确对象。
    // 不关闭外键、不更改 UPDATE 防线，不为消息、披露、任务或收件凭据开例外。
    internal static void Configure(MigrationBuilder migration)
    {
        migration.Sql("""
            CREATE TABLE DeletedGroupOperations(
                Id TEXT PRIMARY KEY NOT NULL, Kind TEXT NOT NULL, Digest TEXT NOT NULL,
                ConversationId TEXT NOT NULL, Result TEXT NOT NULL, Intent TEXT NOT NULL);
            CREATE INDEX IX_DeletedGroupIntent ON DeletedGroupOperations(Intent);
            CREATE TRIGGER KeepDeletedGroupOperation BEFORE INSERT ON DeletedGroupOperations WHEN
              EXISTS(SELECT 1 FROM DeletedGroupOperations WHERE Id=NEW.Id) OR NOT EXISTS(
                SELECT 1 FROM GroupOperations o JOIN GroupRooms r ON r.Id=o.ConversationId
                WHERE verify_permanent_delete('group',r.Id)=1 AND r.Id=NEW.ConversationId
                  AND o.Id=NEW.Id AND o.Kind=NEW.Kind AND o.Digest=NEW.Digest
                  AND o.Result=NEW.Result AND r.Intent=NEW.Intent)
              BEGIN SELECT RAISE(ABORT,'invalid retained receipt'); END;
            CREATE TRIGGER NoEditDeletedGroupOperation BEFORE UPDATE ON DeletedGroupOperations
              BEGIN SELECT RAISE(ABORT,'retained receipt'); END;
            CREATE TRIGGER NoDeleteDeletedGroupOperation BEFORE DELETE ON DeletedGroupOperations
              BEGIN SELECT RAISE(ABORT,'retained receipt'); END;
            CREATE TRIGGER NoReplayDeletedGroup BEFORE INSERT ON GroupRooms
              WHEN EXISTS(SELECT 1 FROM DeletedGroupOperations WHERE Intent=NEW.Intent OR ConversationId=NEW.Id)
              BEGIN SELECT RAISE(ABORT,'retired group'); END;
            """);
        foreach(var table in new[]{"GroupOperations","GroupChanges","GroupRevisions","GroupRounds"})
        {
            var column=table=="GroupChanges"?"OperationId":"Id";
            migration.Sql($"""
                CREATE TRIGGER NoReuse_{table} BEFORE INSERT ON {table} WHEN EXISTS(
                  SELECT 1 FROM DeletedGroupOperations WHERE Id=NEW.{column})
                  BEGIN SELECT RAISE(ABORT,'retired operation'); END;
                """);
        }

        void Protect(string table,string allowed,string? previous=null)
        {
            if(previous!=null)migration.Sql($"DROP TRIGGER {previous};");
            migration.Sql($"""
                CREATE TRIGGER Keep21_{table} BEFORE DELETE ON {table} WHEN NOT coalesce(({allowed}),0)
                  BEGIN SELECT RAISE(ABORT,'protected record'); END;
                """);
        }
        static string Scope(string kind,string key)=>$"""
            verify_permanent_delete('{kind}',{key})=1 AND EXISTS(
              SELECT 1 FROM ArchiveStates s WHERE s.Kind='{kind}' AND s.Id={key} AND s.Archived=1)
            """;
        const string revision="(SELECT CardId FROM CardRevisions WHERE Id=OLD.RevisionId)";
        Protect("ProfileFragments",Scope("card",revision),"Immutable_ProfileFragments_DELETE");
        Protect("CardRevisions",Scope("card","OLD.CardId"),"Immutable_CardRevisions_DELETE");
        Protect("CharacterCards",Scope("card","OLD.Id"));
        Protect("ChatThreads",Scope("private","OLD.Id")+" AND OLD.Kind='private' AND OLD.Turn=0 AND OLD.History=0");
        Protect("Worlds","OLD.Archived=1 AND verify_permanent_delete('world',OLD.Id)=1");
        Protect("WorldRevisions","verify_permanent_delete('world',OLD.WorldId)=1");
        const string visual="""
            verify_permanent_delete('card',v.CardId)=1 OR verify_permanent_delete('world',v.WorldId)=1
            """;
        Protect("AlbumItems",$"EXISTS(SELECT 1 FROM Visuals v WHERE v.Id=OLD.VisualId AND ({visual}))","Preserve_AlbumItems");
        Protect("Visuals",visual.Replace("v.","OLD."),"Preserve_Visuals");

        // 只有完整的首版空群进入这里。初始修订号即会话号。任何二次入群、退群、
        // 更名、改答、发言和模型轮次都不经由这条删除路径。
        static string Group(string id)=>Scope("group",id)+$"""
             AND EXISTS(SELECT 1 FROM ConversationScopes c WHERE c.Id={id} AND c.LastSequence=0)
             AND NOT EXISTS(SELECT 1 FROM GroupRevisions WHERE ConversationId={id} AND Number<>0)
             AND NOT EXISTS(SELECT 1 FROM GroupPosts WHERE ConversationId={id})
             AND NOT EXISTS(SELECT 1 FROM GroupRounds WHERE ConversationId={id})
            """;
        Protect("GroupIntroductions",Group("OLD.RevisionId"),"Group19_NoDelete");
        Protect("GroupEntries",Group("OLD.RevisionId"),"Keep_GroupEntries_DELETE");
        Protect("GroupRevisions",Group("OLD.ConversationId")+" AND OLD.Number=0 AND OLD.Id=OLD.ConversationId",
            "Keep_GroupRevisions_DELETE");
        Protect("GroupSeats",Group("(SELECT ConversationId FROM ConversationMembers WHERE Id=OLD.MemberId)"),
            "Keep_GroupSeats_DELETE");
        Protect("GroupOperations",Group("OLD.ConversationId")+"""
             AND OLD.Kind IN ('open','input') AND EXISTS(
               SELECT 1 FROM DeletedGroupOperations WHERE Id=OLD.Id AND ConversationId=OLD.ConversationId
                 AND Kind=OLD.Kind AND Digest=OLD.Digest AND Result=OLD.Result)
            ""","Keep_GroupOperations_DELETE");
        Protect("GroupRooms",Group("OLD.Id"),"Keep_GroupRooms_DELETE");
    }
}
