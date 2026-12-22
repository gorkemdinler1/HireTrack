using Microsoft.EntityFrameworkCore;

namespace HireTrack;

internal static class AuditModel
{
    internal static void Configure(ModelBuilder model)
    {
        var events = model.Entity<AuditEvent>();
        events.Property(a => a.ActorName).HasMaxLength(32);
        events.Property(a => a.Role).HasMaxLength(16);
        events.Property(a => a.Category).HasMaxLength(24);
        events.Property(a => a.Action).HasMaxLength(48);
        events.Property(a => a.Summary).HasMaxLength(320);
        events.Property(a => a.TraceId).HasMaxLength(32);
        events.HasIndex(a => a.TraceId);
        events.HasIndex(a => new { a.ActorId, a.Id });
        events.HasIndex(a => new { a.Category, a.Id });
        events.HasIndex(a => a.OccurredAt);
        events.ToTable(t => t.HasCheckConstraint("CK_AuditOutcome", """
            "Outcome" IN ('success','denied','failed') AND length("TraceId") = 32
            """));
    }
}

public sealed class AuditContext : IAuditTarget
{
    public string? Action { get; set; }
    public int? RouteId { get; set; }
    public int? TargetId { get; private set; }
    public string? Summary { get; private set; }
    public Account? Actor { get; private set; }
    public bool Recorded { get; set; }

    public void As(Account actor) => Actor = actor;
    public void Target(int id, string? summary = null) => (TargetId, Summary) = (id, summary);
}
