using System.Reflection;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Mediator.Abstractions;
using Modulus.Mediator.Abstractions.Attributes;
using Modulus.Mediator.Behaviors;
using Xunit;

namespace Modulus.Mediator.Tests;

[Trait("Category", "Unit")]
public sealed class TransactionBehaviorTests
{
    // Default policy for the single-context tests below (wrap the one context).
    private static readonly TransactionRuntimeOptions TxOptions =
        new(TransactionMode.TouchedOrSingle);

    // ── Bypass / wiring tests (no database needed) ──────────────────

    [Fact]
    public async Task NoDbContextRegistered_CallsNextDirectly()
    {
        var sp = new ServiceCollection().BuildServiceProvider();
        var behavior = new TransactionBehavior<PlainCommand, string>(sp, TxOptions);
        var called = false;

        var result = await behavior.HandleAsync(
            new PlainCommand(),
            () => { called = true; return Task.FromResult("ok"); },
            default);

        result.Should().Be("ok");
        called.Should().BeTrue();
    }

    [Fact]
    public async Task QueryRequest_BypassesTransaction()
    {
        var services = new ServiceCollection();
        services.AddDbContext<TxDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        var sp = services.BuildServiceProvider();
        var behavior = new TransactionBehavior<PlainQuery, string>(sp, TxOptions);

        var result = await behavior.HandleAsync(
            new PlainQuery(),
            () => Task.FromResult("query-ok"),
            default);

        result.Should().Be("query-ok");
    }

    [Fact]
    public async Task SkipTransactionAttribute_BypassesTransaction()
    {
        var services = new ServiceCollection();
        services.AddDbContext<TxDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        var sp = services.BuildServiceProvider();
        var behavior = new TransactionBehavior<SkippedCommand, string>(sp, TxOptions);

        var result = await behavior.HandleAsync(
            new SkippedCommand(),
            () => Task.FromResult("skipped-ok"),
            default);

        result.Should().Be("skipped-ok");
    }

    [Fact]
    public async Task HandlerSucceeds_ReturnsResult()
    {
        using var fixture = new SqliteFixture();
        var sp = fixture.BuildScope();

        var behavior = new TransactionBehavior<PlainCommand, int>(sp, TxOptions);

        var result = await behavior.HandleAsync(
            new PlainCommand(),
            () => Task.FromResult(42),
            default);

        result.Should().Be(42);
    }

    [Fact]
    public async Task HandlerThrows_RethrowsOriginalException()
    {
        using var fixture = new SqliteFixture();
        var sp = fixture.BuildScope();
        var behavior = new TransactionBehavior<PlainCommand, int>(sp, TxOptions);

        var act = async () => await behavior.HandleAsync(
            new PlainCommand(),
            () => throw new InvalidOperationException("boom"),
            default);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("boom");
    }

    // ── Transactional semantics (SQLite) ────────────────────────────

    [Fact]
    public async Task HandlerSucceeds_ChangesAreCommitted()
    {
        using var fixture = new SqliteFixture();
        await fixture.CreateSchemaAsync();

        var sp = fixture.BuildScope();
        var behavior = new TransactionBehavior<PlainCommand, int>(sp, TxOptions);

        var result = await behavior.HandleAsync(
            new PlainCommand(),
            async () =>
            {
                var db = sp.GetRequiredService<TxDbContext>();
                db.Items.Add(new TxItem { Name = "A" });
                await db.SaveChangesAsync();
                return 1;
            },
            default);

        result.Should().Be(1);
        (await fixture.CountItemsAsync()).Should().Be(1);
    }

