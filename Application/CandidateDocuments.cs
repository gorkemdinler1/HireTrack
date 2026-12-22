using System.Text;
using FluentValidation;
using MediatR;

namespace HireTrack;

public sealed record UpdateSkills(int CandidateId, string?[]? Skills) : ICommand<SkillList>;
public sealed record SkillList(string[] Skills);
public sealed record UploadResume(int CandidateId, string FileName, byte[] Content, byte[][] Images) : ICommand<ResumeInfo>;
public sealed record DeleteResume(int CandidateId, Guid ResumeId) : ICommand<Unit>;
public sealed record DownloadResume(int CandidateId, Guid ResumeId) : IQuery<ResumeFile>;
public sealed record PreviewResume(int CandidateId, Guid ResumeId, int Page) : IQuery<byte[]>;
public sealed record ResumeFile(byte[] Content, string FileName);

public interface ICandidateStore
{
    Task<Candidate?> Find(int candidateId, CancellationToken ct);
    Task<bool> Replace(Resume resume, byte[][] pages, CancellationToken ct);
    Task<bool> Delete(int candidateId, Guid resumeId, CancellationToken ct);
    Task<ResumeFile?> Download(int candidateId, Guid resumeId, CancellationToken ct);
    Task<byte[]?> Preview(int candidateId, Guid resumeId, int page, CancellationToken ct);
    Task Save(CancellationToken ct);
}

public sealed class UpdateSkillsValidator : AbstractValidator<UpdateSkills>
{
    public UpdateSkillsValidator()
    {
        RuleFor(x => x.Skills).Must(s => s is { Length: <= 20 }).WithMessage("En fazla 20 yetenek ekleyin.");
        RuleForEach(x => x.Skills).Must(value =>
        {
            var tag = Normalize(value);
            return tag.Length is >= 1 and <= 40 && !tag.Any(char.IsControl);
        }).When(x => x.Skills is { Length: <= 20 }).WithMessage("Yetenekler 1–40 karakter olmalı.");
    }

    internal static string Normalize(string? value) => string.Join(' ', (value ?? "").Normalize(NormalizationForm.FormC)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

public sealed class UpdateSkillsHandler(ICandidateStore store, IAuditTarget audit) : IRequestHandler<UpdateSkills, SkillList>
{
    public async Task<SkillList> Handle(UpdateSkills request, CancellationToken ct)
    {
        var person = await store.Find(request.CandidateId, ct) ?? throw new UseCaseException(404, "Aday bulunamadı.");
        var previousCount = person.Skills.Length;
        person.Skills = request.Skills!.Select(UpdateSkillsValidator.Normalize).DistinctBy(RecruitingRules.NameKey).ToArray();
        await store.Save(ct);
        audit.Target(person.Id, $"Yetenek sayısı · {previousCount} → {person.Skills.Length}");
        return new(person.Skills);
    }
}

public sealed class UploadResumeHandler(ICandidateStore store, IAuditTarget audit) : IRequestHandler<UploadResume, ResumeInfo>
{
    public async Task<ResumeInfo> Handle(UploadResume request, CancellationToken ct)
    {
        var resume = new Resume
        {
            CandidateId = request.CandidateId, FileName = request.FileName, Content = request.Content,
            Size = request.Content.Length, Pages = request.Images.Length, UploadedAt = DateTimeOffset.UtcNow
        };
        var replaced = await store.Replace(resume, request.Images, ct);
        audit.Target(resume.CandidateId, replaced ? "Mevcut CV değiştirildi" : "Yeni CV yüklendi");
        return new(resume.Id, resume.FileName, resume.Size, resume.Pages, resume.UploadedAt);
    }
}

public sealed class ResumeHandler(ICandidateStore store, IAuditTarget audit) :
    IRequestHandler<DownloadResume, ResumeFile>, IRequestHandler<PreviewResume, byte[]>, IRequestHandler<DeleteResume, Unit>
{
    public async Task<ResumeFile> Handle(DownloadResume query, CancellationToken ct)
    {
        var file = await store.Download(query.CandidateId, query.ResumeId, ct) ?? throw MissingFile();
        audit.Target(query.CandidateId);
        return file;
    }

    public async Task<byte[]> Handle(PreviewResume query, CancellationToken ct)
    {
        var image = await store.Preview(query.CandidateId, query.ResumeId, query.Page, ct) ?? throw MissingFile();
        audit.Target(query.CandidateId, $"Sayfa {query.Page}");
        return image;
    }

    public async Task<Unit> Handle(DeleteResume command, CancellationToken ct)
    {
        if (!await store.Delete(command.CandidateId, command.ResumeId, ct)) throw MissingFile();
        audit.Target(command.CandidateId);
        return Unit.Value;
    }

    private static UseCaseException MissingFile() => new(404, "CV bulunamadı. Aday bilgilerini yenileyin.");
}
