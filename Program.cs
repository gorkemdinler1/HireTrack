using HireTrack;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
OperationalLogs.Configure(builder);
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
    context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier);
builder.Services.AddDbContext<HireDb>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Hire") ??
    throw new InvalidOperationException("Set ConnectionStrings__Hire to the PostgreSQL connection string.")));
builder.Services.AddWorkspaceAccess(builder.Configuration);
builder.Services.AddInterviewMail(builder.Configuration);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);
var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HireDb>();
    await db.Database.MigrateAsync();
    await using var tx = await db.Database.BeginTransactionAsync();
    await LockWorkspace(db, CancellationToken.None);
    await Accounts.Bootstrap(db, scope.ServiceProvider.GetRequiredService<Passwords>(), app.Configuration);
    if (app.Configuration.GetValue<bool>("HireTrack:Demo") && !await db.Jobs.AnyAsync())
        await Demo.SeedAsync(db);
    await tx.CommitAsync();
}

app.StartInterviewMail();
app.UseRouting();
app.UseMiddleware<RequestLog>();
app.UseExceptionHandler();
app.UseStatusCodePages(ctx => ApiExceptionHandler.Respond(ctx.HttpContext, ctx.HttpContext.Response.StatusCode));
app.Use(async (ctx, next) =>
{
    // An early 401/403 still leaves a body for Kestrel to drain. Apply the upload
    // limit before these checks so the next request can reuse the connection.
    var size = ctx.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>();
    if (size != null && ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        limit.MaxRequestBodySize = size.MaxRequestBodySize;

    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && ctx.Request.Headers["X-HireTrack"] != "1")
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", async (HireDb db) => await db.Database.CanConnectAsync()
    ? Results.Ok() : Results.StatusCode(503));
var api = app.MapGroup("/api").RequireAuthorization();
api.MapGet("/workspace", Workspace.Read);
api.MapGet("/analytics", RecruitingAnalytics.Read).Track("report.analytics").RequireAuthorization(Roles.Recruiting);
api.MapGet("/audit", AuditHistory.Read).Track("audit.list").RequireAuthorization(Roles.Admin);
var commands = api.MapGroup("").AddEndpointFilter(WriteTransaction);
WorkspaceAccess.MapSessions(app.MapGroup("/api/session").AddEndpointFilter(WriteTransaction));
Accounts.Map(api, commands);
Hiring.Map(commands);
Evaluations.Map(api, commands);
MailOutbox.Map(api, commands);
var uploads = api.MapGroup("/candidates")
    .RequireAuthorization(Roles.Recruiting)
    .AddEndpointFilter(CandidateProfiles.PrepareUpload)
    .AddEndpointFilter(WriteTransaction);
CandidateProfiles.Map(api, commands, uploads);
app.Run();

static async ValueTask<object?> WriteTransaction(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
{
    var db = context.HttpContext.RequestServices.GetRequiredService<HireDb>();
    var ct = context.HttpContext.RequestAborted;
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockWorkspace(db, ct);
    // A revocation might have committed while the command waited on the lock.
    var http = context.HttpContext;
    if (http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>() != null &&
        !await WorkspaceAccess.IsCurrent(http.User, db, ct))
        return Results.Unauthorized();
    var response = await next(context);
    var mail = http.RequestServices.GetRequiredService<MailOutbox>();
    await mail.Flush(ct);
    await AuditTrail.Save(http, db, db.Audit, AuditTrail.Status(response), ct);
    await tx.CommitAsync(ct);
    db.Audit.Recorded = true;
    mail.Schedule();
    return response;
}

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
