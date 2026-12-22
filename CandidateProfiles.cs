using MediatR;

namespace HireTrack;

public static class CandidateProfiles
{
    private const int FileLimit = 5 * 1024 * 1024;
    private const int RequestLimit = FileLimit + 64 * 1024;
    private const string FileRoute = "/candidates/{candidateId:int}/resume/{resumeId:guid}";
    private sealed record PreparedResume(string Name, byte[] Pdf, byte[][] Images);
    public sealed record TagUpdate(string?[]? Skills);

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder commands, RouteGroupBuilder uploads)
    {
        var readers = api.MapGroup("").RequireAuthorization(Roles.Recruiting);
        var editors = commands.MapGroup("").RequireAuthorization(Roles.Recruiting);
        readers.MapGet(FileRoute, Download).Track("candidate.download");
        readers.MapGet(FileRoute + "/pages/{page:int}", Preview).Track("candidate.preview");
        editors.MapDelete(FileRoute, Remove).WithMetadata(new SuccessStatus(204)).Track("candidate.remove");
        editors.MapPut("/candidates/{candidateId:int}/skills", SetSkills).Track("candidate.skills");
        uploads.MapPut("/{candidateId:int}/resume", Store).Track("candidate.upload")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(RequestLimit));
    }

    private static Task<SkillList> SetSkills(int candidateId, TagUpdate input, ISender sender, CancellationToken ct) =>
        sender.Send(new UpdateSkills(candidateId, input.Skills), ct);

    // Read and render before acquiring the write lock. A failed upload never displaces the old CV.
    public static async ValueTask<object?> PrepareUpload(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var request = http.Request;
        var ct = http.RequestAborted;
        if (request.ContentLength > RequestLimit) throw TooLarge();
        if (!request.HasFormContentType || request.ContentType?.StartsWith("multipart/form-data",
                StringComparison.OrdinalIgnoreCase) != true) throw WrongType();
        IFormCollection form;
        try { form = await request.ReadFormAsync(ct); }
        catch (BadHttpRequestException e) when (e.StatusCode == 413) { throw TooLarge(); }
        catch (InvalidDataException) { throw new UseCaseException(400, "Dosya okunamadı."); }
        if (form.Files.Count != 1 || form.Files[0].Name != "file" || form.Count != 0)
            throw new UseCaseException(400, "Tek bir CV dosyası seçin.");
        var file = form.Files[0];
        if (file.Length > FileLimit) throw TooLarge();
        if (file.Length == 0) throw new UseCaseException(400, "Boş dosya yüklenemez.");
        var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
        if (name.Length is < 5 or > 160 || name.Any(char.IsControl) ||
            !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)) throw WrongType();

        var store = http.RequestServices.GetRequiredService<IApplicationStore>();
        var candidateId = context.GetArgument<int>(0);
        if (!await store.CandidateExists(candidateId, ct)) throw MissingPerson();
        var bytes = new byte[file.Length];
        await using (var source = file.OpenReadStream()) await source.ReadExactlyAsync(bytes, ct);
        if (!bytes.AsSpan().StartsWith("%PDF-"u8)) throw WrongType();
        var images = await PdfPreview.Render(bytes, ct);
        http.Items[typeof(PreparedResume)] = new PreparedResume(name, bytes, images);
        return await next(context);
    }

    private static Task<ResumeInfo> Store(int candidateId, HttpContext http, ISender sender, CancellationToken ct)
    {
        var file = (PreparedResume)http.Items[typeof(PreparedResume)]!;
        return sender.Send(new UploadResume(candidateId, file.Name, file.Pdf, file.Images), ct);
    }

    private static async Task<IResult> Download(int candidateId, Guid resumeId, ISender sender, CancellationToken ct)
    {
        var file = await sender.Send(new DownloadResume(candidateId, resumeId), ct);
        return Results.File(file.Content, "application/pdf", file.FileName);
    }

    private static async Task<IResult> Preview(int candidateId, Guid resumeId, int page, ISender sender, CancellationToken ct)
    {
        var image = await sender.Send(new PreviewResume(candidateId, resumeId, page), ct);
        return Results.File(image, "image/jpeg");
    }

    private static async Task<IResult> Remove(int candidateId, Guid resumeId, ISender sender, CancellationToken ct)
    {
        await sender.Send(new DeleteResume(candidateId, resumeId), ct);
        return Results.NoContent();
    }

    private static UseCaseException TooLarge() => new(413, "CV en fazla 5 MB olabilir.");
    private static UseCaseException WrongType() => new(415, "PDF formatında bir CV seçin.");
    private static UseCaseException MissingPerson() => new(404, "Aday bulunamadı.");
}
