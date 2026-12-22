using System.Diagnostics;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Parsing;
using Serilog.Sinks.Grafana.Loki;

namespace HireTrack;

// Project every event before it reaches either destination. Framework events
// may carry SQL, URLs, cookies, form values or exception messages in their scopes.
internal sealed class OperationalLogs(Logger destination) : ILogEventSink, IDisposable
{
    private static readonly HashSet<string> Fields =
    [
        "TraceId", "Action", "Method", "Route", "StatusCode", "ElapsedMs",
        "NoticeId", "Attempt", "DeliveryStatus", "ErrorType"
    ];
    private static readonly MessageTemplate FrameworkEvent = new MessageTemplateParser()
        .Parse("Diagnostic event from {SourceContext}");

    public static void Configure(WebApplicationBuilder builder)
    {
        var loki = builder.Configuration["Logging:LokiUrl"];
        builder.Services.AddSerilog((_, config) =>
        {
            var formatter = new RenderedCompactJsonFormatter();
            var output = new LoggerConfiguration().WriteTo.Console(formatter);
            if (!string.IsNullOrWhiteSpace(loki))
                output.WriteTo.GrafanaLoki(loki, [new LokiLabel { Key = "app", Value = "hiretrack" }],
                    textFormatter: formatter);
            config.MinimumLevel.Warning().MinimumLevel.Override("HireTrack", LogEventLevel.Information)
                .Enrich.FromLogContext().WriteTo.Sink(new OperationalLogs(output.CreateLogger()));
        });
    }

    public void Emit(LogEvent input)
    {
        var source = (input.Properties.GetValueOrDefault("SourceContext") as ScalarValue)?.Value as string ?? "Host";
        var app = source.StartsWith("HireTrack.", StringComparison.Ordinal);
        var data = new List<LogEventProperty> { new("SourceContext", new ScalarValue(source)) };
        foreach (var (key, value) in input.Properties)
        {
            if ((app && Fields.Contains(key) || key == "TraceId") && value is ScalarValue)
                data.Add(new(key, value));
        }
        if (input.Exception != null && !input.Properties.ContainsKey("ErrorType"))
            data.Add(new("ErrorType", new ScalarValue(input.Exception.GetType().Name)));
        destination.Write(new LogEvent(input.Timestamp, input.Level, null,
            app ? input.MessageTemplate : FrameworkEvent, data));
    }

    public void Dispose() => destination.Dispose();
}

public sealed class RequestLog(RequestDelegate next, ILogger<RequestLog> logger)
{
    public async Task InvokeAsync(HttpContext http)
    {
        // Always generate the ID here. No caller-provided header becomes a log field.
        var traceId = http.TraceIdentifier = Guid.NewGuid().ToString("N");
        http.Response.OnStarting(() =>
        {
            var headers = http.Response.Headers;
            headers["X-Trace-Id"] = traceId;
            headers.ContentSecurityPolicy =
                "default-src 'self'; img-src 'self' blob:; object-src 'none'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            headers.XContentTypeOptions = "nosniff";
            if (http.Request.Path.StartsWithSegments("/api")) headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["TraceId"] = traceId });
        var started = Stopwatch.GetTimestamp();
        var template = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
        AuditTrail.Begin(http);
        try { await next(http); }
        finally
        {
            var status = http.RequestAborted.IsCancellationRequested ? 499 : http.Response.StatusCode;
            var error = http.Features.Get<ApiExceptionHandler.FailureKind>()?.Name;
            var method = http.Request.Method is "GET" or "POST" or "PUT" or "DELETE" or "HEAD"
                ? http.Request.Method : "OTHER";
            var level = status >= 500 ? LogLevel.Error : status >= 400 ? LogLevel.Warning : LogLevel.Information;
            if (http.Request.Path.StartsWithSegments("/api") || status >= 400)
                logger.Log(level, "HTTP {Method} {Route} {Action} returned {StatusCode} in {ElapsedMs} ms ({ErrorType})",
                    method, template, http.Features.Get<AuditContext>()?.Action ?? "http.request", status,
                    Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2), error);
        }
    }
}
