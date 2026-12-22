using MediatR;

namespace HireTrack;

public static class RecruitingAnalytics
{
    public static Task<AnalyticsReport> Read(string? from, string? to, string? department,
        ISender sender, CancellationToken ct) => sender.Send(new GetAnalytics(from, to, department), ct);
}
