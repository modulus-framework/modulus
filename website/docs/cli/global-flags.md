---
sidebar_position: 12
---

# Global Flags

The commands that create or change an app support these flags.

## Flags

| Flag | Short | Description |
|------|-------|-------------|
| `--dry-run` | | Preview changes without writing files |
| `--force` | | Overwrite existing files without prompting |
| `--verbose` | `-v` | Show detailed output |
| `--quiet` | `-q` | Only errors and the result line |
| `--json` | | No prompts and no console text; one JSON document for tools |
| `--help` | `-h` | The command's options and examples |

## Without a command

| Flag | Description |
|------|-------------|
| `-v`, `-V`, `--version` | CLI, framework and .NET versions (the same as [`modulus version`](version)) |
| `-h`, `--help` | The command list (the same as `modulus help`) |

## Aliases

| Alias | Command |
|-------|---------|
| `modulus new` | [`modulus app`](app) |
| `modulus ls` | [`modulus list`](list) |

## Mistyped options and commands

An option the command does not have, or an unknown command, is an error, so `--databse PostgreSQL` cannot silently create a SQLite app.
A mistyped command gets a "did you mean" suggestion. Before 3.6.0 unknown options were ignored.

## Output

A command that changes an app prints a result line, then the files it touched and what is left to do:

```
✓ Background jobs (Quartz)
  update  src/API/MyApp.Api/MyApp.Api.csproj (package reference)
  update  src/API/MyApp.Api/Configuration/FeatureServicesSetup.cs
  ! Inject IJobScheduler to enqueue, schedule or add recurring jobs.
```

`create` is a new file, `update` a changed one and `skip` one that already existed. A console that cannot draw Unicode gets ASCII symbols.

## Examples

```bash
# Preview what would be generated
modulus generate-crud Product --module Catalog --dry-run

# Force overwrite without prompts
modulus add-module Catalog --force

# Verbose output for debugging
modulus app MyApp --verbose

# Quiet mode (errors only)
modulus migrate update --quiet
```
