using System.Diagnostics;
using System.Globalization;

namespace HireTrack;

/// <summary>
/// The web viewer receives rendered pages, never active PDF content. Only an explicit
/// download returns the original document. Linux dependencies are installed in Dockerfile.
/// </summary>
internal static class PdfPreview
{
    private const int MaxPages = 10;
    private const int MaxImageBytes = 3 * 1024 * 1024;
    private static readonly SemaphoreSlim Workers = new(2);

    public static async Task<byte[][]> Render(byte[] pdf, CancellationToken ct)
    {
        if (pdf.AsSpan().LastIndexOf("%%EOF"u8) < Math.Max(0, pdf.Length - 1024)) throw Invalid();
        if (!await Workers.WaitAsync(TimeSpan.FromSeconds(2), ct))
            throw new UseCaseException(503, "Önizleme sırası dolu. Lütfen tekrar deneyin.");
        try
        {
            var folder = Directory.CreateTempSubdirectory("hiretrack-");
            try
            {
                await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "cv.pdf"), pdf, ct);
                var info = await Run(folder.FullName, ct, "/usr/bin/pdfinfo", "cv.pdf");
                if (Field(info, "Encrypted") != "no")
                    throw new UseCaseException(400, "Şifreli PDF kabul edilmiyor.");
                if (Field(info, "JavaScript") == "yes")
                    throw new UseCaseException(400, "Betik içermeyen bir PDF seçin.");
                if (!int.TryParse(Field(info, "Pages"), CultureInfo.InvariantCulture, out var count)
                    || count is < 1 or > MaxPages)
                    throw new UseCaseException(400, "PDF 1–10 sayfa olmalı.");

                await Run(folder.FullName, ct, "/usr/bin/pdftoppm", "-scale-to", "1600", "-jpeg",
                    "-jpegopt", "quality=88", "-l", MaxPages.ToString(CultureInfo.InvariantCulture), "cv.pdf", "page");
                var files = folder.GetFiles("page-*.jpg").OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
                if (files.Length != count || files.Any(f => f.Length is < 4 or > MaxImageBytes)) throw Invalid();
                var images = new byte[count][];
                for (int i = 0; i < count; i++)
                {
                    var image = await File.ReadAllBytesAsync(files[i].FullName, ct);
                    if (image[0] != 0xff || image[1] != 0xd8 || image[^2] != 0xff || image[^1] != 0xd9)
                        throw Invalid();
                    images[i] = image;
                }
                return images;
            }
            finally { folder.Delete(recursive: true); }
        }
        finally { Workers.Release(); }
    }

    private static string Field(string output, string key)
    {
        var lines = output.Split('\n').Where(line => line.StartsWith(key + ":", StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1) throw Invalid();
        return lines[0][(key.Length + 1)..].Trim();
    }

    private static async Task<string> Run(string folder, CancellationToken ct, params string[] command)
    {
        // No shell, caller-controlled paths or inherited database/signing secrets.
        var start = new ProcessStartInfo("/usr/bin/prlimit")
        {
            WorkingDirectory = folder, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        start.Environment["HOME"] = folder;
        start.Environment["TMPDIR"] = folder;
        start.ArgumentList.Add("--as=536870912");
        start.ArgumentList.Add("--cpu=10");
        start.ArgumentList.Add($"--fsize={MaxImageBytes}");
        start.ArgumentList.Add("--");
        foreach (var argument in command) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw Invalid();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var buffer = new char[65536];
            var read = await process.StandardOutput.ReadBlockAsync(buffer.AsMemory(), timeout.Token);
            if (read == buffer.Length) throw Invalid();
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode != 0) throw Invalid();
            return new string(buffer, 0, read);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Invalid(); }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static UseCaseException Invalid() => new(400, "PDF okunamadı. Geçerli, şifresiz bir dosya seçin.");
}
