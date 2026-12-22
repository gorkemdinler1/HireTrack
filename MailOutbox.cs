using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class MailOutbox(HireDb db, MailSettings settings, MailScheduler scheduler)
{
    private readonly List<MailNotice> queued = [];

    // The request's transaction saves these rows before commit. Only after it
    // commits may Hangfire see their IDs. A recurring job covers a crash in between.
    public async Task Flush(CancellationToken ct)
    {
        if (queued.Count != 0) await db.SaveChangesAsync(ct);
    }

    public void Schedule()
    {
        foreach (var notice in queued) scheduler.Schedule(notice.Id, notice.ReadyAt);
    }

    private void Add(int applicationId, int? interviewId, int? reviewerId, string address,
        string kind, DateTimeOffset due, Guid series)
    {
        if (settings.Mode == "off") return;
        var notice = new MailNotice
        {
            ApplicationId = applicationId, InterviewId = interviewId, InterviewerId = reviewerId,
            Recipient = address, Kind = kind, DueAt = due, ReadyAt = due, Mode = settings.Mode, Series = series
        };
        db.Notifications.Add(notice);
        queued.Add(notice);
    }

    private Task<string> CandidateAddress(int applicationId, CancellationToken ct) =>
        (from a in db.Applications
         join c in db.Candidates on a.CandidateId equals c.Id
         where a.Id == applicationId
         select c.Email).SingleAsync(ct);

    public async Task Received(int applicationId, CancellationToken ct)
    {
        if (settings.Mode == "off") return;
        Add(applicationId, null, null, await CandidateAddress(applicationId, ct),
            "received", DateTimeOffset.UtcNow, Guid.NewGuid());
    }

    public async Task Invite(Interview interview, bool includeCandidate, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (settings.Mode == "off" || interview.StartsAt <= now) return;
        var candidate = await CandidateAddress(interview.ApplicationId, ct);
        if (includeCandidate) Plan(candidate, null);
        if (interview.InterviewerId is not int id) return;
        var address = await db.Accounts.Where(u => u.Id == id && u.Active && u.Role == Roles.Interviewer)
            .Select(u => u.Email).SingleOrDefaultAsync(ct);
        if (address == null || address == candidate) return;

        // A disabled reviewer may return with the same address. Resume their
        // outstanding reminders without adding the meeting to their calendar twice.
        var previous = await db.Notifications.Where(n => n.InterviewId == interview.Id &&
            n.InterviewerId == id && n.Mode == settings.Mode && n.Recipient == address).ToListAsync(ct);
        var active = previous.GroupBy(n => n.Series).FirstOrDefault(group =>
            group.Any(n => n.Kind == "invitation" && n.Status == "sent") &&
            !group.Any(n => n.Kind == "cancellation"));
        if (active == null) Plan(address, id);
        else
        {
            foreach (var reminder in active.Where(n => n.Kind is "reminder1" or "reminder24" &&
                         n.Status == "skipped" && n.DueAt > now))
            {
                reminder.Status = "pending";
                reminder.Detail = null;
                queued.Add(reminder);
            }
        }

        void Plan(string recipient, int? reviewer)
        {
            var series = Guid.NewGuid();
            Add(interview.ApplicationId, interview.Id, reviewer, recipient, "invitation", now, series);
            foreach (var hours in new[] { 24, 1 })
            {
                var due = interview.StartsAt.AddHours(-hours);
                if (due > now)
                    Add(interview.ApplicationId, interview.Id, reviewer, recipient, "reminder" + hours, due, series);
            }
        }
    }

    // Serialize a change with any in-flight delivery for this meeting. A cancellation
    // belongs to the original recipient's calendar series, even after reassignment.
    public async Task Close(int interviewId, bool reviewersOnly, bool cancel, CancellationToken ct)
    {
        var notices = await db.Notifications.FromSql($"""
            SELECT * FROM "Notifications" WHERE "InterviewId" = {interviewId}
            AND (NOT {reviewersOnly} OR "InterviewerId" IS NOT NULL) ORDER BY "Id" FOR UPDATE
            """).ToListAsync(ct);
        foreach (var group in notices.GroupBy(n => n.Series))
        {
            foreach (var pending in group.Where(n => n.Kind != "cancellation" && n.Status is "pending" or "failed"))
                pending.Skip("Mülakat veya görüşmeci değişti.");
            if (!cancel || group.Any(n => n.Kind == "cancellation")) continue;
            var invite = group.SingleOrDefault(n => n.Kind == "invitation" && n.Status == "sent");
            if (invite == null || invite.Mode != settings.Mode) continue;
            Add(invite.ApplicationId, interviewId, invite.InterviewerId, invite.Recipient,
                "cancellation", DateTimeOffset.UtcNow, group.Key);
        }
    }

    public async Task ReviewerChanged(int id, CancellationToken ct)
    {
        var meetings = await db.Interviews.Where(i => i.InterviewerId == id && i.Status == "scheduled").ToListAsync(ct);
        foreach (var meeting in meetings)
        {
            // Never send new details to an address removed by the administrator.
            await Close(meeting.Id, reviewersOnly: true, cancel: false, ct);
            await Invite(meeting, includeCandidate: false, ct);
        }
        await db.SaveChangesAsync(ct);
    }

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands)
    {
        api.MapGet("/notifications", List).Track("mail.list").RequireAuthorization(Roles.Recruiting);
        commands.MapPost("/notifications/{id:int}/retry", Retry).Track("mail.retry").RequireAuthorization(Roles.Recruiting);
    }

    private static async Task<IResult> List(int? applicationId, HireDb db, MailSettings settings, CancellationToken ct)
    {
        var items = await db.Notifications.Where(n => applicationId == null || n.ApplicationId == applicationId)
            .OrderByDescending(n => n.Id).Take(250)
            .Select(n => new
            {
                n.Id, n.ApplicationId, n.InterviewId, n.Kind, n.Mode,
                Audience = n.InterviewerId == null ? "candidate" : "interviewer",
                n.Recipient, n.Status, n.DueAt, n.SentAt, n.Attempts, n.Detail
            }).ToListAsync(ct);
        return Results.Ok(new { settings.Mode, items });
    }

    private static async Task<IResult> Retry(int id, MailOutbox outbox, HireDb db, MailSettings settings, CancellationToken ct)
    {
        var notice = await db.Notifications.FindAsync([id], ct) ?? throw new ApiError(404, "E-posta bulunamadı.");
        if (notice.Status != "failed" || notice.Mode != settings.Mode || settings.Mode == "off")
            throw new ApiError(409, "Yalnızca aynı gönderim ortamındaki başarısız iletiler yeniden denenebilir.");
        notice.Status = "pending";
        notice.Detail = null;
        notice.ReadyAt = DateTimeOffset.UtcNow;
        outbox.queued.Add(notice);
        db.Audit.Target(notice.Id, "Başarısız → Bekliyor");
        return Results.Ok(new { notice.Id });
    }
}
