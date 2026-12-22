using Hangfire;
using Hangfire.PostgreSql;
using MailKit;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class MailServices
{
    public static void AddInterviewMail(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = MailSettings.Load(configuration);
        services.AddSingleton(settings);
        services.AddScoped(sp => new NotificationOutbox(sp.GetRequiredService<HireDb>(),
            settings.Mode, sp.GetRequiredService<MailScheduler>().Schedule));
        services.AddSingleton<MailScheduler>();
        if (settings.Mode == "off") return;

        var connection = configuration.GetConnectionString("Hire")!;
        services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(c => c.UseNpgsqlConnection(connection), new PostgreSqlStorageOptions
            {
                QueuePollInterval = TimeSpan.FromSeconds(1),
                AllowDegradedModeWithoutStorage = false
            }));
        services.AddHangfireServer(options =>
        {
            options.WorkerCount = 2;
            options.SchedulePollingInterval = TimeSpan.FromSeconds(2);
        });
    }

    public static void StartInterviewMail(this WebApplication app)
    {
        if (app.Services.GetRequiredService<MailSettings>().Mode == "off") return;
        app.Services.GetRequiredService<IRecurringJobManager>()
            .AddOrUpdate<MailJobs>("recover-interview-mail", j => j.Recover(CancellationToken.None), Cron.Minutely());
        app.Services.GetRequiredService<IBackgroundJobClient>().Enqueue<MailJobs>(j => j.Recover(CancellationToken.None));
    }
}

public sealed class MailScheduler(ILogger<MailScheduler> logger, IBackgroundJobClient? jobs = null)
{
    public void Schedule(int id, DateTimeOffset due)
    {
        if (jobs == null) return;
        try
        {
            if (due <= DateTimeOffset.UtcNow)
                jobs.Enqueue<MailJobs>(worker => worker.Deliver(id, CancellationToken.None));
            else
                jobs.Schedule<MailJobs>(worker => worker.Deliver(id, CancellationToken.None), due);
        }
        catch (Exception)
        {
            // The domain transaction already committed. The recovery job will pick this up.
            logger.LogWarning("Mail job {NoticeId} is waiting for the recovery sweep", id);
        }
    }
}

public sealed class MailJobs(HireDb db, MailSettings settings, MailScheduler scheduler, ILogger<MailJobs> logger)
{
    public async Task Recover(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var due = await db.Notifications.AsNoTracking().Where(n => n.Status == "pending" && n.ReadyAt <= now)
            .OrderBy(n => n.ReadyAt).Select(n => n.Id).Take(100).ToListAsync(ct);
        foreach (var id in due) scheduler.Schedule(id, now);
    }

