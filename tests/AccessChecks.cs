using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static System.Net.HttpStatusCode;
using static System.Net.Http.HttpMethod;
using static Assertions;

internal static class AccessChecks
{
    public static async Task Run(Uri origin, TestSession admin, int application, int colleague, string run)
    {
        string hrName = "hr." + run, panelName = "panel." + run;
        var password = Guid.NewGuid().ToString("N");
        var hrAccount = new { username = hrName, fullName = "İK Ekibi", role = "HR", password };
        var panelAccount = new { username = panelName, fullName = "Mülakat Ekibi " + run, role = "Interviewer", password };

        var me = (await admin.Send(Get, "workspace")).GetProperty("user");
        // Attempt to write the current settings unchanged. Even a no-op self edit is forbidden.
        await admin.Send(Put, $"users/{Id(me)}", new { fullName = Text(me, "fullName"), role = "Admin", active = true }, Conflict);
        await admin.Send(Post, "users", new { username = hrName, hrAccount.fullName, role = "Owner", password }, BadRequest);
        var hrId = Id(await admin.Send(Post, "users", hrAccount, Created));
        var panelId = Id(await admin.Send(Post, "users", panelAccount, Created));
        await admin.Send(Post, "users", new { username = hrName.ToUpperInvariant(), hrAccount.fullName, hrAccount.role, password }, Conflict);
        var users = await admin.Send(Get, "users");
        Check(users.EnumerateArray().Any(u => Id(u) == hrId), "HR account missing");
        Check(!users.EnumerateArray().Any(u => u.TryGetProperty("passwordHash", out _) ||
            u.TryGetProperty("password", out _)), "User list exposed credentials");

        using var hr = new TestSession(origin);
        using var interviewer = new TestSession(origin);
        await hr.Login(hrName.ToUpperInvariant(), password, "HR");
        await interviewer.Login(panelName, password, "Interviewer");
        await hr.Send(Get, "users", null, Forbidden);
        await hr.Send(Post, "users", panelAccount, Forbidden);
        await interviewer.Send(Get, "users", null, Forbidden);
        await interviewer.Send(Put, $"users/{hrId}", new { hrAccount.fullName, role = "Admin", active = true }, Forbidden);
        Console.WriteLine("PASS admin-only user management, self-edit protection and unique usernames");

        var (completed, cancelled) = await CheckAssignments(hr, interviewer, application, colleague, panelId, panelAccount.fullName);
        await EvaluationChecks.Run(admin, hr, interviewer, application, colleague, completed, cancelled);
        await CheckRotation(origin, hrName, password, hr);
        await CheckRevocation(origin, admin, hr, hrName, hrId, password);
    }

