---
sidebar_position: 2
---

# Module System

Modules are the fundamental building blocks of a Modulus application. Each module encapsulates a business domain with its own data, logic, and API surface.

## Module Declaration

```csharp
public sealed class CatalogModule : ModulusModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        // Register module-specific services
        services.AddModuleDatabase<CatalogDbContext>(options =>
            options.UseSqlite(config.GetConnectionString("Catalog")));
        services.AddMediatorHandlers(typeof(CatalogModule).Assembly);
    }
}
```

## Module Registration

Modules are registered **explicitly** in `Program.cs` — there is no
dependency-attribute discovery and no startup module. `AddModulus(configuration,
configure)` invokes a `ModulusBuilder` callback where each module is added in
order. **Registration order is authoritative**: it is the order in which every
lifecycle phase runs, so register a module *before* the modules that rely on its
services.

```csharp
// Program.cs
builder.Services.AddModulus(builder.Configuration, modules => modules
    .AddModule<IdentityModule>()
    .AddModule<CatalogModule>()
    .AddModule<OrdersModule>()
    .AddModule<InventoryModule>());
```

Services are then configured in three phases (each phase runs across **all**
modules, in registration order):

| Phase | Purpose | Example |
|-------|---------|---------|
| `PreConfigureServices` | Seed shared options/registries | Register permission definitions |
| `ConfigureServices` | Main service registration | Register DbContext, repositories, handlers |
| `PostConfigureServices` | Finalize after all modules registered | Freeze registries, build consolidated maps |

## Module Lifecycle

```
┌─────────────────────────────────────────────────────────────┐
│                    Application Startup                       │
├─────────────────────────────────────────────────────────────┤
│  1. Explicit registration (AddModulus callback)             │
│  2. PreConfigureServices (per module, in registration order)│
│  3. ConfigureServices (per module, in registration order)   │
│  4. PostConfigureServices (per module, in registration order)│
│  5. Host Build                                              │
│  6. InitializeAsync (per module, in registration order)     │
├─────────────────────────────────────────────────────────────┤
│                    Application Shutdown                      │
├─────────────────────────────────────────────────────────────┤
│  7. ShutdownAsync (per module, REVERSE registration order)  │
└─────────────────────────────────────────────────────────────┘
```

## Service Registration

Each module registers its own services in `ConfigureServices`:

```csharp
public override void ConfigureServices(IServiceCollection services, IConfiguration config)
{
    // Database
    services.AddModuleDatabase<CatalogDbContext>(options =>
        options.UseSqlite(config.GetConnectionString("Catalog")));

    // Unit of Work
    services.AddScoped<IUnitOfWork>(sp =>
        sp.GetRequiredService<CatalogDbContext>());

    // Mediator handlers
    services.AddMediatorHandlers(typeof(CatalogModule).Assembly);

    // Module-specific services
    services.AddScoped<IProductRepository, ProductRepository>();
}
```

### Decorating a service

`Modulus.Core` can wrap a service another module (or the framework) already registered. Call it from `PostConfigureServices`, once every module has registered:

```csharp
public override void PostConfigureServices(IServiceCollection services, IConfiguration config)
{
    // The decorator takes the inner service as a constructor argument; its other arguments come from DI.
    services.Decorate<IProductRepository, CachedProductRepository>();

    // A factory, when the wrapper needs more control.
    services.Decorate<IClock>((inner, sp) => new LoggingClock(inner, sp.GetRequiredService<ILogger<LoggingClock>>()));

    // Skips quietly when the service is not registered (returns false).
    services.TryDecorate<IAuditSink, BufferedAuditSink>();
}
```

- The decorator keeps the lifetime of the service it wraps (singleton, scoped or transient). Class, factory and instance registrations all work.
- Decorators stack: the last one registered is outermost.
- `Decorate` throws `InvalidOperationException` when the service is not registered; `TryDecorate` does not.
- Only closed types are supported, because `Modulus.Core` is AOT-compatible.

## Cross-Module Communication

Modules communicate through:

1. **Shared services** — register in an earlier module, consume from a later one (registration order guarantees the provider is configured first)
2. **Integration events** — Publish events that other modules subscribe to
3. **Shared kernel** — Common abstractions in `Modulus.Core`

```csharp
// Module A: a marker type per module, then the event (in its IntegrationEvents project)
public sealed class CatalogArea;

[IntegrationEvent<CatalogArea>]
public sealed record ProductCreatedIntegrationEvent(Guid ProductId, string Name)
    : IntegrationEventBase;

// Module B handles the event
public sealed class ProductCreatedHandler
    : IIntegrationEventHandler<ProductCreatedIntegrationEvent>
{
    public async Task HandleAsync(
        ProductCreatedIntegrationEvent @event, CancellationToken ct)
    {
        // React to product creation
    }
}
```

## See Also

- [Service Lifecycle](service-lifecycle) — Phase details
- [Clean Architecture](clean-architecture) — Per-module layer structure
