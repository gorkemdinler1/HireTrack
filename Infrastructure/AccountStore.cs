using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HireTrack;

public static class AccountRegistration
{
    public static IServiceCollection AddAccountStores(this IServiceCollection services)
    {
        services.AddSingleton<Passwords>();
        services.AddSingleton<IPasswords>(sp => sp.GetRequiredService<Passwords>());
        services.AddScoped<IAccountStore, AccountStore>();
        services.AddScoped<IAccountDirectory, AccountStore>();
        services.AddScoped<ISessionStore, SessionStore>();
        return services;
    }
}

public sealed class Passwords : IPasswords
{
    private readonly PasswordHasher<Account> hasher = new();
    private readonly Account dummy = new() { Username = "", FullName = "", Role = "" };

    public Passwords() => dummy.PasswordHash = hasher.HashPassword(dummy, Guid.NewGuid().ToString());

    public bool Verify(Account? account, string? password)
    {
        if (password is null or { Length: > 128 }) return false;
        var subject = account ?? dummy;
        var result = hasher.VerifyHashedPassword(subject, subject.PasswordHash, password);
        return account != null && result != PasswordVerificationResult.Failed;
    }

    public void Set(Account account, string password) => account.PasswordHash = hasher.HashPassword(account, password);
}

public sealed class AccountStore(HireDb db) : IAccountStore, IAccountDirectory
{
    public Task<AccountRow[]> List(CancellationToken ct) => db.Accounts.OrderBy(a => a.Id)
        .Select(a => new AccountRow(a.Id, a.Username, a.FullName, a.Role, a.Active, a.Email))
        .ToArrayAsync(ct);

    public Task<Account?> Find(int id, CancellationToken ct) => db.Accounts.FindAsync([id], ct).AsTask();

    public Task<Account?> ByUsername(string username, CancellationToken ct) =>
        db.Accounts.SingleOrDefaultAsync(a => a.Username == username, ct);

    public Task<bool> UsernameExists(string username, CancellationToken ct) =>
        db.Accounts.AnyAsync(a => a.Username == username, ct);

    public void Add(Account account) => db.Accounts.Add(account);

    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);

    public static async Task Bootstrap(HireDb db, Passwords passwords, IConfiguration config)
    {
        if (await db.Accounts.AnyAsync()) return;
        var admin = new Account { Username = "admin", FullName = "Sistem Yöneticisi", Role = Roles.Admin };
        var password = config["HireTrack:AdminPassword"];
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 128)
            throw new InvalidOperationException("Set HireTrack__AdminPassword to 12–128 characters for initial setup.");
        passwords.Set(admin, password);
        db.Accounts.Add(admin);
        await db.SaveChangesAsync();
    }
}
