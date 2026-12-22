using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class AnalyticsReader(HireDb db) : IAnalyticsReader
{
    private sealed class Cohort
    {
        public int Id { get; init; }
        public int CandidateId { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public required string Stage { get; init; }
        public required string Department { get; init; }
    }

    private IQueryable<Cohort> SelectCohort(DateTimeOffset lower, DateTimeOffset upper, string? department) =>
        from a in db.Applications
        join job in db.Jobs on a.JobId equals job.Id
        where a.CreatedAt >= lower && a.CreatedAt < upper && (string.IsNullOrEmpty(department) || job.Department == department)
        select new Cohort
        {
            Id = a.Id, CandidateId = a.CandidateId, CreatedAt = a.CreatedAt,
            Stage = a.Stage, Department = job.Department
        };

    public Task<List<CohortRow>> Applications(DateTimeOffset lower, DateTimeOffset upper, string? department, CancellationToken ct) =>
        (from a in SelectCohort(lower, upper, department)
         join c in db.Candidates on a.CandidateId equals c.Id
         select new CohortRow(a.Id, a.CandidateId, a.CreatedAt, a.Stage, a.Department, c.Source)).ToListAsync(ct);

    public IAsyncEnumerable<StageVisit> Visits(DateTimeOffset lower, DateTimeOffset upper, string? department) =>
        (from e in db.Activities
         join a in SelectCohort(lower, upper, department) on e.ApplicationId equals a.Id
         where e.Kind == "stage" && e.ToStage != null && e.CreatedAt >= a.CreatedAt
         orderby e.CreatedAt, e.Id
         select new StageVisit(e.ApplicationId, e.ToStage!, e.CreatedAt)).AsAsyncEnumerable();
}