    [Fact]
    public async Task HandlerThrowsAfterSave_ChangesAreRolledBack()
    {
        using var fixture = new SqliteFixture();
        await fixture.CreateSchemaAsync();

        var sp = fixture.BuildScope();
        var behavior = new TransactionBehavior<PlainCommand, int>(sp, TxOptions);

        var act = async () => await behavior.HandleAsync(
            new PlainCommand(),
            async () =>
            {
                var db = sp.GetRequiredService<TxDbContext>();
                db.Items.Add(new TxItem { Name = "A" });
                await db.SaveChangesAsync();          // within ambient tx
                throw new InvalidOperationException("boom");
            },
            default);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await fixture.CountItemsAsync()).Should().Be(0, "the EF transaction should roll back the insert");
    }

    [Fact]
    public async Task A_context_already_in_a_transaction_is_left_to_whoever_opened_it()
    {
        // A command sent from a message consumer: the consume attempt holds the transaction.
        using var fixture = new SqliteFixture();
        await fixture.CreateSchemaAsync();
        var sp = fixture.BuildScope();
        var db = sp.GetRequiredService<TxDbContext>();
        await using var outer = await db.Database.BeginTransactionAsync();
        var behavior = new TransactionBehavior<PlainCommand, int>(sp, TxOptions);

        await behavior.HandleAsync(
            new PlainCommand(),
            async () =>
            {
                db.Items.Add(new TxItem { Name = "A" });
                return await db.SaveChangesAsync();
            },
            default);

        db.Database.CurrentTransaction.Should().BeSameAs(outer);
        await outer.RollbackAsync();
        (await fixture.CountItemsAsync()).Should().Be(0, "the outer owner decides whether the write is kept");
    }

    // ── Scoping policy (the P0-4 fix) ───────────────────────────────

    [Fact]
    public async Task MultipleContexts_NoAttribute_Default_Throws()
    {
        // Two registered contexts + no [Transactional] + TouchedOrSingle:
        // fail fast so the missing intent is fixed instead of silently
        // running without a transaction.
        using var fixture = new SqliteFixture();
        var sp = fixture.BuildScope();
        // Register a second DbContext type so GetServices<DbContext>() yields >1.
        var services = new ServiceCollection();
        services.AddDbContext<TxDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        services.AddDbContext<SecondDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        services.AddScoped<DbContext>(s => s.GetRequiredService<TxDbContext>());
        services.AddScoped<DbContext>(s => s.GetRequiredService<SecondDbContext>());
        var multi = services.BuildServiceProvider().CreateScope().ServiceProvider;

        var behavior = new TransactionBehavior<PlainCommand, int>(multi, TxOptions);

        var act = async () => await behavior.HandleAsync(
            new PlainCommand(), () => Task.FromResult(7), default);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ambiguous transaction scope*");
    }

    [Fact]
    public async Task AllContextsMode_WrapsEveryContext_Commits()
    {
        // Opting into AllContexts restores the fan-out: with a real schema the
        // handler's insert commits across the wrapped context.
        using var fixture = new SqliteFixture();
        await fixture.CreateSchemaAsync();
        var sp = fixture.BuildScope();

        var behavior = new TransactionBehavior<PlainCommand, int>(
            sp, new TransactionRuntimeOptions(TransactionMode.AllContexts));

        await behavior.HandleAsync(
            new PlainCommand(),
            async () =>
            {
                var db = sp.GetRequiredService<TxDbContext>();
                db.Items.Add(new TxItem { Name = "A" });
                await db.SaveChangesAsync();
                return 1;
            },
            default);

        (await fixture.CountItemsAsync()).Should().Be(1);
    }

    // ── Fixture: shared-cache in-memory SQLite so multiple DbContext
    //    instances (one per scope) see the same database. ────────────
    private sealed class SqliteFixture : IDisposable
    {
        private readonly string _datasource = "tx-" + Guid.NewGuid().ToString("N");
        private readonly SqliteConnection _keepAlive;
        private readonly ServiceProvider _root;

        public SqliteFixture()
        {
            // Keep one connection open so the in-memory DB persists for the
            // lifetime of the fixture. Other contexts connect via the shared
            // cache so they see committed data.
            _keepAlive = new SqliteConnection(
                $"DataSource={_datasource};Mode=Memory;Cache=Shared");
            _keepAlive.Open();

            var services = new ServiceCollection();
            services.AddDbContext<TxDbContext>(o =>
                o.UseSqlite($"DataSource={_datasource};Mode=Memory;Cache=Shared"));
            // Mirror AddModuleDatabase: register also as DbContext so that
            // TransactionBehavior can discover the context.
            services.AddScoped<DbContext>(sp => sp.GetRequiredService<TxDbContext>());
            services.AddLogging();
            _root = services.BuildServiceProvider();
        }

        public IServiceProvider BuildScope()
            => _root.CreateScope().ServiceProvider;

        public async Task CreateSchemaAsync()
        {
            using var scope = _root.CreateScope();
            await scope.ServiceProvider
                .GetRequiredService<TxDbContext>()
                .Database.EnsureCreatedAsync();
        }

        public async Task<int> CountItemsAsync()
        {
            using var scope = _root.CreateScope();
            return await scope.ServiceProvider
                .GetRequiredService<TxDbContext>()
                .Items.CountAsync();
        }

        public void Dispose()
        {
            _root.Dispose();
            _keepAlive.Dispose();
        }
    }

    // ── Test doubles ────────────────────────────────────────────────
    public sealed class TxDbContext(DbContextOptions<TxDbContext> options) : DbContext(options)
    {
        public DbSet<TxItem> Items => Set<TxItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<TxItem>().HasKey(x => x.Id);
    }

    public sealed class SecondDbContext(DbContextOptions<SecondDbContext> options) : DbContext(options)
    {
        public DbSet<TxItem> Rows => Set<TxItem>();
    }

    public sealed class TxItem
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public sealed record PlainCommand : ICommand<int>;

    public sealed record PlainQuery : IQuery<string>;

    [SkipTransaction]
    public sealed record SkippedCommand : ICommand<string>;
}
