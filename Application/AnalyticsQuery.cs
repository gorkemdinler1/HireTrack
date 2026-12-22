using System.Globalization;
using FluentValidation;
using MediatR;
using static HireTrack.ReportDates;

namespace HireTrack;

public sealed record GetAnalytics(string? From, string? To, string? Department) : IQuery<AnalyticsReport>;
public sealed record DailyTrend(DateOnly Date, int Applications, int Hires);
public sealed record Milestone(string Stage, int Count, double? Rate, int BaseCount, int Advanced, double? StepRate);
public sealed record AnalyticsReport(DateOnly From, DateOnly To, string? Department, Metrics Summary,
    IEnumerable<Milestone> Stages, IEnumerable<DailyTrend> Trend, IEnumerable<Metrics> Departments, IEnumerable<Metrics> Sources);
public sealed record Metrics(string? Name, int Applications, int Candidates, int Active, int Rejected,
    int Interviews, int Offers, int Hires, double? HireRate, int TimedHires, double? AverageDays, double? MedianDays);

public sealed class GetAnalyticsValidator : AbstractValidator<GetAnalytics>
{
    public GetAnalyticsValidator()
    {
        RuleFor(q => q.Department).MaximumLength(100).WithMessage("Geçersiz departman.");
        RuleFor(q => q.From).Must(Valid).WithMessage("Tarihi YYYY-AA-GG biçiminde girin.");
        RuleFor(q => q.To).Must(Valid).WithMessage("Tarihi YYYY-AA-GG biçiminde girin.");
    }
}

public sealed record CohortRow(int Id, int CandidateId, DateTimeOffset CreatedAt, string Stage, string Department, string Source);
public sealed record StageVisit(int ApplicationId, string Stage, DateTimeOffset At);

public interface IAnalyticsReader
{
    Task<List<CohortRow>> Applications(DateTimeOffset lower, DateTimeOffset upper, string? department, CancellationToken ct);
    IAsyncEnumerable<StageVisit> Visits(DateTimeOffset lower, DateTimeOffset upper, string? department);
}

public sealed class GetAnalyticsHandler(IAnalyticsReader reader) : IRequestHandler<GetAnalytics, AnalyticsReport>
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] Milestones = ["applied", "screening", "interview", "offer", "hired"];

    // Current outcomes of a cohort selected by application date. Events can occur
    // after the upper date bound: hiring a member of an older cohort still counts.
    public async Task<AnalyticsReport> Handle(GetAnalytics query, CancellationToken ct)
    {
        var (from, to, department) = query;
        var end = Parse(to) ?? LocalDay(DateTimeOffset.UtcNow);
        var start = Parse(from) ?? end.AddDays(-29);
        var length = end.DayNumber - start.DayNumber + 1;
        if (length is < 1 or > 366)
            throw new UseCaseException(400, "Başlangıç ve bitiş sırasını kontrol edin. En fazla 366 gün seçebilirsiniz.");
        var lower = Midnight(start);
        var upper = Midnight(end.AddDays(1));
        var cohort = await reader.Applications(lower, upper, department, ct);
        var applications = cohort.ToDictionary(a => a.Id, a => new Entry(a.CandidateId, a.CreatedAt, a.Stage, a.Department, a.Source));
        await foreach (var e in reader.Visits(lower, upper, department).WithCancellation(ct))
            applications[e.ApplicationId].Visit(e.Stage, e.At);

        var rows = applications.Values;
        foreach (var entry in rows) entry.Visit(entry.Stage, null);
        var byDay = rows.ToLookup(a => LocalDay(a.CreatedAt));
        var trend = Enumerable.Range(0, length).Select(i =>
        {
            var date = start.AddDays(i);
            var day = byDay[date];
            return new DailyTrend(date, day.Count(), day.Count(a => a.Stage == "hired"));
        });
        var stages = Milestones.Select((stage, i) =>
        {
            int count = rows.Count(a => a.Reached.Contains(stage));
            int baseCount = i == 0 ? rows.Count : rows.Count(a => a.Reached.Contains(Milestones[i - 1]));
            int advanced = i == 0 ? count : rows.Count(a => a.Advanced.Contains(stage));
            return new Milestone(stage, count, Rate(count, rows.Count), baseCount, advanced, Rate(advanced, baseCount));
        });
        return new(start, end, department, Summarize(rows), stages, trend, Group(rows, a => a.Department),
            Group(rows, a => string.IsNullOrWhiteSpace(a.Source) ? "Belirtilmedi" : a.Source));
    }

    private sealed record Entry(int CandidateId, DateTimeOffset CreatedAt, string Stage, string Department, string Source)
    {
        public HashSet<string> Reached { get; } = ["applied"];
        public HashSet<string> Advanced { get; } = [];
        public double? Days { get; private set; }

        public void Visit(string stage, DateTimeOffset? at)
        {
            // A return to a stage can complete an ordered pair for the first time.
            // Never infer skipped steps or use a subsequent note as a hire date.
            int index = Array.IndexOf(Milestones, stage);
            if (index > 0 && Reached.Contains(Milestones[index - 1])) Advanced.Add(stage);
            Reached.Add(stage);
            if (stage == "hired" && Stage == "hired" && at.HasValue)
                Days ??= (at.Value - CreatedAt).TotalDays;
        }
    }

    private static Metrics Summarize(ICollection<Entry> rows, string? name = null)
    {
        int hires = rows.Count(a => a.Stage == "hired");
        int rejected = rows.Count(a => a.Stage == "rejected");
        var durations = rows.Where(a => a.Days.HasValue).Select(a => a.Days!.Value).Order().ToArray();
        int n = durations.Length;
        return new Metrics(name, rows.Count, rows.Select(a => a.CandidateId).Distinct().Count(),
            rows.Count - hires - rejected, rejected,
            rows.Count(a => a.Reached.Contains("interview")), rows.Count(a => a.Reached.Contains("offer")),
            hires, Rate(hires, rows.Count), n, n == 0 ? null : Round(durations.Average()),
            n == 0 ? null : Round((durations[(n - 1) / 2] + durations[n / 2]) / 2));
    }

    private static IEnumerable<Metrics> Group(IEnumerable<Entry> rows, Func<Entry, string> key) =>
        rows.GroupBy(key).Select(g => Summarize(g.ToList(), g.Key))
            .OrderByDescending(m => m.Applications).ThenBy(m => m.Name, StringComparer.Create(Turkish, false));

    private static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
    private static double? Rate(int count, int total) => total == 0 ? null : Round(100d * count / total);
}
