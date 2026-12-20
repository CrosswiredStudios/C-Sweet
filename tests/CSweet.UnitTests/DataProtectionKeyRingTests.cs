using CSweet.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CSweet.UnitTests;

public sealed class DataProtectionKeyRingTests
{
    [Fact]
    public void Bootstrap_AllowsIndependentHostsToReadProtectedDurablePayloads()
    {
        var databaseName = $"data-protection-{Guid.NewGuid():N}";
        var databaseRoot = new InMemoryDatabaseRoot();
        using var migrator = BuildHost(databaseName, databaseRoot);
        using var producer = BuildHost(databaseName, databaseRoot);
        using var consumer = BuildHost(databaseName, databaseRoot);

        using (var scope = migrator.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<CSweetDbContext>().Database.EnsureCreated();
            // The independent ASP.NET providers evaluate expiration against the system clock.
            CSweetDatabaseInitializer.EnsureDataProtectionKeyRing(scope.ServiceProvider);
            CSweetDatabaseInitializer.EnsureDataProtectionKeyRing(scope.ServiceProvider);
        }

        var producerProtector = producer.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("CSweet.AgentWorkInbox.Payload.v1");
        var consumerProtector = consumer.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("CSweet.AgentWorkInbox.Payload.v1");
        var protectedPayload = producerProtector.Protect("durable chat payload");

        Assert.Equal("durable chat payload", consumerProtector.Unprotect(protectedPayload));
        using var verificationScope = consumer.CreateScope();
        Assert.Single(verificationScope.ServiceProvider
            .GetRequiredService<CSweetDbContext>()
            .DataProtectionKeys);
    }

    [Fact]
    public void ExpiredBootstrapKeyIsRetainedWhenTheProviderRotates()
    {
        var name = $"data-protection-{Guid.NewGuid():N}";
        var root = new InMemoryDatabaseRoot();
        using var migrator = BuildHost(name, root);
        using var producer = BuildHost(name, root);
        using var consumer = BuildHost(name, root);
        using var scope = migrator.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CSweetDbContext>();
        db.Database.EnsureCreated();
        CSweetDatabaseInitializer.EnsureDataProtectionKeyRing(scope.ServiceProvider, DateTimeOffset.UtcNow.AddDays(-100));
        var expired = Assert.Single(db.DataProtectionKeys.AsNoTracking());

        const string purpose = "CSweet.AgentWorkInbox.Payload.v1";
        var payload = producer.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose).Protect("after rotation");
        Assert.Equal("after rotation", consumer.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose).Unprotect(payload));
        var keys = db.DataProtectionKeys.AsNoTracking().ToList();
        Assert.Equal(2, keys.Count);
        Assert.Contains(keys, key => key.Id == expired.Id && key.Xml == expired.Xml);
    }

    private static ServiceProvider BuildHost(string databaseName, InMemoryDatabaseRoot databaseRoot)
    {
        var services = new ServiceCollection();
        services.AddDbContext<CSweetDbContext>(options =>
            options.UseInMemoryDatabase(databaseName, databaseRoot));
        services.AddDataProtection()
            .SetApplicationName("CSweet")
            .PersistKeysToDbContext<CSweetDbContext>();
        return services.BuildServiceProvider();
    }
}
