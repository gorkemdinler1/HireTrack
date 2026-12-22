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
}
