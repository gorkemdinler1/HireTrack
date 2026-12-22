using System.Net;
using System.Text.Json;
using FluentValidation;
using HireTrack;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using static Assertions;

internal static class ArchitectureChecks
{
    public static async Task Run()
    {
        var services = new ServiceCollection();
        services.AddHireTrackApplication();
        CheckLayers(services);
        CheckBookingRules();

        // The real sender, behaviors, validators and job handler run without the HTTP host or PostgreSQL.
        var probe = new JobProbe();
        services.AddSingleton<IJobStore>(probe);
        services.AddSingleton<IAuditTarget>(probe);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        await Reject(sender, new CreateJobCommand(" ", " ", " ", "invalid", null));
        await Reject(sender, new MoveApplicationCommand(1, "invalid", "applied"));
        await Reject(sender, new CompareApplicationsQuery([3, 3]));
        var command = new CreateJobCommand(" Analist ", "Finans", "Ankara", "Ofis", null);
        try
        {
            await sender.Send(command, new CancellationToken(canceled: true));
            throw new InvalidOperationException("Cancelled request was dispatched");
        }
        catch (OperationCanceledException) { }
        Check(probe.Added == null && probe.Saves == 0 && probe.Audited == null, "Rejected command caused side effects");
        var created = await sender.Send(command);
        Check(created.Id == 42 && probe.Added?.Title == "Analist" && probe.Saves == 1 && probe.Audited == created.Id,
            "Expected one normalized job and its generated ID as the audit target");
        Console.WriteLine("PASS MediatR validates commands and queries before dispatch");
    }

    private static void CheckLayers(IServiceCollection services)
    {
        var domain = typeof(Job).Assembly;
        var application = typeof(ICommand<>).Assembly;
        Check(domain != application && domain.GetReferencedAssemblies().All(a => a.Name!.StartsWith("System.", StringComparison.Ordinal)),
            "Domain must be a separate framework-independent assembly");
        string[] outer = ["HireTrack.Infrastructure", "HireTrack.Web", "Microsoft.AspNetCore",
            "Microsoft.EntityFrameworkCore", "Npgsql", "Hangfire", "Serilog"];
        Check(!application.GetReferencedAssemblies().Any(a => a.Name == "HireTrack" ||
            outer.Any(prefix => a.Name!.StartsWith(prefix, StringComparison.Ordinal))),
            "Application depends on an outer layer");

        var requests = application.GetTypes().Where(t => !t.IsAbstract && typeof(IBaseRequest).IsAssignableFrom(t)).ToArray();
        Check(requests.Length > 0, "No application requests discovered");
        foreach (var request in requests)
        {
            var contracts = request.GetInterfaces().Where(i => i.IsGenericType &&
                (i.GetGenericTypeDefinition() == typeof(ICommand<>) || i.GetGenericTypeDefinition() == typeof(IQuery<>))).ToArray();
            Check(contracts.Length == 1, $"{request.Name} must be either a command or a query");
            var handler = typeof(IRequestHandler<,>).MakeGenericType(request, contracts[0].GenericTypeArguments[0]);
            Check(services.Count(s => s.ServiceType == handler) == 1, $"Expected one registered handler for {request.Name}");
        }
        Console.WriteLine($"PASS layer boundaries and handler registration for {requests.Length} CQRS requests");
    }

    private static void CheckBookingRules()
    {
        var start = new DateTimeOffset(2026, 5, 11, 9, 0, 0, TimeSpan.Zero);
        var slot = new BusySlot(start, 30, "Deniz", 7, 1);
        var meeting = new Interview { StartsAt = start.AddMinutes(29), Minutes = 45, Interviewer = "Ece", InterviewerId = 8 };
        Check(slot.ConflictWith(meeting, 1) == BookingConflict.Candidate, "Missed candidate overlap");
        meeting.InterviewerId = 7;
        Check(slot.ConflictWith(meeting, 2) == BookingConflict.Interviewer, "Missed interviewer overlap");
        meeting.InterviewerId = null;
        meeting.Interviewer = " DENİZ ";
        Check(slot.ConflictWith(meeting, 2) == BookingConflict.Interviewer, "Missed external interviewer name match");
        meeting.StartsAt = start.AddMinutes(30);
        Check(slot.ConflictWith(meeting, 1) == BookingConflict.None, "Adjacent bookings must be allowed");
        Console.WriteLine("PASS domain booking rules for overlaps and adjacent interviews");
    }

    private static async Task Reject(ISender sender, IBaseRequest request)
    {
        try { await sender.Send(request); }
        catch (ValidationException e) when (e.Errors.Any()) { return; }
        throw new InvalidOperationException($"Validation accepted invalid {request.GetType().Name}");
    }

    private sealed class JobProbe : IJobStore, IAuditTarget
    {
        public Job? Added { get; private set; }
        public int Saves { get; private set; }
        public int? Audited { get; private set; }
        public void Add(Job job) => Added = job;
        public Task Save(CancellationToken ct)
        {
            Saves++;
            Added!.Id = 42;
            return Task.CompletedTask;
        }
        public void Target(int id, string? summary = null) => Audited = id;
        public Task<Job?> FindJob(int id, CancellationToken ct) => throw new NotSupportedException();
        public void As(Account actor) => throw new NotSupportedException();
    }

    public static async Task CheckValidationResponse(TestSession admin, string run)
    {
        var marker = "private-" + run;
        using var response = await admin.Request(HttpMethod.Post, "jobs", new
        {
            title = " ", department = "", location = " ", mode = marker, description = marker
        });
        var body = await response.Content.ReadAsStringAsync();
        Check(response.StatusCode == HttpStatusCode.BadRequest &&
            response.Content.Headers.ContentType?.MediaType == "application/problem+json" &&
            !body.Contains(marker), "Validation response returned an unexpected status, format or private input");
        var problem = JsonSerializer.Deserialize<JsonElement>(body);
        var trace = response.Headers.GetValues("X-Trace-Id").Single();
        Check(trace.Length == 32 && Text(problem, "traceId") == trace && problem.GetProperty("status").GetInt32() == 400,
            "Uncorrelated validation error");
        var errors = problem.GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
        foreach (var field in new[] { "Title", "Department", "Location", "Mode" })
            Check(errors.Any(e => e.Key.Equals(field, StringComparison.OrdinalIgnoreCase) &&
                e.Value.Any(message => !string.IsNullOrWhiteSpace(message))), $"Missing validation details for {field}");
        Console.WriteLine("PASS field-level validation errors and trace correlation without private input");
    }
}
