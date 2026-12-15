using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSweet.Application.GenAi;
using CSweet.Contracts.GenAi;
using CSweet.Domain.Setup;

namespace CSweet.Infrastructure.GenAi;

internal static class GenAiAdapterHelpers
{
    public static string RenderTemplate(string template, GenAiMediaRequest request)
    {
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{{prompt}}"] = request.Prompt,
            ["{{negative_prompt}}"] = request.NegativePrompt ?? string.Empty,
            ["{{seed}}"] = (request.Seed ?? Random.Shared.Next()).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["{{width}}"] = (request.Width ?? 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["{{height}}"] = (request.Height ?? 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["{{aspect_ratio}}"] = request.AspectRatio ?? "1:1",
            ["{{duration}}"] = (request.DurationSeconds ?? 5).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["{{edit_strength}}"] = (request.EditStrength ?? 0.75).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var node = JsonNode.Parse(template) ?? throw new InvalidOperationException("Template JSON is empty.");
        Replace(node, replacements);
        return node.ToJsonString();
    }

    public static async Task<MemoryStream> DownloadAsync(HttpClient client, string url, Func<Uri, bool> allow, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !allow(uri))
            throw new InvalidOperationException("Provider returned an untrusted output URL.");
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        if (length > 1_073_741_824) throw new InvalidOperationException("Provider output exceeds the 1 GB limit.");
        var output = new MemoryStream();
        await response.Content.CopyToAsync(output, token);
        if (output.Length > 1_073_741_824) throw new InvalidOperationException("Provider output exceeds the 1 GB limit.");
        output.Position = 0;
        return output;
    }

    /// <summary>The characters of <paramref name="value"/> as they must appear inside a JSON string literal.</summary>
    public static string JsonStringContent(string value) => JsonSerializer.Serialize(value)[1..^1];

    public static string Extension(string contentType) => contentType.Split(';')[0].ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg", "image/webp" => ".webp", "video/mp4" => ".mp4", "video/webm" => ".webm", _ => ".png"
    };

    private static void Replace(JsonNode node, IReadOnlyDictionary<string, string> values)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(x => x.Key).ToList())
            {
                var child = obj[key];
                if (child is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    foreach (var pair in values) text = text.Replace(pair.Key, pair.Value, StringComparison.Ordinal);
                    obj[key] = text;
                }
                else if (child is not null) Replace(child, values);
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                var child = array[index];
                if (child is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    foreach (var pair in values) text = text.Replace(pair.Key, pair.Value, StringComparison.Ordinal);
                    array[index] = text;
                }
                else if (child is not null) Replace(child, values);
            }
        }
    }
}

public abstract class ComfyUiGenAiProviderAdapter(IHttpClientFactory clients) : IGenAiProviderAdapter
{
    private const int MaximumErrorCharacters = 1_800;
    private static readonly string[] MediaOutputKeys = ["images", "gifs", "videos"];

    protected abstract bool Cloud { get; }
    public abstract GenAiProviderType ProviderType { get; }

    public async Task<GenAiConnectionTestResponse> TestAsync(GenAiProviderProfile profile, string? apiKey, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(profile, HttpMethod.Get, Route("/object_info"), apiKey);
            using var response = await clients.CreateClient("GenAi").SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new(false, "provider_http_error", $"ComfyUI returned HTTP {(int)response.StatusCode}.", DateTimeOffset.UtcNow);

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var isObjectInfo = json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.EnumerateObject().Any(node =>
                    node.Value.ValueKind == JsonValueKind.Object &&
                    node.Value.TryGetProperty("input", out var input) &&
                    input.ValueKind == JsonValueKind.Object);
            return isObjectInfo
                ? new(true, null, "Connected to ComfyUI.", DateTimeOffset.UtcNow)
                : new(false, "provider_invalid_response", "The endpoint did not return ComfyUI object information.", DateTimeOffset.UtcNow);
        }
        catch (JsonException)
        {
            return new(false, "provider_invalid_response", "The endpoint did not return valid ComfyUI object information.", DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(false, "provider_unreachable", "Could not connect to ComfyUI.", DateTimeOffset.UtcNow);
        }
    }

