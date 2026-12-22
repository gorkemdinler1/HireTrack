using System.Net;
using static Assertions;
using static System.Net.HttpStatusCode;
using static System.Net.Http.HttpMethod;

await ArchitectureChecks.Run();
if (args is ["--architecture"]) return 0;

// Run against a disposable PostgreSQL database. No seed data or fixed IDs required.
var origin = new Uri(args.FirstOrDefault() ?? "http://127.0.0.1:5080/");
if (!origin.IsLoopback)
    throw new ArgumentException("Use a local test instance. This suite writes real records.");

var password = Environment.GetEnvironmentVariable("HireTrack__AdminPassword")
    ?? throw new InvalidOperationException("Set HireTrack__AdminPassword to match the local instance.");
using var admin = new TestSession(origin);
var run = Guid.NewGuid().ToString("N")[..10];

try
{
    await CheckAuthentication();
    await ArchitectureChecks.CheckValidationResponse(admin, run);
    var (firstJob, secondJob) = await CheckJobs();
    var (application, samePerson, colleague) = await CheckApplications(firstJob, secondJob);
    await AccessChecks.Run(origin, admin, application, colleague, run);
    var currentStage = await CheckConcurrentMove(application);
    await CheckCalendar(application, samePerson, colleague, currentStage);
    await MailChecks.Run(origin, admin, firstJob, run);
    await AnalyticsChecks.Run(origin, admin, run);
    await AuditChecks.Run(origin, admin, run);
    using var beforeLogout = admin.CopySession();
    await admin.Send(Delete, "session", null, NoContent);
    await beforeLogout.Send(Get, "workspace", null, Unauthorized);
    await beforeLogout.Send(Post, "session/refresh", new { }, Unauthorized);
    await admin.Send(Get, "workspace", null, Unauthorized);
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
    await admin.Send(Get, "workspace", null, Unauthorized);
    await admin.Send(Post, "session", new { username = "admin", password = "wrong-" + run }, Unauthorized);
    await admin.Login("admin", password, "Admin");
    var workspace = await admin.Send(Get, "workspace");
    Check(workspace.TryGetProperty("mailMode", out var mode) && mode.GetString() == "sandbox",
        "Run the checks against a disposable workspace with Mailpit in sandbox mode.");
    await admin.Send(Post, "jobs", Job("Yetkisiz kayıt"), Forbidden, includeHeader: false);
    Console.WriteLine("PASS password, session cookie and required write header");
}

object Job(string title, string mode = "Hibrit") => new
{
    title, department = "Mühendislik", location = "Ankara", mode,
    description = "İş akışları ve entegrasyonlar"
};

async Task<(int, int)> CheckJobs()
{
    await admin.Send(Post, "jobs", Job("   "), BadRequest);
    await admin.Send(Post, "jobs", Job("Analist", "invalid"), BadRequest);
    var first = Id(await admin.Send(Post, "jobs", Job("Yazılım Geliştirici")));
    var second = Id(await admin.Send(Post, "jobs", Job("Veri Mühendisi", "Uzaktan")));
    await admin.Send(Put, $"jobs/{second}/status", new { isOpen = false });
    var blockedEmail = $"blocked-{run}@example.org";
    await admin.Send(Post, "applications", new { jobId = second, name = "Deniz Öz", email = blockedEmail }, Conflict);
    var snapshot = await admin.Send(Get, "workspace");
    Check(!Find(snapshot, "jobs", second).GetProperty("isOpen").GetBoolean(), "Closed job is still open");
    Check(!snapshot.GetProperty("candidates").EnumerateArray().Any(c => Text(c, "email") == blockedEmail),
        "Failed application left an orphaned candidate");
    await admin.Send(Put, $"jobs/{second}/status", new { isOpen = true });
    Console.WriteLine("PASS job validation, closure, failed application integrity and reopening");
    return (first, second);
}

