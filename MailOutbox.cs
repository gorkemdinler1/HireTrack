using MediatR;

namespace HireTrack;

public static class MailOutbox
{
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands)
    {
        api.MapGet("/notifications", (int? applicationId, ISender sender, CancellationToken ct) =>
            sender.Send(new GetNotifications(applicationId), ct))
            .Track("mail.list").RequireAuthorization(Roles.Recruiting);
        commands.MapPost("/notifications/{id:int}/retry", (int id, ISender sender, CancellationToken ct) =>
            sender.Send(new RetryNotification(id), ct))
            .Track("mail.retry").RequireAuthorization(Roles.Recruiting);
    }
}
