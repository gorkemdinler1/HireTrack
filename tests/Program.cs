using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static System.Net.HttpStatusCode;
using static System.Net.Http.HttpMethod;

// Run against a disposable PostgreSQL database. No seed data or fixed IDs required.
var origin = new Uri(args.FirstOrDefault() ?? "http://127.0.0.1:5080/");
if (!origin.IsLoopback)
    throw new ArgumentException("Use a local test instance. This suite writes real records.");

var password = Environment.GetEnvironmentVariable("HireTrack__Password")
    ?? throw new InvalidOperationException("Set HireTrack__Password to match the local instance.");
using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    BaseAddress = new Uri(origin, "/api/")
};
var run = Guid.NewGuid().ToString("N")[..10];

try
{
    await CheckAuthentication();
    var (firstJob, secondJob) = await CheckJobs();
    var (application, samePerson, colleague) = await CheckApplications(firstJob, secondJob);
    var currentStage = await CheckConcurrentMove(application);
    await CheckCalendar(application, samePerson, colleague, currentStage);
    await Send(Delete, "session", null, NoContent);
    await Send(Get, "workspace", null, Unauthorized);
    Console.WriteLine("PASS sign-out");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"FAIL {error.Message}");
    return 1;
}

async Task CheckAuthentication()
{
    await Send(Get, "workspace", null, Unauthorized);
    await Send(Post, "session", new { password = "wrong-" + run }, Unauthorized);
    await Send(Post, "session", new { password });
    await Send(Post, "jobs", Job("Yetkisiz kayıt"), Forbidden, includeHeader: false);
    Console.WriteLine("PASS password, session cookie and required write header");
}

object Job(string title, string mode = "Hibrit") => new
{
    title, department = "Mühendislik", location = "Ankara", mode,
    description = "İş akışları ve entegrasyonlar"
};

async Task<(int, int)> CheckJobs()
{
    await Send(Post, "jobs", Job("   "), BadRequest);
    await Send(Post, "jobs", Job("Analist", "invalid"), BadRequest);
    var first = Id(await Send(Post, "jobs", Job("Yazılım Geliştirici")));
    var second = Id(await Send(Post, "jobs", Job("Veri Mühendisi", "Uzaktan")));
    await Send(Put, $"jobs/{second}/status", new { isOpen = false });
    var blockedEmail = $"blocked-{run}@example.org";
    await Send(Post, "applications", new { jobId = second, name = "Deniz Öz", email = blockedEmail }, Conflict);
    var snapshot = await Send(Get, "workspace");
    Check(!Find(snapshot, "jobs", second).GetProperty("isOpen").GetBoolean(), "Closed job is still open");
    Check(!snapshot.GetProperty("candidates").EnumerateArray().Any(c => Text(c, "email") == blockedEmail),
        "Failed application left an orphaned candidate");
    await Send(Put, $"jobs/{second}/status", new { isOpen = true });
    Console.WriteLine("PASS job validation, closure, failed application integrity and reopening");
    return (first, second);
}

async Task<(int, int, int)> CheckApplications(int first, int second)
{
    var email = $"arda-{run}@example.org";
    await Send(Post, "applications", new { jobId = first, name = "Arda Ak", email = "broken" }, BadRequest);
    var firstEntry = await Send(Post, "applications", new
    {
        jobId = first, name = "Arda Ak", email, source = "Referans", currentRole = "Stajyer"
    });
    var id = Id(firstEntry);
    var candidateId = firstEntry.GetProperty("candidateId").GetInt32();
    await Send(Post, "applications", new { jobId = first, candidateId }, Conflict);
    await Send(Post, "applications", new { jobId = second, name = "Arda Ak", email = email.ToUpperInvariant() }, Conflict);
    var otherRole = Id(await Send(Post, "applications", new { jobId = second, candidateId }));
    var colleague = Id(await Send(Post, "applications", new
    {
        jobId = first, name = "Ece Yılmaz", email = $"ece-{run}@example.org"
    }));
    await Send(Post, $"applications/{id}/notes", new { text = "  " }, BadRequest);
    const string note = "SQL deneyimi görüşmede değerlendirilecek.";
    await Send(Post, $"applications/{id}/notes", new { text = note });
    var snapshot = await Send(Get, "workspace");
    var related = snapshot.GetProperty("applications").EnumerateArray()
        .Where(a => a.GetProperty("candidateId").GetInt32() == candidateId).ToArray();
    Check(related.Length == 2 && related.All(a => Text(a, "stage") == "applied"), "Incorrect linked applications");
    Check(Events(snapshot, id, "note").Single().GetProperty("text").GetString() == note, "Note did not persist");
    Console.WriteLine("PASS unique candidates, per-job applications and notes");
    return (id, otherRole, colleague);
}

