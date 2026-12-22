using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class Roles
{
    public const string Admin = "Admin";
    public const string HR = "HR";
    public const string Interviewer = "Interviewer";
    public const string Recruiting = "Recruiting";
}

public sealed class Account
{
    public int Id { get; set; }
    public required string Username { get; set; }
    public string? Email { get; set; }
    public required string FullName { get; set; }
    public required string Role { get; set; }
    public bool Active { get; set; } = true;
    [JsonIgnore] public string PasswordHash { get; set; } = "";
}

public sealed record UserInfo(int Id, string Username, string FullName, string Role, bool Active)
{
    public static UserInfo From(Account a) => new(a.Id, a.Username, a.FullName, a.Role, a.Active);
}

// One family per device login. Only digests of refresh tokens are persisted.
public sealed class LoginSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int AccountId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class RefreshGrant
{
    public required string Digest { get; set; }
    public Guid SessionId { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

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