    public Task ValidateOperationAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(operation.TemplateJson)) throw new InvalidOperationException("ComfyUI operations require API-format workflow JSON.");
        if (string.IsNullOrWhiteSpace(operation.OutputSelector)) throw new InvalidOperationException("ComfyUI operations require an output node selector.");
        using var document = JsonDocument.Parse(operation.TemplateJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("ComfyUI workflow must be a JSON object.");
        if (!operation.TemplateJson.Contains("{{prompt}}", StringComparison.Ordinal))
            throw new InvalidOperationException("ComfyUI workflow must contain a {{prompt}} placeholder.");
        return Task.CompletedTask;
    }

    public Task<string> RenderRequestAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, GenAiMediaRequest request,
        IReadOnlyList<string> sourceFileNames, CancellationToken cancellationToken)
    {
        var body = JsonNode.Parse($"{{\"prompt\":{RenderWorkflow(operation, request, sourceFileNames)}}}")
            ?? throw new InvalidOperationException("The rendered workflow is empty.");
        return Task.FromResult(body.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Substitutes request values and uploaded source file names into the workflow template.</summary>
    internal static string RenderWorkflow(GenAiOperationConfiguration operation, GenAiMediaRequest request, IReadOnlyList<string> sourceFileNames)
    {
        var plan = request.Production;
        var swap = plan?.ImageTool == "character-swap";
        var reference = plan?.ReferenceVideo == true;
        if (plan?.Control != null || ReferenceWorkflow.HasControl(operation.TemplateJson))
        {
            if (plan?.Control == null || request.MaskAssetId.HasValue ||
                operation.OperationType is not (GenAiOperationType.VideoEditing or GenAiOperationType.ImageEditing) ||
                !ReferenceWorkflow.IsControl(operation.TemplateJson, operation.OperationType == GenAiOperationType.VideoEditing, operation.OutputSelector))
                throw new GenAiProviderException("invalid_workflow", "Choose a matching control workflow.");
            plan.Control.Validate(plan, sourceFileNames.Count);
        }
        if (swap != ReferenceWorkflow.IsSwap(operation.TemplateJson) || reference != ReferenceWorkflow.IsVideo(operation.TemplateJson) ||
            swap && sourceFileNames.Count != 2 || reference && sourceFileNames.Count is < 1 or > 4)
            throw new GenAiProviderException("invalid_workflow","Choose the dedicated workflow matching the requested reference inputs.");
        // H3 keyframe latents require paired 16-pixel patches. The export remains exact.
        if (plan!=null && (plan.Control != null || reference || operation.TemplateJson!.Contains("MiniMaxH3ImageToVideo",StringComparison.Ordinal) ||
            operation.TemplateJson.Contains("MiniMaxH3ImageConditioning",StringComparison.Ordinal)))
        {
            int? Canvas(int? n) => n switch {
                null => null, >=1 and <=8192 => (n+31)/32*32,
                _ => throw new GenAiProviderException("invalid_workflow","Choose a canvas between 1 and 8192 pixels.") };
            request=request with { Width=Canvas(request.Width),Height=Canvas(request.Height) };
        }
        if (plan?.Shots is { Count: > 0 } shots)
            request = request with { Prompt=shots[0], DurationSeconds=plan.ShotSeconds };
        var workflow = GenAiAdapterHelpers.RenderTemplate(operation.TemplateJson!, request);
        for (var index = 0; index < sourceFileNames.Count; index++)
            workflow = workflow.Replace($"{{{{source_asset_{index}}}}}", GenAiAdapterHelpers.JsonStringContent(sourceFileNames[index]), StringComparison.Ordinal);
        if (plan?.Control is { } guide) return ComfyControlTools.Render(workflow, guide);
        if (!swap && request.Production?.ImageTool is { } tool)
            workflow = ComfyImageTools.Render(workflow, operation.OutputSelector!, sourceFileNames, tool);
        if (plan is { FirstLast:true } or { GenerateAudio:true } or { ReferenceVideo:true })
            workflow = ComfyVideoTools.Render(workflow,operation.OutputSelector!,sourceFileNames,plan);
        if (plan == null) return workflow;
        int branches=plan.Shots?.Count ?? plan.Variants;
        if (branches<=1) return workflow;
        // One provider submission. Independent branches reuse ComfyUI's loaded models.
        var graph = JsonNode.Parse(workflow)!.AsObject();
        var seed = request.Seed ?? 0;
        for (int i = 1; i < branches; i++)
        {
            var branch = JsonNode.Parse(RenderWorkflow(operation, request with
                { Prompt=plan.Shots?[i] ?? request.Prompt, Production = plan with { Variants = 1, Shots=null }, Seed = (int)(((long)seed + i) & int.MaxValue) }, sourceFileNames))!.AsObject();
            string Prefix(string id) => $"variant{i}_{id}";
            foreach (var (id, node) in branch)
            {
                if (node?["inputs"] is JsonObject inputs)
                    foreach (var (_, value) in inputs)
                        if (value is JsonArray { Count: 2 } link && link[0] is JsonValue key &&
                            key.TryGetValue<string>(out var from) && branch.ContainsKey(from) &&
                            link[1] is JsonValue port && port.TryGetValue<int>(out _))
                            link[0] = Prefix(from);
                graph.Add(Prefix(id), node!.DeepClone());
            }
        }
        if (plan.ContinuousShots)
            ComfyVideoTools.Chain(graph, operation.OutputSelector!, branches, plan.ShotSeconds);
        return graph.ToJsonString();
    }

    public async Task<GenAiAdapterSubmission> SubmitAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, GenAiMediaRequest request,
        IReadOnlyDictionary<Guid, GenAiAdapterInput> inputs, string? apiKey, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("GenAi");
        if (!Cloud) await CheckResourcesAsync(client,profile,operation,apiKey,cancellationToken);
        var uploadedNames = new List<string>(inputs.Count);
        if (request.Production?.Control is { } guide)
        {
            if (Cloud || inputs.Count != 1)
                throw new GenAiProviderException("invalid_source", "Choose one still guide on local ComfyUI.");
            guide.Validate(request.Production, inputs.Count);
        }
        if (request.Production?.Control != null || request.Production?.ReferenceVideo==true || request.Production?.ImageTool=="character-swap")
        {
            var ids = request.SourceAssetIds ?? [];
            if (ids.Count!=inputs.Count || ids.Distinct().Count()!=ids.Count || ids.Any(id=>!inputs.ContainsKey(id)))
                throw new GenAiProviderException("invalid_source","All reference images must be distinct and available.");
            // Render in request order even if storage returned a differently ordered dictionary.
            inputs = ids.ToDictionary(id=>id,id=>inputs[id]);
        }
        if (request.Production is { Control:not null } or { FirstLast:true } or { ReferenceVideo:true })
            foreach (var input in inputs.Values)
                await MediaFinisher.CheckImageInputAsync(input,"reference",cancellationToken);
        if (request.Production?.ImageTool is { } tool)
        {
            var geometry = new List<(int Width,int Height)>();
            foreach (var input in inputs.Values)
                geometry.Add(await MediaFinisher.CheckImageInputAsync(input, tool, cancellationToken));
            if (tool == "inpaint" && (geometry.Count != 2 || geometry[0]!=geometry[1]))
                throw new GenAiProviderException("media_export_failed","Use a black-and-white PNG mask matching the original dimensions.");
            if (tool is "inpaint" or "outpaint" or "replace-background" or "character-swap" && geometry.Count>0)
            {
                var (w,h)=geometry[0];
                if (tool=="outpaint") w+=256;
                var scale=Math.Min(1536d/Math.Max(w,h),Math.Sqrt(1048576d/(w*h)));
                int Round(int n) => Math.Max(64,32*(int)Math.Round(n*scale/32));
                request=request with { Width=Round(w),Height=Round(h) };
            }
        }
        foreach (var input in inputs.Values)
        {
            using var upload = Request(profile, HttpMethod.Post, Route("/upload/image"), apiKey);
            using var form = new MultipartFormDataContent();
            form.Add(new StreamContent(input.Content), "image", input.FileName);
            upload.Content = form;
            using var uploaded = await client.SendAsync(upload, cancellationToken);
            if (!uploaded.IsSuccessStatusCode)
                throw await RejectionAsync(uploaded, $"ComfyUI rejected the source file {input.FileName}", cancellationToken);
            // ComfyUI renames an upload when the name is taken, so the workflow must use the stored name.
            uploadedNames.Add(await UploadedNameAsync(uploaded, input.FileName, cancellationToken));
        }

        var workflow = RenderWorkflow(operation, request, uploadedNames);
        using var submit = Request(profile, HttpMethod.Post, Route("/prompt"), apiKey);
        submit.Content = new StringContent($"{{\"prompt\":{workflow}}}", Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(submit, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await RejectionAsync(response, "ComfyUI rejected the workflow", cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (json.RootElement.TryGetProperty("node_errors", out var nodeErrors) &&
            nodeErrors.ValueKind == JsonValueKind.Object && nodeErrors.EnumerateObject().Any())
            throw new GenAiProviderException("provider_rejected", Cap("ComfyUI rejected the workflow. " + DescribeNodeErrors(nodeErrors)));
        var id = json.RootElement.TryGetProperty("prompt_id", out var promptId) ? promptId.GetString() : null;
        if (string.IsNullOrWhiteSpace(id))
            throw new GenAiProviderException("provider_invalid_response", "ComfyUI accepted the workflow but did not return a prompt ID.");
        return new(id, false, []);
    }

    public async Task<GenAiAdapterPollResult> PollAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("GenAi");
        var result = await TryReadHistoryAsync(client, profile, operation, providerJobId, apiKey, cancellationToken);
        if (result is not null) return result;

        // History is written only when a prompt finishes. If the prompt is still queued or running, keep waiting.
        var queue = await ReadQueueAsync(client, profile, providerJobId, apiKey, cancellationToken);
        if (queue.Running || queue.Pending) return new(false, false, null, null, []);

        // Re-read once: the prompt may have finished between the history read and the queue read.
        return await TryReadHistoryAsync(client, profile, operation, providerJobId, apiKey, cancellationToken)
            ?? new(true, true, "provider_job_lost",
                "ComfyUI no longer knows this job. It was probably restarted or its history was cleared before the job finished.", []);
    }

    public async Task CancelAsync(GenAiProviderProfile profile, string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("GenAi");
        var queue = await ReadQueueAsync(client, profile, providerJobId, apiKey, cancellationToken);
        if (queue.Pending)
        {
            // Remove only this prompt from the queue; never interrupt another job.
            using var delete = Request(profile, HttpMethod.Post, Route("/queue"), apiKey);
            delete.Content = new StringContent(JsonSerializer.Serialize(new { delete = new[] { providerJobId } }), Encoding.UTF8, "application/json");
            using var _ = await client.SendAsync(delete, cancellationToken);
        }
        else if (queue.Running)
        {
            using var interrupt = Request(profile, HttpMethod.Post, Route("/interrupt"), apiKey);
            interrupt.Content = new StringContent(JsonSerializer.Serialize(new { prompt_id = providerJobId }), Encoding.UTF8, "application/json");
            using var _ = await client.SendAsync(interrupt, cancellationToken);
        }
    }

    private async Task<GenAiAdapterPollResult?> TryReadHistoryAsync(HttpClient client, GenAiProviderProfile profile,
        GenAiOperationConfiguration operation, string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        using var request = Request(profile, HttpMethod.Get, $"{Route("/history/")}{Uri.EscapeDataString(providerJobId)}", apiKey);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await RejectionAsync(response, "ComfyUI could not report job history", cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var entry = root.TryGetProperty(providerJobId, out var byId) ? byId
            : root.TryGetProperty("outputs", out _) || root.TryGetProperty("status", out _) ? root
            : default;
        if (entry.ValueKind != JsonValueKind.Object) return null;

        if (entry.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object)
        {
            var failure = DescribeExecutionFailure(status);
            if (failure is not null) return new(true, true, failure.Value.Code, failure.Value.Message, []);
        }
        if (!entry.TryGetProperty("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Object) return null;
        if (!outputs.TryGetProperty(operation.OutputSelector!, out var selected))
        {
            var produced = string.Join(", ", outputs.EnumerateObject().Select(x => x.Name));
            return new(true, true, "output_missing",
                $"Output node {operation.OutputSelector} did not produce media." +
                (produced.Length > 0 ? $" Nodes that produced output: {produced}." : " No node produced output."), []);
        }
        var items = MediaOutputKeys.Select(key => selected.TryGetProperty(key, out var value) ? value : default)
            .FirstOrDefault(value => value.ValueKind == JsonValueKind.Array);
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
            return new(true, true, "output_missing", $"Output node {operation.OutputSelector} ran but returned no image or video files.", []);

        var results = new List<GenAiAdapterOutput>();
        try
        {
            var files = items.EnumerateArray().ToList();
            for (var i = 1; i < 12 && outputs.TryGetProperty($"variant{i}_{operation.OutputSelector}", out var variant); i++)
            {
                var extra = MediaOutputKeys.Select(k => variant.TryGetProperty(k, out var value) ? value : default)
                    .FirstOrDefault(x => x.ValueKind == JsonValueKind.Array);
                if (extra.ValueKind == JsonValueKind.Array) files.AddRange(extra.EnumerateArray());
            }
            foreach (var item in files)
            {
                var fileName = item.GetProperty("filename").GetString()!;
                var subfolder = item.TryGetProperty("subfolder", out var sf) ? sf.GetString() : "";
                var type = item.TryGetProperty("type", out var ty) ? ty.GetString() : "output";
                var path = $"{Route("/view")}?filename={Uri.EscapeDataString(fileName)}&subfolder={Uri.EscapeDataString(subfolder ?? "")}&type={Uri.EscapeDataString(type ?? "output")}";
                using var download = Request(profile, HttpMethod.Get, path, apiKey);
                using var media = await client.SendAsync(download, cancellationToken);
                if (!media.IsSuccessStatusCode)
                    throw await RejectionAsync(media, $"ComfyUI could not return output file {fileName}", cancellationToken);
                var stream = new MemoryStream();
                await media.Content.CopyToAsync(stream, cancellationToken);
                stream.Position = 0;
                var contentType = media.Content.Headers.ContentType?.MediaType;
                results.Add(new(fileName, string.IsNullOrWhiteSpace(contentType) || contentType == "application/octet-stream"
                    ? GuessType(fileName) : contentType, stream));
            }
        }
        catch
        {
            foreach (var result in results) await result.Content.DisposeAsync();
            throw;
        }
        return new(true, false, null, null, results);
    }

    private async Task<(bool Running, bool Pending)> ReadQueueAsync(HttpClient client, GenAiProviderProfile profile,
        string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        using var request = Request(profile, HttpMethod.Get, Route("/queue"), apiKey);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await RejectionAsync(response, "ComfyUI could not report its queue", cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return (Contains(json.RootElement, "queue_running", providerJobId), Contains(json.RootElement, "queue_pending", providerJobId));

        static bool Contains(JsonElement root, string key, string id) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var queue) && queue.ValueKind == JsonValueKind.Array &&
            queue.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 1 &&
                item[1].ValueKind == JsonValueKind.String && item[1].GetString() == id);
    }

    /// <summary>
    /// 4xx responses are definitive and carry ComfyUI's own explanation; 5xx responses are transient.
    /// </summary>
    internal static async Task<Exception> RejectionAsync(HttpResponseMessage response, string action, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (status >= 500 || status is 408 or 429)
            return new HttpRequestException($"{action}: HTTP {status}.", null, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var detail = DescribeErrorBody(body);
        return new GenAiProviderException("provider_rejected",
            Cap(string.IsNullOrWhiteSpace(detail) ? $"{action} (HTTP {status})." : $"{action}. {detail}"));
    }

    internal static string DescribeErrorBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Cap(body.Trim());
            var parts = new List<string>();
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String) parts.Add(error.GetString()!.TrimEnd('.') + ".");
                else if (error.ValueKind == JsonValueKind.Object)
                {
                    var message = Text(error, "message");
                    var details = Text(error, "details");
                    if (!string.IsNullOrWhiteSpace(message)) parts.Add(message.TrimEnd('.') + (string.IsNullOrWhiteSpace(details) ? "." : $": {details}"));
                }
            }
            if (root.TryGetProperty("node_errors", out var nodeErrors) && nodeErrors.ValueKind == JsonValueKind.Object)
            {
                var nodes = DescribeNodeErrors(nodeErrors);
                if (nodes.Length > 0) parts.Add(nodes);
            }
            return parts.Count > 0 ? string.Join(" ", parts) : Cap(body.Trim());
        }
        catch (JsonException)
        {
            return Cap(body.Trim());
        }
    }

    internal static string DescribeNodeErrors(JsonElement nodeErrors) => string.Join(" ", nodeErrors.EnumerateObject().Select(node =>
    {
        var classType = node.Value.ValueKind == JsonValueKind.Object ? Text(node.Value, "class_type") : null;
        var messages = node.Value.ValueKind == JsonValueKind.Object && node.Value.TryGetProperty("errors", out var errors) &&
                       errors.ValueKind == JsonValueKind.Array
            ? errors.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x =>
            {
                var message = Text(x, "message");
                var details = Text(x, "details");
                return string.IsNullOrWhiteSpace(details) ? message : $"{message}: {details}";
            }).Where(x => !string.IsNullOrWhiteSpace(x))
            : Enumerable.Empty<string?>();
        return $"Node {node.Name}{(string.IsNullOrWhiteSpace(classType) ? "" : $" ({classType})")}: {string.Join("; ", messages)}.";
    }));

    internal static (string Code, string Message)? DescribeExecutionFailure(JsonElement status)
    {
        var messages = status.TryGetProperty("messages", out var list) && list.ValueKind == JsonValueKind.Array ? list : default;
        if (messages.ValueKind == JsonValueKind.Array)
        {
            foreach (var message in messages.EnumerateArray())
            {
                if (message.ValueKind != JsonValueKind.Array || message.GetArrayLength() < 2 || message[1].ValueKind != JsonValueKind.Object) continue;
                var kind = message[0].GetString();
                var data = message[1];
                if (kind == "execution_error")
                {
                    var node = Text(data, "node_id");
                    var nodeType = Text(data, "node_type");
                    var exception = Text(data, "exception_message")?.Trim();
                    return ("provider_execution_error", Cap(
                        $"ComfyUI failed while running node {node}{(string.IsNullOrWhiteSpace(nodeType) ? "" : $" ({nodeType})")}: " +
                        (string.IsNullOrWhiteSpace(exception) ? "no error message was reported." : exception)));
                }
                if (kind == "execution_interrupted")
                    return ("provider_interrupted", "ComfyUI interrupted the job before it finished.");
            }
        }
        return Text(status, "status_str") == "error"
            ? ("provider_execution_error", "ComfyUI reported an error while running the workflow.")
            : null;
    }

    private static async Task<string> UploadedNameAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var name = Text(json.RootElement, "name");
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            var subfolder = Text(json.RootElement, "subfolder");
            return string.IsNullOrWhiteSpace(subfolder) ? name : $"{subfolder}/{name}";
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind is JsonValueKind.Number ? value.GetRawText() : null
            : null;

    private static string Cap(string value) => value.Length <= MaximumErrorCharacters ? value : value[..MaximumErrorCharacters] + "…";

    private static async Task CheckResourcesAsync(HttpClient client,GenAiProviderProfile profile,
        GenAiOperationConfiguration operation,string? key,CancellationToken ct)
    {
        var policy=MediaResourcePolicy.Read(operation);
        if (!policy.RequireIdleQueue && policy.MinimumFreeVramGiB==null) return;
        async Task<JsonElement> Read(string path)
        {
            using var req=Request(profile,HttpMethod.Get,path,key);
            using var response=await client.SendAsync(req,ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        async Task RequireIdle()
        {
            if (!MediaResourcePolicy.Idle(await Read("/queue")))
                throw new GenAiProviderException("gpu_busy","The local rendering queue is busy. Retry when it is idle.",true);
        }
        if (policy.RequireIdleQueue) await RequireIdle();
        if (policy.MinimumFreeVramGiB==null || policy.Fits(await Read("/system_stats"))) return;
        if (policy.ReleaseIdleModels)
        {
            await RequireIdle();
            using var req=Request(profile,HttpMethod.Post,"/free",key);
            req.Content=JsonContent.Create(new { unload_models=true,free_memory=true });
            using var response=await client.SendAsync(req,ct);
            response.EnsureSuccessStatusCode();
            for (var i=0;i<4;i++)
            {
                await Task.Delay(500,ct);
                if (policy.Fits(await Read("/system_stats"))) return;
            }
        }
        throw new GenAiProviderException("gpu_memory","Insufficient free GPU memory. Release unused models or choose a smaller workflow.");
    }

    private string Route(string path) => Cloud ? "/api" + path : path;

    private static HttpRequestMessage Request(GenAiProviderProfile profile, HttpMethod method, string path, string? apiKey)
    {
        var request = new HttpRequestMessage(method, profile.BaseUrl.TrimEnd('/') + path);
        if (!string.IsNullOrWhiteSpace(apiKey)) request.Headers.TryAddWithoutValidation("X-API-Key", apiKey);
        return request;
    }

    private static string GuessType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif",
        ".mp4" => "video/mp4", ".webm" => "video/webm", _ => "image/png"
    };
}

public sealed class ComfyUiLocalGenAiProviderAdapter(IHttpClientFactory clients) : ComfyUiGenAiProviderAdapter(clients)
{
    protected override bool Cloud => false;
    public override GenAiProviderType ProviderType => GenAiProviderType.ComfyUiLocal;
}

public sealed class ComfyUiCloudGenAiProviderAdapter(IHttpClientFactory clients) : ComfyUiGenAiProviderAdapter(clients)
{
    protected override bool Cloud => true;
    public override GenAiProviderType ProviderType => GenAiProviderType.ComfyUiCloud;
}

public sealed class OpenAiGenAiProviderAdapter(IHttpClientFactory clients) : IGenAiProviderAdapter
{
    public GenAiProviderType ProviderType => GenAiProviderType.OpenAi;

    public async Task<GenAiConnectionTestResponse> TestAsync(GenAiProviderProfile profile, string? apiKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return new(false, "api_key_required", "OpenAI requires an API key.", DateTimeOffset.UtcNow);
        using var request = new HttpRequestMessage(HttpMethod.Get, profile.BaseUrl.TrimEnd('/') + "/v1/models");
        request.Headers.Authorization = new("Bearer", apiKey);
        try
        {
            using var response = await clients.CreateClient("GenAi").SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode ? new(true, null, "Connected to OpenAI.", DateTimeOffset.UtcNow)
                : new(false, "provider_http_error", $"OpenAI returned HTTP {(int)response.StatusCode}.", DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new(false, "provider_unreachable", "Could not connect to OpenAI.", DateTimeOffset.UtcNow); }
    }

    public Task ValidateOperationAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, CancellationToken cancellationToken)
    {
        if (operation.OperationType is GenAiOperationType.VideoGeneration or GenAiOperationType.VideoEditing)
            throw new InvalidOperationException("OpenAI video operations are not enabled because the current Videos API is deprecated.");
        if (string.IsNullOrWhiteSpace(operation.ModelId)) throw new InvalidOperationException("OpenAI image operations require a model ID.");
        return Task.CompletedTask;
    }

    public async Task<GenAiAdapterSubmission> SubmitAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, GenAiMediaRequest request,
        IReadOnlyDictionary<Guid, GenAiAdapterInput> inputs, string? apiKey, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("GenAi");
        using var message = new HttpRequestMessage(HttpMethod.Post, profile.BaseUrl.TrimEnd('/') +
            (operation.OperationType == GenAiOperationType.ImageEditing ? "/v1/images/edits" : "/v1/images/generations"));
        message.Headers.Authorization = new("Bearer", apiKey);
        if (operation.OperationType == GenAiOperationType.ImageEditing)
        {
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(operation.ModelId!), "model");
            form.Add(new StringContent(request.Prompt), "prompt");
            foreach (var input in inputs.Values) form.Add(new StreamContent(input.Content), "image[]", input.FileName);
            message.Content = form;
        }
        else
        {
            message.Content = JsonContent.Create(new { model = operation.ModelId, prompt = request.Prompt, size = Size(request) });
        }
        using var response = await client.SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var results = new List<GenAiAdapterOutput>();
        foreach (var item in json.RootElement.GetProperty("data").EnumerateArray())
        {
            MemoryStream stream;
            if (item.TryGetProperty("b64_json", out var b64)) stream = new(Convert.FromBase64String(b64.GetString()!));
            else stream = await GenAiAdapterHelpers.DownloadAsync(client, item.GetProperty("url").GetString()!,
                uri => uri.Host.EndsWith("openai.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("oaistatic.com", StringComparison.OrdinalIgnoreCase), cancellationToken);
            results.Add(new($"image-{results.Count + 1}.png", "image/png", stream));
        }
        return new(Guid.NewGuid().ToString("N"), true, results);
    }

    public Task<GenAiAdapterPollResult> PollAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, string providerJobId, string? apiKey, CancellationToken cancellationToken) =>
        Task.FromResult(new GenAiAdapterPollResult(true, true, "invalid_state", "OpenAI image jobs complete during submission.", []));
    public Task CancelAsync(GenAiProviderProfile profile, string providerJobId, string? apiKey, CancellationToken cancellationToken) => Task.CompletedTask;
    private static string Size(GenAiMediaRequest request) => request.Width.HasValue && request.Height.HasValue ? $"{request.Width}x{request.Height}" : "1024x1024";
}

