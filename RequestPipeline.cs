using System.Data;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

// Only the host knows how authentication, HTTP status codes and trace IDs are represented.
public sealed record SuccessStatus(int Code);

internal sealed class CurrentActor(IHttpContextAccessor accessor) : IActor
{
    private ClaimsPrincipal Principal => accessor.HttpContext!.User;
    public int Id => Principal.UserId();
    public string Role => Principal.FindFirstValue("role")!;
}

// Validation runs before this behavior. Every command gets one commit boundary
// even when its handler must obtain generated IDs in several SaveChanges calls.
internal sealed class RequestTransaction<TRequest, TResponse>(
    HireDb db, IHttpContextAccessor accessor, NotificationOutbox outbox)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var http = accessor.HttpContext ?? throw new InvalidOperationException("An HTTP scope is required.");
        var endpoint = http.GetEndpoint()!;
        bool write = request is ICommand<TResponse>;
        if (!write && request is not IQuery<TResponse>)
            throw new InvalidOperationException("Unknown request type.");

        var isolation = write ? IsolationLevel.ReadCommitted : IsolationLevel.RepeatableRead;
        await using var transaction = await db.Database.BeginTransactionAsync(isolation, ct);
        if (write) await db.LockWorkspace(ct);
        else await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);

        // Re-check inside the snapshot or after waiting on the writer lock.
        if (endpoint.Metadata.GetMetadata<IAuthorizeData>() != null &&
            !await WorkspaceAccess.IsCurrent(http.User, db, ct))
            throw new UseCaseException(401, "Devam etmek için tekrar giriş yapın.");

        var result = await next(ct);
        if (write)
        {
            var status = result is IRejectedSession { Denied: true }
                ? StatusCodes.Status401Unauthorized
                : endpoint.Metadata.GetMetadata<SuccessStatus>()?.Code ?? StatusCodes.Status200OK;
            await outbox.Flush(ct);
            await AuditTrail.Save(http, db, db.Audit, status, ct);
        }
        await transaction.CommitAsync(ct);
        if (write)
        {
            db.Audit.Recorded = true;
            outbox.Schedule();
        }
        return result;
    }
}
