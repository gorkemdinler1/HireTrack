using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class AuditHistory
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public static async Task<IResult> Read(ClaimsPrincipal principal, HireDb db, CancellationToken ct,
        string? category, string? outcome, int? actorId, string? traceId, string? from, string? to,
        long? before, int limit = 25)
    {
        if (limit is < 1 or > 100 || before <= 0 || actorId <= 0)
            throw new ApiError(400, "Geçersiz kullanıcı veya sayfa bilgisi.");
        if (category is not (null or "session" or "account" or "job" or "application" or
            "interview" or "candidate" or "mail" or "report") ||
            outcome is not (null or "success" or "failed" or "denied"))
            throw new ApiError(400, "Geçersiz işlem türü veya sonuç.");
        if (traceId != null && (traceId.Length != 32 || !traceId.All(char.IsAsciiHexDigit)))
            throw new ApiError(400, "İz kimliği 32 onaltılık karakterden oluşmalı.");
        var first = Bound(from, false);
        var after = Bound(to, true);
        if (first >= after) throw new ApiError(400, "Başlangıç tarihi bitiş tarihinden sonra olamaz.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await WorkspaceAccess.IsCurrent(principal, db, ct)) return Results.Unauthorized();
        IQueryable<AuditEvent> query = db.AuditEvents.AsNoTracking();
        if (category != null) query = query.Where(e => e.Category == category);
        if (outcome != null) query = query.Where(e => e.Outcome == outcome);
        if (actorId != null) query = query.Where(e => e.ActorId == actorId);
        if (traceId != null) query = query.Where(e => e.TraceId == traceId.ToLowerInvariant());
        if (first != null) query = query.Where(e => e.OccurredAt >= first);
        if (after != null) query = query.Where(e => e.OccurredAt < after);
        if (before != null) query = query.Where(e => e.Id < before);
        var rows = await query.OrderByDescending(e => e.Id).Take(limit + 1).ToListAsync(ct);
        await tx.CommitAsync(ct);
        long? nextBefore = rows.Count > limit ? rows[limit - 1].Id : null;
        return Results.Ok(new { items = rows.Take(limit).Select(AuditTrail.Present), nextBefore });
    }

    private static DateTimeOffset? Bound(string? value, bool exclusive)
    {
        if (value == null) return null;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            || day.Year is < 1900 or > 9998)
            throw new ApiError(400, "Geçersiz işlem tarihi.");
        var midnight = day.AddDays(exclusive ? 1 : 0).ToDateTime(TimeOnly.MinValue);
        if (Istanbul.IsInvalidTime(midnight)) midnight = midnight.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(midnight, Istanbul);
    }
}
