using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HireTrack;

public static class RecruitingRegistration
{
    public static IServiceCollection AddRecruitingStores(this IServiceCollection services)
    {
        services.AddScoped<RecruitingStore>();
        services.AddScoped<IJobStore>(sp => sp.GetRequiredService<RecruitingStore>());
        services.AddScoped<IApplicationStore>(sp => sp.GetRequiredService<RecruitingStore>());
        services.AddScoped<IInterviewStore, InterviewStore>();
        services.AddScoped<IEvaluationStore, EvaluationStore>();
        services.AddScoped<IComparisonReader, ComparisonReader>();
        return services;
    }
}

public sealed class RecruitingStore(HireDb db) : IJobStore, IApplicationStore
{
    public Task<Job?> FindJob(int id, CancellationToken ct) => db.Jobs.FindAsync([id], ct).AsTask();

    public Task<Application?> FindApplication(int id, CancellationToken ct) =>
        db.Applications.FindAsync([id], ct).AsTask();

    public Task<bool> CandidateExists(int id, CancellationToken ct) =>
        db.Candidates.AnyAsync(c => c.Id == id, ct);

    public Task<bool> EmailExists(string email, CancellationToken ct) =>
        db.Candidates.AnyAsync(c => c.Email == email, ct);

    public Task<bool> HasApplication(int jobId, int candidateId, CancellationToken ct) =>
        db.Applications.AnyAsync(a => a.CandidateId == candidateId && a.JobId == jobId, ct);

    public Task<List<Interview>> Scheduled(int applicationId, CancellationToken ct) =>
        db.Interviews.Where(i => i.ApplicationId == applicationId && i.Status == "scheduled").ToListAsync(ct);

    public void Add(Job job) => db.Jobs.Add(job);
    public void Add(Candidate candidate) => db.Candidates.Add(candidate);
    public void Add(Application application) => db.Applications.Add(application);
    public void Add(Activity activity) => db.Activities.Add(activity);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);

    public static void LogStage(HireDb db, Application application, string? from, string to, DateTimeOffset at) =>
        db.Activities.Add(RecruitingRules.StageChange(application, from, to, at));
}

internal sealed class InterviewStore(HireDb db, IActor actor) : IInterviewStore
{
    public Task<Interview?> FindInterview(int id, CancellationToken ct)
    {
        var query = db.Interviews.AsQueryable();
        if (actor.Role == Roles.Interviewer)
        {
            var reviewer = actor.Id;
            query = query.Where(i => i.InterviewerId == reviewer && i.Status != "cancelled");
        }
        return query.SingleOrDefaultAsync(i => i.Id == id, ct);
    }

    public Task<string?> FindHost(int userId, CancellationToken ct) =>
        db.Accounts.Where(a => a.Id == userId && a.Active && a.Role == Roles.Interviewer)
            .Select(a => a.FullName).SingleOrDefaultAsync(ct);

    public Task<List<BusySlot>> Nearby(Interview meeting, CancellationToken ct)
    {
        // Bound the calendar scan using the longest permitted booking.
        var earliest = meeting.StartsAt.AddMinutes(-BusySlot.MaxMinutes);
        var end = meeting.StartsAt.AddMinutes(meeting.Minutes);
        return (from other in db.Interviews
                join app in db.Applications on other.ApplicationId equals app.Id
                where other.Id != meeting.Id && other.Status == "scheduled"
                    && other.StartsAt > earliest && other.StartsAt < end
                select new BusySlot(other.StartsAt, other.Minutes, other.Interviewer, other.InterviewerId, app.CandidateId))
            .ToListAsync(ct);
    }

    public void Add(Interview interview) => db.Interviews.Add(interview);
}
