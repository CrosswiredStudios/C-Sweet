using CSweet.Agent.SDK;
using System.Text.Json;

// Compiled separately against each generation by Test-OrchestrationReaders.ps1.
var directory = args[1];
var json = JsonSerializerOptions.Web;
var finding = Guid.Parse("10000000-0000-0000-0000-000000000001");
var owner = Guid.Parse("10000000-0000-0000-0000-000000000002");
var request = new WorkRefinementRequest(Guid.NewGuid(), Guid.NewGuid(), "Update the records",
    new(Guid.NewGuid(), Guid.NewGuid(), "approved-source"), [new("Task","task",true,null)],
    [new("editor","Artifact","author")], []) { FindingIds=[finding], ReviewOwnerId=owner };

WorkRefinementDraft Create(FindingDisposition link, params string[] paths) =>
    new("Independently reviewed records", paths.Select(path =>
        new WorkRefinementItem("Task",path,"Revise the record",["Reviewed"],null,[],"editor")
            { PlannedEdits = [path] }).ToArray()) { Register = new([link],[],paths,[]) };
string PathOf(string id) => Path.Combine(directory,id+".json");
void Save(string id, WorkRefinementDraft draft)
{
    RefinementRecovery.Validate(request,draft);
    using var stream = File.Open(PathOf(id),FileMode.CreateNew);
    JsonSerializer.Serialize(stream,draft,json);
}
WorkRefinementDraft Read(string id) => JsonSerializer.Deserialize<WorkRefinementDraft>(File.ReadAllBytes(PathOf(id)),json)!;
Console.WriteLine($"{args[0]} with {typeof(RefinementRecovery).Assembly.FullName}");
#if CURRENT
var original = Read("original");
if (!original.Register.Findings.Single().Contributions().SequenceEqual([0]))
    throw new InvalidOperationException("Lost legacy destination.");
Save("compatible",original);
if (!File.ReadAllBytes(PathOf("original")).SequenceEqual(File.ReadAllBytes(PathOf("compatible"))))
    throw new InvalidOperationException("Round trip changed accepted bytes.");
Save("split",Create(new(finding,"contributions","Separate records",OwnerId:owner) { ProposedIndexes=[0,1] },"a.md","b.md"));
#else
if (args[0] == "seed")
    Save("original",Create(new(finding,"next","Update",0),"a.md"));
else
{
    RefinementRecovery.Validate(request,Read("compatible"));
    var split = Read("split");
#if SPLIT_READER
    if (!split.Register.Findings.Single().Contributions().SequenceEqual([0,1]))
        throw new InvalidOperationException("Rollback lost a contribution.");
    Save("rollback-split",split);
    if (!File.ReadAllBytes(PathOf("split")).SequenceEqual(File.ReadAllBytes(PathOf("rollback-split"))))
        throw new InvalidOperationException("Rollback changed the split register.");
    Console.WriteLine("Preserved both contributions and the split register bytes.");
#else
    try { RefinementRecovery.Validate(request,split); }
    catch (AgentModelJsonException ex)
    {
        Console.WriteLine($"Preserved the legacy register and refused the unsupported split. {ex.Message}");
        return;
    }
    throw new InvalidOperationException("The legacy validator accepted a partial representation.");
#endif
}
#endif
