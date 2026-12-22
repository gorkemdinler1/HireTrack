using Microsoft.EntityFrameworkCore;

namespace HireTrack;

// Stored in the same transaction as the recruiting change. Hangfire only sees the ID.
public sealed class MailNotice
{
    public int Id { get; set; }
    public int ApplicationId { get; set; }
    public int? InterviewId { get; set; }
    public int? InterviewerId { get; set; }
    public Guid Series { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; } = Guid.NewGuid();
    public required string Mode { get; set; }
    public required string Kind { get; set; }
    public required string Recipient { get; set; }
    public string Status { get; set; } = "pending";
    public int Attempts { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset ReadyAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }

    public void Skip(string reason)
    {
        Status = "skipped";
        Detail = reason;
    }

    internal static void Configure(ModelBuilder model)
    {
        var notices = model.Entity<MailNotice>();
        notices.HasOne<Application>().WithMany().HasForeignKey(n => n.ApplicationId);
        notices.HasOne<Interview>().WithMany().HasForeignKey(n => n.InterviewId);
        notices.HasOne<Account>().WithMany().HasForeignKey(n => n.InterviewerId).OnDelete(DeleteBehavior.Restrict);
        notices.HasIndex(n => new { n.Series, n.Kind }).IsUnique();
        notices.HasIndex(n => n.ReadyAt).HasFilter(""" "Status" = 'pending' """);
        notices.Property(n => n.Recipient).HasMaxLength(254);
        notices.ToTable(t =>
        {
            t.HasCheckConstraint("CK_MailKind", """
                ("Kind" = 'received' AND "InterviewId" IS NULL AND "InterviewerId" IS NULL) OR
                ("Kind" IN ('invitation','reminder24','reminder1','cancellation') AND "InterviewId" IS NOT NULL)
                """);
            t.HasCheckConstraint("CK_MailState", """
                "Status" IN ('pending','sent','skipped','failed') AND "Attempts" >= 0
                AND ("Status" = 'sent') = ("SentAt" IS NOT NULL)
                """);
        });
    }
}
