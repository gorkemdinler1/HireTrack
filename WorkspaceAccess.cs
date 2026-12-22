using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

namespace HireTrack;

public static class WorkspaceAccess
{
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public sealed record Login(string? Password);

    public static void AddWorkspaceAccess(this IServiceCollection services, IConfiguration config)
    {
        if (config["HireTrack:Password"] is not { Length: >= 12 } password || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Set HireTrack__Password to a private password of at least 12 characters.");

        services.AddSingleton(new WorkspaceSecret(Digest(password)));
        // This single-instance app deliberately expires all sessions on restart.
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.Cookie.Name = "hiretrack.session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = ctx =>
            {
                ctx.Response.StatusCode = 401;
                return Task.CompletedTask;
            };
        });
        services.AddAuthorization();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 10 }));
        });
    }

    public static void MapWorkspaceAccess(this WebApplication app)
    {
        app.MapPost("/api/session", async (Login input, HttpContext context, WorkspaceSecret secret) =>
        {
            if (!CryptographicOperations.FixedTimeEquals(secret.Bytes, Digest(input.Password ?? "")))
                throw new ApiError(401, "Çalışma alanı parolası hatalı.");
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "İnsan Kaynakları")], Scheme);
            await context.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { authenticated = true });
        }).RequireRateLimiting("login");

        app.MapDelete("/api/session", async (HttpContext context) =>
        {
            await context.SignOutAsync(Scheme);
            return Results.NoContent();
        }).RequireAuthorization();
    }

    private sealed record WorkspaceSecret(byte[] Bytes);
    private static byte[] Digest(string password) => SHA256.HashData(Encoding.UTF8.GetBytes(password));
}
