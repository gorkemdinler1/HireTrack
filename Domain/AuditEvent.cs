namespace HireTrack;

// A snapshot, not a link to mutable user or applicant records. Only allowlisted
// identifiers and state transitions belong here, never a serialized request/entity.
public sealed class AuditEvent
{
    public long Id { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public int? ActorId { get; init; }
    public string? ActorName { get; init; }
    public string? Role { get; init; }
    public required string Action { get; init; }
    public required string Category { get; init; }
    public int? TargetId { get; init; }
    public string? Summary { get; init; }
    public required string Outcome { get; init; }
    public int? StatusCode { get; init; }
    public required string TraceId { get; init; }
}
