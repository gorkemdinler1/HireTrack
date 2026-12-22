using MediatR;

namespace HireTrack;

public static class Evaluations
{
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands)
    {
        commands.MapPut("/interviews/{id:int}/evaluation", (int id, Assessment input, ISender sender, CancellationToken ct) =>
            sender.Send(new SaveEvaluationCommand(id, input), ct))
            .Track("interview.evaluate");

        api.MapGet("/comparisons", (string? ids, ISender sender, CancellationToken ct) =>
        {
            var selected = (ids ?? "").Split(',').Select(s => int.TryParse(s, out var id) ? id : 0).ToArray();
            return sender.Send(new CompareApplicationsQuery(selected), ct);
        }).Track("report.compare").RequireAuthorization(Roles.Recruiting);
    }
}
