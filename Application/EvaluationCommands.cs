using FluentValidation;
using MediatR;
using static HireTrack.RecruitingRules;

namespace HireTrack;

public sealed record SkillInput(string? Skill, int Score);
public sealed record Assessment(int Knowledge, int ProblemSolving, int Practical, int Communication,
    string? Strengths, string? Improvements, SkillInput?[]? SkillScores, int? Revision);
public sealed record SaveEvaluationCommand(int Id, Assessment Input) : ICommand<InterviewEvaluation>;

public interface IEvaluationStore
{
    Task<InterviewEvaluation?> Find(int interviewId, CancellationToken ct);
    Task<string[]> CandidateSkills(int candidateId, CancellationToken ct);
    Task<string> AuthorName(int userId, CancellationToken ct);
    void Add(InterviewEvaluation assessment);
}

public sealed class SaveEvaluationValidator : AbstractValidator<SaveEvaluationCommand>
{
    private const string ScoreError = "Puanlar 1 ile 5 arasında olmalı.";

    public SaveEvaluationValidator()
    {
        RuleFor(x => x.Input.Revision).Must(version => version is >= 0)
            .WithMessage("Geçerli bir değerlendirme sürümü belirtin.");
        RuleFor(x => x.Input.Knowledge).InclusiveBetween(1, 5).WithMessage(ScoreError);
        RuleFor(x => x.Input.ProblemSolving).InclusiveBetween(1, 5).WithMessage(ScoreError);
        RuleFor(x => x.Input.Practical).InclusiveBetween(1, 5).WithMessage(ScoreError);
        RuleFor(x => x.Input.Communication).InclusiveBetween(1, 5).WithMessage(ScoreError);
        RuleFor(x => x.Input.Strengths).Text("Güçlü yönler", 1000);
        RuleFor(x => x.Input.Improvements).Text("Gelişim alanları", 1000);
        RuleFor(x => x.Input.SkillScores).Custom((items, context) =>
        {
            if (items == null) return;
            if (items.Length > 20)
            {
                context.AddFailure("En fazla 20 yeteneğe puan verilebilir.");
                return;
            }
            var seen = new HashSet<string>();
            foreach (var item in items)
            {
                if (item?.Skill?.Trim() is not { Length: >= 1 and <= 40 } skill || skill.Contains('\0'))
                    context.AddFailure("Yetenekler 1–40 karakter olmalı.");
                else if (!seen.Add(NameKey(skill)))
                    context.AddFailure("Aynı yeteneğe birden çok puan verilemez.");
                else if (item.Score is < 1 or > 5)
                    context.AddFailure(ScoreError);
            }
        });
    }
}

public sealed class SaveEvaluationHandler(IInterviewStore calendar, IEvaluationStore evaluations,
    IApplicationStore applications, IActor actor, IAuditTarget audit)
    : IRequestHandler<SaveEvaluationCommand, InterviewEvaluation>
{
    public async Task<InterviewEvaluation> Handle(SaveEvaluationCommand request, CancellationToken ct)
    {
        var (id, input) = request;
        var interview = await calendar.GetInterview(id, ct);
        if (interview.Status != "completed")
            throw new UseCaseException(409, "Yalnızca tamamlanmış mülakatlar değerlendirilebilir.");
        if (interview.InterviewerId != null && actor.Role != Roles.Interviewer)
            throw new UseCaseException(403, "Bu değerlendirmeyi yalnızca atanan görüşmeci yazabilir.");

        var record = await evaluations.Find(id, ct);
        if (record != null && record.AuthorId != actor.Id)
            throw new UseCaseException(403, "Değerlendirmeyi yalnızca yazarı değiştirebilir.");
        if (input.Revision != (record?.Revision ?? 0))
            throw new UseCaseException(409, "Değerlendirme değişti. Verileri yenileyip tekrar açın.");

        var application = await applications.GetApplication(interview.ApplicationId, ct);
        var skills = await evaluations.CandidateSkills(application.CandidateId, ct);
        if (record == null)
        {
            record = new InterviewEvaluation
            {
                InterviewId = id, AuthorId = actor.Id, AuthorName = await evaluations.AuthorName(actor.Id, ct)
            };
            evaluations.Add(record);
        }

        record.Knowledge = input.Knowledge;
        record.ProblemSolving = input.ProblemSolving;
        record.Practical = input.Practical;
        record.Communication = input.Communication;
        record.Strengths = input.Strengths!.Trim();
        record.Improvements = input.Improvements!.Trim();
        UpdateSkills(record, input.SkillScores ?? [], skills);
        record.Revision++;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        var action = record.Revision == 1 ? "eklendi" : "güncellendi";
        var entry = Record(application, "evaluation",
            $"Mülakat değerlendirmesi {action} · {record.AuthorName}", record.UpdatedAt);
        entry.AuthorId = actor.Id;
        entry.InterviewId = id;
        applications.Add(entry);
        await applications.Save(ct);
        audit.Target(id, $"Değerlendirme {action} · Sürüm {record.Revision}");
        return record;
    }

    private static void UpdateSkills(InterviewEvaluation record, SkillInput?[] items, string[] tags)
    {
        // Keep existing ratings available if the profile's tags changed after the interview.
        var existing = record.SkillScores.ToDictionary(r => NameKey(r.Skill));
        var allowed = tags.ToDictionary(NameKey);
        var seen = new HashSet<string>();
        foreach (var item in items)
        {
            var key = NameKey(item!.Skill!);
            seen.Add(key);
            if (existing.TryGetValue(key, out var current))
                current.Score = item.Score;
            else if (allowed.TryGetValue(key, out var skill))
                record.SkillScores.Add(new SkillRating { Skill = skill, Score = item.Score });
            else
                throw new UseCaseException(400, "Aday profilindeki yeteneklerden birini seçin.");
        }
        record.SkillScores.RemoveAll(r => !seen.Contains(NameKey(r.Skill)));
    }
}
