using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace HireTrack;

// Exactly one current assessment per completed interview. The author is the person
// who entered it, which may differ from the display name of an external interviewer.
public sealed class InterviewEvaluation
{
    public int InterviewId { get; set; }
    public int AuthorId { get; set; }
    public required string AuthorName { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Knowledge { get; set; }
    public int ProblemSolving { get; set; }
    public int Practical { get; set; }
    public int Communication { get; set; }
    public string Strengths { get; set; } = "";
    public string Improvements { get; set; } = "";
    public List<SkillRating> SkillScores { get; set; } = [];

    // Keep the unrounded sum for aggregating multiple rounds.
    internal int TechnicalTotal => Knowledge + ProblemSolving + Practical;
    public decimal Technical => Math.Round(TechnicalTotal / 3m, 2, MidpointRounding.AwayFromZero);

    internal static void Configure(ModelBuilder model)
    {
        var evaluations = model.Entity<InterviewEvaluation>();
        evaluations.HasKey(e => e.InterviewId);
        evaluations.Property(e => e.InterviewId).ValueGeneratedNever();
        evaluations.HasOne<Interview>().WithOne().HasForeignKey<InterviewEvaluation>(e => e.InterviewId);
        evaluations.HasOne<Account>().WithMany().HasForeignKey(e => e.AuthorId).OnDelete(DeleteBehavior.Restrict);
        evaluations.Property(e => e.AuthorName).HasMaxLength(100);
        evaluations.Property(e => e.Strengths).HasMaxLength(1000);
        evaluations.Property(e => e.Improvements).HasMaxLength(1000);
        evaluations.Property(e => e.Revision).IsConcurrencyToken();
        evaluations.ToTable(t =>
        {
            t.HasCheckConstraint("CK_EvaluationScores", """
                "Knowledge" BETWEEN 1 AND 5 AND "ProblemSolving" BETWEEN 1 AND 5
                AND "Practical" BETWEEN 1 AND 5 AND "Communication" BETWEEN 1 AND 5
                """);
            t.HasCheckConstraint("CK_EvaluationRevision", """ "Revision" > 0 """);
        });
        var ratings = model.Entity<SkillRating>();
        ratings.HasKey(r => new { r.InterviewId, r.Skill });
        ratings.Property(r => r.Skill).HasMaxLength(40);
        ratings.HasOne<InterviewEvaluation>().WithMany(e => e.SkillScores).HasForeignKey(r => r.InterviewId);
        ratings.ToTable(t => t.HasCheckConstraint("CK_SkillScore", """ "Score" BETWEEN 1 AND 5 """));
    }
}

public sealed class SkillRating
{
    [JsonIgnore] public int InterviewId { get; set; }
    public required string Skill { get; set; }
    public int Score { get; set; }
}
