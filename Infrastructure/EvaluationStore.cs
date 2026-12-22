using Microsoft.EntityFrameworkCore;

namespace HireTrack;

internal sealed class EvaluationStore(HireDb db) : IEvaluationStore
{
    public Task<InterviewEvaluation?> Find(int interviewId, CancellationToken ct) =>
        db.Evaluations.Include(e => e.SkillScores).SingleOrDefaultAsync(e => e.InterviewId == interviewId, ct);

    public Task<string[]> CandidateSkills(int candidateId, CancellationToken ct) =>
        db.Candidates.Where(c => c.Id == candidateId).Select(c => c.Skills).SingleAsync(ct);

    public Task<string> AuthorName(int userId, CancellationToken ct) =>
        db.Accounts.Where(a => a.Id == userId).Select(a => a.FullName).SingleAsync(ct);

    public void Add(InterviewEvaluation assessment) => db.Evaluations.Add(assessment);
}

internal sealed class ComparisonReader(HireDb db) : IComparisonReader
{
    public Task<int[]> JobIds(int[] ids, CancellationToken ct) =>
        db.Applications.Where(a => ids.Contains(a.Id)).Select(a => a.JobId).ToArrayAsync(ct);

    public Task<EvaluationRound[]> CompletedRounds(int[] ids, CancellationToken ct) =>
        (from i in db.Interviews
         join e in db.Evaluations.AsNoTracking().Include(e => e.SkillScores) on i.Id equals e.InterviewId
         where i.Status == "completed" && ids.Contains(i.ApplicationId)
         select new EvaluationRound(i.ApplicationId, e)).ToArrayAsync(ct);
}
