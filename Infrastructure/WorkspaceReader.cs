using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class WorkspaceReader(HireDb db) : IWorkspaceReader
{
    public async Task<WorkspaceSnapshot> Read(int id, bool restricted, string mailMode, CancellationToken ct)
    {
        var user = await db.Accounts.Where(a => a.Id == id)
            .Select(a => new UserInfo(a.Id, a.Username, a.FullName, a.Role, a.Active)).SingleAsync(ct);
        var interviews = db.Interviews.AsNoTracking();
        var applications = db.Applications.AsNoTracking();
        var jobs = db.Jobs.AsNoTracking();
        var candidates = db.Candidates.AsNoTracking();
        var activities = db.Activities.AsNoTracking();
        var evaluations = db.Evaluations.AsNoTracking();
        if (restricted)
        {
            // Filter in SQL, before any contact fields or unrelated records are loaded.
            interviews = interviews.Where(i => i.InterviewerId == id && i.Status != "cancelled");
            applications = applications.Where(a => interviews.Any(i => i.ApplicationId == a.Id));
            jobs = jobs.Where(j => applications.Any(a => a.JobId == j.Id));
            candidates = candidates.Where(c => applications.Any(a => a.CandidateId == c.Id));
            evaluations = evaluations.Where(e => e.AuthorId == id && interviews.Any(i => i.Id == e.InterviewId));
            activities = activities.Where(e => e.Kind == "feedback" && e.AuthorId == id &&
                interviews.Any(i => i.Id == e.InterviewId));
        }

        return new WorkspaceSnapshot(user, mailMode,
            await db.Accounts.Where(a => !restricted && a.Active && a.Role == Roles.Interviewer)
                .OrderBy(a => a.FullName).Select(a => new InterviewerRow(a.Id, a.FullName, a.Username)).ToListAsync(ct),
            await jobs.OrderByDescending(j => j.CreatedAt).ToListAsync(ct),
            await candidates.OrderBy(c => c.Name).Select(c => new CandidateRow(
                c.Id, c.Name, c.CurrentRole, c.CreatedAt, c.Skills,
                restricted ? null : db.Resumes.Where(r => r.CandidateId == c.Id)
                    .Select(r => new ResumeInfo(r.Id, r.FileName, r.Size, r.Pages, r.UploadedAt)).SingleOrDefault(),
                restricted ? "" : c.Email, restricted ? "" : c.Phone, restricted ? "" : c.Source)).ToListAsync(ct),
            await applications.OrderByDescending(a => a.CreatedAt).ToListAsync(ct),
            await interviews.OrderBy(i => i.StartsAt).ToListAsync(ct),
            await evaluations.Include(e => e.SkillScores).OrderByDescending(e => e.UpdatedAt).ToListAsync(ct),
            await activities.OrderByDescending(e => e.Id).ToListAsync(ct));
    }
}
