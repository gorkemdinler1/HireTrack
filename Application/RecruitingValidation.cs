using FluentValidation;

namespace HireTrack;

internal static class RecruitingValidation
{
    internal static void Text<T>(this IRuleBuilder<T, string?> rule, string label, int limit = 100, bool optional = false)
    {
        rule.Must(value => optional || !string.IsNullOrWhiteSpace(value)).WithMessage($"{label} alanını doldurun.")
            .Must(value => value == null || value.Trim().Length <= limit && !value.Contains('\0'))
            .WithMessage($"{label} alanı en fazla {limit} karakter olabilir.");
    }
}

public sealed class CreateJobValidator : AbstractValidator<CreateJobCommand>
{
    public CreateJobValidator()
    {
        RuleFor(x => x.Title).Text("Pozisyon");
        RuleFor(x => x.Department).Text("Departman");
        RuleFor(x => x.Location).Text("Konum");
        RuleFor(x => x.Mode).Must(value => value?.Trim() is "Hibrit" or "Uzaktan" or "Ofis")
            .WithMessage("Çalışma biçimi olarak Hibrit, Uzaktan veya Ofis seçin.");
        RuleFor(x => x.Description).Text("İlan açıklaması", 3000, optional: true);
    }
}

public sealed class SetJobStatusValidator : AbstractValidator<SetJobStatusCommand>
{
    public SetJobStatusValidator() =>
        RuleFor(x => x.IsOpen).NotNull().WithMessage("İlan durumunu belirtin.");
}

public sealed class ApplyValidator : AbstractValidator<ApplyCommand>
{
    public ApplyValidator()
    {
        When(x => x.CandidateId.HasValue, () =>
        {
            RuleFor(x => x.CandidateId).Must((x, _) =>
                new[] { x.Name, x.Email, x.Phone, x.CurrentRole, x.Source }.All(string.IsNullOrWhiteSpace))
                .WithMessage("Kayıtlı aday için yeni profil bilgisi göndermeyin.");
        }).Otherwise(() =>
        {
            RuleFor(x => x.Name).Text("Ad soyad");
            RuleFor(x => x.Email).Must(value => EmailAddress.Valid(value?.Trim().ToLowerInvariant() ?? ""))
                .WithMessage("Geçerli bir e-posta adresi girin.");
            RuleFor(x => x.Phone).Text("Telefon", optional: true);
            RuleFor(x => x.CurrentRole).Text("Mevcut pozisyon", optional: true);
            RuleFor(x => x.Source).Text("Kaynak", optional: true);
        });
    }
}

public sealed class MoveApplicationValidator : AbstractValidator<MoveApplicationCommand>
{
    public MoveApplicationValidator()
    {
        RuleFor(x => x.Stage).Must(RecruitingRules.IsStage).WithMessage("Yeni başvuru aşamasını belirtin.");
        RuleFor(x => x.ExpectedStage).Must(RecruitingRules.IsStage).WithMessage("Mevcut başvuru aşamasını belirtin.");
    }
}

public sealed class AddNoteValidator : AbstractValidator<AddNoteCommand>
{
    public AddNoteValidator() => RuleFor(x => x.Text).Text("Not", 1500);
}

public sealed class ScheduleInterviewValidator : AbstractValidator<ScheduleInterviewCommand>
{
    public ScheduleInterviewValidator()
    {
        RuleFor(x => x.StartsAt).Must(value => value != null && value < DateTimeOffset.MaxValue.AddHours(-3))
            .WithMessage("Saat dilimi içeren geçerli bir mülakat zamanı seçin.");
        RuleFor(x => x.Minutes).InclusiveBetween(15, BusySlot.MaxMinutes)
            .WithMessage("Mülakat süresi 15 ile 180 dakika arasında olmalı.");
        When(x => x.InterviewerId.HasValue, () =>
            RuleFor(x => x.Interviewer).Must(string.IsNullOrWhiteSpace).WithMessage("Hesap veya dış görüşmeci seçin."))
            .Otherwise(() => RuleFor(x => x.Interviewer).Text("Görüşmeci"));
        RuleFor(x => x.Location).Text("Görüşme yeri");
    }
}

public sealed class AssignInterviewerValidator : AbstractValidator<AssignInterviewerCommand>
{
    public AssignInterviewerValidator() =>
        RuleFor(x => x.InterviewerId).GreaterThan(0).WithMessage("Aktif bir görüşmeci hesabı seçin.");
}

public sealed class AddFeedbackValidator : AbstractValidator<AddFeedbackCommand>
{
    public AddFeedbackValidator() => RuleFor(x => x.Text).Text("Değerlendirme", 1500);
}

public sealed class SetInterviewStatusValidator : AbstractValidator<SetInterviewStatusCommand>
{
    public SetInterviewStatusValidator() =>
        RuleFor(x => x.Status).Must(status => status is "completed" or "cancelled")
            .WithMessage("Geçerli bir mülakat durumu seçin.");
}