public sealed class GoogleGeminiGenAiProviderAdapter(IHttpClientFactory clients) : IGenAiProviderAdapter
{
    public GenAiProviderType ProviderType => GenAiProviderType.GoogleGemini;
    public async Task<GenAiConnectionTestResponse> TestAsync(GenAiProviderProfile profile, string? apiKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return new(false, "api_key_required", "Google Gemini requires an API key.", DateTimeOffset.UtcNow);
        try
        {
            using var response = await clients.CreateClient("GenAi").GetAsync($"{profile.BaseUrl.TrimEnd('/')}/v1beta/models?key={Uri.EscapeDataString(apiKey)}", cancellationToken);
            return response.IsSuccessStatusCode ? new(true, null, "Connected to Google Gemini.", DateTimeOffset.UtcNow)
                : new(false, "provider_http_error", $"Google Gemini returned HTTP {(int)response.StatusCode}.", DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new(false, "provider_unreachable", "Could not connect to Google Gemini.", DateTimeOffset.UtcNow); }
    }

    public Task ValidateOperationAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(operation.ModelId)) throw new InvalidOperationException("Google Gemini operations require a model ID.");
        return Task.CompletedTask;
    }

    public async Task<GenAiAdapterSubmission> SubmitAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, GenAiMediaRequest request,
        IReadOnlyDictionary<Guid, GenAiAdapterInput> inputs, string? apiKey, CancellationToken cancellationToken)
    {
        if (operation.OperationType is GenAiOperationType.VideoGeneration or GenAiOperationType.VideoEditing)
        {
            var url = $"{profile.BaseUrl.TrimEnd('/')}/v1beta/models/{Uri.EscapeDataString(operation.ModelId!)}:predictLongRunning?key={Uri.EscapeDataString(apiKey!)}";
            var instance = new JsonObject { ["prompt"] = request.Prompt };
            if (inputs.Values.FirstOrDefault() is { } source)
            {
                using var memory = new MemoryStream();
                await source.Content.CopyToAsync(memory, cancellationToken);
                var media = new JsonObject
                {
                    ["bytesBase64Encoded"] = Convert.ToBase64String(memory.ToArray()),
                    ["mimeType"] = source.ContentType
                };
                instance[operation.OperationType == GenAiOperationType.VideoEditing ? "video" : "image"] = media;
            }
            using var response = await clients.CreateClient("GenAi").PostAsJsonAsync(url,
                new JsonObject { ["instances"] = new JsonArray(instance) }, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return new(json.RootElement.GetProperty("name").GetString()!, false, []);
        }
        var parts = new List<object> { new { text = request.Prompt } };
        foreach (var input in inputs.Values)
        {
            using var memory = new MemoryStream();
            await input.Content.CopyToAsync(memory, cancellationToken);
            parts.Add(new { inline_data = new { mime_type = input.ContentType, data = Convert.ToBase64String(memory.ToArray()) } });
        }
        var imageUrl = $"{profile.BaseUrl.TrimEnd('/')}/v1beta/models/{Uri.EscapeDataString(operation.ModelId!)}:generateContent?key={Uri.EscapeDataString(apiKey!)}";
        using var imageResponse = await clients.CreateClient("GenAi").PostAsJsonAsync(imageUrl, new
        {
            contents = new[] { new { parts } },
            generationConfig = new { responseModalities = new[] { "TEXT", "IMAGE" } }
        }, cancellationToken);
        imageResponse.EnsureSuccessStatusCode();
        using var imageJson = JsonDocument.Parse(await imageResponse.Content.ReadAsStringAsync(cancellationToken));
        var outputs = new List<GenAiAdapterOutput>();
        foreach (var part in imageJson.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts").EnumerateArray())
        {
            if (!part.TryGetProperty("inlineData", out var data) && !part.TryGetProperty("inline_data", out data)) continue;
            var mime = data.TryGetProperty("mimeType", out var mt) ? mt.GetString()! : data.GetProperty("mime_type").GetString()!;
            outputs.Add(new($"image-{outputs.Count + 1}{GenAiAdapterHelpers.Extension(mime)}", mime,
                new MemoryStream(Convert.FromBase64String(data.GetProperty("data").GetString()!))));
        }
        return new(Guid.NewGuid().ToString("N"), true, outputs);
    }

    public async Task<GenAiAdapterPollResult> PollAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        var url = $"{profile.BaseUrl.TrimEnd('/')}/v1beta/{providerJobId.TrimStart('/')}?key={Uri.EscapeDataString(apiKey!)}";
        using var response = await clients.CreateClient("GenAi").GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!json.RootElement.TryGetProperty("done", out var done) || !done.GetBoolean()) return new(false, false, null, null, []);
        if (json.RootElement.TryGetProperty("error", out var error)) return new(true, true, "provider_error", error.ToString(), []);
        var urls = new List<string>();
        FindUris(json.RootElement, urls);
        var outputs = new List<GenAiAdapterOutput>();
        foreach (var outputUrl in urls)
        {
            var stream = await GenAiAdapterHelpers.DownloadAsync(clients.CreateClient("GenAi"), outputUrl,
                uri => uri.Host.EndsWith("googleapis.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("googleusercontent.com", StringComparison.OrdinalIgnoreCase), cancellationToken);
            outputs.Add(new($"video-{outputs.Count + 1}.mp4", "video/mp4", stream));
        }
        return outputs.Count == 0 ? new(true, true, "output_missing", "Google did not return a video output.", []) : new(true, false, null, null, outputs);
    }

    public Task CancelAsync(GenAiProviderProfile profile, string providerJobId, string? apiKey, CancellationToken cancellationToken) => Task.CompletedTask;

    private static void FindUris(JsonElement element, ICollection<string> results)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("uri") && property.Value.ValueKind == JsonValueKind.String) results.Add(property.Value.GetString()!);
                else FindUris(property.Value, results);
            }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) FindUris(item, results);
    }
}

