---
sidebar_position: 2
---

# Central Package Management

The Modulus repository uses NuGet Central Package Management (CPM) for dependency version control. Apps made by `modulus app` do not: their
versions are in each `.csproj` and in `Directory.Build.props`.

## Directory.Packages.props

All package versions are defined in `Directory.Packages.props`:

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>

  <ItemGroup>
    <PackageVersion Include="Microsoft.EntityFrameworkCore" Version="10.0.16" />
    <PackageVersion Include="OpenIddict.AspNetCore" Version="7.7.2" />
    <PackageVersion Include="FluentValidation" Version="12.2.0" />
    <!-- ... -->
  </ItemGroup>
</Project>
```

## Usage in Projects

Projects reference packages without versions:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.EntityFrameworkCore" />
  <PackageReference Include="FluentValidation" />
</ItemGroup>
```

## Adding a New Package

1. Add `<PackageVersion>` in `Directory.Packages.props`
2. Add `<PackageReference>` in the project file

## Version Upgrades

1. Update `<PackageVersion>` in `Directory.Packages.props`
2. Build to verify compatibility
3. Run tests

## Key Dependencies

| Category | Package | Version |
|----------|---------|---------|
| **EF Core** | Microsoft.EntityFrameworkCore | 10.0.16 |
| **Identity** | OpenIddict.AspNetCore | 7.7.2 |
| **Validation** | FluentValidation | 12.2.0 |
| **Testing** | xunit | 2.9.3 |
| **Messaging** | RabbitMQ.Client | 7.2.2 |
| **Observability** | OpenTelemetry | 1.20.1 |

## See Also

- [Build System](build-system) — Compilation settings
