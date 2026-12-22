using MediatR;

namespace HireTrack;

public sealed record GetNotifications(int? ApplicationId) : IQuery<MailHistory>;
public sealed record RetryNotification(int Id) : ICommand<IdResult>;

public sealed record DeliveryRow(int Id, int ApplicationId, int? InterviewId, string Kind, string Mode, string Audience,
    string Recipient, string Status, DateTimeOffset DueAt, DateTimeOffset? SentAt, int Attempts, string? Detail);
public sealed record MailHistory(string Mode, List<DeliveryRow> Items);

public interface IMailHistory
{
    string Mode { get; }
    Task<List<DeliveryRow>> Recent(int? applicationId, CancellationToken ct);
    Task<MailNotice?> Find(int id, CancellationToken ct);
    void Queue(MailNotice notice);
}

public sealed class GetNotificationsHandler(IMailHistory mail) : IRequestHandler<GetNotifications, MailHistory>
{
    public async Task<MailHistory> Handle(GetNotifications query, CancellationToken ct) =>
        new(mail.Mode, await mail.Recent(query.ApplicationId, ct));
}

public sealed class RetryNotificationHandler(IMailHistory mail, IAuditTarget audit)
    : IRequestHandler<RetryNotification, IdResult>
{
    public async Task<IdResult> Handle(RetryNotification command, CancellationToken ct)
    {
        var notice = await mail.Find(command.Id, ct) ?? throw new UseCaseException(404, "E-posta bulunamadı.");
        if (notice.Status != "failed" || notice.Mode != mail.Mode || mail.Mode == "off")
            throw new UseCaseException(409, "Yalnızca aynı gönderim ortamındaki başarısız iletiler yeniden denenebilir.");
        notice.Status = "pending";
        notice.Detail = null;
        notice.ReadyAt = DateTimeOffset.UtcNow;
        mail.Queue(notice);
        audit.Target(notice.Id, "Başarısız → Bekliyor");
        return new(notice.Id);
    }
}
