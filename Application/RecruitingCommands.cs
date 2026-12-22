using MediatR;
using static HireTrack.RecruitingRules;

namespace HireTrack;

public sealed record CreateJobCommand(string? Title, string? Department, string? Location, string? Mode,
    string? Description) : ICommand<IdResult>;
public sealed record SetJobStatusCommand(int Id, bool? IsOpen) : ICommand<IdResult>;
public sealed record ApplyCommand(int JobId, int? CandidateId, string? Name, string? Email,
    string? Phone, string? CurrentRole, string? Source) : ICommand<ApplicationCreated>;
public sealed record ApplicationCreated(int Id, int CandidateId);
public sealed record MoveApplicationCommand(int Id, string? Stage, string? ExpectedStage) : ICommand<IdResult>;
public sealed record AddNoteCommand(int Id, string? Text) : ICommand<IdResult>;

public interface IJobStore
{
    Task<Job?> FindJob(int id, CancellationToken ct);
    void Add(Job job);
    Task Save(CancellationToken ct);
}

public interface IApplicationStore
{
    Task<Application?> FindApplication(int id, CancellationToken ct);
    Task<bool> CandidateExists(int id, CancellationToken ct);
    Task<bool> EmailExists(string email, CancellationToken ct);
    Task<bool> HasApplication(int jobId, int candidateId, CancellationToken ct);
    Task<List<Interview>> Scheduled(int applicationId, CancellationToken ct);
    void Add(Candidate candidate);
    void Add(Application application);
    void Add(Activity activity);
    Task Save(CancellationToken ct);
}

public sealed class JobHandler(IJobStore jobs, IAuditTarget audit) :
    IRequestHandler<CreateJobCommand, IdResult>, IRequestHandler<SetJobStatusCommand, IdResult>
{
    public async Task<IdResult> Handle(CreateJobCommand input, CancellationToken ct)
    {
        var job = new Job
        {
            Title = input.Title!.Trim(), Department = input.Department!.Trim(), Location = input.Location!.Trim(),
            Mode = input.Mode!.Trim(), Description = input.Description?.Trim() ?? "", CreatedAt = DateTimeOffset.UtcNow
        };
        jobs.Add(job);
        await jobs.Save(ct);
        audit.Target(job.Id);
        return new(job.Id);
    }

    public async Task<IdResult> Handle(SetJobStatusCommand input, CancellationToken ct)
    {
        var job = await jobs.GetJob(input.Id, ct);
        var wasOpen = job.IsOpen;
        job.IsOpen = input.IsOpen!.Value;
        await jobs.Save(ct);
        audit.Target(job.Id, wasOpen == job.IsOpen ? "Durum değişmedi" : job.IsOpen ? "Kapalı → Açık" : "Açık → Kapalı");
        return new(job.Id);
    }
}

public sealed class ApplyHandler(IJobStore jobs, IApplicationStore store, IRecruitingMail mail, IAuditTarget audit)
    : IRequestHandler<ApplyCommand, ApplicationCreated>
{
    public async Task<ApplicationCreated> Handle(ApplyCommand input, CancellationToken ct)
    {
        var job = await jobs.GetJob(input.JobId, ct);
        if (!job.IsOpen) throw new UseCaseException(409, "Bu ilan yeni başvurulara kapalı.");

        var now = DateTimeOffset.UtcNow;
        int candidateId;
        if (input.CandidateId is int existingId)
        {
            if (!await store.CandidateExists(existingId, ct))
                throw new UseCaseException(404, "Aday bulunamadı.");
            if (await store.HasApplication(job.Id, existingId, ct))
                throw new UseCaseException(409, "Bu adayın seçilen ilana zaten bir başvurusu var.");
            candidateId = existingId;
        }
        else
        {
            var email = input.Email!.Trim().ToLowerInvariant();
            if (await store.EmailExists(email, ct))
                throw new UseCaseException(409, "Bu e-posta adresi kayıtlı. Kayıtlı aday listesinden seçim yapın.");
            var candidate = new Candidate
            {
                Name = input.Name!.Trim(), Email = email, Phone = input.Phone?.Trim() ?? "",
                CurrentRole = input.CurrentRole?.Trim() ?? "", Source = input.Source?.Trim() ?? "", CreatedAt = now
            };
            store.Add(candidate);
            await store.Save(ct);
            candidateId = candidate.Id;
        }

        // Flush generated keys inside the transaction shared with the receipt and activity.
        var application = new Application
        {
            CandidateId = candidateId, JobId = job.Id, CreatedAt = now, UpdatedAt = now
        };
        store.Add(application);
        await store.Save(ct);
        await mail.Received(application.Id, ct);
        store.Add(StageChange(application, null, application.Stage, now));
        await store.Save(ct);
        audit.Target(application.Id, $"İlan #{job.Id} · Aday #{candidateId}");
        return new(application.Id, candidateId);
    }
}

