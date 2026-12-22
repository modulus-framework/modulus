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
