using System.Text;
using System.Text.Json;
using static System.Net.HttpStatusCode;
using static System.Net.Http.HttpMethod;
using static Assertions;

internal static class ProfileChecks
{
    public static async Task Run(TestSession hr, TestSession interviewer, int id, int otherApplication)
    {
        var tags = $"candidates/{id}/skills";
        var upload = $"candidates/{id}/resume";
        var input = new { skills = new[] { "C#", "c#", " ASP.NET   Core ", "İngilizce", "ingilizce" } };
        await interviewer.Send(Put, tags, input, Forbidden);
        var saved = await hr.Send(Put, tags, input, OK);
        Check(saved.GetProperty("skills").EnumerateArray().Select(s => s.GetString())
            .SequenceEqual(["C#", "ASP.NET Core", "İngilizce"]), "Skill normalization failed");
        foreach (var invalid in new[] { new[] { "  " }, new[] { new string('a', 41) },
            Enumerable.Range(1, 21).Select(i => $"skill-{i}").ToArray() })
            await hr.Send(Put, tags, new { skills = invalid }, BadRequest);

        var pdf = Document(2);
        await interviewer.Send(Put, upload, Form(pdf), Forbidden);
        await hr.Send(Put, upload, Form(pdf), Forbidden, includeHeader: false);
        var meta = await hr.Send(Put, upload, Form(pdf), OK);
        var version = Text(meta, "id");
        var file = $"{upload}/{version}";
        var page = $"{file}/pages/2";
        var snapshot = await hr.Send(Get, "workspace");
        var summary = Find(snapshot, "candidates", id).GetProperty("resume");
        Check(Text(summary, "id") == version && summary.GetProperty("pages").GetInt32() == 2 &&
            !summary.TryGetProperty("content", out _), "Expected document metadata only");
        var restricted = Find(await interviewer.Send(Get, "workspace"), "candidates", id);
        Check(restricted.GetProperty("resume").ValueKind == JsonValueKind.Null &&
            restricted.GetProperty("skills").GetArrayLength() == 3, "Interviewer profile scope");
        await interviewer.Send(Get, file, null, Forbidden);
        await interviewer.Send(Get, page, null, Forbidden);
        await interviewer.Send(Delete, file, null, Forbidden);
        var other = Find(snapshot, "applications", otherApplication).GetProperty("candidateId").GetInt32();
        var wrong = $"candidates/{other}/resume/{version}";
        await hr.Send(Get, wrong, null, NotFound);
        await hr.Send(Get, wrong + "/pages/1", null, NotFound);
        await hr.Send(Delete, wrong, null, NotFound);
        await hr.Send(Get, file + "/pages/3", null, NotFound);
        Console.WriteLine("PASS normalized skills, document permissions and candidate scope");

        await hr.Send(Put, upload, Form("not PDF"u8.ToArray()), UnsupportedMediaType);
        await hr.Send(Put, upload, Form(pdf, "cv.txt"), UnsupportedMediaType);
        await hr.Send(Put, upload, Form("%PDF-1.4\nbroken\n%%EOF"u8.ToArray()), BadRequest);
        await hr.Send(Put, upload, Form(Document(11)), BadRequest);
        await hr.Send(Put, upload, Form(new byte[5 * 1024 * 1024 + 1]), RequestEntityTooLarge);
        using var original = await hr.Request(Get, file, null);
        Check(original.StatusCode == OK && original.Content.Headers.ContentType?.MediaType == "application/pdf" &&
            original.Content.Headers.ContentDisposition?.DispositionType == "attachment" &&
            original.Headers.CacheControl?.NoStore == true &&
            (await original.Content.ReadAsByteArrayAsync()).SequenceEqual(pdf), "Previous CV not preserved");
        using var preview = await hr.Request(Get, page, null);
        Check(preview.StatusCode == OK && preview.Content.Headers.ContentType?.MediaType == "image/jpeg" &&
            (await preview.Content.ReadAsByteArrayAsync()) is [0xff, 0xd8, .., 0xff, 0xd9], "Missing JPEG preview");

        var updated = await hr.Send(Put, upload, Form(Document(1)), OK);
        var replacement = upload + "/" + Text(updated, "id");
        await hr.Send(Get, file, null, NotFound);
        await hr.Send(Get, page, null, NotFound);
        await hr.Send(Delete, file, null, NotFound);
        await hr.Send(Delete, replacement, null, NoContent);
        await hr.Send(Get, replacement + "/pages/1", null, NotFound);
        await hr.Send(Put, tags, new { skills = Array.Empty<string>() }, OK);
        var cleared = Find(await hr.Send(Get, "workspace"), "candidates", id);
        Check(cleared.GetProperty("resume").ValueKind == JsonValueKind.Null &&
            cleared.GetProperty("skills").GetArrayLength() == 0, "Profile not cleared");
        Console.WriteLine("PASS PDF validation, intact download, page preview, replacement and removal");
    }

    private static MultipartFormDataContent Form(byte[] bytes, string name = "cv.pdf")
    {
        var multipart = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new("application/pdf");
        multipart.Add(file, "file", name);
        return multipart;
    }

    // Produce blank pages with a valid cross-reference table. Comments exercise the
    // larger multipart request allowance without adding a binary fixture to Git.
    private static byte[] Document(int count)
    {
        var text = new StringBuilder("%PDF-1.4\n");
        for (int i = 0; i < 100; i++) text.Append('%').Append('a', 700).Append('\n');
        var offsets = new List<int>();
        void Add(string value)
        {
            offsets.Add(text.Length);
            text.Append($"{offsets.Count} 0 obj\n<< {value} >>\nendobj\n");
        }
        Add("/Type /Catalog /Pages 2 0 R");
        var refs = Enumerable.Range(3, count).Select(n => $"{n} 0 R");
        Add($"/Type /Pages /Count {count} /Kids [{string.Join(' ', refs)}]");
        for (int i = 0; i < count; i++)
            Add("/Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources <<>>");
        var start = text.Length;
        text.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}
