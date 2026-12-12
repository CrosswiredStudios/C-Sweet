using System.Text.Json;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.Setup;

// The checkpoint lives in the existing protected work store, so it participates in
// the same erasure inventory, source lineage and lease transaction as other progress.
public sealed record ChatTextCheckpoint(Guid Id, long Sequence, int Attempt, string Reasoning, string Draft,
    string Output, string Sensitivity)
{
    public string[] PreviousDrafts { get; init; } = [];

    public static Guid Key(Guid attemptId) => CSweetDbContext.AuditSourceId($"chat-checkpoint:{attemptId:D}");

    public object Presentation() => new
    {
        reasoning = AuditPayloadSanitizer.RedactText(Reasoning),
        draft = AuditPayloadSanitizer.RedactText(Draft),
        previousDrafts = PreviousDrafts.Select(AuditPayloadSanitizer.RedactText).ToArray(),
        output = AuditPayloadSanitizer.RedactText(Output)
    };
}

public sealed partial class AgentWorkInbox
{
    private async Task<bool> CheckpointChatAsync(AgentWorkAttempt attempt, long sequence, JsonElement value, CancellationToken ct)
    {
        if (attempt.AgentWorkItem!.SourceType != "chat-turn" || value.ValueKind != JsonValueKind.Object) return false;
        // The SDK lease reporter serializes AgentTurnStreamEvent using CLR names.
        // Web clients use camel case. Never compact final commits or unrelated work telemetry.
        bool Field(string camel, string clr, out JsonElement result) =>
            value.TryGetProperty(camel, out result) || value.TryGetProperty(clr, out result);
        if (Field("isFinal", "IsFinal", out var final) && final.ValueKind == JsonValueKind.True ||
            Field("error", "Error", out var error) && error.ValueKind == JsonValueKind.String) return false;
        var kind = Field("kind", "Kind", out var k) ? k.GetString() : "output";
        if (kind != "draft.reset" && !Field("delta", "Delta", out _)) return false;
        if (kind is not ("reasoning.delta" or "draft.delta" or "output" or "output.delta" or "draft.reset")) return false;
        var id = ChatTextCheckpoint.Key(attempt.Id);
        var row = await db.AgentWorkProgress.FindAsync([id], ct);
        if (row == null && kind == "draft.reset") return false;
        var number = Field("attempt", "Attempt", out var n) && n.TryGetInt32(out var a) ? a : 0;
        var sensitivity = Field("sensitivity", "Sensitivity", out var s) ? s.GetString() ?? "Internal" : "Internal";
        var state = row == null ? new ChatTextCheckpoint(id, 0, number, "", "", "", sensitivity) :
            JsonSerializer.Deserialize<ChatTextCheckpoint>(_protector.Unprotect(row.ProtectedValue), JsonOptions)!;
        if (state.Attempt != number) return true; // Never merge a foreign turn attempt.
        var delta = Field("delta", "Delta", out var d) ? d.GetString() ?? "" : "";
        state = state with { Sequence = sequence };
        state = kind switch
        {
            "reasoning.delta" => state with { Reasoning = state.Reasoning + delta },
            "draft.delta" => state with { Draft = state.Draft + delta },
            "draft.reset" => state with
            {
                PreviousDrafts = state.Draft.Length == 0 ? state.PreviousDrafts : [..state.PreviousDrafts, state.Draft],
                Draft = ""
            },
            _ => state with { Output = state.Output + delta }
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
        if (row == null)
        {
            row = new() { Id = id, AgentWorkItemId = attempt.AgentWorkItemId, AgentWorkAttemptId = attempt.Id };
            db.AgentWorkProgress.Add(row);
        }
        // Resets remain distinct durable actions. They occupy their own sequence.
        if (kind != "draft.reset") row.Sequence = sequence;
        row.ProtectedValue = _protector.Protect(body);
        row.SizeBytes = body.Length;
        row.OccurredAt = timeProvider.GetUtcNow();
        return kind != "draft.reset";
    }
}