    private static async Task<(int Completed, int Cancelled)> CheckAssignments(TestSession hr, TestSession interviewer, int application,
        int colleague, int panelId, string displayName)
    {
        const string comment = "Teknik değerlendirme tamamlandı.";
        await interviewer.Send(Put, $"applications/{application}/stage",
            new { stage = "hired", expectedStage = "applied" }, Forbidden);
        await interviewer.Send(Post, $"applications/{application}/notes", new { text = comment }, Forbidden);

        // An external name match alone must never confer access to a candidate.
        var future = DateTimeOffset.UtcNow.AddDays(15);
        var external = Id(await hr.Send(Post, "interviews", new
        {
            applicationId = colleague, interviewer = displayName, startsAt = future, minutes = 45, location = "Salon A"
        }, Created));
        var empty = await interviewer.Send(Get, "workspace");
        foreach (var key in new[] { "jobs", "candidates", "applications", "interviews", "activities", "interviewers", "evaluations" })
            Check(empty.GetProperty(key).GetArrayLength() == 0, $"Unassigned interviewer could see {key}");

        object Slot(DateTimeOffset date) => new
        {
            applicationId = application, interviewerId = panelId, startsAt = date, minutes = 45, location = "Salon B"
        };
        await hr.Send(Post, "interviews", Slot(future), Conflict);
        await hr.Send(Put, $"interviews/{external}/status", new { status = "cancelled" }, OK);
        var assigned = Id(await hr.Send(Post, "interviews", Slot(future), Created));
        var snapshot = await interviewer.Send(Get, "workspace");
        Check(Id(snapshot.GetProperty("applications").EnumerateArray().Single()) == application, "Application scope");
        Check(Id(snapshot.GetProperty("interviews").EnumerateArray().Single()) == assigned, "Interview scope");
        Check(snapshot.GetProperty("jobs").GetArrayLength() == 1, "Unrelated jobs visible");
        Check(snapshot.GetProperty("activities").GetArrayLength() == 0, "Private timeline visible");
        var candidate = snapshot.GetProperty("candidates").EnumerateArray().Single();
        foreach (var field in new[] { "email", "phone", "source" })
            Check(Text(candidate, field) == "", $"Private candidate field visible: {field}");

        await ProfileChecks.Run(hr, interviewer, Id(candidate), colleague);
        await interviewer.Send(Post, $"interviews/{assigned}/feedback", new { text = comment }, Conflict);
        await interviewer.Send(Put, $"interviews/{assigned}/status", new { status = "cancelled" }, Forbidden);
        await hr.Send(Post, $"interviews/{assigned}/feedback", new { text = comment }, Forbidden);
        await hr.Send(Put, $"interviews/{assigned}/status", new { status = "cancelled" }, OK);
        Check((await interviewer.Send(Get, "workspace")).GetProperty("candidates").GetArrayLength() == 0,
            "Cancellation did not remove candidate access");

        // Use a real start time, then verify both sides of the feedback workflow.
        var start = DateTimeOffset.UtcNow.AddSeconds(6);
        var meeting = Id(await hr.Send(Post, "interviews", new
        {
            applicationId = application, interviewer = "Harici " + displayName, startsAt = start, minutes = 30, location = "Salon C"
        }, Created));
        await interviewer.Send(Post, $"interviews/{meeting}/feedback", new { text = comment }, NotFound);
        await hr.Send(Put, $"interviews/{meeting}/assignment", new { interviewerId = panelId }, OK);
        var remaining = start.AddMilliseconds(150) - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        await interviewer.Send(Post, $"interviews/{meeting}/feedback", new { text = comment }, Created);
        await interviewer.Send(Put, $"interviews/{meeting}/status", new { status = "completed" }, OK);
        foreach (var actor in new[] { interviewer, hr })
        {
            var current = await actor.Send(Get, "workspace");
            Check(Text(Find(current, "interviews", meeting), "status") == "completed", "Completion missing");
            var feedback = Events(current, application, "feedback").Single();
            Check(Text(feedback, "text")!.Contains(comment), "Feedback missing");
        }
        Console.WriteLine("PASS private assignment scope, redaction, calendar conflicts, feedback and completion");
        return (meeting, assigned);
    }

    private static async Task CheckRotation(Uri origin, string username, string password, TestSession independent)
    {
        using var recent = new TestSession(origin);
        await recent.Login(username, password, "HR");
        using var prior = recent.CopySession();
        await recent.Send(Post, "session/refresh", new { }, OK);
        Check(recent.RefreshCookie.Value != prior.RefreshCookie.Value, "Refresh cookie was not rotated");
        await recent.Send(Get, "workspace", null, OK);
        await prior.Send(Post, "session/refresh", new { }, Unauthorized);
        await recent.Send(Get, "workspace", null, Unauthorized);
        await recent.Send(Post, "session/refresh", new { }, Unauthorized);
        await independent.Send(Get, "workspace", null, OK);
        Console.WriteLine("PASS refresh rotation and replay revocation isolated to the affected session");
    }