    // Lock one delivery only. Concurrent jobs and old scheduled jobs become no-ops.
    [AutomaticRetry(Attempts = 2)]
    public async Task Deliver(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Notifications.FromSql($"""
            SELECT * FROM "Notifications" WHERE "Id" = {id} AND "Status" = 'pending' FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        var notice = rows.SingleOrDefault();
        if (notice == null) return;
        if (notice.ReadyAt > DateTimeOffset.UtcNow)
        {
            // Hangfire's scheduling timestamp can be rounded down to the second.
            await tx.CommitAsync(ct);
            scheduler.Schedule(id, notice.ReadyAt.AddSeconds(1));
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["TraceId"] = notice.MessageId.ToString("N") });
        var meeting = notice.InterviewId is int key ? await db.Interviews.FindAsync([key], ct) : null;
        var skip = await SkipReason(notice, meeting, ct);
        if (skip != null)
            notice.Skip(skip);
        else
            await Send(notice, meeting, ct);

        db.AuditEvents.Add(new AuditEvent
        {
            Action = notice.Status == "skipped" ? "mail.skip" : "mail.deliver",
            Category = "mail", TargetId = notice.Id, Role = "System",
            TraceId = notice.MessageId.ToString("N"),
            Outcome = notice.Status is "pending" or "failed" ? "failed" : "success",
            Summary = notice.Status switch
            {
                "sent" => $"Gönderildi · Deneme {notice.Attempts}",
                "skipped" => "Gönderim atlandı",
                "pending" => $"Yeniden denenecek · Deneme {notice.Attempts}",
                _ => $"Gönderilemedi · Deneme {notice.Attempts}"
            }
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Mail job {NoticeId} {DeliveryStatus} on attempt {Attempt}",
            id, notice.Status, notice.Attempts);
        if (notice.Status == "pending") scheduler.Schedule(id, notice.ReadyAt);
    }

    private async Task<string?> SkipReason(MailNotice notice, Interview? meeting, CancellationToken ct)
    {
        if (notice.Mode != settings.Mode || settings.Mode == "off") return "Gönderim ortamı değişti.";
        if (notice.InterviewerId is int userId && !await db.Accounts.AnyAsync(u =>
                u.Id == userId && u.Active && u.Role == Roles.Interviewer && u.Email == notice.Recipient, ct))
            return "Görüşmeci hesabı veya e-postası değişti.";
        if (notice.Kind is "received" or "cancellation") return null;
        var now = DateTimeOffset.UtcNow;
        if (meeting == null || meeting.Status != "scheduled" || meeting.StartsAt <= now ||
            (notice.InterviewerId != null && meeting.InterviewerId != notice.InterviewerId))
            return "Mülakat artık geçerli değil.";
        if (notice.Kind == "reminder24" && meeting.StartsAt <= now.AddHours(1))
            return "Hatırlatma zamanı geçti.";
        if (notice.Kind is "reminder1" or "reminder24")
        {
            var invitation = await db.Notifications.SingleAsync(n => n.Series == notice.Series && n.Kind == "invitation", ct);
            if (invitation.SentAt == null || invitation.SentAt >= notice.DueAt)
                return "Davet bu hatırlatma saatinden önce gönderilmedi.";
        }
        return null;
    }

    private async Task Send(MailNotice notice, Interview? meeting, CancellationToken ct)
    {
        var profile = await (from a in db.Applications
                             join c in db.Candidates on a.CandidateId equals c.Id
                             join j in db.Jobs on a.JobId equals j.Id
                             where a.Id == notice.ApplicationId
                             select new { c.Name, j.Title }).SingleAsync(ct);
        notice.Attempts++;
        try
        {
            using var message = MessageComposer.Compose(new MailContent(notice.MessageId, settings.Sender,
                notice.Recipient, notice.Kind, notice.InterviewerId == null ? "candidate" : "interviewer",
                profile.Name, profile.Title, meeting?.Id, meeting?.StartsAt, meeting?.Minutes ?? 0,
                meeting?.Location, $"{notice.Series:N}@hiretrack.local", notice.CreatedAt));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var smtp = new SmtpClient();
            await smtp.ConnectAsync(settings.Host, settings.Port, settings.Security, timeout.Token);
            if (settings.Mode == "smtp")
                await smtp.AuthenticateAsync(settings.Username, settings.Password, timeout.Token);
            await smtp.SendAsync(message, timeout.Token);
            notice.Status = "sent";
            notice.SentAt = DateTimeOffset.UtcNow;
            notice.Detail = null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Never log server replies, recipient addresses or SMTP credentials.
            logger.LogWarning("Mail job {NoticeId} attempt {Attempt} failed ({ErrorType})",
                notice.Id, notice.Attempts, ex.GetType().Name);
            var attempt = notice.Attempts % 3;
            if (attempt == 0)
            {
                notice.Status = "failed";
                notice.Detail = "Üç gönderim denemesi başarısız oldu.";
            }
            else
            {
                notice.ReadyAt = DateTimeOffset.UtcNow.AddSeconds(attempt == 1 ? 15 : 60);
                notice.Detail = "Gönderilemedi. Otomatik olarak yeniden denenecek.";
            }
        }
    }
}
