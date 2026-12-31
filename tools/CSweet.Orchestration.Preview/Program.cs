using System.Text.Json;
using CSweet.Infrastructure.Persistence;
using CSweet.Orchestration.Preview;
using Microsoft.EntityFrameworkCore;

if (args.Length is < 2 or > 3 || !Guid.TryParse(args[0], out var organization) || organization == Guid.Empty ||
    Environment.GetEnvironmentVariable("CSWEET_PREVIEW_DATABASE") is not { Length: > 0 } connection)
{
    Console.Error.WriteLine("Set CSWEET_PREVIEW_DATABASE for the read-only clone. Supply organization UUID, new report path and optional previous report.");
    return 2;
}

try
{
    var before = args.Length == 3
        ? JsonSerializer.Deserialize<AdoptionSnapshot>(await File.ReadAllBytesAsync(args[2]))
            ?? throw new InvalidDataException()
        : null;
    await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>().UseNpgsql(connection).Options);
    var snapshot = await AdoptionSnapshot.ReadAsync(db, organization, CancellationToken.None);
    var changes = before is null ? [] : before.Differences(snapshot);
    await using var stream = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.None);
    await JsonSerializer.SerializeAsync(stream, snapshot, new JsonSerializerOptions { WriteIndented = true });
    Console.WriteLine($"Captured {snapshot.Work.Length} tasks across {snapshot.Sections.Count} sections.");
    foreach (var group in snapshot.Work.GroupBy(t => new { t.BoardId, t.PolicyRevisionId, t.Stage, t.Package, t.Wait, t.Action }))
        Console.WriteLine(JsonSerializer.Serialize(new { group.Key, Count = group.Count() }));
    foreach (var change in changes) Console.WriteLine($"Review changes in {change}.");
    return changes.Length == 0 ? 0 : 1;
}
catch (Exception error)
{
    // Do not include SQL, connection details, record payloads or private evidence in console logs.
    Console.Error.WriteLine($"Preview unavailable ({error.GetType().Name}). Check access, schema and report paths.");
    return 2;
}
