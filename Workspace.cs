using MediatR;

namespace HireTrack;

public static class Workspace
{
    public static Task<WorkspaceSnapshot> Read(ISender sender, CancellationToken ct) =>
        sender.Send(new GetWorkspace(), ct);
}
