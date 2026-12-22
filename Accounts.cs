using MediatR;

namespace HireTrack;

public static class Accounts
{
    public sealed record EditUser(string? FullName, string? Role, bool? Active, string? Password, string? Email)
    {
        public override string ToString() => nameof(EditUser);
    }

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands)
    {
        api.MapGet("/users", (ISender sender, CancellationToken ct) => sender.Send(new ListAccountsQuery(), ct))
            .Track("account.list").RequireAuthorization(Roles.Admin);
        commands.MapPost("/users", async (CreateAccountCommand input, ISender sender, CancellationToken ct) =>
                Results.Json(await sender.Send(input, ct), statusCode: 201))
            .WithMetadata(new SuccessStatus(201)).Track("account.create").RequireAuthorization(Roles.Admin);
        commands.MapPut("/users/{id:int}", (int id, EditUser input, ISender sender, CancellationToken ct) =>
                sender.Send(new EditAccountCommand(id, input.FullName, input.Role, input.Active, input.Password, input.Email), ct))
            .Track("account.edit").RequireAuthorization(Roles.Admin);
        commands.MapPut("/session/password", async (ChangePasswordCommand input, ISender sender, HttpContext ctx, CancellationToken ct) =>
            {
                await sender.Send(input, ct);
                WorkspaceAccess.ClearCookies(ctx);
                return Results.NoContent();
            })
            .WithMetadata(new SuccessStatus(204)).Track("account.password").RequireRateLimiting("login");
    }
}
