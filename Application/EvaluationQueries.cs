using FluentValidation;
using MediatR;

namespace HireTrack;

public sealed record CompareApplicationsQuery(int[] Ids) : IQuery<ComparisonResult>;
public sealed record ComparisonResult(int JobId, EvaluationSummary[] Applications);
public sealed record EvaluationSummary(int ApplicationId, int Count, LatestEvaluation? Latest,
    decimal? Technical, decimal? Knowledge, decimal? ProblemSolving, decimal? Practical, decimal? Communication,
    SkillAverage[] SkillScores);
public sealed record LatestEvaluation(string AuthorName, DateTimeOffset UpdatedAt, string Strengths, string Improvements);
public sealed record SkillAverage(string Skill, decimal Score, int Count);
public sealed record EvaluationRound(int ApplicationId, InterviewEvaluation Evaluation);

public interface IComparisonReader
{
    Task<int[]> JobIds(int[] ids, CancellationToken ct);
    Task<EvaluationRound[]> CompletedRounds(int[] ids, CancellationToken ct);
}

public sealed class CompareApplicationsValidator : AbstractValidator<CompareApplicationsQuery>
{
    public CompareApplicationsValidator() =>
        RuleFor(x => x.Ids).Must(ids => ids is { Length: >= 2 and <= 4 } &&
            ids.All(id => id > 0) && ids.Distinct().Count() == ids.Length)
            .WithMessage("Karşılaştırmak için 2–4 farklı başvuru seçin.");
}

public sealed class CompareApplicationsHandler(IComparisonReader reader, IAuditTarget audit)
    : IRequestHandler<CompareApplicationsQuery, ComparisonResult>
{
    public async Task<ComparisonResult> Handle(CompareApplicationsQuery request, CancellationToken ct)
    {
        var jobs = await reader.JobIds(request.Ids, ct);
        if (jobs.Length != request.Ids.Length) throw new UseCaseException(404, "Başvuru bulunamadı.");
        if (jobs.Distinct().Count() != 1) throw new UseCaseException(400, "Aynı ilana ait başvuruları seçin.");
        var rounds = (await reader.CompletedRounds(request.Ids, ct)).ToLookup(r => r.ApplicationId, r => r.Evaluation);
        var applications = request.Ids.Select(id => Summarize(id, rounds[id].ToArray())).ToArray();
        audit.Target(jobs[0], $"{applications.Length} başvuru karşılaştırıldı");
        return new(jobs[0], applications);
    }

    private static EvaluationSummary Summarize(int applicationId, InterviewEvaluation[] rounds)
    {
        static decimal Rounded(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
        decimal? Mean(Func<InterviewEvaluation, int> selector, int divisor = 1) =>
            rounds.Length == 0 ? null : Rounded(rounds.Sum(selector) / (decimal)rounds.Length / divisor);
        var last = rounds.OrderByDescending(e => e.UpdatedAt).ThenByDescending(e => e.InterviewId).FirstOrDefault();
        var latest = last == null ? null : new LatestEvaluation(last.AuthorName, last.UpdatedAt, last.Strengths, last.Improvements);
        var skills = rounds.SelectMany(e => e.SkillScores)
            .GroupBy(r => RecruitingRules.NameKey(r.Skill)).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new SkillAverage(g.First().Skill, Rounded(g.Average(r => (decimal)r.Score)), g.Count()))
            .ToArray();
        return new(applicationId, rounds.Length, latest, Mean(e => e.TechnicalTotal, 3),
            Mean(e => e.Knowledge), Mean(e => e.ProblemSolving), Mean(e => e.Practical), Mean(e => e.Communication), skills);
    }
}
