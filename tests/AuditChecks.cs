using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using static Assertions;
using static System.Net.Http.HttpMethod;
using static System.Net.HttpStatusCode;

internal static class AuditChecks
{
    private sealed record Entry(long Id, DateTimeOffset OccurredAt, int? ActorId, string? ActorName, string? Role,
        string Category, string Action, int? TargetId, string? Summary, string Outcome, int? StatusCode, string TraceId);
    private sealed record Page(Entry[] Items, long? NextBefore);

    public static async Task Run(Uri origin, TestSession admin, string run)
    {
        var password = Guid.NewGuid().ToString("N");
        var privateText = "private-" + run;
        var username = "audit.hr." + run;
        var email = $"audit-candidate-{run}@example.org";
        using var hr = new TestSession(origin);
        using var reviewer = new TestSession(origin);
        var actor = Id(await admin.Send(Post, "users", new
        {
            username, fullName = "Audit Test", role = "HR", password
        }, Created));
        var panel = "audit.panel." + run;
        await admin.Send(Post, "users", new { username = panel, fullName = "Test Panel", role = "Interviewer", password }, Created);

        await Problem(hr, Get, "audit", null, Unauthorized);
        var rejected = await Problem(hr, Post, "session", new { username = privateText, password }, Unauthorized);
        await hr.Login(username, password, "HR");
        await reviewer.Login(panel, password, "Interviewer");
        await Problem(reviewer, Get, "audit", null, Forbidden);
        var denied = await Problem(hr, Get, "audit", null, Forbidden);

        async Task<Page> Read(string query)
        {
            var result = await admin.Send(Get, "audit?" + query, null, OK);
            var json = result.GetRawText();
            foreach (var secret in new[] { password, email, privateText, hr.RefreshCookie.Value, "passwordHash", "hiretrack.access" })
                Check(!json.Contains(secret, StringComparison.OrdinalIgnoreCase), "Audit data contained a credential or private value");
            return result.Deserialize<Page>(JsonSerializerOptions.Web)!;
        }

        async Task<Entry> ByTrace(string trace)
        {
            var page = await Read("traceId=" + trace);
            Check(page.Items.Length == 1 && page.Items[0].TraceId == trace, "Missing or duplicate request audit record");
            return page.Items[0];
        }

        Check(await ByTrace(rejected) is { Action: "session.login", ActorId: null, Outcome: "denied", StatusCode: 401 },
            "Failed login was attributed to an authenticated user");
        var access = await ByTrace(denied);
        Check(access is { Action: "audit.list", Role: "HR", Outcome: "denied", StatusCode: 403 } &&
            access.ActorId == actor && access.ActorName == username, "Incorrect audit access attribution");
        var sessions = await Read($"actorId={actor}&category=session");
        Check(sessions.Items.Any(e => e.Action == "session.login" && e.Outcome == "success" && e.ActorId == actor),
            "Login did not record the new identity");
        Console.WriteLine("PASS admin-only audit, denied requests and session attribution");

        var jobId = Id(await hr.Send(Post, "jobs", new
        {
            title = "Test", department = "Kalite", location = "Ankara", mode = "Hibrit", description = privateText
        }, Created));
        var id = Id(await hr.Send(Post, "applications", new { jobId, name = privateText, email }, Created));
        var path = $"applications/{id}";
        await hr.Send(Post, path + "/notes", new { text = privateText }, Created);
        using var move = await hr.Request(Put, path + "/stage", new { stage = "interview", expectedStage = "applied" });
        Check(move.StatusCode == OK, "Stage move failed");
        var change = await ByTrace(Trace(move));
        Check(change is { Action: "application.stage", Outcome: "success", StatusCode: 200 } &&
            change.TargetId == id && change.Summary?.Contains("Başvuru → Mülakat") == true,
            "Committed stage change missing its target or transition");
        var stale = await Problem(hr, Put, path + "/stage", new { stage = "offer", expectedStage = "applied" }, Conflict);
        var invalid = await Problem(hr, Put, path + "/stage", new { stage = privateText, expectedStage = "interview" }, BadRequest);
        var conflict = await ByTrace(stale);
        Check(conflict is { Action: "application.stage", Outcome: "failed", StatusCode: 409 } && conflict.ActorId == actor &&
            (await ByTrace(invalid)) is { Outcome: "failed", StatusCode: 400 }, "Rejected stage changes were recorded as committed");
        using var malformed = new StringContent("{", Encoding.UTF8, "application/json");
        await Problem(hr, Post, "jobs", malformed, BadRequest);
        var snapshot = await hr.Send(Get, "workspace");
        Check(Text(Find(snapshot, "applications", id), "stage") == "interview" &&
            Events(snapshot, id, "stage").Count() == 1, "Failed request changed the application history");
        Console.WriteLine("PASS correlated ProblemDetails, malformed JSON and committed versus rejected changes");

        // Isolate the new actor so concurrent notification jobs cannot move this cursor.
        var filter = $"actorId={actor}&category=application&outcome=success&limit=2";
        var first = await Read(filter);
        Check(first.Items.Length == 2 && first.NextBefore is > 0, "Missing audit cursor");
        var second = await Read($"{filter}&before={first.NextBefore}");
        var rows = first.Items.Concat(second.Items).ToArray();
        Check(rows.Select(e => e.Action).SequenceEqual(["application.stage", "application.note", "application.create"]) &&
            rows.All(e => e.ActorId == actor && e.TargetId == id && e.Outcome == "success") &&
            rows[0].Id > rows[1].Id && rows[1].Id > rows[2].Id && second.NextBefore == null,
            "Audit filters or cursor returned incorrect or duplicate results");
        var day = conflict.OccurredAt.ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var failures = await Read($"actorId={actor}&outcome=failed&from={day}&to={day}");
        Check(failures.Items.Any(e => e.TraceId == stale) && failures.Items.All(e => e.Outcome == "failed"),
            "Audit date or outcome filtering failed");
        await Read($"actorId={actor}");
        foreach (var query in new[] { "limit=0", "limit=101", "from=2026-02-03&to=2026-02-02" })
            await Problem(admin, Get, "audit?" + query, null, BadRequest);
        Console.WriteLine("PASS audit cursor, actor, category, date and outcome filters with private fields excluded");
    }

    private static string Trace(HttpResponseMessage response)
    {
        var trace = response.Headers.GetValues("X-Trace-Id").Single();
        Check(trace.Length == 32 && trace.All(char.IsAsciiHexDigit), "Invalid request trace ID");
        return trace;
    }

    private static async Task<string> Problem(TestSession user, HttpMethod method, string path, object? body,
        HttpStatusCode expected)
    {
        using var response = await user.Request(method, path, body);
        Check(response.StatusCode == expected && response.Content.Headers.ContentType?.MediaType == "application/problem+json",
            $"{method} {path} expected {(int)expected} ProblemDetails, got {(int)response.StatusCode}");
        var trace = Trace(response);
        var error = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        Check(error.GetProperty("status").GetInt32() == (int)expected && Text(error, "traceId") == trace &&
            !string.IsNullOrWhiteSpace(Text(error, "title")) && !string.IsNullOrWhiteSpace(Text(error, "detail")) &&
            !error.TryGetProperty("exception", out _) && !error.TryGetProperty("stackTrace", out _),
            "Incomplete or unsafe error details");
        return trace;
    }
}
