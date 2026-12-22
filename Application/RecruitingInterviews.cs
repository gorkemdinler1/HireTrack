using MediatR;
using static HireTrack.RecruitingRules;

namespace HireTrack;

public sealed record ScheduleInterviewCommand(int ApplicationId, DateTimeOffset? StartsAt, int Minutes,
    string? Interviewer, string? Location, int? InterviewerId) : ICommand<IdResult>;
public sealed record AssignInterviewerCommand(int Id, int InterviewerId) : ICommand<IdResult>;
public sealed record AddFeedbackCommand(int Id, string? Text) : ICommand<IdResult>;
public sealed record SetInterviewStatusCommand(int Id, string? Status) : ICommand<IdResult>;

public interface IInterviewStore
{
    Task<Interview?> FindInterview(int id, CancellationToken ct);
    Task<string?> FindHost(int userId, CancellationToken ct);
    Task<List<BusySlot>> Nearby(Interview meeting, CancellationToken ct);
    void Add(Interview interview);
}

public sealed class BookingHandler(IApplicationStore applications, IInterviewStore calendar,
    IRecruitingMail mail, IAuditTarget audit) :
    IRequestHandler<ScheduleInterviewCommand, IdResult>, IRequestHandler<AssignInterviewerCommand, IdResult>
{
    public async Task<IdResult> Handle(ScheduleInterviewCommand input, CancellationToken ct)
    {
        var application = await applications.GetApplication(input.ApplicationId, ct);
        if (IsTerminal(application.Stage))
            throw new UseCaseException(409, "Bu başvurunun işe alım süreci sonuçlandı.");
        var now = DateTimeOffset.UtcNow;
        var startsAt = input.StartsAt!.Value.ToUniversalTime();
        if (startsAt <= now) throw new UseCaseException(400, "Gelecekteki bir tarih ve saat seçin.");
        var interview = new Interview
        {
            ApplicationId = application.Id, StartsAt = startsAt, Minutes = input.Minutes,
            InterviewerId = input.InterviewerId,
            Interviewer = input.InterviewerId is int userId ? await calendar.HostName(userId, ct) : input.Interviewer!.Trim(),
            Location = input.Location!.Trim(), CreatedAt = now
        };

        await CheckConflicts(interview, application, ct);
        calendar.Add(interview);
        applications.Add(InterviewChange(application, interview, now));
        await applications.Save(ct);
        await mail.Invite(interview, includeCandidate: true, ct);
        audit.Target(interview.Id, $"Başvuru #{application.Id} · {Reviewer(interview.InterviewerId)}");
        return new(interview.Id);
    }

    public async Task<IdResult> Handle(AssignInterviewerCommand input, CancellationToken ct)
    {
        var interview = await calendar.GetInterview(input.Id, ct);
        if (interview.Status != "scheduled")
            throw new UseCaseException(409, "Yalnızca planlanmış mülakatlara görüşmeci atanabilir.");
        var application = await applications.GetApplication(interview.ApplicationId, ct);
        var previous = interview.InterviewerId;
        if (previous == input.InterviewerId)
        {
            audit.Target(input.Id, "Görüşmeci değişmedi");
            return new(input.Id);
        }
        interview.Interviewer = await calendar.HostName(input.InterviewerId, ct);
        interview.InterviewerId = input.InterviewerId;
        await CheckConflicts(interview, application, ct);
        await mail.Close(input.Id, reviewersOnly: true, cancel: true, ct);
        await mail.Invite(interview, includeCandidate: false, ct);
        applications.Add(Record(application, "interview", $"Görüşmeci atandı · {interview.Interviewer}", DateTimeOffset.UtcNow));
        await applications.Save(ct);
        audit.Target(input.Id, $"{Reviewer(previous)} → {Reviewer(interview.InterviewerId)}");
        return new(input.Id);
    }

    private async Task CheckConflicts(Interview interview, Application application, CancellationToken ct)
    {
        foreach (var slot in await calendar.Nearby(interview, ct))
        {
            switch (slot.ConflictWith(interview, application.CandidateId))
            {
                case BookingConflict.Candidate:
                    throw new UseCaseException(409, "Adayın bu saat aralığında başka bir mülakatı var.");
                case BookingConflict.Interviewer:
                    throw new UseCaseException(409, "Görüşmecinin bu saat aralığında başka bir mülakatı var.");
            }
        }
    }

    private static string Reviewer(int? id) => id.HasValue ? $"Görüşmeci #{id}" : "Dış görüşmeci";
}

public sealed class InterviewOutcomeHandler(IApplicationStore applications, IInterviewStore calendar,
    IRecruitingMail mail, IAuditTarget audit, IActor actor) :
    IRequestHandler<AddFeedbackCommand, IdResult>, IRequestHandler<SetInterviewStatusCommand, IdResult>
{
    public async Task<IdResult> Handle(AddFeedbackCommand input, CancellationToken ct)
    {
        var interview = await calendar.GetInterview(input.Id, ct);
        var now = DateTimeOffset.UtcNow;
        if (interview.StartsAt > now) throw new UseCaseException(409, "Mülakat henüz başlamadı.");
        var application = await applications.GetApplication(interview.ApplicationId, ct);
        var entry = Record(application, "feedback", $"{interview.Interviewer} · {input.Text!.Trim()}", now);
        entry.AuthorId = actor.Id;
        entry.InterviewId = input.Id;
        applications.Add(entry);
        await applications.Save(ct);
        audit.Target(interview.Id, $"Geri bildirim #{entry.Id}");
        return new(entry.Id);
    }

    public async Task<IdResult> Handle(SetInterviewStatusCommand input, CancellationToken ct)
    {
        var interview = await calendar.GetInterview(input.Id, ct);
        if (actor.Role == Roles.Interviewer && input.Status != "completed")
            throw new UseCaseException(403, "Görüşmeci mülakatı iptal edemez.");
        if (interview.Status != "scheduled") throw new UseCaseException(409, "Bu mülakat daha önce sonuçlandırıldı.");
        var now = DateTimeOffset.UtcNow;
        if (input.Status == "completed" && interview.StartsAt > now)
            throw new UseCaseException(409, "Henüz başlamamış bir mülakat tamamlanamaz.");

        var application = await applications.GetApplication(interview.ApplicationId, ct);
        await mail.Close(input.Id, reviewersOnly: false, cancel: input.Status == "cancelled", ct);
        interview.Status = input.Status!;
        applications.Add(InterviewChange(application, interview, now));
        await applications.Save(ct);
        audit.Target(input.Id, interview.Status == "completed" ? "Planlandı → Tamamlandı" : "Planlandı → İptal edildi");
        return new(input.Id);
    }
}
