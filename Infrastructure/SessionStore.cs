using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class SessionStore(HireDb db) : ISessionStore
{
    public static Task<bool> IsCurrent(HireDb db, int id, Guid sessionId, string? role, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return (from session in db.Sessions
                join user in db.Accounts on session.AccountId equals user.Id
                where session.Id == sessionId && session.RevokedAt == null && session.ExpiresAt > now
                      && user.Id == id && user.Active && user.Role == role
                select session.Id).AnyAsync(ct);
    }

    public Task<RefreshGrant?> FindGrant(string? digest, CancellationToken ct) => digest == null
        ? Task.FromResult<RefreshGrant?>(null) : db.RefreshGrants.FindAsync([digest], ct).AsTask();

    public Task<LoginSession?> FindSession(Guid id, CancellationToken ct) => db.Sessions.FindAsync([id], ct).AsTask();

    public Task<Account?> ActiveOwner(Guid sessionId, DateTimeOffset now, CancellationToken ct) =>
        (from session in db.Sessions
         join account in db.Accounts on session.AccountId equals account.Id
         where session.Id == sessionId && session.ExpiresAt > now && session.RevokedAt == null && account.Active
         select account).SingleOrDefaultAsync(ct);

    public Task DeleteExpired(DateTimeOffset now, CancellationToken ct) =>
        db.Sessions.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(ct);

    public Task Revoke(Guid? accessId, Guid? refreshId, CancellationToken ct)
    {
        if (accessId == null && refreshId == null) return Task.CompletedTask;
        var now = DateTimeOffset.UtcNow;
        return db.Sessions.Where(s => (s.Id == refreshId || s.Id == accessId) && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);
    }

    public Task RevokeAll(int userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return db.Sessions.Where(s => s.AccountId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);
    }

    public void Add(LoginSession session) => db.Sessions.Add(session);
    public void Add(RefreshGrant grant) => db.RefreshGrants.Add(grant);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
