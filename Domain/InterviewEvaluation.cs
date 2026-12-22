using System.Text.Json.Serialization;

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
    [JsonIgnore] public int TechnicalTotal => Knowledge + ProblemSolving + Practical;
    public decimal Technical => Math.Round(TechnicalTotal / 3m, 2, MidpointRounding.AwayFromZero);
}

public sealed class SkillRating
{
    [JsonIgnore] public int InterviewId { get; set; }
    public required string Skill { get; set; }
    public int Score { get; set; }
}
