using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using CSweet.Contracts.Llm;
using CSweet.Contracts.Setup;
using CSweet.Domain.Setup;
using CSweet.UI.Pages;
using CSweet.UI.Services;
using CSweet.UI.Setup;

namespace CSweet.UnitTests;

public sealed class LlmProviderModelSelectionTests
{
    [Fact]
    public async Task SetupSavesTheApiBaseReturnedByDiscovery()
    {
        const string root = "http://studio.test:8000";
        CreateLlmProviderProfileRequest? saved = null;
        var profile = new LlmProviderProfileResponse(Guid.NewGuid(), "Basalt", LlmProviderType.Custom, root + "/v1",
            null, "", null, null, null, true, false, false, false, true, null, default, default);
        using var http = new HttpClient(new CatalogHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/preview"))
            {
                var preview = await request.Content!.ReadFromJsonAsync<PreviewModelCatalogRequest>(ct);
                Assert.Equal(root, preview!.BaseUrl);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PreviewModelCatalogResponse(
                    true, null, null, [new("qwen", "basalt")]) { ResolvedBaseUrl = profile.BaseUrl }) };
            }
            if (request.Method == HttpMethod.Post)
            {
                saved = await request.Content!.ReadFromJsonAsync<CreateLlmProviderProfileRequest>(ct);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(profile) };
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { profile }) };
        })) { BaseAddress = new Uri("http://localhost/") };

        var step = TestLocalization.Inject(new LlmProviderSetupStep());
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = step.GetType();
        type.GetProperty("LlmProviderApi", flags)!.SetValue(step, new LlmProviderApiClient(http));
        type.GetField("_providerName", flags)!.SetValue(step, "Basalt");
        type.GetField("_providerType", flags)!.SetValue(step, LlmProviderType.Custom);
        await (Task)type.GetMethod("OnBaseUrlChanged", flags)!.Invoke(step, [root])!;
        await (Task)type.GetMethod("ValidateConnectionAsync", flags)!.Invoke(step, null)!;
        await (Task)type.GetMethod("SaveProviderAsync", flags)!.Invoke(step, null)!;
        Assert.Equal(root + "/v1", saved?.BaseUrl);
    }

    [Fact]
    public async Task DeleteDialogRequiresExplicitReplacementBeforeSendingDelete()
    {
        using var http = new HttpClient(new CatalogHandler((_, _) => throw new InvalidOperationException("Deletion must stay blocked.")))
            { BaseAddress = new Uri("http://localhost/") };
        var page = CreatePage(http);
        var first = new LlmProviderProfileResponse(Guid.NewGuid(), "Default", LlmProviderType.Vllm, "http://localhost/v1", null, "chosen-model", null,
            null, null, true, false, false, false, true, null, default, default);
        var second = first with { Id = Guid.NewGuid(), Name = "Other" };
        SetField(page, "_profiles", new[] { first, second }); SetField(page, "_selectedProfile", first);
        SetField(page, "_status", new CSweet.Contracts.Setup.SetupStatusResponse(true, first.Id, null, []));
        Invoke(page, "RequestDeleteSelectedProvider");
        Assert.True((bool)typeof(LlmProviders).GetProperty("RequiresDefaultReplacement", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!);
        Assert.Null(typeof(LlmProviders).GetField("_replacementDefault", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
        await InvokeAsync(page, "DeleteSelectedProviderAsync");
        Assert.Null(typeof(LlmProviders).GetField("_actionMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RowDeleteRequiresConfirmationAndOnlyRemovesTheRequestedProfile(bool deletingDefault)
    {
        var current = new LlmProviderProfileResponse(Guid.NewGuid(), "Current", LlmProviderType.Vllm, "http://localhost/v1",
            null, "chat", null, null, null, true, false, false, false, true, null, default, default);
        var target = current with { Id = Guid.NewGuid(), Name = "Offline", IsEnabled = deletingDefault };
        var deletes = new List<string>();
        var status = new SetupStatusResponse(true, deletingDefault ? target.Id : current.Id, null, []);
        using var http = new HttpClient(new CatalogHandler(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/setup/default-chat-provider")
            {
                var selection = await request.Content!.ReadFromJsonAsync<SetDefaultChatProviderRequest>(token);
                status = status with { DefaultChatProviderId = selection!.ProviderProfileId };
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new LlmProviderProfileActionResponse(true, null, "Saved")) };
            }
            if (request.Method == HttpMethod.Delete)
            {
                deletes.Add(path);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new LlmProviderProfileActionResponse(true, null, "Deleted")) };
            }
            return new(HttpStatusCode.OK)
            {
                Content = path switch
                {
                    "/api/setup/status" => JsonContent.Create(status),
                    "/api/llm-provider-profiles" => JsonContent.Create(new[] { current }),
                    "/api/llm-provider-profiles/usage/summary" => JsonContent.Create(new { providers = Array.Empty<object>() }),
                    _ => throw new InvalidOperationException(path)
                }
            };
        })) { BaseAddress = new Uri("http://localhost/") };
        var page = CreatePage(http);
        Invoke(page, "CloseDialog");
        SetField(page, "_profiles", new[] { current, target });
        SetField(page, "_selectedProfile", current);
        SetField(page, "_status", status);
        Invoke(page, "RequestDelete", target);
        Invoke(page, "CancelDelete");
        await InvokeAsync(page, "DeleteSelectedProviderAsync");
        Assert.Empty(deletes);

        Invoke(page, "RequestDelete", target);
        if (deletingDefault)
        {
            SetField(page, "_replacementDefault", current.Id);
            await InvokeAsync(page, "DeleteSelectedProviderAsync");
            Assert.Empty(deletes);
            await InvokeAsync(page, "SaveReplacementDefaultAsync");
            Assert.Equal(current.Id, status.DefaultChatProviderId);
            Assert.Empty(deletes);
        }
        await InvokeAsync(page, "DeleteSelectedProviderAsync");
        await InvokeAsync(page, "DeleteSelectedProviderAsync");
        Assert.Equal($"/api/llm-provider-profiles/{target.Id}", Assert.Single(deletes));
        Assert.Null(Field<string?>(page, "_pageError"));
        Assert.Equal(current.Id, Assert.Single(Field<IReadOnlyList<LlmProviderProfileResponse>>(page, "_profiles")).Id);
        Assert.Equal(current.Id, Field<Guid?>(page, "_defaultChoice"));
        Assert.False(Field<bool>(page, "_dialogOpen"));
    }

    [Fact]
    public async Task LastProviderDeleteShowsRejectionThenClosesBothDialogsAfterRetry()
    {
        var profile = new LlmProviderProfileResponse(Guid.NewGuid(), "Last", LlmProviderType.Vllm, "http://localhost/v1",
            null, "chat", null, null, null, true, false, false, false, true, null, default, default);
        var attempts = 0;
        using var http = new HttpClient(new CatalogHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                var accepted = ++attempts > 1;
                return Task.FromResult(new HttpResponseMessage(accepted ? HttpStatusCode.OK : HttpStatusCode.Conflict)
                    { Content = JsonContent.Create(new LlmProviderProfileActionResponse(accepted, null, accepted ? "Deleted" : "Try again")) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath == "/api/llm-provider-profiles"
                    ? JsonContent.Create(Array.Empty<LlmProviderProfileResponse>()) : JsonContent.Create(new { })
            });
        })) { BaseAddress = new Uri("http://localhost/") };
        var page = CreatePage(http);
        SetField(page, "_profiles", new[] { profile });
        SetField(page, "_selectedProfile", profile);
        SetField(page, "_status", new SetupStatusResponse(true, profile.Id, null, []));
        Invoke(page, "RequestDeleteSelectedProvider");
        await InvokeAsync(page, "DeleteSelectedProviderAsync");
        Assert.Equal("Try again", Field<string>(page, "_deleteError"));
        Assert.Equal(profile, Field<LlmProviderProfileResponse>(page, "_pendingDelete"));
        await InvokeAsync(page, "DeleteSelectedProviderAsync");
        Assert.Null(Field<string?>(page, "_pageError"));
        Assert.Empty(Field<IReadOnlyList<LlmProviderProfileResponse>>(page, "_profiles"));
        Assert.Null(Field<Guid?>(page, "_defaultChoice"));
        Assert.Null(Field<LlmProviderProfileResponse?>(page, "_pendingDelete"));
        Assert.False(Field<bool>(page, "_dialogOpen"));
    }

    [Fact]
    public async Task CatalogOffersEveryModelWithoutAutomaticallyChoosingTheFirst()
    {
        using var http = new HttpClient(new CatalogHandler((_, _) => Task.FromResult(Catalog("first", "second", "third"))))
            { BaseAddress = new Uri("http://localhost/") };
        var page = CreatePage(http);

        await InvokeAsync(page, "PreviewModelCatalogAsync");

        Assert.Equal(["first", "second", "third"], Models(page).Select(model => model.Id));
        Assert.Equal(string.Empty, Field<string>(page, "_defaultChatModel"));

        SetField(page, "_defaultChatModel", "second");
        await InvokeAsync(page, "PreviewModelCatalogAsync");
        Assert.Equal("second", Field<string>(page, "_defaultChatModel"));
    }

    [Fact]
    public async Task ConnectionChangeDiscardsModelsAndIgnoresAnOlderCatalogResponse()
    {
        var firstResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var http = new HttpClient(new CatalogHandler((_, _) =>
            ++calls == 1 ? firstResponse.Task : Task.FromResult(Catalog("current-model"))))
            { BaseAddress = new Uri("http://localhost/") };
        var page = CreatePage(http);

        var oldRequest = InvokeAsync(page, "PreviewModelCatalogAsync");
        Invoke(page, "OnBaseUrlChanged", "https://api.meta.ai/v1");
        Assert.Empty(Models(page));
        await InvokeAsync(page, "PreviewModelCatalogAsync");
        SetField(page, "_defaultChatModel", "current-model");

        firstResponse.SetResult(Catalog("outdated-model"));
        await oldRequest;

        Assert.Equal("current-model", Assert.Single(Models(page)).Id);
        Assert.Equal("current-model", Field<string>(page, "_defaultChatModel"));
        Invoke(page, "OnApiKeyChanged", "replacement-key");
        Assert.Empty(Models(page));
        Assert.Equal(string.Empty, Field<string>(page, "_defaultChatModel"));
    }

    [Fact]
    public async Task SavedProviderLoadsModelsUsingItsStoredCredentialsAndClearsUnavailableSelection()
    {
        var profile = new LlmProviderProfileResponse(Guid.NewGuid(), "Meta Muse", LlmProviderType.MetaMuse,
            "https://api.meta.ai/v1", "stored-secret", "removed-model", null, null, null,
            true, false, false, false, true, null, default, default);
        using var http = new HttpClient(new CatalogHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/api/llm-provider-profiles/{profile.Id}/models", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Catalog("available-model"));
        })) { BaseAddress = new Uri("http://localhost/") };
        var page = CreatePage(http);
        Invoke(page, "OpenDialog", profile);

        await InvokeAsync(page, "EnsureModelCatalogAsync");

        Assert.Equal("available-model", Assert.Single(Models(page)).Id);
        Assert.Equal(string.Empty, Field<string>(page, "_defaultChatModel"));
    }

    private static LlmProviders CreatePage(HttpClient http)
    {
        var page = TestLocalization.Inject(new LlmProviders());
        typeof(LlmProviders).GetProperty("LlmProviderApi", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(page, new LlmProviderApiClient(http));
        typeof(LlmProviders).GetProperty("SetupApi", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(page, new SetupApiClient(http));
        Invoke(page, "StartNewProvider");
        return page;
    }

    private static IReadOnlyList<ModelDescriptor> Models(LlmProviders page) =>
        Field<IReadOnlyList<ModelDescriptor>>(page, "_availableChatModels");

    private static T Field<T>(LlmProviders page, string name) =>
        (T)typeof(LlmProviders).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static void SetField(LlmProviders page, string name, object value) =>
        typeof(LlmProviders).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static object? Invoke(LlmProviders page, string method, params object[] args) =>
        typeof(LlmProviders).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, args);

    private static Task InvokeAsync(LlmProviders page, string method) => (Task)Invoke(page, method)!;

    private static HttpResponseMessage Catalog(params string[] models) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new PreviewModelCatalogResponse(true, null, null,
            models.Select(model => new ModelDescriptor(model, null)).ToArray()))
    };

    private sealed class CatalogHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
