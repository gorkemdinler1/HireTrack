using System.Diagnostics;
using System.Text.Json;
using static Assertions;
using static System.Net.Http.HttpMethod;
using static System.Net.HttpStatusCode;

// Exercise the production scheduling path through the API. Program.cs requires the
// local SMTP sandbox before any records are created. No test talks to SMTP directly.
internal static class MailChecks
{
    private sealed record Notice(int Id, int ApplicationId, int? InterviewId, string Kind, string Audience,
        string Recipient, string Status, DateTimeOffset DueAt, DateTimeOffset? SentAt, int Attempts);

    public static async Task Run(Uri origin, TestSession admin, int jobId, string run)
    {
        var password = Guid.NewGuid().ToString("N");
        var first = $"reviewer-{run}@example.org";
        var second = $"alternate-{run}@example.org";
        var candidate = $"candidate-{run}@example.org";
        object Reviewer(string name, string email) => new
        {
            username = name + run, fullName = name + " " + run, email, role = "Interviewer", password
        };
        await admin.Send(Post, "users", Reviewer("invalid", "broken"), BadRequest);
        var firstId = Id(await admin.Send(Post, "users", Reviewer("first", first), Created));
        var secondId = Id(await admin.Send(Post, "users", Reviewer("second", second), Created));
        var accounts = await admin.Send(Get, "users");
        Check(Text(accounts.EnumerateArray().Single(u => Id(u) == firstId), "email") == first,
            "Reviewer email did not persist");

        var applicationId = Id(await admin.Send(Post, "applications", new
        {
            jobId, name = "Deniz Test", email = candidate
        }, Created));
        var path = $"notifications?applicationId={applicationId}";
        using var reviewer = new TestSession(origin);
        await reviewer.Send(Get, path, null, Unauthorized);
        await reviewer.Login("first" + run, password, "Interviewer");
        await reviewer.Send(Get, path, null, Forbidden);

        // A distant meeting needs both reminders. A second meeting has already
        // missed its 24-hour window and reaches the 1-hour mark during this test.
        var distant = DateTimeOffset.UtcNow.AddDays(3);
        var slot = new { applicationId, interviewerId = firstId, startsAt = distant, minutes = 30, location = "Ofis" };
        var meeting = Id(await admin.Send(Post, "interviews", slot, Created));
        await admin.Send(Post, "interviews", slot, Conflict);
        var near = DateTimeOffset.UtcNow.AddHours(1).AddSeconds(12);
        var early = Id(await admin.Send(Post, "interviews", new
        {
            applicationId, interviewer = "Harici " + run, startsAt = near, minutes = 30, location = "Salon B"
        }, Created));

        var clock = Stopwatch.StartNew();
        async Task<Notice[]> WaitFor(string action, Func<Notice[], bool> ready)
        {
            while (true)
            {
                var response = await admin.Send(Get, path, null, OK);
                Check(Text(response, "mode") == "sandbox", "Unexpected mail delivery mode");
                var rows = response.GetProperty("items").Deserialize<Notice[]>(JsonSerializerOptions.Web)!;
                Check(rows.All(n => n.ApplicationId == applicationId), "Notification filter leaked another application");
                Check(!rows.Any(n => n.Status == "failed"), $"Delivery failed while waiting for {action}");
                if (ready(rows)) return rows;
                Check(clock.Elapsed < TimeSpan.FromSeconds(75), $"Timed out waiting for {action}");
                await Task.Delay(500);
            }
        }

        var initial = await WaitFor("invites", rows => rows.Count(n => n.Kind == "invitation" && n.Status == "sent") >= 3);
        Check(initial.Length == 9, "Expected one receipt, three invites, five reminders and no mail for a conflict");
        Check(initial.Count(n => n.InterviewId == early) == 2 &&
            initial.All(n => n.InterviewId != early || (n.Recipient == candidate && n.Kind != "reminder24")),
            "Late scheduling created a past-due reminder or notified an external name");
        foreach (var recipient in new[] { first, candidate })
        {
            var rows = initial.Where(n => n.InterviewId == meeting && n.Recipient == recipient).ToArray();
            Check(rows.Length == 3 && rows.All(n => n.Audience == (recipient == first ? "interviewer" : "candidate")),
                "Incorrect invitation audience");
            foreach (var hours in new[] { 24, 1 })
            {
                var reminder = rows.Single(n => n.Kind == "reminder" + hours);
                Check(reminder.Status == "pending" && (reminder.DueAt - distant.AddHours(-hours)).Duration()
                    < TimeSpan.FromMilliseconds(1), "Wrong reminder time");
            }
        }
        var invitation = initial.Single(n => n.InterviewId == meeting && n.Recipient == first && n.Kind == "invitation");
        await reviewer.Send(Post, $"notifications/{invitation.Id}/retry", new { }, Forbidden);
        await admin.Send(Post, $"notifications/{invitation.Id}/retry", new { }, Conflict);
        Console.WriteLine("PASS notification scope, invitation recipients, reminder windows and retry permissions");

        foreach (var enabled in new[] { false, true })
        {
            await admin.Send(Put, $"users/{firstId}", new
            {
                fullName = "First Reviewer", email = first, role = "Interviewer", active = enabled
            }, OK);
            var afterEdit = await WaitFor("reviewer update", _ => true);
            var expected = enabled ? "pending" : "skipped";
            Check(afterEdit.Count(n => n.Recipient == first) == 3 &&
                afterEdit.Count(n => n.Recipient == first && n.Status == expected) == 2,
                "Changing account status duplicated an invitation or left incorrect reminders");
        }
        Console.WriteLine("PASS reviewer deactivation and reactivation reuse the delivered calendar invitation");

        await admin.Send(Put, $"interviews/{meeting}/assignment", new { interviewerId = secondId }, OK);
        var changed = await WaitFor("reassignment", rows =>
            rows.Any(n => n.Recipient == second && n.Kind == "invitation" && n.Status == "sent") &&
            rows.Any(n => n.Recipient == first && n.Kind == "cancellation" && n.Status == "sent"));
        Check(changed.Count(n => n.Recipient == first && n.Status == "skipped") == 2 &&
            changed.Count(n => n.Recipient == second && n.Status == "pending") == 2 &&
            changed.Count(n => n.Recipient == candidate && n.InterviewId == meeting) == 3,
            "Reassignment did not replace the reviewer's reminders or duplicated the candidate invite");

        var delivered = await WaitFor("one-hour reminder", rows => rows.Any(n =>
            n.InterviewId == early && n.Kind == "reminder1" && n.Status == "sent"));
        var sent = delivered.Single(n => n.InterviewId == early && n.Kind == "reminder1");
        Check((sent.DueAt - near.AddHours(-1)).Duration() < TimeSpan.FromMilliseconds(1) &&
            sent.SentAt >= sent.DueAt && sent.Recipient == candidate && sent.Attempts >= 1 &&
            delivered.Single(n => n.Kind == "received") is { Status: "sent", Audience: "candidate" } receipt &&
            receipt.Recipient == candidate, "Reminder sent early or missing application receipt");
        Console.WriteLine("PASS Hangfire delivered the application receipt and one-hour reminder to the sandbox");

        await admin.Send(Put, $"interviews/{early}/status", new { status = "cancelled" }, OK);
        await admin.Send(Put, $"applications/{applicationId}/stage", new { stage = "hired", expectedStage = "applied" }, OK);
        var final = await WaitFor("cancellations", rows => rows.Count(n => n.Kind == "cancellation" && n.Status == "sent") >= 4);
        var invites = final.Where(n => n.Kind == "invitation").ToArray();
        Check(invites.Length == 4 && invites.All(i => final.Count(n => n.Kind == "cancellation" &&
            n.Recipient == i.Recipient && n.InterviewId == i.InterviewId) == 1), "Cancellation recipient mismatch");
        Check(final.Count(n => n.InterviewId == meeting && n.Status == "skipped") == 6 &&
            final.All(n => n.Status is "sent" or "skipped"), "Inactive meetings have pending reminders");
        Console.WriteLine("PASS reassignment, direct cancellation and terminal stage cleanup");
    }
}
