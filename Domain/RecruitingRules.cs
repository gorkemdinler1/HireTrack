namespace HireTrack;

public static class RecruitingRules
{
    private static readonly Dictionary<string, string> Stages = new()
    {
        ["applied"] = "Başvuru", ["screening"] = "Ön görüşme", ["interview"] = "Mülakat",
        ["offer"] = "Teklif", ["hired"] = "İşe alındı", ["rejected"] = "Reddedildi"
    };

    public static bool IsStage(string? stage) => stage != null && Stages.ContainsKey(stage);
    public static bool IsTerminal(string stage) => stage is "hired" or "rejected";

    public static Activity StageChange(Application application, string? from, string to, DateTimeOffset at)
    {
        var text = from == null ? "Başvuru oluşturuldu." : $"{Stages[from]} → {Stages[to]}";
        var entry = Record(application, from == null ? "applied" : "stage", text, at);
        entry.ToStage = to;
        return entry;
    }

    public static Activity Record(Application application, string kind, string text, DateTimeOffset at)
    {
        application.UpdatedAt = at;
        return new Activity { ApplicationId = application.Id, Kind = kind, Text = text, CreatedAt = at };
    }

    public static Activity InterviewChange(Application application, Interview interview, DateTimeOffset at)
    {
        var description = interview.Status switch
        {
            "completed" => "Mülakat tamamlandı",
            "cancelled" => "Mülakat iptal edildi",
            _ => "Mülakat planlandı"
        };
        var local = interview.StartsAt.ToOffset(TimeSpan.FromHours(3));
        return Record(application, "interview", $"{description} · {local:dd.MM.yyyy HH:mm} · {interview.Interviewer}", at);
    }

    // Match Turkish and ASCII spellings independently of the server's culture.
    public static string NameKey(string name) =>
        string.Join(' ', name.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace('İ', 'I').Replace('ı', 'I').ToUpperInvariant();
}

public enum BookingConflict { None, Candidate, Interviewer }

public sealed record BusySlot(DateTimeOffset StartsAt, int Minutes, string Interviewer, int? InterviewerId, int CandidateId)
{
    public const int MaxMinutes = 180;

    public BookingConflict ConflictWith(Interview meeting, int candidateId)
    {
        // Half-open intervals allow adjacent bookings for the same person.
        if (StartsAt >= meeting.StartsAt.AddMinutes(meeting.Minutes) || StartsAt.AddMinutes(Minutes) <= meeting.StartsAt)
            return BookingConflict.None;
        if (CandidateId == candidateId) return BookingConflict.Candidate;
        var sameHost = InterviewerId.HasValue && meeting.InterviewerId.HasValue
            ? InterviewerId == meeting.InterviewerId
            : RecruitingRules.NameKey(Interviewer) == RecruitingRules.NameKey(meeting.Interviewer);
        return sameHost ? BookingConflict.Interviewer : BookingConflict.None;
    }
}
