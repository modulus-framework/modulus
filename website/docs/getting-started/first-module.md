---
sidebar_position: 3
---

# First Module

This guide walks you through creating a business module with CRUD operations.

## 1. Add a Module

```bash
modulus add-module Products
```

This creates five projects under `src/Modules/MyApp.Modules.Products/`:

| Layer | Project | Contains |
|-------|---------|----------|
| **Domain** | `.Domain` | Entity, `IRepository` |
| **IntegrationEvents** | `.IntegrationEvents` | The events other modules may subscribe to |
| **Application** | `.Application` | `IUnitOfWork`, commands/queries, DTOs |
| **Infrastructure** | `.Infrastructure` | `ProductsDbContext`, repository impl, module composition |
| **Presentation** | `.Presentation` | API endpoints |

## 2. Generate CRUD

```bash
modulus generate-crud Product --module Products
```

This generates:

- **Entity** (`Product`) — `AggregateRoot<Guid>` with a `Name`
- **Repository** interface (`IProductRepository`) and spec-based implementation
- **DTO** (`ProductDto` with `Id` + `Name`) under `Application/Dtos/`
- **Commands** (`CreateProductCommand`, …) + handlers using `IUnitOfWork.CommitAsync`
- **Queries** (`GetProductsQuery`, `GetProductByIdQuery`) + handlers
- **Integration Event** (`ProductCreatedIntegrationEvent`) under `IntegrationEvents/IntegrationEvents/`
- **API Endpoints** (REPR `Endpoint<>` classes with `RequireAuthorization()`)
- **DbContext mapping** (auto-wired `DbSet<Product>`)

## 3. Implement Business Logic

Edit the command handlers in `Application/`:

```csharp
public sealed class CreateProductHandler(
    IProductRepository repo,
    IUnitOfWork unitOfWork)
    : ICommandHandler<CreateProductCommand, Guid>
{
    public async Task<Guid> HandleAsync(
        CreateProductCommand command,
        CancellationToken ct)
    {
        var product = new Product { Name = command.Name };
        await repo.AddAsync(product, ct);
        await unitOfWork.CommitAsync(ct);
        return product.Id;
    }
}
```

## 4. Run Migrations

```bash
modulus migrate add InitialCreate
modulus migrate update
```

## 5. Test the API

Generated endpoints need a signed-in caller with the module's permission (the `Admin` role holds it), so get an
access token first. With `--auth openiddict`, see [Token server](../identity/openiddict).

```bash
# Create a product (the route is /api/{module}/{entities})
curl -X POST http://localhost:5180/api/products/products \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"name": "Widget"}'

# List products
curl http://localhost:5180/api/products/products -H "Authorization: Bearer $TOKEN"
```

## Module Lifecycle

Modules can hook into the application lifecycle:

```csharp
public sealed class ProductsModule : ModulusModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        services.AddModuleDatabase<ProductsDbContext>(options =>
            options.UseSqlite(config.GetConnectionString("Products")
                ?? "Data Source=products.db"));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<ProductsDbContext>());
        services.AddMediatorHandlers(typeof(IUnitOfWork).Assembly);
    }

    public override async Task InitializeAsync(
    ModuleContext context, CancellationToken cancellationToken = default)
    {
        // Run after host builds (seeding, migrations, etc.)
        var db = context.ServiceProvider.GetRequiredService<ProductsDbContext>();
        await db.Database.MigrateAsync();
    }

    public override async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        // Cleanup on graceful shutdown
    }
}
```

## Next Steps

- [Module System](../architecture/module-system) — Deep dive into module dependencies
- [Data Layer](../data/overview) — Database configuration and repositories
- [Messaging](../messaging/overview) — Event-driven communication
