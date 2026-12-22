using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class Passwords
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

    public void Set(Account account, string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 128)
            throw new ApiError(400, "Parola 12–128 karakter olmalı.");
        account.PasswordHash = hasher.HashPassword(account, password);
    }
}

public static class Accounts
{
    public sealed record NewUser(string? Username, string? FullName, string? Role, string? Password, string? Email);
    public sealed record EditUser(string? FullName, string? Role, bool? Active, string? Password, string? Email);
    public sealed record ChangePassword(string? CurrentPassword, string? NewPassword);

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands)
    {
        api.MapGet("/users", async (HireDb db, CancellationToken ct) => await db.Accounts.OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.Username, a.FullName, a.Role, a.Active, a.Email }).ToListAsync(ct))
            .Track("account.list").RequireAuthorization(Roles.Admin);
        commands.MapPost("/users", Create).Track("account.create").RequireAuthorization(Roles.Admin);
        commands.MapPut("/users/{id:int}", Edit).Track("account.edit").RequireAuthorization(Roles.Admin);
        commands.MapPut("/session/password", Change).Track("account.password").RequireRateLimiting("login");
    }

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

    private static string Role(string? value) => value is Roles.Admin or Roles.HR or Roles.Interviewer
        ? value : throw new ApiError(400, "Geçerli bir rol seçin.");

    private static string FullName(string? value)
    {
        var name = value?.Trim() ?? "";
        if (name.Length is < 2 or > 100 || name.Any(char.IsControl))
            throw new ApiError(400, "Ad soyad 2–100 karakter olmalı.");
        return name;
    }

    private static string? ReviewerEmail(string role, string? value)
    {
        if (role != Roles.Interviewer || string.IsNullOrWhiteSpace(value)) return null;
        var email = value.Trim().ToLowerInvariant();
        return MailSettings.ValidAddress(email) ? email : throw new ApiError(400, "Geçerli bir e-posta adresi girin.");
    }

    private static async Task<IResult> Create(NewUser input, HireDb db, Passwords passwords, CancellationToken ct)
    {
        var username = input.Username?.Trim() ?? "";
        if (username.Length is < 3 or > 32 || !username.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new ApiError(400, "Kullanıcı adı 3–32 karakter olmalı. İngilizce harf, rakam, nokta, tire veya alt çizgi kullanın.");
        username = username.ToLowerInvariant();
        if (await db.Accounts.AnyAsync(a => a.Username == username, ct))
            throw new ApiError(409, "Bu kullanıcı adı kullanımda.");
        var account = new Account { Username = username, FullName = FullName(input.FullName), Role = Role(input.Role) };
        account.Email = ReviewerEmail(account.Role, input.Email);
        passwords.Set(account, input.Password);
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        db.Audit.Target(account.Id, $"Rol · {account.Role}");
        return Results.Json(new { account.Id }, statusCode: 201);
    }

    private static async Task<IResult> Edit(int id, EditUser input, ClaimsPrincipal principal, HireDb db,
        Passwords passwords, MailOutbox mail, CancellationToken ct)
    {
        // Admins can never remove their own access, including the last active admin.
        if (id == principal.UserId()) throw new ApiError(409, "Kendi hesabınızı bu ekrandan değiştiremezsiniz.");
        var account = await db.Accounts.FindAsync([id], ct) ?? throw new ApiError(404, "Kullanıcı bulunamadı.");
        var oldAddress = account.Active ? account.Email : null;
        account.FullName = FullName(input.FullName);
        account.Role = Role(input.Role);
        account.Email = ReviewerEmail(account.Role, input.Email);
        account.Active = input.Active ?? throw new ApiError(400, "Hesap durumunu seçin.");
        if (!string.IsNullOrEmpty(input.Password)) passwords.Set(account, input.Password);

        // Record only controlled states and field names, never the edited values.
        var changes = new List<string>();
        var edit = db.Entry(account);
        if (edit.Property(a => a.Role).IsModified)
            changes.Add($"{edit.Property(a => a.Role).OriginalValue} → {account.Role}");
        if (edit.Property(a => a.Active).IsModified)
            changes.Add(account.Active ? "Hesap etkinleştirildi" : "Hesap devre dışı bırakıldı");
        if (edit.Property(a => a.FullName).IsModified) changes.Add("Ad soyad değişti");
        if (edit.Property(a => a.Email).IsModified) changes.Add("E-posta değişti");
        if (edit.Property(a => a.PasswordHash).IsModified) changes.Add("Parola sıfırlandı");
        await db.SaveChangesAsync(ct);
        if (oldAddress != (account.Active ? account.Email : null)) await mail.ReviewerChanged(id, ct);
        await RevokeAll(id, db, ct);
        changes.Add("Oturumlar sonlandırıldı");
        db.Audit.Target(account.Id, string.Join(" · ", changes));
        return Results.Ok(new { id });
    }

    private static async Task<IResult> Change(ChangePassword input, HttpContext ctx, HireDb db,
        Passwords passwords, CancellationToken ct)
    {
        var account = await db.Accounts.SingleAsync(a => a.Id == ctx.User.UserId(), ct);
        if (!passwords.Verify(account, input.CurrentPassword))
            throw new ApiError(400, "Mevcut parola yanlış.");
        if (input.CurrentPassword == input.NewPassword)
            throw new ApiError(400, "Yeni parola mevcut paroladan farklı olmalı.");
        passwords.Set(account, input.NewPassword);
        await db.SaveChangesAsync(ct);
        await RevokeAll(account.Id, db, ct);
        WorkspaceAccess.ClearCookies(ctx);
        db.Audit.Target(account.Id, "Oturumlar sonlandırıldı");
        return Results.NoContent();
    }

    private static Task RevokeAll(int userId, HireDb db, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return db.Sessions.Where(s => s.AccountId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);
    }
}
