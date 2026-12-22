using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class AuditReader(HireDb db) : IAuditReader
{
    public Task<List<AuditEvent>> Recent(GetAudit filter, DateTimeOffset? first, DateTimeOffset? after, CancellationToken ct)
    {
        var query = db.AuditEvents.AsNoTracking();
        if (filter.Category != null) query = query.Where(e => e.Category == filter.Category);
        if (filter.Outcome != null) query = query.Where(e => e.Outcome == filter.Outcome);
        if (filter.ActorId != null) query = query.Where(e => e.ActorId == filter.ActorId);
        if (filter.TraceId != null) query = query.Where(e => e.TraceId == filter.TraceId.ToLowerInvariant());
        if (first != null) query = query.Where(e => e.OccurredAt >= first);
        if (after != null) query = query.Where(e => e.OccurredAt < after);
        if (filter.Before != null) query = query.Where(e => e.Id < filter.Before);
        return query.OrderByDescending(e => e.Id).Take(filter.Limit + 1).ToListAsync(ct);
    }
}