    private static async Task CheckRevocation(Uri origin, TestSession admin, TestSession hr, string username,
        int userId, string password)
    {
        using var other = new TestSession(origin);
        await other.Login(username, password, "HR");
        var newPassword = Guid.NewGuid().ToString("N");
        await hr.Send(Put, "session/password", new { currentPassword = "incorrect", newPassword }, BadRequest);
        await hr.Send(Put, "session/password", new { currentPassword = password, newPassword }, NoContent);
        await other.Send(Get, "workspace", null, Unauthorized);
        await other.Send(Post, "session/refresh", new { }, Unauthorized);
        await hr.Send(Post, "session", new { username, password }, Unauthorized);
        await hr.Login(username, newPassword, "HR");

        object Update(bool active) => new { fullName = "Görüşmeci " + username, role = "Interviewer", active };
        await admin.Send(Put, $"users/{userId}", Update(true), OK);
        await hr.Send(Get, "workspace", null, Unauthorized);
        await hr.Send(Post, "session/refresh", new { }, Unauthorized);
        await hr.Login(username, newPassword, "Interviewer");
        await admin.Send(Put, $"users/{userId}", Update(false), OK);
        await hr.Send(Get, "workspace", null, Unauthorized);
        await hr.Send(Post, "session/refresh", new { }, Unauthorized);
        await hr.Send(Post, "session", new { username, password = newPassword }, Unauthorized);
        Console.WriteLine("PASS password change, role change and account deactivation revoke sessions");
    }
}

internal sealed class TestSession : IDisposable
{
    private readonly Uri origin;
    private readonly CookieContainer cookies = new();
    private readonly HttpClient client;

    public TestSession(Uri origin)
    {
        this.origin = origin;
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies })
        {
            BaseAddress = new Uri(origin, "/api/")
        };
    }

    public void Dispose() => client.Dispose();

    private Cookie GetCookie(string name) => cookies.GetCookies(new Uri(origin, "/api/session"))[name]
        ?? throw new InvalidOperationException($"Missing {name} cookie");
    public Cookie RefreshCookie => GetCookie("hiretrack.refresh");

    public TestSession CopySession()
    {
        var copy = new TestSession(origin);
        foreach (var name in new[] { "hiretrack.access", "hiretrack.refresh" })
        {
            var item = GetCookie(name);
            copy.cookies.Add(origin, new Cookie(item.Name, item.Value, item.Path));
        }
        return copy;
    }

    public async Task Login(string username, string password, string role)
    {
        var result = await Send(Post, "session", new { username, password }, OK);
        Check(Text(result.GetProperty("user"), "role") == role, "Login role mismatch");
        var access = GetCookie("hiretrack.access");
        Check(access.Value.Split('.').Length == 3 && access.HttpOnly && access.Path == "/api", "Missing JWT cookie flags");
        Check(RefreshCookie.HttpOnly && RefreshCookie.Path == "/api/session", "Missing refresh cookie flags");
    }

    public async Task<HttpResponseMessage> Request(HttpMethod method, string path, object? body, bool includeHeader = true)
    {
        using var request = new HttpRequestMessage(method, path);
        if (includeHeader) request.Headers.Add("X-HireTrack", "1");
        if (body != null) request.Content = body as HttpContent ?? JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    public async Task<JsonElement> Send(HttpMethod method, string path, object? body = null,
        HttpStatusCode? expected = null, bool includeHeader = true)
    {
        using var response = await Request(method, path, body, includeHeader);
        var result = await response.Content.ReadAsStringAsync();
        Check(expected is null ? response.IsSuccessStatusCode : response.StatusCode == expected,
            $"{method} {path} expected {expected?.ToString() ?? "success"}, got {response.StatusCode}");
        return response.IsSuccessStatusCode && result.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(result) : default;
    }
}

internal static class Assertions
{
    public static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static int Id(JsonElement record) => record.GetProperty("id").GetInt32();
    public static string? Text(JsonElement record, string key) => record.GetProperty(key).GetString();
    public static JsonElement Find(JsonElement snapshot, string collection, int id)
        => snapshot.GetProperty(collection).EnumerateArray().Single(record => Id(record) == id);
    public static IEnumerable<JsonElement> Events(JsonElement snapshot, int id, string kind)
        => snapshot.GetProperty("activities").EnumerateArray()
            .Where(a => a.GetProperty("applicationId").GetInt32() == id && Text(a, "kind") == kind);
}