public sealed class ReplicateGenAiProviderAdapter(IHttpClientFactory clients) : IGenAiProviderAdapter
{
    public GenAiProviderType ProviderType => GenAiProviderType.Replicate;
    public async Task<GenAiConnectionTestResponse> TestAsync(GenAiProviderProfile profile, string? apiKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return new(false, "api_key_required", "Replicate requires an API token.", DateTimeOffset.UtcNow);
        using var request = Request(profile, HttpMethod.Get, "/v1/account", apiKey);
        try
        {
            using var response = await clients.CreateClient("GenAi").SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode ? new(true, null, "Connected to Replicate.", DateTimeOffset.UtcNow)
                : new(false, "provider_http_error", $"Replicate returned HTTP {(int)response.StatusCode}.", DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new(false, "provider_unreachable", "Could not connect to Replicate.", DateTimeOffset.UtcNow); }
    }

    public Task ValidateOperationAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(operation.ModelId) || !operation.ModelId.Contains('/'))
            throw new InvalidOperationException("Replicate operations require an owner/model identifier.");
        if (string.IsNullOrWhiteSpace(operation.TemplateJson))
            throw new InvalidOperationException("Replicate operations require prediction input template JSON.");
        if (string.IsNullOrWhiteSpace(operation.OutputSelector))
            throw new InvalidOperationException("Replicate operations require an output selector such as 'output'.");
        using var document = JsonDocument.Parse(operation.TemplateJson);
        if (!operation.TemplateJson.Contains("{{prompt}}", StringComparison.Ordinal))
            throw new InvalidOperationException("Replicate input template must contain a {{prompt}} placeholder.");
        return Task.CompletedTask;
    }

    public Task<string> RenderRequestAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, GenAiMediaRequest request,
        IReadOnlyList<string> sourceFileNames, CancellationToken cancellationToken)
    {
        var rendered = GenAiAdapterHelpers.RenderTemplate(operation.TemplateJson!, request);
        for (var index = 0; index < sourceFileNames.Count; index++)
            rendered = rendered.Replace($"{{{{source_asset_{index}}}}}", GenAiAdapterHelpers.JsonStringContent(sourceFileNames[index]), StringComparison.Ordinal);
        var body = JsonNode.Parse($"{{\"input\":{rendered}}}") ?? throw new InvalidOperationException("The rendered input is empty.");
        return Task.FromResult(body.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public async Task<GenAiAdapterSubmission> SubmitAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, GenAiMediaRequest request,
        IReadOnlyDictionary<Guid, GenAiAdapterInput> inputs, string? apiKey, CancellationToken cancellationToken)
    {
        var rendered = GenAiAdapterHelpers.RenderTemplate(operation.TemplateJson!, request);
        foreach (var input in inputs.Values.Select((value, index) => (value, index)))
        {
            using var memory = new MemoryStream();
            await input.value.Content.CopyToAsync(memory, cancellationToken);
            var dataUri = $"data:{input.value.ContentType};base64,{Convert.ToBase64String(memory.ToArray())}";
            rendered = rendered.Replace($"{{{{source_asset_{input.index}}}}}", dataUri, StringComparison.Ordinal);
        }
        using var message = Request(profile, HttpMethod.Post, $"/v1/models/{operation.ModelId}/predictions", apiKey);
        message.Content = new StringContent($"{{\"input\":{rendered}}}", Encoding.UTF8, "application/json");
        using var response = await clients.CreateClient("GenAi").SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return new(json.RootElement.GetProperty("id").GetString()!, false, []);
    }

    public async Task<GenAiAdapterPollResult> PollAsync(GenAiProviderProfile profile, GenAiOperationConfiguration operation, string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        using var request = Request(profile, HttpMethod.Get, $"/v1/predictions/{Uri.EscapeDataString(providerJobId)}", apiKey);
        using var response = await clients.CreateClient("GenAi").SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var status = json.RootElement.GetProperty("status").GetString();
        if (status is "starting" or "processing") return new(false, false, null, null, []);
        if (status != "succeeded") return new(true, true, "provider_error",
            json.RootElement.TryGetProperty("error", out var error) ? error.ToString() : "Replicate prediction failed.", []);
        var urls = new List<string>();
        if (TrySelect(json.RootElement, operation.OutputSelector!, out var output))
        {
            if (output.ValueKind == JsonValueKind.String) urls.Add(output.GetString()!);
            else if (output.ValueKind == JsonValueKind.Array) urls.AddRange(output.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
        }
        var results = new List<GenAiAdapterOutput>();
        foreach (var url in urls)
        {
            var stream = await GenAiAdapterHelpers.DownloadAsync(clients.CreateClient("GenAi"), url,
                uri => uri.Host.EndsWith("replicate.delivery", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("replicate.com", StringComparison.OrdinalIgnoreCase), cancellationToken);
            var isVideo = operation.OperationType is GenAiOperationType.VideoGeneration or GenAiOperationType.VideoEditing;
            results.Add(new($"{(isVideo ? "video" : "image")}-{results.Count + 1}{(isVideo ? ".mp4" : ".png")}",
                isVideo ? "video/mp4" : "image/png", stream));
        }
        return results.Count == 0 ? new(true, true, "output_missing", "Replicate returned no media output.", []) : new(true, false, null, null, results);
    }

    public async Task CancelAsync(GenAiProviderProfile profile, string providerJobId, string? apiKey, CancellationToken cancellationToken)
    {
        using var request = Request(profile, HttpMethod.Post, $"/v1/predictions/{Uri.EscapeDataString(providerJobId)}/cancel", apiKey);
        using var response = await clients.CreateClient("GenAi").SendAsync(request, cancellationToken);
    }

    private static HttpRequestMessage Request(GenAiProviderProfile profile, HttpMethod method, string path, string? key)
    {
        var request = new HttpRequestMessage(method, profile.BaseUrl.TrimEnd('/') + path);
        request.Headers.Authorization = new("Bearer", key);
        return request;
    }

    private static bool TrySelect(JsonElement root, string selector, out JsonElement selected)
    {
        selected = root;
        foreach (var segment in selector.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (selected.ValueKind != JsonValueKind.Object || !selected.TryGetProperty(segment, out selected))
                return false;
        }
        return true;
    }
}
