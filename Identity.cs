using Microsoft.EntityFrameworkCore;

namespace HireTrack;

internal static class IdentityModel
{
    public static void Configure(ModelBuilder model)
    {
        var accounts = model.Entity<Account>();
        accounts.HasIndex(a => a.Username).IsUnique();
        accounts.Property(a => a.Username).HasMaxLength(32);
        accounts.Property(a => a.Email).HasMaxLength(254);
        accounts.Property(a => a.FullName).HasMaxLength(100);
        accounts.ToTable(t => t.HasCheckConstraint("CK_Role", """ "Role" IN ('Admin','HR','Interviewer') """));

        var sessions = model.Entity<LoginSession>();
        sessions.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId);
        sessions.HasIndex(s => s.ExpiresAt);
        var grants = model.Entity<RefreshGrant>();
        grants.HasKey(g => g.Digest);
        grants.Property(g => g.Digest).HasMaxLength(64);
        grants.HasOne<LoginSession>().WithMany().HasForeignKey(g => g.SessionId);

        model.Entity<Interview>().HasOne<Account>().WithMany()
            .HasForeignKey(i => i.InterviewerId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Activity>().HasOne<Account>().WithMany()
            .HasForeignKey(a => a.AuthorId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Activity>().HasOne<Interview>().WithMany()
            .HasForeignKey(a => a.InterviewId).OnDelete(DeleteBehavior.Restrict);
    }
}
