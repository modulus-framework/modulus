namespace Modulus.EntityFrameworkCore.Tests;

using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Core.Abstractions;
using Modulus.Core.Abstractions.Entities;
using Modulus.Core.Null;
using Modulus.Events;
using Xunit;

/// <summary>What a module configures after <c>base.OnModelCreating</c> must not remove tenant or soft-delete isolation.</summary>
[Trait("Category", "Unit")]
public sealed class ModuleFilterIsolationTests
{
    [Fact]
    public async Task A_modules_own_filter_narrows_the_tenant_and_soft_delete_filters()
    {
        var mine = Guid.NewGuid();
        await using var db = await Create();
        db.Add(new Filtered { Id = Guid.NewGuid(), TenantId = mine });
        db.Add(new Filtered { Id = Guid.NewGuid(), TenantId = mine, Hidden = true });
        db.Add(new Filtered { Id = Guid.NewGuid(), TenantId = mine, IsDeleted = true });
        db.Add(new Filtered { Id = Guid.NewGuid(), TenantId = Guid.NewGuid() });
        await db.SaveChangesAsync();

        db.Tenant.Set(mine);

        (await db.Set<Filtered>().CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task An_entity_first_mapped_after_base_is_isolated()
    {
        var mine = Guid.NewGuid();
        await using var db = await Create();
        db.Add(new Late { Id = Guid.NewGuid(), TenantId = mine });
        db.Add(new Late { Id = Guid.NewGuid(), TenantId = Guid.NewGuid() });
        await db.SaveChangesAsync();

        db.Tenant.Set(mine);

        (await db.Set<Late>().CountAsync()).Should().Be(1);
        db.Model.FindEntityType(typeof(Late))!.FindProperty(nameof(Late.TenantId))!.IsConcurrencyToken.Should().BeTrue();
    }

    [Fact]
    public async Task A_named_filter_on_a_late_entity_sits_beside_the_isolation_filter()
    {
        var mine = Guid.NewGuid();
        await using var db = await Create();
        db.Add(new Named { Id = Guid.NewGuid(), TenantId = mine });
        db.Add(new Named { Id = Guid.NewGuid(), TenantId = Guid.NewGuid() });
        await db.SaveChangesAsync();

        db.Tenant.Set(mine);

        (await db.Set<Named>().CountAsync()).Should().Be(1);
    }

    private static async Task<ProbeDb> Create()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var tenant = new MutableTenant();
        var db = new ProbeDb(new DbContextOptionsBuilder<ProbeDb>().UseSqlite(connection).Options,
            tenant, new NullCurrentUser(), new DomainEventDispatcher(services), services);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private sealed class Filtered : IHasTenantId, ISoftDelete
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public bool Hidden { get; set; }
        public bool IsDeleted { get; set; }
        public DateTime? DeletedAt { get; set; }
        public string? DeletedBy { get; set; }
    }

    private sealed class Late : IHasTenantId
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
    }

    private sealed class Named : IHasTenantId
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
    }

    private sealed class ProbeDb(
        DbContextOptions<ProbeDb> options, MutableTenant tenant, ICurrentUser user, DomainEventDispatcher dispatcher, IServiceProvider sp)
        : ModuleDbContext(options, tenant, user, dispatcher, sp)
    {
        public MutableTenant Tenant => tenant;

        protected override string TablePrefix => "p_";

        public DbSet<Filtered> Rows => Set<Filtered>();

        protected override void OnModelCreating(ModelBuilder mb)
        {
            base.OnModelCreating(mb);
            mb.Entity<Filtered>().HasQueryFilter(f => !f.Hidden);
            mb.Entity<Late>().HasKey(x => x.Id);
            mb.Entity<Named>().HasQueryFilter("visible", x => x.Id != Guid.Empty);
        }
    }

    private sealed class MutableTenant : ICurrentTenant
    {
        private Guid? _tenant;
        private bool _host = true;

        public void Set(Guid id)
        {
            _tenant = id;
            _host = false;
        }

        public Guid? TenantId => _tenant;
        public string? TenantSlug => null;
        public bool IsAvailable => _tenant is not null;
        public bool IsHost => _host;
        public IDisposable Change(TenantInfo? tenant) => throw new NotSupportedException();
    }
}
