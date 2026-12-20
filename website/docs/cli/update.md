---
sidebar_position: 13
---

# modulus update

Updates packages to their latest versions with backup and rollback support.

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
│  4. Update .csproj / Directory.Packages.props           │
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
Microsoft.EntityFrameworkCore     10.0.9     10.0.11    Minor
Synvro.Modulus.Core           1.3.0      1.4.0      Minor

Update 2 package(s)? [y/N]: y

> Updating packages...
  ✓ Microsoft.EntityFrameworkCore 10.0.9 → 10.0.11
  ✓ Synvro.Modulus.Core 1.3.0 → 1.4.0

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

# Update framework packages only
modulus update --framework-only

# Update with confirmation prompts
modulus update

# Update without prompts
modulus update --force
```

## See Also

- [`outdated`](outdated) — Check for available updates
- [`doctor`](doctor) — Check environment health
