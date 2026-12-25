using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Authorization.EntityFrameworkCore;
using Modulus.Authorization.Workflow;
using Modulus.Core.Abstractions;
using Xunit;

namespace Modulus.Authorization.EntityFrameworkCore.Tests;

[Trait("Category", "Unit")]
public sealed class ApprovalRequestRaceTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"modulus-approval-race-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }

    // Each provider stands for a replica: nothing in memory is shared, only the database.
    private ServiceProvider Replica()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEfCoreAuthorizationStores(o => o.UseSqlite($"Data Source={_databasePath}"));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Two_replicas_cannot_both_add_a_pending_request_for_one_document()
    {
        var replicas = Enumerable.Range(0, 6).Select(_ => Replica()).ToList();
        await using (var db = await replicas[0].GetRequiredService<IDbContextFactory<AuthorizationStoreDbContext>>().CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        var now = DateTimeOffset.UtcNow;
        ApprovalRequest Request() => new(
            Guid.NewGuid(), null, Guid.NewGuid(), "PurchaseOrder", "PO-1", 10, null, null, Guid.NewGuid(), null,
            [], 0, ApprovalStatus.Pending, [], now, now, false, 1);

        var added = await Task.WhenAll(replicas.Select(r =>
            Task.Run(() => r.GetRequiredService<EfApprovalRequestStore>().TryAddAsync(Request()))));

        added.Count(a => a).Should().Be(1);
        foreach (var replica in replicas)
            await replica.DisposeAsync();
    }
}
