using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public static class Evaluations
{
    public sealed record SkillInput(string? Skill, int Score);
    public sealed record Assessment(int Knowledge, int ProblemSolving, int Practical, int Communication,
        string? Strengths, string? Improvements, SkillInput?[]? SkillScores, int? Revision);

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands)
    {
        commands.MapPut("/interviews/{id:int}/evaluation", Save).Track("interview.evaluate");
        api.MapGet("/comparisons", Compare).Track("report.compare").RequireAuthorization(Roles.Recruiting);
    }

    private static async Task<IResult> Save(int id, Assessment input, ClaimsPrincipal principal, HireDb db,
        CancellationToken ct)
    {
        var interview = await Hiring.VisibleInterview(id, principal, db, ct);
        if (interview.Status != "completed")
            throw new ApiError(409, "Yalnızca tamamlanmış mülakatlar değerlendirilebilir.");
        // An account assignment always takes precedence over a display name.
        if (interview.InterviewerId != null && !principal.IsInRole(Roles.Interviewer))
            throw new ApiError(403, "Bu değerlendirmeyi yalnızca atanan görüşmeci yazabilir.");

        var actor = principal.UserId();
        var record = await db.Evaluations.Include(e => e.SkillScores)
            .SingleOrDefaultAsync(e => e.InterviewId == id, ct);
        if (record != null && record.AuthorId != actor)
            throw new ApiError(403, "Değerlendirmeyi yalnızca yazarı değiştirebilir.");
        if (input.Revision is null or < 0)
            throw new ApiError(400, "Geçerli bir değerlendirme sürümü belirtin.");
        if (input.Revision != (record?.Revision ?? 0))
            throw new ApiError(409, "Değerlendirme değişti. Verileri yenileyip tekrar açın.");

        var application = await db.Applications.SingleAsync(a => a.Id == interview.ApplicationId, ct);
        var skills = await db.Candidates.Where(c => c.Id == application.CandidateId).Select(c => c.Skills).SingleAsync(ct);
        if (record == null)
        {
            record = new InterviewEvaluation
            {
                InterviewId = id, AuthorId = actor,
                AuthorName = await db.Accounts.Where(u => u.Id == actor).Select(u => u.FullName).SingleAsync(ct)
            };
            db.Evaluations.Add(record);
        }

        record.Knowledge = ValidateScore(input.Knowledge);
        record.ProblemSolving = ValidateScore(input.ProblemSolving);
        record.Practical = ValidateScore(input.Practical);
        record.Communication = ValidateScore(input.Communication);
        record.Strengths = Hiring.Field(input.Strengths, "Güçlü yönler", 1000);
        record.Improvements = Hiring.Field(input.Improvements, "Gelişim alanları", 1000);
        UpdateSkills(record, input.SkillScores ?? [], skills);
        record.Revision++;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        var action = record.Revision == 1 ? "eklendi" : "güncellendi";
        var entry = Hiring.Log(db, application, "evaluation",
            $"Mülakat değerlendirmesi {action} · {record.AuthorName}", record.UpdatedAt);
        entry.AuthorId = actor;
        entry.InterviewId = id;
        await db.SaveChangesAsync(ct);
        db.Audit.Target(id, $"Değerlendirme {action} · Sürüm {record.Revision}");
        return Results.Ok(record);
    }

    private static int ValidateScore(int value) => value is >= 1 and <= 5
        ? value : throw new ApiError(400, "Puanlar 1 ile 5 arasında olmalı.");

    private static void UpdateSkills(InterviewEvaluation record, SkillInput?[] items, string[] tags)
    {
        if (items.Length > 20) throw new ApiError(400, "En fazla 20 yeteneğe puan verilebilir.");
        // Preserve ratings if the profile's tags change between the interview and an edit.
        var existing = record.SkillScores.ToDictionary(r => Hiring.NameKey(r.Skill));
        var allowed = tags.ToDictionary(Hiring.NameKey);
        var seen = new HashSet<string>();
        foreach (var item in items)
        {
            var key = Hiring.NameKey(Hiring.Field(item?.Skill, "Yetenek", 40).Normalize());
            if (!seen.Add(key)) throw new ApiError(400, "Aynı yeteneğe birden çok puan verilemez.");
            var score = ValidateScore(item!.Score);
            if (existing.TryGetValue(key, out var current))
                current.Score = score;
            else if (allowed.TryGetValue(key, out var skill))
                record.SkillScores.Add(new SkillRating { Skill = skill, Score = score });
            else
                throw new ApiError(400, "Aday profilindeki yeteneklerden birini seçin.");
        }
        record.SkillScores.RemoveAll(r => !seen.Contains(Hiring.NameKey(r.Skill)));
    }

    private static async Task<IResult> Compare(string? ids, ClaimsPrincipal principal, HireDb db, CancellationToken ct)
    {
        var selected = (ids ?? "").Split(',').Select(s => int.TryParse(s, out var id) ? id : 0).ToArray();
        if (selected.Length is < 2 or > 4 || selected.Any(id => id <= 0) || selected.Distinct().Count() != selected.Length)
            throw new ApiError(400, "Karşılaştırmak için 2–4 farklı başvuru seçin.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await WorkspaceAccess.IsCurrent(principal, db, ct)) return Results.Unauthorized();
        var jobs = await db.Applications.Where(a => selected.Contains(a.Id)).Select(a => a.JobId).ToListAsync(ct);
        if (jobs.Count != selected.Length) throw new ApiError(404, "Başvuru bulunamadı.");
        if (jobs.Distinct().Count() != 1) throw new ApiError(400, "Aynı ilana ait başvuruları seçin.");
        var rows = await (from i in db.Interviews
                          join e in db.Evaluations.AsNoTracking().Include(e => e.SkillScores) on i.Id equals e.InterviewId
                          where i.Status == "completed" && selected.Contains(i.ApplicationId)
                          select new { i.ApplicationId, Evaluation = e }).ToListAsync(ct);
        var rounds = rows.ToLookup(row => row.ApplicationId, row => row.Evaluation);
        var applications = selected.Select(id => Summary(id, rounds[id].ToArray())).ToArray();
        await tx.CommitAsync(ct);
        db.Audit.Target(jobs[0], $"{applications.Length} başvuru karşılaştırıldı");
        return Results.Ok(new { jobId = jobs[0], applications });
    }

    private static object Summary(int applicationId, InterviewEvaluation[] rounds)
    {
        static decimal Rounded(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
        decimal? Mean(Func<InterviewEvaluation, int> selector, int divisor = 1) =>
            rounds.Length == 0 ? null : Rounded(rounds.Sum(selector) / (decimal)rounds.Length / divisor);
        var last = rounds.OrderByDescending(e => e.UpdatedAt).ThenByDescending(e => e.InterviewId).FirstOrDefault();
        return new
        {
            applicationId, count = rounds.Length,
            latest = last == null ? null : new { last.AuthorName, last.UpdatedAt, last.Strengths, last.Improvements },
            technical = Mean(e => e.TechnicalTotal, 3),
            knowledge = Mean(e => e.Knowledge),
            problemSolving = Mean(e => e.ProblemSolving),
            practical = Mean(e => e.Practical),
            communication = Mean(e => e.Communication),
            skillScores = rounds.SelectMany(e => e.SkillScores)
                .GroupBy(r => Hiring.NameKey(r.Skill)).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new { g.First().Skill, score = Rounded(g.Average(r => (decimal)r.Score)), count = g.Count() })
                .ToArray()
        };
    }
}
