using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CSweet.Contracts.BusinessAffairs;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed partial class AffairsService
{
    public async Task<NoticeProposal> ReviewOriginalAsync(Guid org, Guid user, Guid id, IntakeRequest request, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        var (row, data) = await Load(org, ct);
        CheckRevision(row, request.Revision);
        if (request.Excerpt?.Length > 4000) throw new ArgumentException("Use an excerpt of up to 4,000 characters.");
        var file = await ReadOriginal(org, data, id, ct);
        try
        {
            var text = request.Excerpt;
            var method = "Owner excerpt";
            if (string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    if (file.ContentType == "application/pdf")
                    {
                        method = "First five PDF pages";
                        using var pdf = PdfDocument.Open(file.Content);
                        var pages = new StringBuilder();
                        for (int i = 1; i <= Math.Min(5, pdf.NumberOfPages) && pages.Length < 32000; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            pages.AppendLine(ContentOrderTextExtractor.GetText(pdf.GetPage(i)));
                        }
                        text = pages.ToString();
                    }
                    else if (storage.ImageReader != null)
                    {
                        method = "Local image recognition";
                        text = await Recognize(storage.ImageReader, file.Content, ct);
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested)
                {
                    // Malformed, scanned or encrypted documents can still use owner-supplied lines.
                    text = null;
                }
            }
            ct.ThrowIfCancellationRequested();
            var proposal = Interpret(id, text ?? "", method);
            Log(org, actor, "Original reviewed for suggestions", id);
            await db.SaveChangesAsync(ct);
            return proposal;
        }
        finally { CryptographicOperations.ZeroMemory(file.Content); }
    }

    private static async Task<string> Recognize(string path, byte[] content, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var process = new Process
        {
            StartInfo = new(path, "stdin stdout -l eng")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            }
        };
        process.Start();
        try
        {
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await process.StandardInput.BaseStream.WriteAsync(content, token);
            process.StandardInput.Close();
            var buffer = new char[32000];
            var length = await process.StandardOutput.ReadBlockAsync(buffer.AsMemory(), token);
            if (length == buffer.Length) return "";
            await process.WaitForExitAsync(token);
            await drain;
            return process.ExitCode == 0 ? new string(buffer, 0, length) : "";
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    // The text is untrusted. Return only closed choices and one unambiguous, labeled date.
    // Never copy a raw excerpt, identifier, document instruction or inferred owner into chat.
    internal static NoticeProposal Interpret(Guid id, string text, string method)
    {
        text = text[..Math.Min(text.Length, 32000)].ToLowerInvariant();
        var matches = Regex.Matches(text, @"\b(?:due(?: date)?|renew(?:al)?(?: by| date)?|expires?|expiration date|respond by|response deadline|deadline)\s*(?:on|is|by)?\s*[:\-]?\s*(\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{4}|[a-z]{3,9}\s+\d{1,2},?\s+\d{4})\b",
            RegexOptions.NonBacktracking);
        HashSet<DateOnly> dates = [];
        foreach (Match m in matches)
            if (DateOnly.TryParseExact(m.Groups[1].Value.Replace(",", ""), ["yyyy-MM-dd", "M/d/yyyy", "MMM d yyyy", "MMMM d yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date) && date.Year is >= 1900 and <= 2200)
                dates.Add(date);
        var ein = text.Contains("cp 575") || text.Contains("cp575") || text.Contains("147c") ||
            text.Contains("we assigned you an employer identification number");
        string? topic = text.Contains("trademark") ? "trademark" : text.Contains("patent") ? "patent" :
            text.Contains("copyright") ? "copyright" : text.Contains("annual report") ? "annual-report" :
            text.Contains("permit") ? "permit" : text.Contains("articles of") || text.Contains("certificate of formation") ? "formation" : null;
        string? stage = text.Contains("returned for correction") || text.Contains("filing rejected") ? "Returned" :
            text.Contains("filing accepted") || text.Contains("application approved") ? "Accepted" :
            text.Contains("submission received") ? "Submitted" : null;
        return new(id, ein ? null : topic, ein ? null : stage, dates.Count == 1 ? dates.Single() : null,
            ein, !string.IsNullOrWhiteSpace(text), dates.Count > 1, method);
    }
}
