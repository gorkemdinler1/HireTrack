using System.Data;
using HireTrack;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<HireDb>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Hire") ??
    throw new InvalidOperationException("Set ConnectionStrings__Hire to the PostgreSQL connection string.")));
builder.Services.AddWorkspaceAccess(builder.Configuration);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);
var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HireDb>();
    await db.Database.MigrateAsync();
    if (app.Configuration.GetValue<bool>("HireTrack:Demo"))
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockWorkspace(db, CancellationToken.None);
        if (!await db.Jobs.AnyAsync()) await Demo.SeedAsync(db);
        await tx.CommitAsync();
    }
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.ContentSecurityPolicy =
        "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    if (ctx.Request.Path.StartsWithSegments("/api"))
        ctx.Response.Headers.CacheControl = "no-store";
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && ctx.Request.Headers["X-HireTrack"] != "1")
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    try { await next(); }
    catch (ApiError error)
    {
        ctx.Response.StatusCode = error.Status;
        await ctx.Response.WriteAsJsonAsync(new { detail = error.Message });
    }
    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
    {
        ctx.Response.StatusCode = 409;
        await ctx.Response.WriteAsJsonAsync(new { detail = "Bu kayıt zaten mevcut." });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", async (HireDb db) => await db.Database.CanConnectAsync()
    ? Results.Ok() : Results.StatusCode(503));
app.MapWorkspaceAccess();

var api = app.MapGroup("/api").RequireAuthorization();
api.MapGet("/workspace", async (HireDb db, CancellationToken ct) =>
{
    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
    var snapshot = new
    {
        jobs = await db.Jobs.AsNoTracking().OrderByDescending(j => j.CreatedAt).ToListAsync(ct),
        candidates = await db.Candidates.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct),
        applications = await db.Applications.AsNoTracking().OrderByDescending(a => a.CreatedAt).ToListAsync(ct),
        interviews = await db.Interviews.AsNoTracking().OrderBy(i => i.StartsAt).ToListAsync(ct),
        activities = await db.Activities.AsNoTracking().OrderByDescending(e => e.Id).ToListAsync(ct)
    };
    await tx.CommitAsync(ct);
    return snapshot;
});

var commands = api.MapGroup("");
commands.AddEndpointFilter(async (context, next) =>
{
    var db = context.HttpContext.RequestServices.GetRequiredService<HireDb>();
    var ct = context.HttpContext.RequestAborted;
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockWorkspace(db, ct);
    var response = await next(context);
    await tx.CommitAsync(ct);
    return response;
});
Hiring.Map(commands);
app.Run();

// One small team, one transaction-scoped lock. Readers never wait on this lock.
// In particular, an overlap check and its insert cannot race another booking.
static Task LockWorkspace(HireDb db, CancellationToken ct) =>
    db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(72849012)", ct);

namespace HireTrack
{
    public sealed class ApiError(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }
}
