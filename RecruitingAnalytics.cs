using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class RecruitingAnalytics
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] Milestones = ["applied", "screening", "interview", "offer", "hired"];

    // Current outcomes of a cohort selected by application date. Events can occur
    // after the upper date bound: hiring a member of an older cohort still counts.
    public static async Task<IResult> Read(string? from, string? to, string? department,
        ClaimsPrincipal principal, HireDb db, CancellationToken ct)
    {
        var end = Parse(to) ?? LocalDay(DateTimeOffset.UtcNow);
        var start = Parse(from) ?? end.AddDays(-29);
        var length = end.DayNumber - start.DayNumber + 1;
        if (length is < 1 or > 366)
            throw new ApiError(400, "Başlangıç ve bitiş sırasını kontrol edin. En fazla 366 gün seçebilirsiniz.");
        if (department?.Length > 100) throw new ApiError(400, "Geçersiz departman.");
        var lower = Midnight(start);
        var upper = Midnight(end.AddDays(1));

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await WorkspaceAccess.IsCurrent(principal, db, ct)) return Results.Unauthorized();
        var cohort = from a in db.Applications
                     join job in db.Jobs on a.JobId equals job.Id
                     where a.CreatedAt >= lower && a.CreatedAt < upper
                     select new { a.Id, a.CandidateId, a.CreatedAt, a.Stage, job.Department };
        if (!string.IsNullOrEmpty(department))
            cohort = cohort.Where(a => a.Department == department);

        // Only fetch fields needed by the aggregates. The two narrow queries use
        // one snapshot so a concurrent stage move can't split the report.
        var applications = await (from a in cohort
                                  join c in db.Candidates on a.CandidateId equals c.Id
                                  select new Entry(a.Id, a.CandidateId, a.CreatedAt, a.Stage, a.Department, c.Source))
                                  .ToDictionaryAsync(a => a.Id, ct);
        var history = from e in db.Activities
                      join a in cohort on e.ApplicationId equals a.Id
                      where e.Kind == "stage" && e.ToStage != null && e.CreatedAt >= a.CreatedAt
                      orderby e.CreatedAt, e.Id
                      select new { e.ApplicationId, e.ToStage, e.CreatedAt };
        await foreach (var e in history.AsAsyncEnumerable().WithCancellation(ct))
            applications[e.ApplicationId].Visit(e.ToStage!, e.CreatedAt);
        await tx.CommitAsync(ct);

        var rows = applications.Values;
        foreach (var entry in rows) entry.Visit(entry.Stage, null);
        var byDay = rows.ToLookup(a => LocalDay(a.CreatedAt));
        var trend = Enumerable.Range(0, length).Select(i =>
        {
            var date = start.AddDays(i);
            var day = byDay[date];
            return new { date, applications = day.Count(), hires = day.Count(a => a.Stage == "hired") };
        });
        var stages = Milestones.Select((stage, i) =>
        {
            int count = rows.Count(a => a.Reached.Contains(stage));
            int baseCount = i == 0 ? rows.Count : rows.Count(a => a.Reached.Contains(Milestones[i - 1]));
            int advanced = i == 0 ? count : rows.Count(a => a.Advanced.Contains(stage));
            return new { stage, count, rate = Rate(count, rows.Count), baseCount, advanced, stepRate = Rate(advanced, baseCount) };
        });
        return Results.Ok(new
        {
            from = start, to = end, department, summary = Summarize(rows), stages, trend,
            departments = Group(rows, a => a.Department),
            sources = Group(rows, a => string.IsNullOrWhiteSpace(a.Source) ? "Belirtilmedi" : a.Source)
        });
    }

    private sealed record Entry(int Id, int CandidateId, DateTimeOffset CreatedAt, string Stage, string Department, string Source)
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

    private sealed record Metrics(string? Name, int Applications, int Candidates, int Active, int Rejected,
        int Interviews, int Offers, int Hires, double? HireRate, int TimedHires, double? AverageDays, double? MedianDays);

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
    private static DateOnly LocalDay(DateTimeOffset stamp) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(stamp, Istanbul).DateTime);
    private static DateTimeOffset Midnight(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Istanbul);

    private static DateOnly? Parse(string? text)
    {
        if (text == null) return null;
        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            || day.Year is < 1900 or > 9998)
            throw new ApiError(400, "Tarihi YYYY-AA-GG biçiminde girin.");
        return day;
    }
}
