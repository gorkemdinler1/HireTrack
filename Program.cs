using MediatR;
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
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IActor, CurrentActor>();
builder.Services.AddScoped<IAuditTarget>(sp => sp.GetRequiredService<HireDb>().Audit);
builder.Services.AddScoped<IRecruitingMail>(sp => sp.GetRequiredService<NotificationOutbox>());
builder.Services.AddHireTrackApplication();
builder.Services.AddScoped(typeof(IPipelineBehavior<,>), typeof(RequestTransaction<,>));
builder.Services.AddRecruitingStores();
builder.Services.AddAccountStores();
builder.Services.AddScoped<ICandidateStore, CandidateStore>();
builder.Services.AddScoped<IAnalyticsReader, AnalyticsReader>();
builder.Services.AddScoped<IWorkspaceReader, WorkspaceReader>();
builder.Services.AddScoped<IAuditReader, AuditReader>();
builder.Services.AddScoped<IMailHistory>(sp => sp.GetRequiredService<NotificationOutbox>());
builder.Services.AddWorkspaceAccess(builder.Configuration);
builder.Services.AddInterviewMail(builder.Configuration);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);
var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HireDb>();
    await db.Database.MigrateAsync();
    await using var tx = await db.Database.BeginTransactionAsync();
    await db.LockWorkspace(CancellationToken.None);
    await AccountStore.Bootstrap(db, scope.ServiceProvider.GetRequiredService<Passwords>(), app.Configuration);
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
var commands = api.MapGroup("");
WorkspaceAccess.MapSessions(app.MapGroup("/api/session"));
Accounts.Map(api, commands);
Hiring.Map(commands);
Evaluations.Map(api, commands);
MailOutbox.Map(api, commands);
var uploads = api.MapGroup("/candidates")
    .RequireAuthorization(Roles.Recruiting)
    .AddEndpointFilter(CandidateProfiles.PrepareUpload);
CandidateProfiles.Map(api, commands, uploads);
app.Run();
