using MediatR;

namespace HireTrack;

public static class AuditHistory
{
    public static async Task<IResult> Read(ISender sender, CancellationToken ct,
        string? category, string? outcome, int? actorId, string? traceId, string? from, string? to,
        long? before, int limit = 25)
    {
        var page = await sender.Send(new GetAudit(category, outcome, actorId, traceId, from, to, before, limit), ct);
        return Results.Ok(new { items = page.Items.Select(AuditTrail.Present), page.NextBefore });
    }
}
