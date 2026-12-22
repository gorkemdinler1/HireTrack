using System.Text.Json;
using MediatR;

namespace HireTrack;

public static class Hiring
{
    public sealed record JobStatus(bool? IsOpen);
    public sealed record MoveApplication(string? Stage, string? ExpectedStage);
    public sealed record NewNote(string? Text);
    public sealed record NewInterview(int ApplicationId, JsonElement StartsAt, int Minutes,
        string? Interviewer, string? Location, int? InterviewerId);
    public sealed record Assignment(int InterviewerId);
    public sealed record InterviewStatus(string? Status);

    public static void Map(RouteGroupBuilder api)
    {
        var recruiting = api.MapGroup("").RequireAuthorization(Roles.Recruiting);

        recruiting.MapPost("/jobs", async (CreateJobCommand input, ISender sender, CancellationToken ct) =>
            Created(await sender.Send(input, ct)))
            .WithMetadata(new SuccessStatus(201)).Track("job.create");

        recruiting.MapPut("/jobs/{id:int}/status", (int id, JobStatus input, ISender sender, CancellationToken ct) =>
            sender.Send(new SetJobStatusCommand(id, input.IsOpen), ct))
            .Track("job.status");

        recruiting.MapPost("/applications", async (ApplyCommand input, ISender sender, CancellationToken ct) =>
            Created(await sender.Send(input, ct)))
            .WithMetadata(new SuccessStatus(201)).Track("application.create");

        recruiting.MapPut("/applications/{id:int}/stage", (int id, MoveApplication input, ISender sender, CancellationToken ct) =>
            sender.Send(new MoveApplicationCommand(id, input.Stage, input.ExpectedStage), ct))
            .Track("application.stage");

        recruiting.MapPost("/applications/{id:int}/notes", async (int id, NewNote input, ISender sender, CancellationToken ct) =>
            Created(await sender.Send(new AddNoteCommand(id, input.Text), ct)))
            .WithMetadata(new SuccessStatus(201)).Track("application.note");

        recruiting.MapPost("/interviews", async (NewInterview input, ISender sender, CancellationToken ct) =>
            Created(await sender.Send(new ScheduleInterviewCommand(input.ApplicationId, ReadInstant(input.StartsAt),
                input.Minutes, input.Interviewer, input.Location, input.InterviewerId), ct)))
            .WithMetadata(new SuccessStatus(201)).Track("interview.create");

        recruiting.MapPut("/interviews/{id:int}/assignment", (int id, Assignment input, ISender sender, CancellationToken ct) =>
            sender.Send(new AssignInterviewerCommand(id, input.InterviewerId), ct))
            .Track("interview.assign");

        api.MapPost("/interviews/{id:int}/feedback", async (int id, NewNote input, ISender sender, CancellationToken ct) =>
            Created(await sender.Send(new AddFeedbackCommand(id, input.Text), ct)))
            .WithMetadata(new SuccessStatus(201)).Track("interview.feedback").RequireAuthorization(Roles.Interviewer);

        api.MapPut("/interviews/{id:int}/status", (int id, InterviewStatus input, ISender sender, CancellationToken ct) =>
            sender.Send(new SetInterviewStatusCommand(id, input.Status), ct))
            .Track("interview.status");
    }

    private static IResult Created<T>(T value) => Results.Json(value, statusCode: StatusCodes.Status201Created);

    private static DateTimeOffset? ReadInstant(JsonElement value)
    {
        // Do not infer an offset from the web server's local time zone.
        if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out var timestamp) ||
            value.GetString() is not { } raw || !raw.Contains('T') ||
            !(raw.EndsWith('Z') || (raw.Length >= 6 && raw[^6] is '+' or '-' && raw[^3] == ':')))
            return null;
        return timestamp.ToUniversalTime();
    }
}
