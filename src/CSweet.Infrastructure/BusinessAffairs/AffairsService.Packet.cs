using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CSweet.Contracts.BusinessAffairs;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace CSweet.Infrastructure.BusinessAffairs;

public sealed partial class AffairsService
{
    public async Task<AffairsDownload> PacketAsync(Guid org, Guid user, PacketRequest request, CancellationToken ct)
    {
        var actor = await Authorize(org, user, ct);
        var (row, data) = await Load(org, ct);
        CheckRevision(row, request.Revision);
        var company = data.Company;
        var record = request.RecordId is { } id ? data.Records.SingleOrDefault(r => r.Id == id)
            ?? throw new KeyNotFoundException() : null;
        var originals = request.Originals ?? [];
        if (request.Kind is not ("ss4" or "worksheet" or "accountant" or "attorney" or "patent") ||
            request.Kind == "worksheet" && record == null || originals.Length > 4 || originals.Distinct().Count() != originals.Length ||
            !Text(request.Questions, null) || !Text(request.MailingStreet, 48) || !Text(request.MailingCityStateZip, 48))
            throw new ArgumentException("Choose a packet type and up to four originals.");
        if (request.Kind == "ss4")
        {
            if (record != null || originals.Length != 0 || data.EinStage is "Issued" or "Submitted" or "Checking existing EIN" || data.Number != null)
                throw new ArgumentException("Check the existing EIN record first.");
            var bytes = Prefill(sources?.Form() ?? throw new AffairsStorageUnavailableException("Template unavailable."), company, request);
            Log(org, actor, "SS-4 draft downloaded");
            await db.SaveChangesAsync(ct);
            return new("SS-4-incomplete-draft.pdf", "application/pdf", bytes);
        }
        var documents = originals.Select(key => data.Documents.SingleOrDefault(d => d.Id == key &&
            (d.RecordId == null || d.RecordId == record?.Id)) ?? throw new KeyNotFoundException()).ToArray();
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var html = new StringBuilder("""
                <!doctype html><html lang=en><meta charset=utf-8>
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
                <title>Business Affairs review</title><style>
                body{font:16px/1.5 system-ui;margin:3em auto;max-width:48em;padding:0 2em;color:#30263f}
                h1,h2{color:#674783}dt{font-weight:bold}dd{margin:0 0 12px;white-space:pre-wrap;overflow-wrap:anywhere}
                </style><h1>Business Affairs review</h1><p>Private draft. Owner-reported information. No filing or verification has taken place through this download.</p><dl>
                """);
            void Field(string label, string? value) => html.Append("<dt>").Append(label).Append("</dt><dd>")
                .Append(WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(value) ? "Not provided" : value)).Append("</dd>");
            Field("Prepared for", request.Kind switch { "attorney" => "Attorney", "patent" => "Patent professional",
                "accountant" => "Accountant", _ => "Owner filing worksheet" });
            Field("Prepared on (UTC)", Now.ToString("yyyy-MM-dd"));
            Field("Registered name", company.Name);
            Field("Trade name", company.TradeName);
            Field("Structure", AffairsOptions.Label(company.Structure));
            Field("State", company.State);
            Field("Formation date", company.Formed?.ToString("yyyy-MM-dd"));
            Field("Business address", company.Address);
            Field("Registered agent", company.RegisteredAgent);
            Field("Registration number", company.RegistryNumber);
            Field("EIN status", data.EinStage);
            if (request.IncludeNotes)
            {
                Field("Company notes", company.Officers);
                if (data.Plan is { Applied: true, Activity.Length: > 0 } plan) Field("Business activity", plan.Activity);
            }
            if (record != null)
            {
                Field("Selected matter", record.Title);
                Field("Category", AffairsOptions.Label(record.Topic));
                Field("Reported status", record.Stage);
                Field("Agency reference", record.Reference);
                Field("Next date", record.Due == null ? null : $"{record.Due:yyyy-MM-dd} ({record.Source})");
                if (record.Topic == "patent")
                {
                    Field("Applicant", record.Applicant);
                    Field("Disclosed", record.Disclosed);
                }
                if (record.Portfolio is { } ip)
                {
                    Field("Rights owner", ip.Owner);
                    Field("Contributors", ip.Contributors);
                    Field("Territory", ip.Territory);
                    Field("Filing date", ip.FiledOn?.ToString("yyyy-MM-dd"));
                    Field("Disclosure date", ip.DisclosureDate?.ToString("yyyy-MM-dd"));
                    if (request.IncludeNotes) Field("Ownership notes", ip.RightsBasis);
                }
                if (request.IncludeNotes) Field("Private notes", record.Notes);
            }
            Field("Items to check", string.Join(Environment.NewLine, AffairsChecklist.Missing(company, record).Append("Confirm current agency instructions, supporting documents, deadlines and fees.")));
            Field("Questions for review", request.Questions);
            if (request.Kind == "worksheet" && record != null)
            {
                html.Append("</dl><h2>Owner worksheet</h2><p>Complete privately after checking the current instructions. Keep tax IDs and passwords off this sheet.</p><dl>");
                string[] prompts = record.Topic switch
                {
                    "formation" => ["Proposed effective date", "Organizer and authorized signer", "Registered agent confirmation", "Management arrangements"],
                    "permit" => ["Activity and location covered", "Issuing authority", "Inspection or renewal details"],
                    "annual-report" => ["Reporting period", "Changes to company details", "Authorized submitter"],
                    "patent" => ["Inventor records checked", "Ownership evidence", "Disclosure timeline reviewed with a patent professional"],
                    "trademark" => ["Mark and goods or services", "Use history and evidence", "Territories to review"],
                    "copyright" => ["Work title and version", "Creation and publication history", "Authorship and ownership records"],
                    "license" or "agreement" => ["Parties and scope", "Key dates and renewal terms", "Signed copy location"],
                    "privacy" => ["Data and purpose", "People responsible", "Review and retention dates"],
                    "governance" => ["Decision to record", "Approvals and date", "Minutes or supporting resolution"],
                    _ => ["Notice or correspondence", "Response needed", "Person responsible"]
                };
                foreach (var prompt in prompts.Append("Official instructions and date checked").Append("Next step and owner")
                    .Append("Fee, if applicable").Append("Receipt reference and follow-up date"))
                    Field(prompt, "________________________________________________");
            }
            for (var i = 0; i < documents.Length; i++)
            {
                var file = await ReadOriginal(org, data, documents[i].Id, ct);
                try
                {
                    var name = $"originals/{i + 1}{Path.GetExtension(file.Name).ToLowerInvariant()}";
                    Field($"Attachment {i + 1}", file.Name);
                    using var part = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    part.Write(file.Content);
                }
                finally { CryptographicOperations.ZeroMemory(file.Content); }
            }
            using var writer = new StreamWriter(archive.CreateEntry("Review.html").Open(), Encoding.UTF8);
            writer.Write(html.Append("</dl></html>").ToString());
        }
        Log(org, actor, request.Kind == "worksheet" ? "Filing worksheet downloaded" : "Professional review packet downloaded", request.RecordId);
        foreach (var doc in documents) Log(org, actor, "Original exported in packet", doc.Id);
        await db.SaveChangesAsync(ct);
        return new("Business-Affairs-review.zip", "application/zip", output.ToArray());
    }

    internal static byte[] Prefill(byte[] template, AffairsCompany company, PacketRequest request)
    {
        if (!Convert.ToHexString(SHA256.HashData(template)).Equals(AffairsSources.FormHash, StringComparison.Ordinal))
            throw new AffairsStorageUnavailableException("Review the changed SS-4 before prefilling it.");
        if (!Text(company.Name, 95, true) || !Text(company.TradeName, 48))
            throw new ArgumentException("Use the IRS form directly for long names. No values were truncated.");
        using var input = new MemoryStream(template, writable: false);
        using var pdf = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var form = pdf.AcroForm ?? throw new InvalidOperationException("The reviewed template has no form.");
        // The reviewed template contains an XFA mirror. Preserve the interactive AcroForm.
        form.Elements.Remove("/XFA");
        form.Elements.SetBoolean("/NeedAppearances", true);
        var values = new Dictionary<string, string>
        {
            ["f1_2[0]"] = company.Name, ["f1_3[0]"] = company.TradeName,
            ["f1_5[0]"] = request.MailingStreet, ["f1_6[0]"] = request.MailingCityStateZip
        };
        var annotations = pdf.Pages[0].Annotations;
        for (var i = 0; i < annotations.Count; i++)
        {
            var annotation = annotations[i];
            var name = annotation.Elements.GetString("/T");
            if (!values.Remove(name, out var value) || value.Length == 0) continue;
            annotation.Elements.SetString("/V", value);
            annotation.Elements.Remove("/AP");
        }
        if (values.Count > 0) throw new AffairsStorageUnavailableException("The reviewed SS-4 fields are unavailable.");
        using var result = new MemoryStream();
        pdf.Save(result, false);
        return result.ToArray();
    }
}
