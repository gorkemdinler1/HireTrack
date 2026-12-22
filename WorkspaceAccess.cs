using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

namespace HireTrack;

public static class WorkspaceAccess
{
    private const string Issuer = "HireTrack";
    private const string Audience = "HireTrack.Api";
    private const string AccessCookie = "hiretrack.access";
    private const string RefreshCookie = "hiretrack.refresh";
    public sealed record Login(string? Username, string? Password)
    {
        public override string ToString() => nameof(Login);
    }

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
        sessions.MapDelete("", SignOut).WithMetadata(new SuccessStatus(204)).Track("session.logout");
    }

    public static int UserId(this ClaimsPrincipal user) => int.Parse(user.FindFirstValue("sub")!);

    public static async Task<bool> IsCurrent(ClaimsPrincipal principal, HireDb db, CancellationToken ct)
    {
        if (!int.TryParse(principal.FindFirstValue("sub"), out var id) ||
            !Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId)) return false;
        return await SessionStore.IsCurrent(db, id, sessionId, principal.FindFirstValue("role"), ct);
    }

    private static async Task<IResult> SignIn(Login input, ISender sender, HttpContext ctx,
        SigningCredentials credentials, CancellationToken ct)
    {
        var refresh = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var ticket = await sender.Send(new OpenSessionCommand(input.Username, input.Password, Presented(ctx), Digest(refresh)), ct);
        return Issue(ctx, ticket, refresh, credentials);
    }

    private static async Task<IResult> Refresh(HttpContext ctx, ISender sender, SigningCredentials credentials, CancellationToken ct)
    {
        var refresh = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var result = await sender.Send(new RotateSessionCommand(Presented(ctx).RefreshDigest, Digest(refresh)), ct);
        if (result.Ticket != null) return Issue(ctx, result.Ticket, refresh, credentials);
        ClearCookies(ctx);
        return Results.Unauthorized();
    }

    // Emit cookies only once the command, outbox and audit record have committed.
    private static IResult Issue(HttpContext ctx, SessionTicket ticket, string refresh, SigningCredentials credentials)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddMinutes(10);
        if (expires > ticket.ExpiresAt) expires = ticket.ExpiresAt;
        var jwt = new JwtSecurityToken(Issuer, Audience, [
            new Claim("sub", ticket.User.Id.ToString()),
            new Claim("role", ticket.User.Role),
            new Claim("sid", ticket.SessionId.ToString()),
            new Claim("jti", Guid.NewGuid().ToString("N"))
        ], now.UtcDateTime, expires.UtcDateTime, credentials);
        ctx.Response.Cookies.Append(AccessCookie, new JwtSecurityTokenHandler().WriteToken(jwt),
            Cookie(ctx, "/api", expires));
        ctx.Response.Cookies.Append(RefreshCookie, refresh, Cookie(ctx, "/api/session", ticket.ExpiresAt));
        return Results.Ok(new { user = ticket.User });
    }

    private static string Digest(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private static PresentedSession Presented(HttpContext ctx) => new(
        Guid.TryParse(ctx.User.FindFirstValue("sid"), out var sessionId) ? sessionId : null,
        ctx.Request.Cookies[RefreshCookie] is { Length: 43 } token ? Digest(token) : null);

    private static async Task<IResult> SignOut(HttpContext ctx, ISender sender, CancellationToken ct)
    {
        int? actorId = ctx.User.Identity?.IsAuthenticated == true ? ctx.User.UserId() : null;
        await sender.Send(new CloseSessionCommand(Presented(ctx), actorId), ct);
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
}
