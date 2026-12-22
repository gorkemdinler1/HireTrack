using System.Text.Json;
using static System.Net.HttpStatusCode;
using static System.Net.Http.HttpMethod;
using static Assertions;

internal static class EvaluationChecks
{
    private sealed record Rating(string Skill, int Score);

    private sealed record Review(int Knowledge = 4, int ProblemSolving = 3, int Practical = 3, int Communication = 1,
        string Strengths = "  Hata ayıklama  ", string Improvements = "Test kapsamı", int Revision = 0,
        Rating[]? SkillScores = null);

    public static async Task Run(TestSession admin, TestSession hr, TestSession interviewer,
        int application, int colleague, int completed, int cancelled)
    {
        var snapshot = await hr.Send(Get, "workspace");
        var entry = Find(snapshot, "applications", application);
        var candidate = entry.GetProperty("candidateId").GetInt32();
        var otherRole = snapshot.GetProperty("applications").EnumerateArray()
            .Single(a => a.GetProperty("candidateId").GetInt32() == candidate && Id(a) != application);
        await hr.Send(Put, $"candidates/{candidate}/skills", new { skills = new[] { "C#", "SQL" } }, OK);

        // A second round with an external interviewer on the same application.
        var start = DateTimeOffset.UtcNow.AddSeconds(4);
        var external = Id(await hr.Send(Post, "interviews", new
        {
            applicationId = application, interviewer = "Dış uzman", startsAt = start, minutes = 30, location = "Salon D"
        }, Created));
        var first = $"interviews/{completed}/evaluation";
        var second = $"interviews/{external}/evaluation";
        var review = new Review(SkillScores: [new("C#", 5), new("SQL", 2)]);
        await hr.Send(Put, second, review, Conflict);
        await interviewer.Send(Put, $"interviews/{cancelled}/evaluation", review, NotFound);
        await hr.Send(Put, first, review, Forbidden);
        await interviewer.Send(Put, first, new { review.Strengths, review.Improvements, review.Revision }, BadRequest);
        foreach (var invalid in new[]
        {
            review with { Knowledge = 0 }, review with { ProblemSolving = 6 },
            review with { Practical = -1 }, review with { Communication = 6 },
            review with { Strengths = "  " }, review with { Improvements = new string('x', 1001) },
            review with { SkillScores = [new("Java", 4)] }, review with { SkillScores = [new("SQL", 0)] },
            review with { SkillScores = [new("SQL", 5), new("sql", 3)] }
        }) await interviewer.Send(Put, first, invalid, BadRequest);

        var saved = await interviewer.Send(Put, first, review, OK);
        Check(saved.GetProperty("revision").GetInt32() == 1 && Text(saved, "strengths") == "Hata ayıklama" &&
            saved.GetProperty("technical").GetDecimal() == 3.33m, "Invalid initial review or technical score");
        // Only one of two tabs may replace revision 1.
        var edit = review with { Revision = 1, Knowledge = 5, SkillScores = [new("C#", 4), new("SQL", 2)] };
        async Task<System.Net.HttpStatusCode> Update()
        {
            using var response = await interviewer.Request(Put, first, edit);
            return response.StatusCode;
        }
        var outcomes = await Task.WhenAll(Update(), Update());
        Check(outcomes.Count(s => s == OK) == 1 && outcomes.Count(s => s == Conflict) == 1, "Stale review edit");
        Console.WriteLine("PASS completed interview requirement, score validation and concurrent edits");

        var remaining = start.AddMilliseconds(150) - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        await hr.Send(Put, $"interviews/{external}/status", new { status = "completed" }, OK);
        await interviewer.Send(Put, second, review, NotFound);
        var externalReview = review with { Practical = 5, Communication = 5, SkillScores = [new("C#", 1)], Strengths = "SQL" };
        await hr.Send(Put, second, externalReview, OK);
        await admin.Send(Put, second, externalReview with { Revision = 1 }, Forbidden);
        var panel = await interviewer.Send(Get, "workspace");
        var own = panel.GetProperty("evaluations").EnumerateArray().Single();
        Check(own.GetProperty("interviewId").GetInt32() == completed && own.GetProperty("revision").GetInt32() == 2 &&
            own.GetProperty("authorId").GetInt32() == Id(panel.GetProperty("user")) &&
            own.GetProperty("knowledge").GetInt32() == 5, "Incorrect authorship or scope");
        Console.WriteLine("PASS external reviews, author-only edits and interviewer privacy");

        var path = $"comparisons?ids={colleague},{application}";
        await interviewer.Send(Get, path, null, Forbidden);
        foreach (var ids in new[] { $"{application}", $"{application},{application}", $"{application},0",
            $"{application},{Id(otherRole)}", "1,2,3,4,5", "1,abc" })
            await hr.Send(Get, "comparisons?ids=" + ids, null, BadRequest);
        await hr.Send(Get, $"comparisons?ids={application},{int.MaxValue}", null, NotFound);
        foreach (var actor in new[] { hr, admin })
        {
            var result = await actor.Send(Get, path, null, OK);
            var rows = result.GetProperty("applications");
            Check(result.GetProperty("jobId").GetInt32() == entry.GetProperty("jobId").GetInt32() &&
                rows.GetArrayLength() == 2 && rows[0].GetProperty("applicationId").GetInt32() == colleague &&
                rows[1].GetProperty("applicationId").GetInt32() == application, "Comparison order or job");
            Check(rows[0].GetProperty("count").GetInt32() == 0 && rows[0].GetProperty("skillScores").GetArrayLength() == 0 &&
                rows[0].GetProperty("technical").ValueKind == JsonValueKind.Null, "Unrated applicant scored");
            var rated = rows[1];
            // Round once after aggregating the six criteria. Averaging 3.67 and 4 would yield 3.84.
            Check(rated.GetProperty("count").GetInt32() == 2 && rated.GetProperty("technical").GetDecimal() == 3.83m &&
                rated.GetProperty("knowledge").GetDecimal() == 4.5m && rated.GetProperty("communication").GetDecimal() == 3m,
                "Wrong multi-round means");
            var scores = rated.GetProperty("skillScores").EnumerateArray().ToDictionary(s => Text(s, "skill")!);
            Check(scores.Count == 2 && scores["C#"].GetProperty("score").GetDecimal() == 2.5m &&
                scores["C#"].GetProperty("count").GetInt32() == 2 && scores["SQL"].GetProperty("score").GetDecimal() == 2m &&
                scores["SQL"].GetProperty("count").GetInt32() == 1, "Missing skills must not count as zeros");
        }
        Console.WriteLine("PASS same-job comparisons, round averages and missing scores");

        // An edited profile must not silently change the skills measured during the interview.
        await hr.Send(Put, $"candidates/{candidate}/skills", new { skills = new[] { "Docker" } }, OK);
        var revised = edit with { Revision = 2, SkillScores = [new("C#", 4), new("Docker", 3)] };
        await interviewer.Send(Put, first, revised, OK);
        var latest = (await admin.Send(Get, path)).GetProperty("applications")[1];
        var names = latest.GetProperty("skillScores").EnumerateArray().Select(s => Text(s, "skill")).ToArray();
        Check(names.Length == 2 && names.Contains("C#") && names.Contains("Docker") &&
            Text(latest.GetProperty("latest"), "strengths") == revised.Strengths.Trim(), "Skill history or latest notes");
        await interviewer.Send(Put, first, revised with { Revision = 3, SkillScores = [new("SQL", 2)] }, BadRequest);
        Console.WriteLine("PASS skill changes, removed ratings and current assessment notes");
    }
}