async Task<string> CheckConcurrentMove(int id)
{
    var path = $"applications/{id}/stage";
    await Send(Put, path, new { stage = "invalid", expectedStage = "applied" }, BadRequest);
    // Two browser tabs move the same card using the same initial stage.
    async Task<HttpStatusCode> Move(string stage)
    {
        using var response = await Request(Put, path, new { stage, expectedStage = "applied" });
        return response.StatusCode;
    }
    var attempts = await Task.WhenAll(Move("screening"), Move("interview"));
    Check(attempts.Count(s => s == OK) == 1 && attempts.Count(s => s == Conflict) == 1,
        $"Expected one winner and one stale write, got {string.Join(", ", attempts)}");
    var winner = attempts[0] == OK ? "screening" : "interview";
    var snapshot = await Send(Get, "workspace");
    Check(Text(Find(snapshot, "applications", id), "stage") == winner, "Winning stage did not persist");
    Check(Events(snapshot, id, "stage").Count() == 1, "Stale write created a second event");
    Console.WriteLine("PASS competing stage updates and audit trail");
    return winner;
}

async Task CheckCalendar(int id, int samePerson, int colleague, string currentStage)
{
    var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(2).AddHours(9)).ToOffset(TimeSpan.FromHours(3));
    var host = $"Selin Ak {run}";
    var otherHost = $"Burak Öz {run}";
    object Slot(int applicationId, DateTimeOffset startsAt, string interviewer, int minutes = 30)
        => new { applicationId, startsAt, interviewer, minutes, location = "Toplantı odası" };
    await Send(Post, "interviews", new
    {
        applicationId = id, startsAt = start.ToString("yyyy-MM-dd'T'HH:mm:ss"),
        interviewer = host, minutes = 30, location = "Ofis"
    }, BadRequest);
    await Send(Post, "interviews", Slot(id, start.AddDays(-3), host), BadRequest);
    await Send(Post, "interviews", Slot(id, start, host, 181), BadRequest);
    var meeting = Id(await Send(Post, "interviews", Slot(id, start, host)));
    await Send(Put, $"interviews/{meeting}/status", new { status = "completed" }, Conflict);
    await Send(Post, "interviews", Slot(samePerson, start.AddMinutes(-15), otherHost), Conflict);
    var overlap = Slot(colleague, start.ToUniversalTime().AddMinutes(15), host.ToUpperInvariant());
    await Send(Post, "interviews", overlap, Conflict);
    var adjacent = Id(await Send(Post, "interviews", Slot(colleague, start.AddMinutes(30), host)));
    await Send(Put, $"interviews/{adjacent}/status", new { status = "cancelled" });
    await Send(Put, $"interviews/{adjacent}/status", new { status = "cancelled" }, Conflict);
    Console.WriteLine("PASS interview validation, candidate and interviewer conflicts, adjacent slots");

    await Send(Put, $"applications/{id}/stage", new { stage = "hired", expectedStage = currentStage });
    await Send(Put, $"applications/{id}/stage", new { stage = "applied", expectedStage = "hired" }, Conflict);
    await Send(Post, "interviews", Slot(id, start.AddHours(2), otherHost), Conflict);
    // Both reservations have now been released, so this exact meeting must fit.
    var replacement = Id(await Send(Post, "interviews", overlap));
    var snapshot = await Send(Get, "workspace");
    Check(Text(Find(snapshot, "interviews", meeting), "status") == "cancelled", "Hire kept its future interview");
    Check(Text(Find(snapshot, "interviews", replacement), "status") == "scheduled", "Slot was not released");
    Check(Text(Find(snapshot, "applications", samePerson), "stage") == "applied", "Unrelated application changed");
    await Send(Put, $"applications/{colleague}/stage", new { stage = "rejected", expectedStage = "applied" });
    var afterRejection = await Send(Get, "workspace");
    Check(Text(Find(afterRejection, "interviews", replacement), "status") == "cancelled", "Rejection kept a booking");
    Console.WriteLine("PASS terminal states, interview cancellation and reuse");
}

async Task<HttpResponseMessage> Request(HttpMethod method, string path, object? body, bool includeHeader = true)
{
    using var request = new HttpRequestMessage(method, path);
    if (includeHeader) request.Headers.Add("X-HireTrack", "1");
    if (body != null) request.Content = JsonContent.Create(body);
    return await client.SendAsync(request);
}

async Task<JsonElement> Send(HttpMethod method, string path, object? body = null,
    HttpStatusCode? expected = null, bool includeHeader = true)
{
    using var response = await Request(method, path, body, includeHeader);
    var result = await response.Content.ReadAsStringAsync();
    Check(expected is null ? response.IsSuccessStatusCode : response.StatusCode == expected,
        $"{method} {path} expected {expected?.ToString() ?? "success"}, got {response.StatusCode}");
    return response.IsSuccessStatusCode && result.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(result) : default;
}

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static int Id(JsonElement record) => record.GetProperty("id").GetInt32();
static string? Text(JsonElement record, string key) => record.GetProperty(key).GetString();
static JsonElement Find(JsonElement snapshot, string collection, int id)
    => snapshot.GetProperty(collection).EnumerateArray().Single(record => Id(record) == id);
static IEnumerable<JsonElement> Events(JsonElement snapshot, int id, string kind)
    => snapshot.GetProperty("activities").EnumerateArray()
        .Where(a => a.GetProperty("applicationId").GetInt32() == id && Text(a, "kind") == kind);
