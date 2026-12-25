using DotNet.Testcontainers.Containers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Authorization.EntityFrameworkCore;
using Modulus.Authorization.Workflow;
using Modulus.Core.Null;
using Modulus.Identity;
using Modulus.Identity.Abstractions;
using Modulus.Identity.EntityFrameworkCore;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Modulus.EFCore.Integration.Tests;

// The database row locks that keep a session limit and "one pending approval per document" true across replicas. SQLite
// serializes writers by itself, so only a real server shows whether the lock is taken.
public abstract class RowLockRaceTests : IAsyncLifetime
{
    protected abstract IDatabaseContainer Container { get; }

    protected abstract void Use(DbContextOptionsBuilder options, string connectionString);

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    // A database of its own: the container's default one already exists, so EnsureCreated would create no tables in it twice.
    private string Database(string name)
        => Container.GetConnectionString().Replace("Database=", $"Database={name}_", StringComparison.Ordinal);

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Concurrent_submits_of_one_document_add_one_pending_request()
    {
        var connection = Database("approvals");
        var replicas = Enumerable.Range(0, 8).Select(_ =>
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddEfCoreAuthorizationStores(o => Use(o, connection));
            return services.BuildServiceProvider();
        }).ToList();
        await using (var db = await replicas[0].GetRequiredService<IDbContextFactory<AuthorizationStoreDbContext>>().CreateDbContextAsync())
            await db.Database.EnsureCreatedAsync();
        var chain = await replicas[0].GetRequiredService<EfApprovalChainStore>().SaveAsync(
            new ApprovalChain(Guid.NewGuid(), "po", "PurchaseOrder", null, null, null, [new ApprovalStep("Manager", "po:approve")], true));
        var now = DateTimeOffset.UtcNow;

        for (var document = 0; document < 5; document++)
        {
            var id = $"PO-{document}";
            var added = await Task.WhenAll(replicas.Select(r => Task.Run(() => r.GetRequiredService<EfApprovalRequestStore>().TryAddAsync(
                new ApprovalRequest(Guid.NewGuid(), null, chain.Id, "PurchaseOrder", id, 10, null, null, Guid.NewGuid(), null,
                    chain.Steps, 0, ApprovalStatus.Pending, [], now, now, false, 1)))));

            added.Count(a => a).Should().Be(1, id);
        }

        foreach (var replica in replicas)
            await replica.DisposeAsync();
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task The_session_lock_makes_a_second_transaction_wait_for_the_first()
    {
        var builder = new DbContextOptionsBuilder();
        Use(builder, Database("sessions"));
        var user = new ModulusUser { Id = Guid.NewGuid(), UserName = "a", NormalizedUserName = "A" };
        await using var first = new ModulusIdentityDbContext(builder.Options, new NullCurrentTenant());
        await using var second = new ModulusIdentityDbContext(builder.Options, new NullCurrentTenant());
        await first.Database.EnsureCreatedAsync();
        first.Users.Add(user);
        await first.SaveChangesAsync();
        var sessionLock = SessionUserLock.For<ModulusUser>();

        await using var holding = await first.Database.BeginTransactionAsync();
        await sessionLock.AcquireAsync(first, user.Id, CancellationToken.None);
        await using var waiting = await second.Database.BeginTransactionAsync();
        var acquire = Task.Run(() => sessionLock.AcquireAsync(second, user.Id, CancellationToken.None));

        (await Task.WhenAny(acquire, Task.Delay(TimeSpan.FromSeconds(2)))).Should().NotBeSameAs(acquire, "the first holds the row");
        await holding.CommitAsync();
        await acquire.WaitAsync(TimeSpan.FromSeconds(20));
    }
}

public sealed class PostgreSqlRowLockRaceTests : RowLockRaceTests
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    protected override IDatabaseContainer Container => _container;

    protected override void Use(DbContextOptionsBuilder options, string connectionString) => options.UseNpgsql(connectionString);
}

public sealed class SqlServerRowLockRaceTests : RowLockRaceTests
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    protected override IDatabaseContainer Container => _container;

    protected override void Use(DbContextOptionsBuilder options, string connectionString) => options.UseSqlServer(connectionString);
}

// No EF Core 11 provider for MySQL yet.
#if !NET11_0_OR_GREATER
public sealed class MySqlRowLockRaceTests : RowLockRaceTests
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4").WithUsername("root").WithPassword("root").Build();

    protected override IDatabaseContainer Container => _container;

    protected override void Use(DbContextOptionsBuilder options, string connectionString) => options.UseMySQL(connectionString);
}
#endif
