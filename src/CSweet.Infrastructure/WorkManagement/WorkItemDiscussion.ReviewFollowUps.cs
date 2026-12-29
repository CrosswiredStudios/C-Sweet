using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSweet.Domain.Security;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using W = CSweet.WorkManagement.Contracts;

namespace CSweet.Infrastructure.WorkManagement;

public static partial class WorkItemDiscussion
{
    // Each observation has its own discussion record, activity and notification.
    // Logging never grants execution, changes approved scope or adds a dependency.
    internal static async Task RecordSeparateFindingsAsync(CSweetDbContext db, WorkSprintExecution run, WorkStageExecution stage,
        WorkExecutionAttempt attempt, W.WorkExecutionOutcomeV1 result, DateTimeOffset now, CancellationToken ct)
    {
        if (stage.StageKey != "technical-review" || stage.OrganizationUserId is not Guid employee ||
            result.Output.ValueKind != JsonValueKind.Object ||
            !result.Output.TryGetProperty("sourceCommitSha", out var source) || source.ValueKind != JsonValueKind.String ||
            source.GetString() is not { Length: 40 or 64 } sha || !sha.All(Uri.IsHexDigit) ||
            result.Evidence?.Any(e => e.Kind == "commit" && e.Value == sha) != true) return;

        var notes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in new[] { "separateFindings", "ownerFindings" })
            if (result.Output.TryGetProperty(field, out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var value in list.EnumerateArray())
                    if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                        notes.Add(value.GetString()!.Trim());
        if (notes.Count == 0) return;

        var ticket = stage.ItemExecution!.WorkItemId;
        var name = await db.CoreOrganizationUsers.Where(u => u.OrganizationId == run.OrganizationId &&
            u.Id == employee).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "Reviewer";
        foreach (var note in notes)
        {
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(note)));
            var key = $"review-follow-up:{ticket:N}:{digest}";
            if (db.WorkItemComments.Local.Any(c => c.IdempotencyKey == key) ||
                await db.WorkItemComments.AnyAsync(c => c.WorkItemId == ticket && c.IdempotencyKey == key, ct)) continue;
            var detail = note.Length <= 7800 ? note : note[..(char.IsHighSurrogate(note[7799]) ? 7799 : 7800)] +
                "… Full observation retained with the review.";
            await PublishAsync(db, run, new WorkItemComment { Id = Guid.NewGuid(), OrganizationId = run.OrganizationId,
                WorkItemId = ticket, Kind = "review.follow-up", IdempotencyKey = key, CreatedAt = now,
                AuthorKind = stage.AgentInstallationId.HasValue ? GrantSubjectKind.AgentInstallation : GrantSubjectKind.OrganizationUser,
                AuthorSubjectId = stage.AgentInstallationId ?? employee, AuthorDisplayName = name,
                CausationId = attempt.Id.ToString("D"),
                Body = $"Separate review follow-up · {sha[..12]}\n\n{detail}" }, attempt.Id, ct);
        }
    }
}