async Task<(int, int, int)> CheckApplications(int first, int second)
{
    var email = $"arda-{run}@example.org";
    await admin.Send(Post, "applications", new { jobId = first, name = "Arda Ak", email = "broken" }, BadRequest);
    var firstEntry = await admin.Send(Post, "applications", new
    {
        jobId = first, name = "Arda Ak", email, phone = "555 000 0000", source = "Referans", currentRole = "Stajyer"
    });
    var id = Id(firstEntry);
    var candidateId = firstEntry.GetProperty("candidateId").GetInt32();
    await admin.Send(Post, "applications", new { jobId = first, candidateId }, Conflict);
    await admin.Send(Post, "applications", new { jobId = second, name = "Arda Ak", email = email.ToUpperInvariant() }, Conflict);
    var otherRole = Id(await admin.Send(Post, "applications", new { jobId = second, candidateId }));
    var colleague = Id(await admin.Send(Post, "applications", new
    {
        jobId = first, name = "Ece Yılmaz", email = $"ece-{run}@example.org"
    }));
    await admin.Send(Post, $"applications/{id}/notes", new { text = "  " }, BadRequest);
    const string note = "SQL deneyimi görüşmede değerlendirilecek.";
    await admin.Send(Post, $"applications/{id}/notes", new { text = note });
    var snapshot = await admin.Send(Get, "workspace");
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
    await admin.Send(Put, path, new { stage = "invalid", expectedStage = "applied" }, BadRequest);
    // Two browser tabs move the same card using the same initial stage.
    async Task<HttpStatusCode> Move(string stage)
    {
        using var response = await admin.Request(Put, path, new { stage, expectedStage = "applied" });
        return response.StatusCode;
    }
    var attempts = await Task.WhenAll(Move("screening"), Move("interview"));
    Check(attempts.Count(s => s == OK) == 1 && attempts.Count(s => s == Conflict) == 1,
        $"Expected one winner and one stale write, got {string.Join(", ", attempts)}");
    var winner = attempts[0] == OK ? "screening" : "interview";
    var snapshot = await admin.Send(Get, "workspace");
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
    await admin.Send(Post, "interviews", new
    {
        applicationId = id, startsAt = start.ToString("yyyy-MM-dd'T'HH:mm:ss"),
        interviewer = host, minutes = 30, location = "Ofis"
    }, BadRequest);
    await admin.Send(Post, "interviews", Slot(id, start.AddDays(-3), host), BadRequest);
    await admin.Send(Post, "interviews", Slot(id, start, host, 181), BadRequest);
    var meeting = Id(await admin.Send(Post, "interviews", Slot(id, start, host)));
    await admin.Send(Put, $"interviews/{meeting}/status", new { status = "completed" }, Conflict);
    await admin.Send(Post, "interviews", Slot(samePerson, start.AddMinutes(-15), otherHost), Conflict);
    var overlap = Slot(colleague, start.ToUniversalTime().AddMinutes(15), host.ToUpperInvariant());
    await admin.Send(Post, "interviews", overlap, Conflict);
    var adjacent = Id(await admin.Send(Post, "interviews", Slot(colleague, start.AddMinutes(30), host)));
    await admin.Send(Put, $"interviews/{adjacent}/status", new { status = "cancelled" });
    await admin.Send(Put, $"interviews/{adjacent}/status", new { status = "cancelled" }, Conflict);
    Console.WriteLine("PASS interview validation, candidate and interviewer conflicts, adjacent slots");

    await admin.Send(Put, $"applications/{id}/stage", new { stage = "hired", expectedStage = currentStage });
    await admin.Send(Put, $"applications/{id}/stage", new { stage = "applied", expectedStage = "hired" }, Conflict);
    await admin.Send(Post, "interviews", Slot(id, start.AddHours(2), otherHost), Conflict);
    // Both reservations have now been released, so this exact meeting must fit.
    var replacement = Id(await admin.Send(Post, "interviews", overlap));
    var snapshot = await admin.Send(Get, "workspace");
    Check(Text(Find(snapshot, "interviews", meeting), "status") == "cancelled", "Hire kept its future interview");
    Check(Text(Find(snapshot, "interviews", replacement), "status") == "scheduled", "Slot was not released");
    Check(Text(Find(snapshot, "applications", samePerson), "stage") == "applied", "Unrelated application changed");
    await admin.Send(Put, $"applications/{colleague}/stage", new { stage = "rejected", expectedStage = "applied" });
    var afterRejection = await admin.Send(Get, "workspace");
    Check(Text(Find(afterRejection, "interviews", replacement), "status") == "cancelled", "Rejection kept a booking");
    Console.WriteLine("PASS terminal states, interview cancellation and reuse");
}
