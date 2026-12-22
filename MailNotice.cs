using Microsoft.EntityFrameworkCore;

namespace HireTrack;

internal static class MailModel
{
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
