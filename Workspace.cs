using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class Workspace
{
    public static async Task<IResult> Read(ClaimsPrincipal principal, HireDb db, MailSettings mail, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await WorkspaceAccess.IsCurrent(principal, db, ct)) return Results.Unauthorized();
        var id = principal.UserId();
        var restricted = principal.IsInRole(Roles.Interviewer);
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

        var snapshot = new
        {
            user,
            mailMode = mail.Mode,
            interviewers = await db.Accounts.Where(a => !restricted && a.Active && a.Role == Roles.Interviewer)
                .OrderBy(a => a.FullName).Select(a => new { a.Id, a.FullName, a.Username }).ToListAsync(ct),
            jobs = await jobs.OrderByDescending(j => j.CreatedAt).ToListAsync(ct),
            candidates = await candidates.OrderBy(c => c.Name).Select(c => new
            {
                c.Id, c.Name, c.CurrentRole, c.CreatedAt, c.Skills,
                Resume = restricted ? null : db.Resumes.Where(r => r.CandidateId == c.Id)
                    .Select(r => new { r.Id, r.FileName, r.Size, r.Pages, r.UploadedAt }).SingleOrDefault(),
                Email = restricted ? "" : c.Email, Phone = restricted ? "" : c.Phone, Source = restricted ? "" : c.Source
            }).ToListAsync(ct),
            applications = await applications.OrderByDescending(a => a.CreatedAt).ToListAsync(ct),
            interviews = await interviews.OrderBy(i => i.StartsAt).ToListAsync(ct),
            evaluations = await evaluations.Include(e => e.SkillScores).OrderByDescending(e => e.UpdatedAt).ToListAsync(ct),
            activities = await activities.OrderByDescending(e => e.Id).ToListAsync(ct)
        };
        await tx.CommitAsync(ct);
        return Results.Ok(snapshot);
    }
}
