---
sidebar_position: 6
---

# DbContext API

## ModuleDbContext

```csharp
public abstract class ModuleDbContext : DbContext
{
    protected string TablePrefix { get; } = "";
    protected ICurrentTenant? CurrentTenant { get; }
    protected ICurrentUser? CurrentUser { get; }
    protected IOutboxWriter? OutboxWriter { get; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 1. Apply entity configurations
        // 2. Apply table prefixing
        // 3. Apply soft-delete query filter
        // 4. Apply tenant query filter
        // 5. Apply PII encryption
    }

    // Once the whole model is configured, re-applies the soft-delete, tenant and organization filters, so
    // a module's own HasQueryFilter narrows them instead of replacing them. An override must call base.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder);

    public override async Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        // 1. Enqueue integration events to outbox
        // 2. Stamp audit fields (CreatedAt, UpdatedAt)
        // 3. Handle soft-delete conversions
        // 4. Call base.SaveChangesAsync()
    }
}
```

## AddModuleDatabase\<TContext\>

```csharp
public static IServiceCollection AddModuleDatabase<TContext>(
    this IServiceCollection services,
    Action<DbContextOptionsBuilder> configure)
    where TContext : ModuleDbContext
{
    // Registers DbContext with the provider configured in the lambda
    // Registers generic IRepository<T>
    // Exposes context as DbContext for TransactionBehavior
    // Registers the deferred-domain-event transaction interceptor
}

// Per-tenant variant: connection string resolved per scope
public static IServiceCollection AddModuleDatabase<TContext>(
    this IServiceCollection services,
    Func<IServiceProvider, string> resolveConnectionString,
    Action<DbContextOptionsBuilder, string>? configure = null)
    where TContext : ModuleDbContext;
```

## MigrateModulusDatabasesAsync

```csharp
public static async Task MigrateModulusDatabasesAsync(
    this IServiceProvider serviceProvider,
    DatabaseInitializationMode mode = DatabaseInitializationMode.Migrate,
    CancellationToken ct = default)
{
    // Resolves every DbContext (deduped by type)
    // Per module, through its own execution strategy:
    //   Migrate (default): apply migrations, throw if none
    //   MigrateOrCreate: migrate when migrations exist, else EnsureCreated
    //   EnsureCreated: snapshot only
}

// Per-tenant fan-out (migrator job / init container)
public static async Task MigrateModulusDatabasesForTenantsAsync(
    this IServiceProvider serviceProvider,
    DatabaseInitializationMode mode = DatabaseInitializationMode.Migrate,
    CancellationToken ct = default);
```

## See Also

- [Entity Framework](/docs/data/entity-framework) — EF Core integration
