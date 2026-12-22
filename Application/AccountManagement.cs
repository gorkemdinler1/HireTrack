using FluentValidation;
using MediatR;

namespace HireTrack;

public sealed record AccountRow(int Id, string Username, string FullName, string Role, bool Active, string? Email);
public sealed record ListAccountsQuery : IQuery<AccountRow[]>;
public sealed record CreateAccountCommand(string? Username, string? FullName, string? Role, string? Password,
    string? Email) : ICommand<IdResult>
{
    public override string ToString() => nameof(CreateAccountCommand);
}

public sealed record EditAccountCommand(int Id, string? FullName, string? Role, bool? Active, string? Password,
    string? Email) : ICommand<IdResult>
{
    public override string ToString() => nameof(EditAccountCommand);
}

public sealed record ChangePasswordCommand(string? CurrentPassword, string? NewPassword) : ICommand<Unit>
{
    public override string ToString() => nameof(ChangePasswordCommand);
}

public interface IAccountDirectory
{
    Task<AccountRow[]> List(CancellationToken ct);
}

public interface IAccountStore
{
    Task<Account?> Find(int id, CancellationToken ct);
    Task<Account?> ByUsername(string username, CancellationToken ct);
    Task<bool> UsernameExists(string username, CancellationToken ct);
    void Add(Account account);
    Task Save(CancellationToken ct);
}

public interface IPasswords
{
    bool Verify(Account? account, string? password);
    void Set(Account account, string password);
}

