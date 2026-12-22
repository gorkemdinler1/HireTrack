using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

// A snapshot, not a link to mutable user or applicant records. Only allowlisted
// identifiers and state transitions belong here, never a serialized request/entity.
public sealed class AuditEvent
{
    public long Id { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public int? ActorId { get; init; }
    public string? ActorName { get; init; }
    public string? Role { get; init; }
    public required string Action { get; init; }
    public required string Category { get; init; }
    public int? TargetId { get; init; }
    public string? Summary { get; init; }
    public required string Outcome { get; init; }
    public int? StatusCode { get; init; }
    public required string TraceId { get; init; }

    internal static void Configure(ModelBuilder model)
    {
        var events = model.Entity<AuditEvent>();
        events.Property(a => a.ActorName).HasMaxLength(32);
        events.Property(a => a.Role).HasMaxLength(16);
        events.Property(a => a.Category).HasMaxLength(24);
        events.Property(a => a.Action).HasMaxLength(48);
        events.Property(a => a.Summary).HasMaxLength(320);
        events.Property(a => a.TraceId).HasMaxLength(32);
        events.HasIndex(a => a.TraceId);
        events.HasIndex(a => new { a.ActorId, a.Id });
        events.HasIndex(a => new { a.Category, a.Id });
        events.HasIndex(a => a.OccurredAt);
        events.ToTable(t => t.HasCheckConstraint("CK_AuditOutcome", """
            "Outcome" IN ('success','denied','failed') AND length("TraceId") = 32
            """));
    }
}

public sealed class AuditContext
{
    internal string? Action { get; set; }
    internal int? RouteId { get; set; }
    internal int? TargetId { get; private set; }
    internal string? Summary { get; private set; }
    internal Account? Actor { get; private set; }
    internal bool Recorded { get; set; }

    public void As(Account actor) => Actor = actor;
    public void Target(int id, string? summary = null) => (TargetId, Summary) = (id, summary);
}

public static class AuditTrail
{
    private sealed record Operation(string Action);
    private static readonly Dictionary<string, (string Label, string Target)> Events = new()
    {
        ["session.login"] = ("Oturum açma", "Kullanıcı"),
        ["session.logout"] = ("Oturumu kapatma", "Kullanıcı"),
        ["session.refresh"] = ("Oturum yenileme", "Kullanıcı"),
        ["account.create"] = ("Kullanıcı oluşturma", "Kullanıcı"),
        ["account.edit"] = ("Kullanıcı düzenleme", "Kullanıcı"),
        ["account.password"] = ("Parola değiştirme", "Kullanıcı"),
        ["account.list"] = ("Kullanıcı listesini görüntüleme", "Ekip"),
        ["job.create"] = ("İlan oluşturma", "İlan"),
        ["job.status"] = ("İlan durumu", "İlan"),
        ["application.create"] = ("Başvuru oluşturma", "Başvuru"),
        ["application.stage"] = ("Aşama değişikliği", "Başvuru"),
        ["application.note"] = ("Not ekleme", "Başvuru"),
        ["interview.create"] = ("Mülakat planlama", "Mülakat"),
        ["interview.assign"] = ("Görüşmeci atama", "Mülakat"),
        ["interview.feedback"] = ("Geri bildirim ekleme", "Mülakat"),
        ["interview.evaluate"] = ("Mülakat değerlendirmesi", "Mülakat"),
        ["interview.status"] = ("Mülakat durumu", "Mülakat"),
        ["candidate.skills"] = ("Yetenekleri güncelleme", "Aday"),
        ["candidate.upload"] = ("CV yükleme", "Aday"),
        ["candidate.download"] = ("CV indirme", "Aday"),
        ["candidate.preview"] = ("CV görüntüleme", "Aday"),
        ["candidate.remove"] = ("CV silme", "Aday"),
        ["mail.list"] = ("Gönderim geçmişini görüntüleme", "Bildirimler"),
        ["mail.retry"] = ("Gönderimi yeniden deneme", "Bildirim"),
        ["mail.skip"] = ("Gönderimi atlama", "Bildirim"),
        ["mail.deliver"] = ("E-posta gönderimi", "Bildirim"),
        ["report.compare"] = ("Aday karşılaştırma", "İlan"),
        ["report.analytics"] = ("Analitik raporu görüntüleme", "Analitik"),
        ["audit.list"] = ("İşlem geçmişine erişim", "Denetim kaydı")
    };

