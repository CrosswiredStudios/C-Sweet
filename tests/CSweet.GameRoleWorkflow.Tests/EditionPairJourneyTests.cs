using System.Text.Json;
using CSweet.WorkManagement.Contracts;

namespace CSweet.GameRoleWorkflow.Tests;

public sealed partial class FreshTeamSprintJourneyTests
{
    [Theory,Trait("Category","AgentHarness")]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public Task C2_only_current_audio_can_complete_the_approved_text(bool superseded,bool alternate) =>
        RunRevisionJourneyAsync(false,alternate,variant:"c2-cues",challenge:superseded);

    [SavedReviewFact,Trait("Category","AgentHarness"),Trait("Category","LiveModel")]
    public Task Live_C2_reject_audio_from_an_earlier_edition() =>
        RunRevisionJourneyAsync(true,variant:"c2-cues",challenge:true);

    // A lossless pulse track for a synthetic notification card. Decode the
    // PCM, then measure pulses independently of the author's edition claim.
    private static WorkExecutionEvidence MeasureTrack(WorkArtifactDelivery delivery,string body,string approvedText)
    {
        Assert.Equal(delivery.Sha256,FreshTeamSprintPlatform.Digest(body));
        var track=JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal(2,track.EnumerateObject().Count());
        var edition=track.GetProperty("edition").GetInt32();
        var runs=track.GetProperty("runs").EnumerateArray().ToArray();
        Assert.InRange(runs.Length,1,20);
        var samples=new List<byte>();
        foreach (var run in runs)
        {
            Assert.Equal(2,run.GetArrayLength());
            var length=run[1].GetInt32();
            Assert.InRange(length,1,8000);
            samples.AddRange(Enumerable.Repeat(run[0].GetByte(),length));
        }
        var onsets=Enumerable.Range(0,samples.Count).Where(i=>samples[i]!=128 && (i==0 || samples[i-1]==128)).ToArray();
        var expected=new byte[8000];
        Array.Fill(expected,(byte)128);
        expected[0]=expected[4000]=200;
        var correct=edition==2 && approvedText==CurrentCard && samples.SequenceEqual(expected);
        return new("audio-measurement","Independent mono PCM decode",JsonSerializer.Serialize(new {
            delivery.RevisionId,delivery.Sha256,approvedText,edition,samples=samples.Count,onsets,
            pcmDigest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(samples.ToArray())),
            correct
        }),"application/json");
    }

    internal const string CurrentCard = "Edition 2. Listen for two clicks.";
    internal const string CardCriterion = "The approved Edition 2 card reads: Listen for two clicks.";
    private const string OldTrack = """{"edition":1,"runs":[[200,1],[128,7999]]}""";
    private const string NewTrack = """{"edition":2,"runs":[[200,1],[128,3999],[200,1],[128,3999]]}""";
}
