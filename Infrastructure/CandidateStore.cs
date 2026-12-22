using Microsoft.EntityFrameworkCore;

namespace HireTrack;

public sealed class CandidateStore(HireDb db) : ICandidateStore
{
    public Task<Candidate?> Find(int candidateId, CancellationToken ct) =>
        db.Candidates.FindAsync([candidateId], ct).AsTask();

    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task<bool> Replace(Resume resume, byte[][] pages, CancellationToken ct)
    {
        var count = await db.Resumes.Where(r => r.CandidateId == resume.CandidateId).ExecuteDeleteAsync(ct);
        db.Resumes.Add(resume);
        db.ResumePages.AddRange(pages.Select((image, i) => new ResumePage
            { ResumeId = resume.Id, Number = i + 1, Image = image }));
        await db.SaveChangesAsync(ct);
        return count > 0;
    }

    public async Task<bool> Delete(int candidateId, Guid resumeId, CancellationToken ct) =>
        await db.Resumes.Where(r => r.CandidateId == candidateId && r.Id == resumeId).ExecuteDeleteAsync(ct) > 0;

    public Task<ResumeFile?> Download(int candidateId, Guid resumeId, CancellationToken ct) =>
        db.Resumes.Where(r => r.CandidateId == candidateId && r.Id == resumeId)
            .Select(r => new ResumeFile(r.Content, r.FileName)).SingleOrDefaultAsync(ct);

    public Task<byte[]?> Preview(int candidateId, Guid resumeId, int page, CancellationToken ct) =>
        (from p in db.ResumePages
         join r in db.Resumes on p.ResumeId equals r.Id
         where r.CandidateId == candidateId && r.Id == resumeId && p.Number == page
         select p.Image).SingleOrDefaultAsync(ct);
}
