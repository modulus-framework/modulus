---
sidebar_position: 13
---

# modulus update

Updates the app's packages with backup and rollback support: `Synvro.Modulus.*` to the latest release, third-party packages within their current major version.

## Usage

```bash
modulus update [options]
```

## Options

| Option | Description | Default |
|--------|-------------|---------|
| `--dry-run` | Preview changes without modifying files | false |
| `--force` | Skip confirmation prompts | false |
| `--framework-only` | Only update `Synvro.Modulus.*` packages | false |
| `--major` | Also move third-party packages to a new major version | false |
| `-o, --output` | App root directory | Current directory |

## What It Does

1. Scans your project for package references
2. Queries NuGet V3 API for latest stable versions; third-party packages stay within their current major version unless `--major` is given (a new major may need another .NET version or license)
3. Creates backups of modified files
4. Updates package versions in every file that names one: `.csproj`, `Directory.Build.props` and `Directory.Packages.props`
5. Runs `dotnet restore` to verify compatibility
6. Rolls back on restore failure (run `dotnet build` yourself to verify the result)

## Update Process

```
┌─────────────────────────────────────────────────────────┐
│  1. Scan packages                                       │
├─────────────────────────────────────────────────────────┤
│  2. Check for updates                                   │
├─────────────────────────────────────────────────────────┤
│  3. Create backups (*.bak files)                        │
├─────────────────────────────────────────────────────────┤
│  4. Update every file that names a version              │
├─────────────────────────────────────────────────────────┤
│  5. Run dotnet restore                                  │
├─────────────────────────────────────────────────────────┤
│  6. Roll back if restore fails (then `dotnet build`)     │
└─────────────────────────────────────────────────────────┘
```

## Backup and Rollback

- **Backups**: Creates `.bak` files before modifying
- **Rollback**: Restores from `.bak` if `dotnet restore` fails
- **Cleanup**: Removes `.bak` files after successful update

## Example Output

```
────────────────────────── Modulus update ──────────────────────────

> Scanning 27 packages for updates...

Package                          Current    Latest     Update
────────────────────────────────────────────────────────────────────
Microsoft.EntityFrameworkCore     10.0.13    10.0.16    Patch
Synvro.Modulus.Core           3.2.0      3.2.1      Patch

Update 2 package(s)? [y/N]: y

> Updating packages...
  ✓ Microsoft.EntityFrameworkCore 10.0.13 → 10.0.16
  ✓ Synvro.Modulus.Core 3.2.0 → 3.2.1

> Running dotnet restore...
  ✓ Restore successful

> Cleaning up backups...
  ✓ Done

✓ 2 package(s) updated successfully.
```

## Examples

```bash
# Preview changes without modifying files
modulus update --dry-run

# Update framework packages only (see the note below)
modulus update --framework-only

# Update with confirmation prompts
modulus update

# Update without prompts
modulus update --force
```

## Framework-only updates

A framework release can require newer third-party packages. With `--framework-only` the restore then fails (`NU1605`, package downgrade)
and the changes are rolled back. Run `modulus update` without the option.

## Upgrading to 3.6.0

```bash
dotnet tool update -g Synvro.Modulus.Cli
cd MyApp
modulus update
dotnet build
dotnet test
```

Then check what applies to the app. The [changelog](https://github.com/modulus-framework/modulus/blob/main/CHANGELOG.md) lists every fix.

| If you use | Do this |
|---|---|
| The CLI in scripts | An option a command does not have is now an error: remove it or correct it |
| The Messaging EF inbox with `EnableRetryOnFailure` (the default of the SQL Server, PostgreSQL and MySQL providers) | Replay the messages parked in `_error` with "does not support user-initiated transactions" |
| `Modulus.Sagas` or Rebus-delivered handlers in a multi-company app | Check the data they wrote: they ran with no company |
| The RabbitMQ transport and keep parked messages for replay or audit | Check them: a parked copy could carry another message's body |
| `HasQueryFilter` in a module to widen or remove the tenant filter | It only narrows now. Use the host context, or `IgnoreQueryFilters()` with `CrossTenantSql.Allow(reason)` |
| Authorization administration | An administrator can no longer widen their own access; another administrator has to make the change |
| The AI connector with a scope map | `Search` and `Calculate` now return only the records the caller's grants cover |
| The AI connector at all | Breaking: it follows the AI Platform's wire contract v1. Do the changelog's upgrade note, and upgrade the platform first |
| The Doris analytics sink | It could not load into a real Doris before. Replay the dead letters (`POST /analytics/dead-letters/replay`) |

## Upgrading to 3.5.0

```bash
dotnet tool update -g Synvro.Modulus.Cli
cd MyApp
modulus update
dotnet build
dotnet test
```

Then check what applies to the app:

| If you use | Do this |
|---|---|
| The EF Core messaging outbox (`Modulus.Messaging.Outbox.EntityFrameworkCore`) | Add a migration: the outbox table gains `Attempts`, `NextAttemptAt`, `PartitionKey`, `LastError` and an index |
| The Npgsql messaging outbox with `CreateSchema = false` | Run `OutboxSchemaScript()` before deploying |
| Encrypted messages that carry a tenant | Upgrade consumers first. To drain messages sealed by an earlier build, call `AcceptUnboundEncryptedTenant()` until the queues are empty, then remove it |
| `Modulus.Search` in a multi-company app | Index the documents again, each inside its company |
| `Modulus.Cryptography` | Configure both halves of the recipient key pair; a half-filled pair now stops the app at startup |

## Upgrading an app from 3.2.0

3.2.1 moves to dependencies without the published security advisories of 3.2.0. The 3.2.0 CLI cannot apply it, so update the CLI first:

```bash
dotnet tool update -g Synvro.Modulus.Cli
cd MyApp
modulus update
dotnet build
dotnet test
```

## See Also

- [`outdated`](outdated) — Check for available updates
- [`doctor`](doctor) — Check environment health
