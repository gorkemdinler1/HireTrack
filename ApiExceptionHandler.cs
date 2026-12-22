using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HireTrack;

public sealed class ApiExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception error, CancellationToken ct)
    {
        var status = error switch
        {
            UseCaseException known => known.Status,
            ValidationException => 400,
            BadHttpRequestException invalid => invalid.StatusCode,
            DbUpdateConcurrencyException => 409,
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } } => 409,
            TimeoutException or NpgsqlException { IsTransient: true } => 503,
            _ => 500
        };
        // Never send an exception message from a framework, parser or provider to the client.
        var detail = error switch
        {
            UseCaseException known => known.Message,
            DbUpdateException when status == 409 => "Kayıt zaten mevcut veya başka bir kullanıcı tarafından değiştirildi.",
            _ => null
        };
        http.Features.Set(new FailureKind(error.GetType().Name));
        var fields = (error as ValidationException)?.Errors
            .GroupBy(f => f.PropertyName)
            .ToDictionary(group => group.Key, group => group.Select(f => f.ErrorMessage).Distinct().ToArray());
        await Respond(http, status, detail ?? fields?.Values.FirstOrDefault()?.FirstOrDefault(), fields);
        return true;
    }

    internal sealed record FailureKind(string Name);

    internal static async Task Respond(HttpContext http, int status, string? detail = null,
        Dictionary<string, string[]>? errors = null)
    {
        await AuditTrail.Failure(http, status);
        var (title, fallback) = status switch
        {
            400 => ("Geçersiz istek", "Gönderdiğiniz alanları ve veri biçimini kontrol edin."),
            401 => ("Oturum gerekli", "Devam etmek için tekrar giriş yapın."),
            403 => ("Erişim engellendi", "Bu işlem için yetkiniz yok."),
            404 => ("Bulunamadı", "İstenen kayıt veya adres bulunamadı."),
            405 => ("Geçersiz yöntem", "Bu adres istenen yöntemi desteklemiyor."),
            409 => ("Kayıt çakışması", "Verileri yenileyip tekrar deneyin."),
            413 => ("İstek çok büyük", "Gönderilen veri boyut sınırını aşıyor."),
            415 => ("Geçersiz içerik türü", "Gönderilen veri biçimi desteklenmiyor."),
            429 => ("Çok fazla istek", "Lütfen bir süre bekleyip tekrar deneyin."),
            503 => ("Hizmet geçici olarak kullanılamıyor", "Lütfen biraz sonra tekrar deneyin."),
            >= 500 => ("Sunucu hatası", "İşlem tamamlanamadı. Sorun devam ederse iz kimliğini yöneticiyle paylaşın."),
            _ => ("İstek tamamlanamadı", "İsteği kontrol edip tekrar deneyin.")
        };
        var extensions = new Dictionary<string, object?> { ["traceId"] = http.TraceIdentifier };
        if (errors != null) extensions["errors"] = errors;
        await Results.Problem(statusCode: status, title: title, detail: detail ?? fallback, extensions: extensions)
            .ExecuteAsync(http);
    }
}
