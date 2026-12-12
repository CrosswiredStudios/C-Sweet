using CSweet.Agent.SDK;
using CSweet.FinanceSpecialists;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

var manifest = await AgentManifestLoader.LoadAsync(Path.Combine(AppContext.BaseDirectory, "csweet-plugin.json"), default);
var agent = new ReviewAgent(new(manifest.Id));
if (manifest.Version != agent.Version) throw new InvalidOperationException("Manifest version mismatch.");
if (args.Contains("--self-test")) return;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(new SpecialistIdentity(manifest.Id));
builder.AddCSweetAgent<ReviewAgent>();
await builder.Build().RunAsync();
