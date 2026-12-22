using MediatR;

namespace HireTrack;

// The web adapter supplies only token digests. Cookies and JWTs never enter these handlers.
public sealed record PresentedSession(Guid? AccessId, string? RefreshDigest)
{
    public override string ToString() => nameof(PresentedSession);
}

public sealed record OpenSessionCommand(string? Username, string? Password, PresentedSession Previous,
    string NextDigest) : ICommand<SessionTicket>
{
    public override string ToString() => nameof(OpenSessionCommand);
}

public sealed record RotateSessionCommand(string? PreviousDigest, string NextDigest) : ICommand<RotationResult>
{
    public override string ToString() => nameof(RotateSessionCommand);
}

public sealed record CloseSessionCommand(PresentedSession Previous, int? AccountId) : ICommand<Unit>;
public sealed record SessionTicket(UserInfo User, Guid SessionId, DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(SessionTicket);
}

public sealed record RotationResult(SessionTicket? Ticket) : IRejectedSession
{
    public bool Denied => Ticket is null;
}

public interface ISessionStore
{
    Task<RefreshGrant?> FindGrant(string? digest, CancellationToken ct);
    Task<LoginSession?> FindSession(Guid id, CancellationToken ct);
    Task<Account?> ActiveOwner(Guid sessionId, DateTimeOffset now, CancellationToken ct);
    Task DeleteExpired(DateTimeOffset now, CancellationToken ct);
    Task Revoke(Guid? accessId, Guid? refreshId, CancellationToken ct);
    Task RevokeAll(int userId, CancellationToken ct);
    void Add(LoginSession session);
    void Add(RefreshGrant grant);
    Task Save(CancellationToken ct);
}

public sealed class SessionHandler(IAccountStore accounts, ISessionStore sessions, IPasswords passwords,
    IAuditTarget audit) : IRequestHandler<OpenSessionCommand, SessionTicket>,
    IRequestHandler<RotateSessionCommand, RotationResult>, IRequestHandler<CloseSessionCommand, Unit>
{
    public async Task<SessionTicket> Handle(OpenSessionCommand request, CancellationToken ct)
    {
        // Reject invalid credentials uniformly, including malformed or unknown user names.
        var username = request.Username?.Trim().ToLowerInvariant();
        var account = username is { Length: >= 3 and <= 32 } && !username.Contains('\0')
            ? await accounts.ByUsername(username, ct) : null;
        if (!passwords.Verify(account, request.Password) || account is not { Active: true })
            throw new UseCaseException(401, "Kullanıcı adı veya parola hatalı.");

        var now = DateTimeOffset.UtcNow;
        await sessions.DeleteExpired(now, ct);
        var grant = await sessions.FindGrant(request.Previous.RefreshDigest, ct);
        await sessions.Revoke(request.Previous.AccessId, grant?.SessionId, ct);
        var session = new LoginSession { AccountId = account.Id, ExpiresAt = now.AddDays(7) };
        sessions.Add(session);
        return await Issue(account, session, request.NextDigest, ct);
    }

    public async Task<RotationResult> Handle(RotateSessionCommand request, CancellationToken ct)
    {
        var grant = await sessions.FindGrant(request.PreviousDigest, ct);
        var session = grant == null ? null : await sessions.FindSession(grant.SessionId, ct);
        var now = DateTimeOffset.UtcNow;
        if (grant == null || session == null || session.RevokedAt.HasValue || session.ExpiresAt <= now)
            return new(Ticket: null);

        var account = await accounts.Find(session.AccountId, ct);
        if (grant.ConsumedAt != null || account is not { Active: true })
        {
            // Returning a denial lets the command transaction commit the revocation and audit row.
            session.RevokedAt = now;
            await sessions.Save(ct);
            if (account != null) audit.As(account);
            audit.Target(session.AccountId, grant.ConsumedAt != null
                ? "Yenileme anahtarı tekrar kullanıldı · Oturum sonlandırıldı"
                : "Hesap etkin değil · Oturum sonlandırıldı");
            return new(Ticket: null);
        }
        grant.ConsumedAt = now;
        return new(await Issue(account, session, request.NextDigest, ct));
    }

    private async Task<SessionTicket> Issue(Account account, LoginSession session, string digest, CancellationToken ct)
    {
        sessions.Add(new RefreshGrant { Digest = digest, SessionId = session.Id });
        await sessions.Save(ct);
        audit.As(account);
        audit.Target(account.Id);
        return new(UserInfo.From(account), session.Id, session.ExpiresAt);
    }

    public async Task<Unit> Handle(CloseSessionCommand request, CancellationToken ct)
    {
        var grant = await sessions.FindGrant(request.Previous.RefreshDigest, ct);
        if (request.AccountId is int actorId)
            audit.Target(actorId);
        else if (grant is { ConsumedAt: null } &&
            await sessions.ActiveOwner(grant.SessionId, DateTimeOffset.UtcNow, ct) is { } actor)
        {
            // A valid refresh cookie can identify the actor even after the access token expires.
            audit.As(actor);
            audit.Target(actor.Id);
        }
        await sessions.Revoke(request.Previous.AccessId, grant?.SessionId, ct);
        return Unit.Value;
    }
}
