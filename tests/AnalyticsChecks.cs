using System.Globalization;
using System.Text.Json;
using static Assertions;
using static System.Net.Http.HttpMethod;
using static System.Net.HttpStatusCode;

internal static class AnalyticsChecks
{
    private sealed record Metrics(string? Name, int Applications, int Candidates, int Active, int Rejected,
        int Hires, int Interviews, int Offers, decimal? HireRate, decimal? AverageDays, decimal? MedianDays, int TimedHires);
    private sealed record Milestone(string Stage, int Count, decimal? Rate, int BaseCount, int Advanced, decimal? StepRate);
    private sealed record Day(DateOnly Date, int Applications, int Hires);
    private sealed record Report(DateOnly From, DateOnly To, Metrics Summary, Metrics[] Departments,
        Metrics[] Sources, Milestone[] Stages, Day[] Trend);

    public static async Task Run(Uri origin, TestSession admin, string run)
    {
        var department = "Ürün & Veri " + run;
        var path = "analytics?department=" + Uri.EscapeDataString(department);
        var password = Guid.NewGuid().ToString("N");
        using var reviewer = new TestSession(origin);
        using var hr = new TestSession(origin);
        await reviewer.Send(Get, path, null, Unauthorized);
        async Task SignIn(TestSession user, string role)
        {
            var username = "stats." + role.ToLowerInvariant() + run;
            await admin.Send(Post, "users", new { username, role, fullName = "Rapor Ekibi", password }, Created);
            await user.Login(username, password, role);
        }
        await SignIn(reviewer, "Interviewer");
        await reviewer.Send(Get, path, null, Forbidden);
        await SignIn(hr, "HR");
        foreach (var range in new[]
        {
            "from=2025-02-29&to=2025-03-01", "from=2024-03-02&to=2024-03-01",
            "from=2024-01-01&to=2025-01-01"
        })
            await hr.Send(Get, path + "&" + range, null, BadRequest);

        var leapDay = await hr.Send(Get, path + "&from=2024-02-29&to=2024-02-29");
        var empty = leapDay.Deserialize<Report>(JsonSerializerOptions.Web)!;
        Check(empty.Summary is { Applications: 0, HireRate: null, AverageDays: null, MedianDays: null } &&
            empty.Departments.Length == 0 && empty.Sources.Length == 0 &&
            empty.Stages.All(s => s is { Count: 0, Rate: null, BaseCount: 0, Advanced: 0, StepRate: null }) &&
            empty.Trend.SequenceEqual([new Day(new DateOnly(2024, 2, 29), 0, 0)]),
            "Empty cohort must have a zero-filled trend and no computed rates or durations");
        Console.WriteLine("PASS analytics access, date bounds and empty cohorts");

        async Task<int> PostJob(string title) => Id(await admin.Send(Post, "jobs",
            new { title, department, location = "Ankara", mode = "Hibrit" }, Created));
        var first = await PostJob("Analist");
        var second = await PostJob("Uzman");
        var email = $"report-{run}@example.org";
        var hire = await admin.Send(Post, "applications", new
        {
            jobId = first, name = "Eylül Kaya", email, source = "Referans"
        }, Created);
        var other = Id(await admin.Send(Post, "applications", new
        {
            jobId = second, candidateId = hire.GetProperty("candidateId").GetInt32()
        }, Created));
        var active = Id(await admin.Send(Post, "applications", new
        {
            jobId = second, name = "Can Güven", email = $"active-{run}@example.org", source = "LinkedIn"
        }, Created));
        // One direct hire, one rejection and one applicant who revisits an earlier stage.
        async Task Move(int id, string expectedStage, string stage) =>
            await admin.Send(Put, $"applications/{id}/stage", new { expectedStage, stage }, OK);
        await Move(Id(hire), "applied", "hired");
        await Move(other, "applied", "rejected");
        await Move(active, "applied", "interview");
        await Move(active, "interview", "screening");
        await Move(active, "screening", "interview");
        await Move(active, "interview", "offer");
        await admin.Send(Post, $"applications/{other}/notes", new { text = "Teklif → İşe alındı" }, Created);
        await admin.Send(Put, $"jobs/{first}/status", new { isOpen = false }, OK);

        var response = await hr.Send(Get, path);
        var report = response.Deserialize<Report>(JsonSerializerOptions.Web)!;
        Check(!response.GetRawText().Contains(email), "Analytics exposed candidate contact details");
        Check(report.Summary is { Applications: 3, Candidates: 2, Active: 1, Rejected: 1, Hires: 1, Interviews: 1,
            Offers: 1, HireRate: 33.3m, AverageDays: 0, MedianDays: 0, TimedHires: 1 },
            "Incorrect cohort totals, distinct candidates, conversion or time to hire");
        Check(report.Departments.Single() == report.Summary with { Name = department },
            "The department breakdown must include closed and open jobs");
        Check(report.Sources.Length == 2 &&
            report.Sources.Single(s => s.Name == "Referans") is { Applications: 2, Candidates: 1, HireRate: 50 } &&
            report.Sources.Single(s => s.Name == "LinkedIn") is { Applications: 1, HireRate: 0, AverageDays: null, MedianDays: null },
            "Incorrect source attribution or treatment of zero hires");
        Check(report.Stages.SequenceEqual([new("applied", 3, 100, 3, 3, 100), new("screening", 1, 33.3m, 3, 1, 33.3m),
            new("interview", 1, 33.3m, 1, 1, 100), new("offer", 1, 33.3m, 1, 1, 100), new("hired", 1, 33.3m, 1, 0, 0)]),
            "Repeated, skipped or note-only stages changed conversion counts");
        Console.WriteLine("PASS department and source metrics, distinct candidates, skipped and revisited stages");

        // Derive each local date from the persisted application to allow crossing midnight during setup.
        var workspace = await admin.Send(Get, "workspace");
        DateOnly Applied(int id) => DateOnly.FromDateTime(Find(workspace, "applications", id)
            .GetProperty("createdAt").GetDateTimeOffset().ToOffset(TimeSpan.FromHours(3)).Date);
        var dates = new[] { Applied(Id(hire)), Applied(other), Applied(active) };
        var expected = Enumerable.Range(0, 30).Select(i => report.From.AddDays(i))
            .Select(day => new Day(day, dates.Count(d => d == day), day == dates[0] ? 1 : 0));
        Check(report.To == report.From.AddDays(29) && report.Trend.SequenceEqual(expected),
            "Daily series should cover the full 30-day cohort using Türkiye dates");
        var date = dates[0].ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var single = (await admin.Send(Get, $"{path}&from={date}&to={date}")).Deserialize<Report>(JsonSerializerOptions.Web)!;
        Check(single.Trend.Single() == expected.Single(d => d.Date == dates[0]) && single.Summary.Hires == 1,
            "Inclusive single-day filter dropped a hire");
        Console.WriteLine("PASS zero-filled daily trends and inclusive application dates");
    }
}
