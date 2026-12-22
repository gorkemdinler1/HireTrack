using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace HireTrack;

public interface ICommand<T> : IRequest<T>;
public interface IQuery<T> : IRequest<T>;

public sealed record IdResult(int Id);
public sealed class UseCaseException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public interface IActor
{
    int Id { get; }
    string Role { get; }
}

// A rejected refresh can revoke a session. The transaction must still commit.
public interface IRejectedSession
{
    bool Denied { get; }
}

public interface IAuditTarget
{
    void Target(int id, string? summary = null);
    void As(Account actor);
}

public interface IRecruitingMail
{
    Task Received(int applicationId, CancellationToken ct);
    Task Invite(Interview interview, bool includeCandidate, CancellationToken ct);
    Task Close(int interviewId, bool reviewersOnly, bool cancel, CancellationToken ct);
    Task ReviewerChanged(int id, CancellationToken ct);
}

public static class ApplicationServices
{
    public static IServiceCollection AddHireTrackApplication(this IServiceCollection services)
    {
        var assembly = typeof(ApplicationServices).Assembly;
        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        return services.AddMediatR(config =>
        {
            config.RegisterServicesFromAssembly(assembly);
            config.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
    }
}

public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Run sequentially so scoped validators can safely share dependencies.
        List<ValidationFailure>? failures = null;
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(request, cancellationToken);
            if (!result.IsValid) (failures ??= []).AddRange(result.Errors);
        }
        if (failures != null) throw new ValidationException(failures);
        return await next(cancellationToken);
    }
}
