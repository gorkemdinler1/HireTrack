using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class Hiring
{
    public sealed record NewJob(string? Title, string? Department, string? Location, string? Mode, string? Description);
    public sealed record JobStatus(bool? IsOpen);
    public sealed record NewApplication(int JobId, int? CandidateId, string? Name, string? Email,
        string? Phone, string? CurrentRole, string? Source);
    public sealed record MoveApplication(string? Stage, string? ExpectedStage);
    public sealed record NewNote(string? Text);
    public sealed record NewInterview(int ApplicationId, JsonElement StartsAt, int Minutes,
        string? Interviewer, string? Location, int? InterviewerId);
    public sealed record Assignment(int InterviewerId);
    public sealed record InterviewStatus(string? Status);

    private const int MaxMinutes = 180;

    private static readonly Dictionary<string, string> Stages = new()
    {
        ["applied"] = "Başvuru", ["screening"] = "Ön görüşme", ["interview"] = "Mülakat",
        ["offer"] = "Teklif", ["hired"] = "İşe alındı", ["rejected"] = "Reddedildi"
    };

    public static void Map(RouteGroupBuilder api)
    {
        var recruiting = api.MapGroup("").RequireAuthorization(Roles.Recruiting);
        recruiting.MapPost("/jobs", CreateJob).Track("job.create");
        recruiting.MapPut("/jobs/{id:int}/status", SetJobStatus).Track("job.status");
        recruiting.MapPost("/applications", Apply).Track("application.create");
        recruiting.MapPut("/applications/{id:int}/stage", Move).Track("application.stage");
        recruiting.MapPost("/applications/{id:int}/notes", AddNote).Track("application.note");
        recruiting.MapPost("/interviews", Schedule).Track("interview.create");
        recruiting.MapPut("/interviews/{id:int}/assignment", Assign).Track("interview.assign");
        api.MapPost("/interviews/{id:int}/feedback", Feedback).Track("interview.feedback")
            .RequireAuthorization(Roles.Interviewer);
        api.MapPut("/interviews/{id:int}/status", SetInterviewStatus).Track("interview.status");
    }

    private static async Task<IResult> CreateJob(NewJob input, HireDb db, CancellationToken ct)
    {
        var job = new Job
        {
            Title = Field(input.Title, "Pozisyon"),
            Department = Field(input.Department, "Departman"),
            Location = Field(input.Location, "Konum"),
            Mode = Field(input.Mode, "Çalışma biçimi"),
            Description = Field(input.Description, "İlan açıklaması", 3000, optional: true),
            IsOpen = true, CreatedAt = DateTimeOffset.UtcNow
        };
        if (job.Mode is not ("Hibrit" or "Uzaktan" or "Ofis"))
            throw new ApiError(400, "Çalışma biçimi olarak Hibrit, Uzaktan veya Ofis seçin.");

        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        db.Audit.Target(job.Id);
        return Results.Json(new { job.Id }, statusCode: 201);
    }

    private static async Task<IResult> SetJobStatus(int id, JobStatus input, HireDb db, CancellationToken ct)
    {
        var job = await db.Jobs.FindAsync([id], ct) ?? throw new ApiError(404, "İlan bulunamadı.");
        var wasOpen = job.IsOpen;
        job.IsOpen = input.IsOpen ?? throw new ApiError(400, "İlan durumunu belirtin.");
        await db.SaveChangesAsync(ct);
        db.Audit.Target(job.Id, wasOpen == job.IsOpen ? "Durum değişmedi" : job.IsOpen ? "Kapalı → Açık" : "Açık → Kapalı");
        return Results.Ok(new { job.Id });
    }

    private static async Task<IResult> Apply(NewApplication input, HireDb db, MailOutbox mail, CancellationToken ct)
    {
        var job = await db.Jobs.FindAsync([input.JobId], ct) ?? throw new ApiError(404, "İlan bulunamadı.");
        if (!job.IsOpen) throw new ApiError(409, "Bu ilan yeni başvurulara kapalı.");

        var now = DateTimeOffset.UtcNow;
        int candidateId;
        if (input.CandidateId is int existingId)
        {
            if (new[] { input.Name, input.Email, input.Phone, input.CurrentRole, input.Source }
                .Any(x => !string.IsNullOrWhiteSpace(x)))
                throw new ApiError(400, "Kayıtlı aday için yeni profil bilgisi göndermeyin.");
            if (!await db.Candidates.AnyAsync(c => c.Id == existingId, ct))
                throw new ApiError(404, "Aday bulunamadı.");
            if (await db.Applications.AnyAsync(a => a.CandidateId == existingId && a.JobId == job.Id, ct))
                throw new ApiError(409, "Bu adayın seçilen ilana zaten bir başvurusu var.");
            candidateId = existingId;
        }
        else
        {
            var email = Field(input.Email, "E-posta", 254).ToLowerInvariant();
            if (!MailSettings.ValidAddress(email))
                throw new ApiError(400, "Geçerli bir e-posta adresi girin.");
            if (await db.Candidates.AnyAsync(c => c.Email == email, ct))
                throw new ApiError(409, "Bu e-posta adresi kayıtlı. Kayıtlı aday listesinden seçim yapın.");

            var candidate = new Candidate
            {
                Name = Field(input.Name, "Ad soyad"), Email = email,
                Phone = Field(input.Phone, "Telefon", optional: true),
                CurrentRole = Field(input.CurrentRole, "Mevcut pozisyon", optional: true),
                Source = Field(input.Source, "Kaynak", optional: true),
                CreatedAt = now
            };
            db.Candidates.Add(candidate);
            await db.SaveChangesAsync(ct);
            candidateId = candidate.Id;
        }

        // The request transaction commits the profile, application and first activity together.
        var application = new Application
        {
            CandidateId = candidateId, JobId = job.Id, Stage = "applied", CreatedAt = now, UpdatedAt = now
        };
        db.Applications.Add(application);
        await db.SaveChangesAsync(ct);
        await mail.Received(application.Id, ct);
        LogStage(db, application, null, application.Stage, now);
        await db.SaveChangesAsync(ct);
        db.Audit.Target(application.Id, $"İlan #{job.Id} · Aday #{candidateId}");
        return Results.Json(new { application.Id, candidateId }, statusCode: 201);
    }

    private static async Task<IResult> Move(int id, MoveApplication input, HireDb db, MailOutbox mail, CancellationToken ct)
    {
        var application = await FindApplication(db, id, ct);
        if (input.Stage is null || input.ExpectedStage is null ||
            !Stages.ContainsKey(input.Stage) || !Stages.ContainsKey(input.ExpectedStage))
            throw new ApiError(400, "Mevcut ve yeni başvuru aşamalarını belirtin.");
        if (application.Stage != input.ExpectedStage)
            throw new ApiError(409, "Başvuru aşaması değişti. Sayfayı yenileyin.");
        EnsureActive(application);
        if (application.Stage == input.Stage)
        {
            db.Audit.Target(id, "Aşama değişmedi");
            return Results.Ok(new { id });
        }

        var now = DateTimeOffset.UtcNow;
        var summary = $"{Stages[application.Stage]} → {Stages[input.Stage]}";
        LogStage(db, application, application.Stage, input.Stage, now);
        application.Stage = input.Stage;
        if (IsTerminal(input.Stage))
        {
            var pending = await db.Interviews
                .Where(i => i.ApplicationId == id && i.Status == "scheduled").ToListAsync(ct);
            if (pending.Count > 0) summary += $" · {pending.Count} mülakat iptal edildi";
            foreach (var interview in pending)
            {
                await mail.Close(interview.Id, reviewersOnly: false, cancel: true, ct);
                interview.Status = "cancelled";
                LogInterview(db, application, interview, now);
            }
        }
        await db.SaveChangesAsync(ct);
        db.Audit.Target(id, summary);
        return Results.Ok(new { id });
    }

    private static async Task<IResult> AddNote(int id, NewNote input, HireDb db, CancellationToken ct)
    {
        var application = await FindApplication(db, id, ct);
        var note = Log(db, application, "note", Field(input.Text, "Not", 1500), DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        db.Audit.Target(application.Id, $"Not #{note.Id}");
        return Results.Json(new { note.Id }, statusCode: 201);
    }

    private static async Task<IResult> Schedule(NewInterview input, HireDb db, MailOutbox mail, CancellationToken ct)
    {
        var application = await FindApplication(db, input.ApplicationId, ct);
        EnsureActive(application);
        var now = DateTimeOffset.UtcNow;
        var startsAt = ReadInstant(input.StartsAt);
        if (startsAt <= now) throw new ApiError(400, "Gelecekteki bir tarih ve saat seçin.");
        if (input.Minutes is < 15 or > MaxMinutes)
            throw new ApiError(400, "Mülakat süresi 15 ile 180 dakika arasında olmalı.");
        if (input.InterviewerId != null && !string.IsNullOrWhiteSpace(input.Interviewer))
            throw new ApiError(400, "Hesap veya dış görüşmeci seçin.");
        var interview = new Interview
        {
            ApplicationId = application.Id, StartsAt = startsAt, Minutes = input.Minutes,
            InterviewerId = input.InterviewerId,
            Interviewer = input.InterviewerId is int userId
                ? await HostName(userId, db, ct) : Field(input.Interviewer, "Görüşmeci"),
            Location = Field(input.Location, "Görüşme yeri"),
            Status = "scheduled", CreatedAt = now
        };

        await CheckConflicts(db, interview, application, ct);
        db.Interviews.Add(interview);
        LogInterview(db, application, interview, now);
        await db.SaveChangesAsync(ct);
        await mail.Invite(interview, includeCandidate: true, ct);
        db.Audit.Target(interview.Id, $"Başvuru #{application.Id} · {Reviewer(interview.InterviewerId)}");
        return Results.Json(new { interview.Id }, statusCode: 201);
    }

    private static async Task CheckConflicts(HireDb db, Interview interview, Application application, CancellationToken ct)
    {
        // Adjacent slots are allowed. Bound the search using the maximum length of any interview.
        var startsAt = interview.StartsAt;
        var earliest = startsAt.AddMinutes(-MaxMinutes);
        var end = startsAt.AddMinutes(interview.Minutes);
        var slots = await (from other in db.Interviews
                           join app in db.Applications on other.ApplicationId equals app.Id
                           where other.Id != interview.Id && other.Status == "scheduled" && other.StartsAt > earliest && other.StartsAt < end
                           select new { other.StartsAt, other.Minutes, other.Interviewer, other.InterviewerId, app.CandidateId })
                           .ToListAsync(ct);
        var interviewer = NameKey(interview.Interviewer);
        foreach (var slot in slots)
        {
            if (slot.StartsAt.AddMinutes(slot.Minutes) <= startsAt) continue;
            if (slot.CandidateId == application.CandidateId)
                throw new ApiError(409, "Adayın bu saat aralığında başka bir mülakatı var.");
            if (slot.InterviewerId.HasValue && interview.InterviewerId.HasValue
                ? slot.InterviewerId == interview.InterviewerId
                : NameKey(slot.Interviewer) == interviewer)
                throw new ApiError(409, "Görüşmecinin bu saat aralığında başka bir mülakatı var.");
        }
    }

    private static string Reviewer(int? id) => id.HasValue ? $"Görüşmeci #{id}" : "Dış görüşmeci";

    private static async Task<string> HostName(int userId, HireDb db, CancellationToken ct) =>
        await db.Accounts.Where(a => a.Id == userId && a.Active && a.Role == Roles.Interviewer)
            .Select(a => a.FullName).SingleOrDefaultAsync(ct)
        ?? throw new ApiError(400, "Aktif bir görüşmeci hesabı seçin.");

    private static async Task<IResult> Assign(int id, Assignment input, HireDb db, MailOutbox mail, CancellationToken ct)
    {
        var interview = await db.Interviews.FindAsync([id], ct) ?? throw new ApiError(404, "Mülakat bulunamadı.");
        if (interview.Status != "scheduled")
            throw new ApiError(409, "Yalnızca planlanmış mülakatlara görüşmeci atanabilir.");
        var application = await FindApplication(db, interview.ApplicationId, ct);
        var previous = interview.InterviewerId;
        if (previous == input.InterviewerId)
        {
            db.Audit.Target(id, "Görüşmeci değişmedi");
            return Results.Ok(new { id });
        }
        interview.Interviewer = await HostName(input.InterviewerId, db, ct);
        interview.InterviewerId = input.InterviewerId;
        await CheckConflicts(db, interview, application, ct);
        await mail.Close(id, reviewersOnly: true, cancel: true, ct);
        await mail.Invite(interview, includeCandidate: false, ct);
        Log(db, application, "interview", $"Görüşmeci atandı · {interview.Interviewer}", DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        db.Audit.Target(id, $"{Reviewer(previous)} → {Reviewer(interview.InterviewerId)}");
        return Results.Ok(new { id });
    }

    internal static async Task<Interview> VisibleInterview(int id, ClaimsPrincipal principal, HireDb db, CancellationToken ct)
    {
        var query = db.Interviews.AsQueryable();
        if (principal.IsInRole(Roles.Interviewer))
        {
            var actor = principal.UserId();
            query = query.Where(i => i.InterviewerId == actor && i.Status != "cancelled");
        }
        return await query.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new ApiError(404, "Mülakat bulunamadı.");
    }

    private static async Task<IResult> Feedback(int id, NewNote input, ClaimsPrincipal principal, HireDb db, CancellationToken ct)
    {
        var interview = await VisibleInterview(id, principal, db, ct);
        var now = DateTimeOffset.UtcNow;
        if (interview.StartsAt > now) throw new ApiError(409, "Mülakat henüz başlamadı.");
        var application = await FindApplication(db, interview.ApplicationId, ct);
        var text = Field(input.Text, "Değerlendirme", 1500);
        var entry = Log(db, application, "feedback", $"{interview.Interviewer} · {text}", now);
        entry.AuthorId = principal.UserId();
        entry.InterviewId = id;
        await db.SaveChangesAsync(ct);
        db.Audit.Target(interview.Id, $"Geri bildirim #{entry.Id}");
        return Results.Json(new { entry.Id }, statusCode: 201);
    }

    private static async Task<IResult> SetInterviewStatus(int id, InterviewStatus input, ClaimsPrincipal principal, HireDb db, MailOutbox mail, CancellationToken ct)
    {
        if (input.Status is not ("completed" or "cancelled"))
            throw new ApiError(400, "Geçerli bir mülakat durumu seçin.");
        var interview = await VisibleInterview(id, principal, db, ct);
        if (principal.IsInRole(Roles.Interviewer) && input.Status != "completed")
            throw new ApiError(403, "Görüşmeci mülakatı iptal edemez.");
        if (interview.Status != "scheduled") throw new ApiError(409, "Bu mülakat daha önce sonuçlandırıldı.");
        var now = DateTimeOffset.UtcNow;
        if (input.Status == "completed" && interview.StartsAt > now)
            throw new ApiError(409, "Henüz başlamamış bir mülakat tamamlanamaz.");

        var application = await FindApplication(db, interview.ApplicationId, ct);
        await mail.Close(id, reviewersOnly: false, cancel: input.Status == "cancelled", ct);
        interview.Status = input.Status;
        LogInterview(db, application, interview, now);
        await db.SaveChangesAsync(ct);
        db.Audit.Target(id, interview.Status == "completed" ? "Planlandı → Tamamlandı" : "Planlandı → İptal edildi");
        return Results.Ok(new { id });
    }

    private static async Task<Application> FindApplication(HireDb db, int id, CancellationToken ct) =>
        await db.Applications.FindAsync([id], ct) ?? throw new ApiError(404, "Başvuru bulunamadı.");

    private static bool IsTerminal(string stage) => stage is "hired" or "rejected";

    private static void EnsureActive(Application application)
    {
        if (IsTerminal(application.Stage))
            throw new ApiError(409, "Bu başvurunun işe alım süreci sonuçlandı.");
    }

    internal static void LogStage(HireDb db, Application application, string? from, string to, DateTimeOffset at)
    {
        var kind = from == null ? "applied" : "stage";
        var text = from == null ? "Başvuru oluşturuldu." : $"{Stages[from]} → {Stages[to]}";
        Log(db, application, kind, text, at).ToStage = to;
    }

    internal static Activity Log(HireDb db, Application application, string kind, string text, DateTimeOffset now)
    {
        application.UpdatedAt = now;
        var activity = new Activity { ApplicationId = application.Id, Kind = kind, Text = text, CreatedAt = now };
        db.Activities.Add(activity);
        return activity;
    }

    private static void LogInterview(HireDb db, Application application, Interview interview, DateTimeOffset now)
    {
        var description = interview.Status switch
        {
            "completed" => "Mülakat tamamlandı",
            "cancelled" => "Mülakat iptal edildi",
            _ => "Mülakat planlandı"
        };
        var local = interview.StartsAt.ToOffset(TimeSpan.FromHours(3));
        Log(db, application, "interview", $"{description} · {local:dd.MM.yyyy HH:mm} · {interview.Interviewer}", now);
    }

    private static DateTimeOffset ReadInstant(JsonElement value)
    {
        // Reject ambiguous wall-clock values instead of inheriting the web server's time zone.
        if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out var timestamp) ||
            value.GetString() is not { } raw || !raw.Contains('T') ||
            !(raw.EndsWith('Z') || (raw.Length >= 6 && raw[^6] is '+' or '-' && raw[^3] == ':')) ||
            timestamp >= DateTimeOffset.MaxValue.AddHours(-3))
            throw new ApiError(400, "Saat dilimi içeren geçerli bir mülakat zamanı seçin.");
        return timestamp.ToUniversalTime();
    }

    internal static string Field(string? value, string title, int limit = 100, bool optional = false)
    {
        var text = value?.Trim() ?? "";
        if (!optional && text.Length == 0) throw new ApiError(400, $"{title} alanını doldurun.");
        if (text.Length > limit || text.Contains('\0'))
            throw new ApiError(400, $"{title} alanı en fazla {limit} karakter olabilir.");
        return text;
    }

    // Match both Turkish and ASCII spellings of uppercase i, regardless of the host's locale.
    internal static string NameKey(string name) =>
        string.Join(' ', name.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace('İ', 'I').Replace('ı', 'I').ToUpperInvariant();
}
