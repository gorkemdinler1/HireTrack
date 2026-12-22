using FluentValidation;
using MediatR;

namespace HireTrack;

public sealed record GetAudit(string? Category, string? Outcome, int? ActorId, string? TraceId,
    string? From, string? To, long? Before, int Limit) : IQuery<AuditPage>;
public sealed record AuditPage(IEnumerable<AuditEvent> Items, long? NextBefore);

public sealed class GetAuditValidator : AbstractValidator<GetAudit>
{
    public GetAuditValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Sayfa boyutu 1–100 arasında olmalı.");
        RuleFor(x => x.Before).GreaterThan(0).WithMessage("Geçersiz sayfa bilgisi.");
        RuleFor(x => x.ActorId).GreaterThan(0).WithMessage("Geçersiz kullanıcı.");
        RuleFor(x => x.Category).Must(value => value is null or "session" or "account" or "job" or "application"
            or "interview" or "candidate" or "mail" or "report").WithMessage("Geçersiz işlem türü.");
        RuleFor(x => x.Outcome).Must(value => value is null or "success" or "failed" or "denied")
            .WithMessage("Geçersiz işlem sonucu.");
        RuleFor(x => x.TraceId).Must(value => value == null || value.Length == 32 && value.All(char.IsAsciiHexDigit))
            .WithMessage("İz kimliği 32 onaltılık karakterden oluşmalı.");
        RuleFor(x => x.From).Must(ReportDates.Valid).WithMessage("Geçersiz başlangıç tarihi.");
        RuleFor(x => x.To).Must(ReportDates.Valid).WithMessage("Geçersiz bitiş tarihi.");
        RuleFor(x => x.To).Must((x, end) => string.CompareOrdinal(x.From, end) <= 0)
            .When(x => x.From != null && x.To != null).WithMessage("Başlangıç tarihi bitiş tarihinden sonra olamaz.");
    }
}

public interface IAuditReader
{
    Task<List<AuditEvent>> Recent(GetAudit filter, DateTimeOffset? first, DateTimeOffset? after, CancellationToken ct);
}

public sealed class GetAuditHandler(IAuditReader reader) : IRequestHandler<GetAudit, AuditPage>
{
    public async Task<AuditPage> Handle(GetAudit query, CancellationToken ct)
    {
        DateTimeOffset? first = ReportDates.Parse(query.From) is { } from ? ReportDates.Midnight(from) : null;
        DateTimeOffset? after = ReportDates.Parse(query.To) is { } to ? ReportDates.Midnight(to.AddDays(1)) : null;
        var rows = await reader.Recent(query, first, after, ct);
        return new(rows.Take(query.Limit), rows.Count > query.Limit ? rows[query.Limit - 1].Id : null);
    }
}
