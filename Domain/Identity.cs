using System.Text.Json.Serialization;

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
