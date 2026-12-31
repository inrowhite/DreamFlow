using Microsoft.EntityFrameworkCore;

namespace DreamFlow.Core;

public static class Writes
{
    internal static readonly object Gate = new();

    // 仅执行短同步事务。网络、用户确认和模型等待均在此范围外。
    public static T Run<T>(Profile profile, Func<Store, T> change)
        => Run(profile,change,null);

    internal static T Run<T>(Profile profile, Func<Store, T> change, Action? beforeCommit)
    {
        lock (Gate)
        {
            using var db = new Store(profile.Database) {
                ClockTime=profile.ClockTime,ClockRecoveryPending=BranchClocks.RecoveryPending(profile)
            };
            using var transaction = db.Database.BeginTransaction();
            T result = change(db);
            db.SaveChanges();
            beforeCommit?.Invoke();
            transaction.Commit();
            return result;
        }
    }
}
