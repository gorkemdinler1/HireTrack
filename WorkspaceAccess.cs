using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace HireTrack;

public static class WorkspaceAccess
{
    private const string Issuer = "HireTrack";
    private const string Audience = "HireTrack.Api";
    private const string AccessCookie = "hiretrack.access";
    private const string RefreshCookie = "hiretrack.refresh";
    public sealed record Login(string? Username, string? Password);

    public static void AddWorkspaceAccess(this IServiceCollection services, IConfiguration config)
    {
        // A single local instance can use a random per-process key. A restart then
        // forces a refresh against PostgreSQL. Replicas must share a configured key.
        var configured = config["HireTrack:JwtKey"];
        byte[] bytes;
        if (string.IsNullOrEmpty(configured)) bytes = RandomNumberGenerator.GetBytes(32);
        else if (configured.Length != 64 || !configured.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("HireTrack__JwtKey must contain 64 hex characters.");
        else bytes = Convert.FromHexString(configured);

        var key = new SymmetricSecurityKey(bytes);
        services.AddSingleton(new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        services.AddSingleton<Passwords>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.SaveToken = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = key,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateIssuer = true, ValidIssuer = Issuer,
                ValidateAudience = true, ValidAudience = Audience,
                ValidateLifetime = true, RequireExpirationTime = true, ClockSkew = TimeSpan.Zero,
                RoleClaimType = "role", NameClaimType = "sub"
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    if (!context.Request.Headers.ContainsKey("Authorization"))
                        context.Token = context.Request.Cookies[AccessCookie];
                    return Task.CompletedTask;
                },
                OnTokenValidated = async context =>
                {
                    var db = context.HttpContext.RequestServices.GetRequiredService<HireDb>();
                    if (!await IsCurrent(context.Principal!, db, context.HttpContext.RequestAborted))
                        context.Fail("Session no longer active.");
                }
            };
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(Roles.Admin, p => p.RequireRole(Roles.Admin))
            .AddPolicy(Roles.Recruiting, p => p.RequireRole(Roles.Admin, Roles.HR))
            .AddPolicy(Roles.Interviewer, p => p.RequireRole(Roles.Interviewer));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 30 }));
            options.AddPolicy("refresh", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 60 }));
        });
    }

    public static void MapSessions(RouteGroupBuilder sessions)
    {
        sessions.MapPost("", SignIn).Track("session.login").RequireRateLimiting("login");
        sessions.MapPost("/refresh", Refresh).Track("session.refresh").RequireRateLimiting("refresh");
        sessions.MapDelete("", SignOut).Track("session.logout");
    }

    public static int UserId(this ClaimsPrincipal user) => int.Parse(user.FindFirstValue("sub")!);

    public static async Task<bool> IsCurrent(ClaimsPrincipal principal, HireDb db, CancellationToken ct)
    {
        if (!int.TryParse(principal.FindFirstValue("sub"), out var id) ||
            !Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId)) return false;
        var role = principal.FindFirstValue("role");
        var now = DateTimeOffset.UtcNow;
        return await (from session in db.Sessions
                      join user in db.Accounts on session.AccountId equals user.Id
                      where session.Id == sessionId && session.RevokedAt == null && session.ExpiresAt > now
                            && user.Id == id && user.Active && user.Role == role
                      select session.Id).AnyAsync(ct);
    }

    private static async Task<IResult> SignIn(Login input, HireDb db, Passwords passwords, HttpContext ctx,
        SigningCredentials credentials, CancellationToken ct)
    {
        var username = input.Username?.Trim().ToLowerInvariant();
        var account = username is { Length: >= 3 and <= 32 } && !username.Contains('\0')
            ? await db.Accounts.SingleOrDefaultAsync(u => u.Username == username, ct) : null;
        if (!passwords.Verify(account, input.Password) || account is not { Active: true })
            throw new ApiError(401, "Kullanıcı adı veya parola hatalı.");

        var now = DateTimeOffset.UtcNow;
        await db.Sessions.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        await RevokePresentedSession(ctx, db, ct);
        var session = new LoginSession { AccountId = account.Id, ExpiresAt = now.AddDays(7) };
        db.Sessions.Add(session);
        return await Issue(ctx, db, account, session, credentials, ct);
    }

    private static async Task<IResult> Refresh(HttpContext ctx, HireDb db, SigningCredentials credentials, CancellationToken ct)
    {
        var grant = await FindGrant(ctx, db, ct);
        var session = grant == null ? null : await db.Sessions.FindAsync([grant.SessionId], ct);
        var now = DateTimeOffset.UtcNow;
        if (grant == null || session == null || session.RevokedAt.HasValue || session.ExpiresAt <= now)
            return Reject(ctx);
        var account = await db.Accounts.FindAsync([session.AccountId], ct);
        if (grant.ConsumedAt != null || account is not { Active: true })
        {
            // A spent token has reappeared. Commit the family revocation even on 401.
            session.RevokedAt = now;
            await db.SaveChangesAsync(ct);
            if (account != null) db.Audit.As(account);
            db.Audit.Target(session.AccountId, grant.ConsumedAt != null
                ? "Yenileme anahtarı tekrar kullanıldı · Oturum sonlandırıldı"
                : "Hesap etkin değil · Oturum sonlandırıldı");
            return Reject(ctx);
        }
        grant.ConsumedAt = now;
        return await Issue(ctx, db, account, session, credentials, ct);
    }

    private static async Task<IResult> Issue(HttpContext ctx, HireDb db, Account account, LoginSession session,
        SigningCredentials credentials, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddMinutes(10);
        if (expires > session.ExpiresAt) expires = session.ExpiresAt;
        var jwt = new JwtSecurityToken(Issuer, Audience, [
            new Claim("sub", account.Id.ToString()),
            new Claim("role", account.Role),
            new Claim("sid", session.Id.ToString()),
            new Claim("jti", Guid.NewGuid().ToString("N"))
        ], now.UtcDateTime, expires.UtcDateTime, credentials);
        var refresh = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        db.RefreshGrants.Add(new RefreshGrant { Digest = Digest(refresh), SessionId = session.Id });
        await db.SaveChangesAsync(ct);
        db.Audit.As(account);
        db.Audit.Target(account.Id);
        ctx.Response.Cookies.Append(AccessCookie, new JwtSecurityTokenHandler().WriteToken(jwt),
            Cookie(ctx, "/api", expires));
        ctx.Response.Cookies.Append(RefreshCookie, refresh, Cookie(ctx, "/api/session", session.ExpiresAt));
        return Results.Ok(new { user = UserInfo.From(account) });
    }

    private static string Digest(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private static async Task<RefreshGrant?> FindGrant(HttpContext ctx, HireDb db, CancellationToken ct)
    {
        if (ctx.Request.Cookies[RefreshCookie] is not { Length: 43 } token) return null;
        return await db.RefreshGrants.FindAsync([Digest(token)], ct);
    }

    private static async Task RevokePresentedSession(HttpContext ctx, HireDb db, CancellationToken ct)
    {
        var grant = await FindGrant(ctx, db, ct);
        var refreshId = grant?.SessionId;
        Guid.TryParse(ctx.User.FindFirstValue("sid"), out var accessId);
        var now = DateTimeOffset.UtcNow;
        await db.Sessions.Where(s => (s.Id == refreshId || s.Id == accessId) && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);
    }

    private static async Task<IResult> SignOut(HttpContext ctx, HireDb db, CancellationToken ct)
    {
        if (ctx.User.Identity?.IsAuthenticated == true)
            db.Audit.Target(ctx.User.UserId());
        else if (await FindGrant(ctx, db, ct) is { ConsumedAt: null } grant)
        {
            // The short-lived JWT may have expired while a valid refresh cookie remains.
            var now = DateTimeOffset.UtcNow;
            var actor = await (from session in db.Sessions
                               join account in db.Accounts on session.AccountId equals account.Id
                               where session.Id == grant.SessionId && session.ExpiresAt > now
                                   && session.RevokedAt == null && account.Active
                               select account).SingleOrDefaultAsync(ct);
            if (actor != null)
            {
                db.Audit.As(actor);
                db.Audit.Target(actor.Id);
            }
        }
        await RevokePresentedSession(ctx, db, ct);
        ClearCookies(ctx);
        return Results.NoContent();
    }

    private static CookieOptions Cookie(HttpContext ctx, string path, DateTimeOffset? expiry = null) =>
        new() { HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = path, Expires = expiry };

    public static void ClearCookies(HttpContext ctx)
    {
        ctx.Response.Cookies.Delete(AccessCookie, Cookie(ctx, "/api"));
        ctx.Response.Cookies.Delete(RefreshCookie, Cookie(ctx, "/api/session"));
        ctx.Response.Cookies.Delete("hiretrack.session", Cookie(ctx, "/"));
    }

    private static IResult Reject(HttpContext ctx)
    {
        ClearCookies(ctx);
        return Results.Unauthorized();
    }
}
