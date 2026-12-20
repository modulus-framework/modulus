# modulus add-tenant-lifecycle

Adds the tenant data lifecycle to a multi-tenant API app: exports of a company's data, offboarding, legal holds and retention.

```bash
modulus add-tenant-lifecycle
```

The command needs an app generated with multi-tenancy (`modulus app --multi-tenancy --auth openiddict`). An app without it is refused, because the lifecycle acts on companies.

## What it adds

- **A store module**, `src/Modules/{App}.Modules.TenantLifecycle/{App}.Modules.TenantLifecycle.Infrastructure`: the host database context that keeps lifecycle operations, legal holds and pending deletions. It belongs to the host, not to any company.
- **Host wiring**: the module registration, file storage (only when the host has none), `AddTenantLifecycle`, the export endpoints (`MapModulusTenantLifecycle`), and the `tenant-data:export` grant for the administrator roles (`Authorization:AdministratorRoles`, default `Admin`), also added to `CompanyProvisioning:Grants:Admin` so new companies get it.
- **Settings**: the `TenantLifecycle` connection string.
- **A tenant data handler per module with entities** (`{Module}TenantDataHandler`: export, count and delete over the module's context), registered in the host.
- **Tests**: the export endpoints are closed to anonymous and to callers without the permission, an export runs end to end, and each handler sees only one company's rows.

Running it again adds only what is missing and overwrites nothing.

## Before exports work

Two secrets must be set in the environment or user secrets, never in `appsettings.json`:

- `TenantLifecycle:ExportEncryptionKey`: 32 random bytes, base64.
- `TenantLifecycle:CertificateSigningKey`: at least 32 random bytes, base64.

Until they are set, export requests are refused with 503.

## Data added later

Modules without entities get no handler. After adding entities with `generate-crud`, run the command again for a module that had none; add an entity to an existing handler by hand. Data kept outside a module's context needs its own `ITenantDataHandler`, registered with `AddHandler`.
