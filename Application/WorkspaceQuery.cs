using MediatR;

namespace HireTrack;

public sealed record GetWorkspace : IQuery<WorkspaceSnapshot>;
public sealed record InterviewerRow(int Id, string FullName, string Username);
public sealed record ResumeInfo(Guid Id, string FileName, int Size, int Pages, DateTimeOffset UploadedAt);
public sealed record CandidateRow(int Id, string Name, string CurrentRole, DateTimeOffset CreatedAt, string[] Skills,
    ResumeInfo? Resume, string Email, string Phone, string Source);
public sealed record WorkspaceSnapshot(UserInfo User, string MailMode, List<InterviewerRow> Interviewers,
    List<Job> Jobs, List<CandidateRow> Candidates, List<Application> Applications, List<Interview> Interviews,
    List<InterviewEvaluation> Evaluations, List<Activity> Activities);

public interface IWorkspaceReader
{
    Task<WorkspaceSnapshot> Read(int id, bool restricted, string mailMode, CancellationToken ct);
}

public sealed class GetWorkspaceHandler(IWorkspaceReader reader, IActor actor, IMailHistory mail)
    : IRequestHandler<GetWorkspace, WorkspaceSnapshot>
{
    public Task<WorkspaceSnapshot> Handle(GetWorkspace request, CancellationToken ct) =>
        reader.Read(actor.Id, actor.Role == Roles.Interviewer, mail.Mode, ct);
}