    public static RouteHandlerBuilder Track(this RouteHandlerBuilder endpoint, string action)
    {
        if (!Events.ContainsKey(action)) throw new InvalidOperationException("Unregistered audit operation.");
        endpoint.WithMetadata(new Operation(action));
        return endpoint.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            var http = context.HttpContext;
            // Protected reads are recorded before releasing the result (including PDFs).
            // The audit viewer itself must not generate a new row on every page turn.
            if (HttpMethods.IsGet(http.Request.Method) && action != "audit.list" && Status(result) < 400)
            {
                var db = http.RequestServices.GetRequiredService<HireDb>();
                await Save(http, db, db.Audit, Status(result), http.RequestAborted);
                db.Audit.Recorded = true;
            }
            return result;
        });
    }

    internal static int Status(object? result) => (result as IStatusCodeHttpResult)?.StatusCode ?? 200;

    internal static void Begin(HttpContext http)
    {
        var op = http.GetEndpoint()?.Metadata.GetMetadata<Operation>();
        if (op == null) return;
        var state = http.RequestServices.GetRequiredService<HireDb>().Audit;
        state.Action = op.Action;
        var values = http.Request.RouteValues;
        if (int.TryParse((values["id"] ?? values["candidateId"])?.ToString(), out var id))
            state.RouteId = id;
        // Exception handling may clear the endpoint and route values.
        http.Features.Set(state);
    }

    internal static async Task Save(HttpContext http, HireDb db, AuditContext state, int status, CancellationToken ct,
        bool rolledBack = false)
    {
        if (state.Action is not { } action) throw new InvalidOperationException("Untracked command.");
        var actor = state.Actor;
        int? actorId = actor?.Id;
        var role = actor?.Role;
        if (actor == null && action is not ("session.login" or "session.refresh") && http.User.Identity?.IsAuthenticated == true)
        {
            actorId = http.User.UserId();
            role = http.User.FindFirstValue("role");
        }
        var name = actor?.Username;
        if (name == null && actorId.HasValue)
            name = await db.Accounts.Where(a => a.Id == actorId).Select(a => a.Username).SingleOrDefaultAsync(ct);

        db.AuditEvents.Add(new()
        {
            ActorId = actorId, ActorName = name, Role = role, Action = action,
            Category = action == "audit.list" ? "account" : action.Split('.')[0],
            TargetId = rolledBack ? state.RouteId : state.TargetId ?? state.RouteId,
            Summary = rolledBack ? null : state.Summary,
            Outcome = status switch { 401 or 403 => "denied", >= 400 => "failed", _ => "success" },
            TraceId = http.TraceIdentifier, StatusCode = status
        });
        await db.SaveChangesAsync(ct);
    }

    internal static async Task Failure(HttpContext http, int status)
    {
        if (http.Features.Get<AuditContext>() is not { Recorded: false } state) return;
        // Never SaveChanges on a failed unit of work. Even an invalid request
        // can leave unsaved mutations in its change tracker.
        try
        {
            await using var scope = http.RequestServices.CreateAsyncScope();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await Save(http, scope.ServiceProvider.GetRequiredService<HireDb>(), state, status, timeout.Token, rolledBack: true);
            state.Recorded = true;
        }
        catch (Exception ex)
        {
            http.RequestServices.GetRequiredService<ILogger<AuditEvent>>()
                .LogError("Audit write unavailable {TraceId} {ErrorType}", http.TraceIdentifier, ex.GetType().Name);
        }
    }

    internal static object Present(AuditEvent e)
    {
        var (label, targetType) = Events.GetValueOrDefault(e.Action, ("İşlem", "Kayıt"));
        return new { e.Id, e.OccurredAt, e.ActorId, e.ActorName, e.Role, e.Category, e.Action,
            label, targetType, e.TargetId, e.Summary, e.Outcome, e.StatusCode, e.TraceId };
    }
}
