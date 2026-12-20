---
sidebar_position: 15
---

# modulus outdated

Shows all packages with newer versions available on NuGet, new major versions included.

## Usage

```bash
modulus outdated [options]
```

## Options

| Option | Description | Default |
|--------|-------------|---------|
| `--framework-only` | Only check `Synvro.Modulus.*` packages | false |
| `-o, --output` | App root directory | Current directory |

## What It Does

1. Reads the package versions from every `.csproj`, `Directory.Build.props` and `Directory.Packages.props` file of the app
2. Queries NuGet V3 API for latest stable versions
3. Displays packages with available updates. `modulus update` applies third-party major updates only with `--major`

## Package Categories

| Category | Description |
|----------|-------------|
| **Framework** | `Synvro.Modulus.*` packages |
| **Third-party** | Microsoft, Rebus, Serilog, etc. |

## Example Output

A 5-column table (`Package` / `Current` / `Available` / `Type` / `Update`):

```
Package                          Current    Available  Type         Update
────────────────────────────────────────────────────────────────────────
Microsoft.EntityFrameworkCore     10.0.13    11.0.1     Third-party  Major
Synvro.Modulus.Core           3.2.0      3.2.1      Framework    Patch
```

## Examples

```bash
# Check all packages
modulus outdated

# Only check framework packages
modulus outdated --framework-only

# Check in a specific directory
modulus outdated --output /path/to/myapp
```

## See Also

- [`update`](update) — Apply available updates
- [`doctor`](doctor) — Check environment health
