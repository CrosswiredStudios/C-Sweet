using CSweet.ServiceDefaults;
using CSweet.Api.Setup;
using CSweet.Domain.Setup;
using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CSweet.UnitTests;

public sealed class BusinessRequestCancellationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledInstallationListRequestStopsAtGuardAndBusinessSaveCanStillPass(bool alreadyAborted)
    {
        await using var db = new CSweetDbContext(new DbContextOptionsBuilder<CSweetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.SystemConfigurations.Add(new SystemConfiguration { Id = Guid.NewGuid(), IsFirstRunComplete = true });
        await db.SaveChangesAsync();
        using var disconnect = new CancellationTokenSource();
        var entered = 0;
        var reached = new List<PathString>();
        var guard = new FirstRunSetupGuardMiddleware(http => { reached.Add(http.Request.Path); return Task.CompletedTask; });
        var boundary = new RequestAbortedMiddleware(async http =>
        {
            entered++;
            if (http.RequestAborted.CanBeCanceled) disconnect.Cancel();
            await guard.InvokeAsync(http, db);
        });
        var http = new DefaultHttpContext { RequestAborted = disconnect.Token };
        http.Request.Method = "GET";
        http.Request.Path = "/api/agents/installations";
        if (alreadyAborted) disconnect.Cancel();
        await boundary.InvokeAsync(http);
        Assert.Equal(alreadyAborted ? 0 : 1, entered);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, http.Response.StatusCode);
        Assert.Empty(reached);

        var retry = new DefaultHttpContext();
        retry.Request.Method = "POST";
        retry.Request.Path = "/api/business-onboarding/operations";
        await boundary.InvokeAsync(retry);
        Assert.Equal(StatusCodes.Status200OK, retry.Response.StatusCode);
        Assert.Equal(retry.Request.Path, Assert.Single(reached));
        Assert.Empty(db.OnboardingSteps);
    }

    [Fact]
    public async Task IndependentCancellationPropagatesWhileClientIsConnected()
    {
        using var timeout = new CancellationTokenSource();
        timeout.Cancel();
        var boundary = new RequestAbortedMiddleware(_ => Task.FromCanceled(timeout.Token));
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => boundary.InvokeAsync(new DefaultHttpContext()));
        Assert.Equal(timeout.Token, error.CancellationToken);
    }
}