internal static class AccountFields
{
    internal static bool ValidName(string? text) => text?.Trim() is { Length: >= 2 and <= 100 } name &&
        !name.Any(char.IsControl);
    internal static bool ValidRole(string? role) => role is Roles.Admin or Roles.HR or Roles.Interviewer;
    internal static bool ValidPassword(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length is >= 12 and <= 128;

    internal static string? ReviewerEmail(string? role, string? email) =>
        role == Roles.Interviewer && !string.IsNullOrWhiteSpace(email) ? email.Trim().ToLowerInvariant() : null;

    internal static bool ValidEmail(string? role, string? email) =>
        ReviewerEmail(role, email) is not { } address || EmailAddress.Valid(address);
}

public sealed class CreateAccountValidator : AbstractValidator<CreateAccountCommand>
{
    public CreateAccountValidator()
    {
        RuleFor(c => c.Username).Must(text => text?.Trim() is { Length: >= 3 and <= 32 } name &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            .WithMessage("Kullanıcı adı 3–32 karakter olmalı. İngilizce harf, rakam, nokta, tire veya alt çizgi kullanın.");
        RuleFor(c => c.FullName).Must(AccountFields.ValidName).WithMessage("Ad soyad 2–100 karakter olmalı.");
        RuleFor(c => c.Role).Must(AccountFields.ValidRole).WithMessage("Geçerli bir rol seçin.");
        RuleFor(c => c.Email).Must((c, email) => AccountFields.ValidEmail(c.Role, email))
            .WithMessage("Geçerli bir e-posta adresi girin.");
        RuleFor(c => c.Password).Must(AccountFields.ValidPassword).WithMessage("Parola 12–128 karakter olmalı.");
    }
}

public sealed class EditAccountValidator : AbstractValidator<EditAccountCommand>
{
    public EditAccountValidator()
    {
        RuleFor(c => c.FullName).Must(AccountFields.ValidName).WithMessage("Ad soyad 2–100 karakter olmalı.");
        RuleFor(c => c.Role).Must(AccountFields.ValidRole).WithMessage("Geçerli bir rol seçin.");
        RuleFor(c => c.Email).Must((c, email) => AccountFields.ValidEmail(c.Role, email))
            .WithMessage("Geçerli bir e-posta adresi girin.");
        RuleFor(c => c.Active).NotNull().WithMessage("Hesap durumunu seçin.");
        RuleFor(c => c.Password).Must(AccountFields.ValidPassword).WithMessage("Parola 12–128 karakter olmalı.")
            .When(c => !string.IsNullOrEmpty(c.Password));
    }
}

public sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordValidator()
    {
        RuleFor(c => c.NewPassword).Must(AccountFields.ValidPassword).WithMessage("Parola 12–128 karakter olmalı.")
            .NotEqual(c => c.CurrentPassword).WithMessage("Yeni parola mevcut paroladan farklı olmalı.");
    }
}

public sealed class ListAccountsHandler(IAccountDirectory directory) : IRequestHandler<ListAccountsQuery, AccountRow[]>
{
    public Task<AccountRow[]> Handle(ListAccountsQuery query, CancellationToken ct) => directory.List(ct);
}

public sealed class CreateAccountHandler(IAccountStore accounts, IPasswords passwords, IAuditTarget audit)
    : IRequestHandler<CreateAccountCommand, IdResult>
{
    public async Task<IdResult> Handle(CreateAccountCommand request, CancellationToken ct)
    {
        var username = request.Username!.Trim().ToLowerInvariant();
        if (await accounts.UsernameExists(username, ct))
            throw new UseCaseException(409, "Bu kullanıcı adı kullanımda.");
        var account = new Account
        {
            Username = username, FullName = request.FullName!.Trim(), Role = request.Role!,
            Email = AccountFields.ReviewerEmail(request.Role, request.Email)
        };
        passwords.Set(account, request.Password!);
        accounts.Add(account);
        await accounts.Save(ct);
        audit.Target(account.Id, $"Rol · {account.Role}");
        return new(account.Id);
    }
}

public sealed class EditAccountHandler(IAccountStore accounts, ISessionStore sessions, IPasswords passwords,
    IActor actor, IRecruitingMail mail, IAuditTarget audit) : IRequestHandler<EditAccountCommand, IdResult>
{
    public async Task<IdResult> Handle(EditAccountCommand request, CancellationToken ct)
    {
        var id = request.Id;
        if (id == actor.Id) throw new UseCaseException(409, "Kendi hesabınızı bu ekrandan değiştiremezsiniz.");
        var account = await accounts.Find(id, ct) ?? throw new UseCaseException(404, "Kullanıcı bulunamadı.");
        var oldAddress = account.Active ? account.Email : null;
        var fullName = request.FullName!.Trim();
        var email = AccountFields.ReviewerEmail(request.Role, request.Email);
        var active = request.Active!.Value;

        // Only the changed field labels and controlled state transitions belong in the audit trail.
        var changes = new List<string>();
        if (account.Role != request.Role) changes.Add($"{account.Role} → {request.Role}");
        if (account.Active != active) changes.Add(active ? "Hesap etkinleştirildi" : "Hesap devre dışı bırakıldı");
        if (account.FullName != fullName) changes.Add("Ad soyad değişti");
        if (account.Email != email) changes.Add("E-posta değişti");
        account.FullName = fullName;
        account.Role = request.Role!;
        account.Email = email;
        account.Active = active;
        if (!string.IsNullOrEmpty(request.Password))
        {
            passwords.Set(account, request.Password);
            changes.Add("Parola sıfırlandı");
        }
        await accounts.Save(ct);
        if (oldAddress != (account.Active ? account.Email : null)) await mail.ReviewerChanged(id, ct);
        await sessions.RevokeAll(id, ct);
        changes.Add("Oturumlar sonlandırıldı");
        audit.Target(id, string.Join(" · ", changes));
        return new(id);
    }
}

public sealed class ChangePasswordHandler(IAccountStore accounts, ISessionStore sessions, IPasswords passwords,
    IActor actor, IAuditTarget audit) : IRequestHandler<ChangePasswordCommand, Unit>
{
    public async Task<Unit> Handle(ChangePasswordCommand request, CancellationToken ct)
    {
        var account = await accounts.Find(actor.Id, ct) ?? throw new UseCaseException(401, "Oturum geçersiz.");
        if (!passwords.Verify(account, request.CurrentPassword))
            throw new UseCaseException(400, "Mevcut parola yanlış.");
        passwords.Set(account, request.NewPassword!);
        await accounts.Save(ct);
        await sessions.RevokeAll(account.Id, ct);
        audit.Target(account.Id, "Oturumlar sonlandırıldı");
        return Unit.Value;
    }
}
