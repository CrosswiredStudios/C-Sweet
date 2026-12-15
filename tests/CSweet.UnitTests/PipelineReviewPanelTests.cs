using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using CSweet.UI.Components.Projects;
using CSweet.WorkManagement.Contracts;

namespace CSweet.UnitTests;

public sealed class PipelineReviewPanelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnerResolvedAfterFirstRenderLoadsOneReviewWithoutManualRefresh(bool late)
    {
        var handler = new Responses(late);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") };
        var panel = new Panel(http);
        var first = panel.Load(false);
        Assert.Equal(0, handler.Reviews);
        await panel.Load(true);
        handler.Release.TrySetResult(true);
        await first;
        await panel.Load(true);
        Assert.Equal(1, handler.Reviews);
        Assert.True(panel.HasReview);
        await panel.Load(false);
        Assert.False(panel.HasReview);
        Assert.Equal(1, handler.Reviews);
    }

    private sealed class Panel : ProjectPipelinesPanel
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        public Panel(HttpClient http) =>
            typeof(ProjectPipelinesPanel).GetProperty("Http", Private)!.SetValue(this, http);
        public bool HasReview => typeof(ProjectPipelinesPanel).GetField("_packages", Private)!.GetValue(this) != null;
        public Task Load(bool owner)
        {
            Owner = owner;
            return OnParametersSetAsync();
        }
    }

    private sealed class Responses(bool late) : HttpMessageHandler
    {
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int reads;
        public int Reviews;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/packages", StringComparison.Ordinal))
            {
                Reviews++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                    { digest = "review", commits = new[] { "123bda00" }, packages = Array.Empty<object>() }) };
            }
            if (++reads == 1 && late) await Release.Task.WaitAsync(token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProjectPipelineSnapshot(Guid.NewGuid(), [],
                [new(Guid.NewGuid(), Guid.NewGuid(), "123bda00", "Task", "Failed", null, null, DateTimeOffset.UtcNow)],
                null, null, null, 1)) };
        }
    }
}
