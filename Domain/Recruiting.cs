namespace HireTrack;

public sealed class Job
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Department { get; set; } = "";
    public string Location { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsOpen { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Candidate
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string CurrentRole { get; set; } = "";
    public string[] Skills { get; set; } = [];
    public string Source { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Resume
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int CandidateId { get; set; }
    public required string FileName { get; set; }
    public int Size { get; set; }
    public int Pages { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public required byte[] Content { get; set; }
}

public sealed class ResumePage
{
    public Guid ResumeId { get; set; }
    public int Number { get; set; }
    public required byte[] Image { get; set; }
}

public sealed class Application
{
    public int Id { get; set; }
    public int CandidateId { get; set; }
    public int JobId { get; set; }
    public string Stage { get; set; } = "applied";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Interview
{
    public int Id { get; set; }
    public int ApplicationId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public int Minutes { get; set; }
    public int? InterviewerId { get; set; }
    public string Interviewer { get; set; } = "";
    public string Location { get; set; } = "";
    public string Status { get; set; } = "scheduled";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Activity
{
    public int Id { get; set; }
    public int ApplicationId { get; set; }
    public int? AuthorId { get; set; }
    public int? InterviewId { get; set; }
    public string Kind { get; set; } = "";
    public string? ToStage { get; set; }
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