public sealed class MoveApplicationHandler(IApplicationStore store, IRecruitingMail mail, IAuditTarget audit)
    : IRequestHandler<MoveApplicationCommand, IdResult>
{
    public async Task<IdResult> Handle(MoveApplicationCommand input, CancellationToken ct)
    {
        var application = await store.GetApplication(input.Id, ct);
        if (application.Stage != input.ExpectedStage)
            throw new UseCaseException(409, "Başvuru aşaması değişti. Sayfayı yenileyin.");
        if (IsTerminal(application.Stage))
            throw new UseCaseException(409, "Bu başvurunun işe alım süreci sonuçlandı.");
        if (application.Stage == input.Stage)
        {
            audit.Target(input.Id, "Aşama değişmedi");
            return new(input.Id);
        }

        var now = DateTimeOffset.UtcNow;
        var entry = StageChange(application, application.Stage, input.Stage!, now);
        store.Add(entry);
        var summary = entry.Text;
        application.Stage = input.Stage!;
        if (IsTerminal(application.Stage))
        {
            var pending = await store.Scheduled(input.Id, ct);
            if (pending.Count > 0) summary += $" · {pending.Count} mülakat iptal edildi";
            foreach (var interview in pending)
            {
                await mail.Close(interview.Id, reviewersOnly: false, cancel: true, ct);
                interview.Status = "cancelled";
                store.Add(InterviewChange(application, interview, now));
            }
        }
        await store.Save(ct);
        audit.Target(input.Id, summary);
        return new(input.Id);
    }
}

public sealed class AddNoteHandler(IApplicationStore store, IAuditTarget audit) : IRequestHandler<AddNoteCommand, IdResult>
{
    public async Task<IdResult> Handle(AddNoteCommand input, CancellationToken ct)
    {
        var application = await store.GetApplication(input.Id, ct);
        var note = Record(application, "note", input.Text!.Trim(), DateTimeOffset.UtcNow);
        store.Add(note);
        await store.Save(ct);
        audit.Target(application.Id, $"Not #{note.Id}");
        return new(note.Id);
    }
}

internal static class RecruitingLookup
{
    public static async Task<Job> GetJob(this IJobStore store, int id, CancellationToken ct) =>
        await store.FindJob(id, ct) ?? throw new UseCaseException(404, "İlan bulunamadı.");

    public static async Task<Application> GetApplication(this IApplicationStore store, int id, CancellationToken ct) =>
        await store.FindApplication(id, ct) ?? throw new UseCaseException(404, "Başvuru bulunamadı.");

    public static async Task<Interview> GetInterview(this IInterviewStore calendar, int id, CancellationToken ct) =>
        await calendar.FindInterview(id, ct) ?? throw new UseCaseException(404, "Mülakat bulunamadı.");

    public static async Task<string> HostName(this IInterviewStore calendar, int userId, CancellationToken ct) =>
        await calendar.FindHost(userId, ct) ?? throw new UseCaseException(400, "Aktif bir görüşmeci hesabı seçin.");
}
