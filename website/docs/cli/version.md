---
sidebar_position: 13
---

# modulus version

Shows the installed CLI version, the framework version new apps reference, the .NET runtime, and whether NuGet has a newer CLI.

## Usage

```bash
modulus version [--offline]
modulus --version
modulus -v
```

`--offline` skips the NuGet check. `--json` prints the same as one JSON document.

## Example

```
Modulus CLI           3.2.0
Framework packages    3.2.0 (new apps reference this version)
.NET runtime          .NET 10.0.14
OS                    Ubuntu 24.04
Latest on NuGet       3.2.0 (up to date)
```

Every other command starts with a `Modulus CLI 3.2.0` line, so a log shows which version ran it.

## Update notices

Any command ends with a notice when a newer CLI is on NuGet:

```
A new version of the Modulus CLI is available: 3.3.0 (you have 3.2.0)
Update with: dotnet tool update -g Synvro.Modulus.Cli
```

Inside an app, it also tells you when newer framework packages exist than the app uses:

```
Newer Modulus framework packages are available: 3.3.0 (this app uses 3.2.0)
Update with: modulus update --framework-only (see the changes first with modulus outdated)
```

NuGet is asked at most once a day, in the background; a command is never slowed down. The notices are off in CI, with `--json`
or `-q`, when output is redirected, and with `MODULUS_NO_UPDATE_CHECK=1`.
