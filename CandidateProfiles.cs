using System.Text;
using Microsoft.EntityFrameworkCore;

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
        editors.MapDelete(FileRoute, Remove).Track("candidate.remove");
        editors.MapPut("/candidates/{candidateId:int}/skills", SetSkills).Track("candidate.skills");
        uploads.MapPut("/{candidateId:int}/resume", Store).Track("candidate.upload")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(RequestLimit));
    }

    private static async Task<IResult> SetSkills(int candidateId, TagUpdate input, HireDb db, CancellationToken ct)
    {
        if (input.Skills == null || input.Skills.Length > 20)
            throw new ApiError(400, "En fazla 20 yetenek ekleyin.");
        var tags = new List<string>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in input.Skills)
        {
            var tag = string.Join(' ', (value ?? "").Normalize(NormalizationForm.FormC)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (tag.Length is < 1 or > 40 || tag.Any(char.IsControl))
                throw new ApiError(400, "Yetenekler 1–40 karakter olmalı.");
            if (keys.Add(tag.Replace('İ', 'I').Replace('ı', 'I'))) tags.Add(tag);
        }
        var person = await db.Candidates.FindAsync([candidateId], ct) ?? throw MissingPerson();
        var previousCount = person.Skills.Length;
        person.Skills = tags.ToArray();
        await db.SaveChangesAsync(ct);
        db.Audit.Target(candidateId, $"Yetenek sayısı · {previousCount} → {person.Skills.Length}");
        return Results.Ok(new { person.Skills });
    }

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
        catch (InvalidDataException) { throw new ApiError(400, "Dosya okunamadı."); }
        if (form.Files.Count != 1 || form.Files[0].Name != "file" || form.Count != 0)
            throw new ApiError(400, "Tek bir CV dosyası seçin.");
        var file = form.Files[0];
        if (file.Length > FileLimit) throw TooLarge();
        if (file.Length == 0) throw new ApiError(400, "Boş dosya yüklenemez.");
        var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
        if (name.Length is < 5 or > 160 || name.Any(char.IsControl) ||
            !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)) throw WrongType();

        var db = http.RequestServices.GetRequiredService<HireDb>();
        var candidateId = context.GetArgument<int>(0);
        if (!await db.Candidates.AnyAsync(c => c.Id == candidateId, ct)) throw MissingPerson();
        var bytes = new byte[file.Length];
        await using (var source = file.OpenReadStream()) await source.ReadExactlyAsync(bytes, ct);
        if (!bytes.AsSpan().StartsWith("%PDF-"u8)) throw WrongType();
        var images = await PdfPreview.Render(bytes, ct);
        http.Items[typeof(PreparedResume)] = new PreparedResume(name, bytes, images);
        return await next(context);
    }

    private static async Task<IResult> Store(int candidateId, HttpContext http, HireDb db, CancellationToken ct)
    {
        var file = (PreparedResume)http.Items[typeof(PreparedResume)]!;
        var resume = new Resume
        {
            CandidateId = candidateId, FileName = file.Name, Content = file.Pdf, Size = file.Pdf.Length,
            Pages = file.Images.Length, UploadedAt = DateTimeOffset.UtcNow
        };
        var replaced = await db.Resumes.Where(r => r.CandidateId == candidateId).ExecuteDeleteAsync(ct);
        db.Resumes.Add(resume);
        db.ResumePages.AddRange(file.Images.Select((image, i) => new ResumePage
            { ResumeId = resume.Id, Number = i + 1, Image = image }));
        await db.SaveChangesAsync(ct);
        db.Audit.Target(candidateId, replaced > 0 ? "Mevcut CV değiştirildi" : "Yeni CV yüklendi");
        return Results.Ok(new { resume.Id, resume.FileName, resume.Size, resume.Pages, resume.UploadedAt });
    }

    private static async Task<IResult> Download(int candidateId, Guid resumeId, HireDb db, CancellationToken ct)
    {
        var file = await db.Resumes.Where(r => r.CandidateId == candidateId && r.Id == resumeId)
            .Select(r => new { r.Content, r.FileName }).SingleOrDefaultAsync(ct) ?? throw MissingFile();
        db.Audit.Target(candidateId);
        return Results.File(file.Content, "application/pdf", file.FileName);
    }

    private static async Task<IResult> Preview(int candidateId, Guid resumeId, int page, HireDb db, CancellationToken ct)
    {
        var image = await (from p in db.ResumePages
                           join r in db.Resumes on p.ResumeId equals r.Id
                           where r.CandidateId == candidateId && r.Id == resumeId && p.Number == page
                           select p.Image).SingleOrDefaultAsync(ct) ?? throw MissingFile();
        db.Audit.Target(candidateId, $"Sayfa {page}");
        return Results.File(image, "image/jpeg");
    }

    private static async Task<IResult> Remove(int candidateId, Guid resumeId, HireDb db, CancellationToken ct)
    {
        var removed = await db.Resumes.Where(r => r.CandidateId == candidateId && r.Id == resumeId).ExecuteDeleteAsync(ct);
        if (removed == 0) throw MissingFile();
        db.Audit.Target(candidateId);
        return Results.NoContent();
    }

    private static ApiError TooLarge() => new(413, "CV en fazla 5 MB olabilir.");
    private static ApiError WrongType() => new(415, "PDF formatında bir CV seçin.");
    private static ApiError MissingFile() => new(404, "CV bulunamadı. Aday bilgilerini yenileyin.");
    private static ApiError MissingPerson() => new(404, "Aday bulunamadı.");
}
