using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace CSweet.GameRoleWorkflow.Tests;

// Opt-in for synthetic, isolated cases only. No headers, credentials or ambient application state.
internal sealed class RefinementInferenceCapture(string scenario, string? baseUrl = null, string? expectedModel = null)
{
    private readonly string? capture = Environment.GetEnvironmentVariable("CSWEET_PHASE1_CAPTURE");
    private readonly string? replay = Environment.GetEnvironmentVariable("CSWEET_PHASE1_REPLAY");
    private int calls;

    internal Task<JsonElement> SendAsync(HttpClient client, string actor, object body, CancellationToken ct) =>
        RecordAsync(actor, body, async (route, request) =>
        {
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json","utf-8");
            using var response = await client.PostAsync(route, content, ct);
            return (await response.Content.ReadAsByteArrayAsync(ct), response.StatusCode);
        }, ct);

    // Keep the full SDK payload, including its schema. The broker streams text and does
    // not expose provider usage, so this receipt records only the requested model and text.
    internal async Task<string> ThroughBrokerAsync(string actor, JsonElement payload,
        CheckpointModelEndpoint? endpoint, CancellationToken ct)
    {
        var reply = await RecordAsync(actor, payload, async (_, _) => {
            var text = await endpoint!.GenerateTextAsync(payload, ct);
            return (JsonSerializer.SerializeToUtf8Bytes(new { model = endpoint.Model, text }), System.Net.HttpStatusCode.OK);
        }, ct);
        return reply.GetProperty("text").GetString()!;
    }

    private async Task<JsonElement> RecordAsync(string actor, object body,
        Func<Uri, byte[], Task<(byte[] Bytes, System.Net.HttpStatusCode Status)>> send, CancellationToken ct)
    {
        var route = new Uri((baseUrl ?? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_URL"))!.TrimEnd('/')+"/chat/completions");
        if (route.UserInfo.Length + route.Query.Length + route.Fragment.Length != 0 || capture != null && replay != null)
            throw new InvalidOperationException("Use one test mode and an inference route without credentials.");
        var request = JsonSerializer.SerializeToUtf8Bytes(body,JsonSerializerOptions.Web);
        var number = Interlocked.Increment(ref calls);
        var prefix = Path.Combine(replay ?? capture ?? "", $"{scenario}-{number:D3}");
        var binding = JsonSerializer.SerializeToUtf8Bytes(new {
            scenario, number, actor, route, digest = Convert.ToHexStringLower(SHA256.HashData(request))
        });
        byte[] bytes;
        if (replay != null)
        {
            Assert.Equal(binding,await File.ReadAllBytesAsync(prefix+".binding.json",ct));
            Assert.Equal(request,await File.ReadAllBytesAsync(prefix+".request.json",ct));
            bytes = await File.ReadAllBytesAsync(prefix+".response.json",ct);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)),await File.ReadAllTextAsync(prefix+".sha256",ct));
        }
        else
        {
            if (capture != null)
            {
                Save(".binding.json",binding);
                Save(".request.json",request);
            }
            try
            {
                var response = await send(route, request);
                bytes = response.Bytes;
                if (capture != null) Save(".response.json",bytes);
                if ((int)response.Status is < 200 or >= 300)
                    throw new HttpRequestException($"Inference returned {response.Status}.", null, response.Status);
                if (capture != null) Save(".sha256",System.Text.Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(bytes))));
            }
            catch (Exception error)
            {
                if (capture != null) Save(".failure.json",JsonSerializer.SerializeToUtf8Bytes(new { error = error.GetType().Name }));
                throw;
            }
        }
        var result = JsonSerializer.Deserialize<JsonElement>(bytes);
        Assert.Equal(expectedModel ?? Environment.GetEnvironmentVariable("CSWEET_CORRECTION_MODEL"),result.GetProperty("model").GetString());
        return result;

        void Save(string suffix,byte[] value)
        {
            using var file = new FileStream(prefix+suffix,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(value);
        }
    }

    internal void CheckReplay()
    {
        if (replay == null) return;
        // The same case has separate planning and execution streams. Verify every
        // ordinal in this stream, including any unconsumed tail after a restart.
        var expected = Enumerable.Range(1,calls).Select(i => $"{scenario}-{i:D3}.binding.json");
        var recorded = Directory.EnumerateFiles(replay,scenario+"-*.binding.json")
            .Select(path => Path.GetFileName(path))
            .Where(name => !name.StartsWith(scenario+"-delivery-",StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected,recorded);
    }
}
