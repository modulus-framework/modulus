using System.ComponentModel;
using Modulus.Cli.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Modulus.Cli.Commands;

/// <summary>
/// <c>modulus update</c> — updates NuGet package versions in the current
/// Modulus application. Checks for outdated packages, applies updates to every
/// file that names a version (<c>Directory.Packages.props</c>,
/// <c>Directory.Build.props</c> and <c>.csproj</c> files), and runs <c>dotnet restore</c> to verify the changes compile.
/// </summary>
internal sealed class UpdateCommand : Command<UpdateCommand.Settings>
{
    internal sealed class Settings : ModulusSettings
    {
        [Description("App root directory (default: current directory)")]
        [CommandOption("-o|--output")]
        public string? Output { get; init; }

        [Description("Only update Modulus.* framework packages")]
        [CommandOption("--framework-only")]
        public bool FrameworkOnly { get; init; }

        [Description("Also move third-party packages to a new major version (may need another .NET version or licence)")]
        [CommandOption("--major")]
        public bool Major { get; init; }
    }

    public override int Execute(CommandContext ctx, Settings s)
    {
        s.Apply();
        return CommandRunner.Run(async () =>
        {
            var start = Path.GetFullPath(s.Output ?? "./");

            // Verify we're inside a Modulus app.
            var inventory = ModuleDiscovery.Inventory(start);
            if (inventory is null)
            {
                Ux.Error("Not inside a Modulus application. No .slnx found.");
                return 1;
            }

            AnsiConsole.Write(new Rule("[cyan]Modulus update[/]") { Border = BoxBorder.Rounded });
            AnsiConsole.WriteLine();

            if (Ux.DryRun)
                Ux.Warning("DRY-RUN mode — no files will be modified.");

            // 1. The versions the app names, in any of its files.
            var currentVersions = ProjectFileService.ReadVersions(inventory.SolutionDir);

            // Filter to only Modulus.* packages if framework-only mode.
            var packagesToCheck = s.FrameworkOnly
                ? currentVersions.Where(kvp => ThirdPartyPackages.IsFrameworkPackage(kvp.Key))
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value)
                : currentVersions;

            if (packagesToCheck.Count == 0)
            {
                Ux.Warning("No package versions found in the project.");
                return 0;
            }

            // 2. Check for updates.
            Ux.Info($"Scanning {packagesToCheck.Count} packages for updates...");
            var updates = await Ux.StatusAsync("Checking NuGet for updates...", () =>
                NuGetVersionService.CheckUpdatesAsync(packagesToCheck, s.FrameworkOnly, s.Major));

            if (updates.Count == 0)
            {
                Ux.Success("All packages are already up to date.");
                return 0;
            }

            // 3. Display proposed changes.
            var table = new Table()
                .Border(TableBorder.Minimal)
                .AddColumn("[grey]Package[/]")
                .AddColumn("[grey]Current[/]")
                .AddColumn("[grey]Target[/]")
                .AddColumn("[grey]Update[/]");

            foreach (var update in updates)
            {
                var (updateLabel, updateColor) = update.UpdateType switch
                {
                    UpdateType.Major => ("Major", "red"),
                    UpdateType.Minor => ("Minor", "yellow"),
                    _ => ("Patch", "green"),
                };

                table.AddRow(
                    update.PackageId,
                    $"[grey]{update.CurrentVersion}[/]",
                    $"[bold]{update.LatestVersion}[/]",
                    $"[{updateColor}]{update.UpdateType}[/]");
            }

            AnsiConsole.Write(table);
            AnsiConsole.WriteLine();

            // 4. Check for major version bumps and warn.
            var majorUpdates = updates.Where(u => u.UpdateType == UpdateType.Major).ToList();
            if (majorUpdates.Count > 0)
            {
                Ux.Warning($"WARNING: {majorUpdates.Count} package(s) have MAJOR version bumps:");
                foreach (var u in majorUpdates)
                    AnsiConsole.MarkupLine($"  [red]•[/] {u.PackageId}: {u.CurrentVersion} → {u.LatestVersion}");
                AnsiConsole.MarkupLine("[grey]  Major updates may contain breaking changes. Review the release notes before upgrading.[/]");
                AnsiConsole.WriteLine();
            }

            // 5. Confirm (unless --force or --dry-run).
            if (!Ux.DryRun && !Ux.Force)
            {
                if (!Ux.Confirm("Apply these updates?", nonInteractiveDefault: false))
                {
                    Ux.Info("Update cancelled.");
                    return 0;
                }
            }

            // 6. Build the update map.
            var updateMap = updates.ToDictionary(u => u.PackageId, u => u.LatestVersion);

            // 7. Update every file that names one of the packages, backing each one up first.
            var changed = new List<string>();
            var changes = ProjectFileService.ApplyVersions(inventory.SolutionDir, updateMap, Ux.DryRun, file =>
            {
                ProjectFileService.BackupFile(file);
                changed.Add(file);
            });

            // A package named in several files (services, test projects) is one update.
            var updated = changes.Distinct().ToList();
            foreach (var change in updated)
                Ux.Success($"{change.PackageId}: {change.OldVersion} → {change.NewVersion}");

            if (changes.Count == 0)
                Ux.Info("No changes applied.");

            // 8. Run dotnet restore.
            if (!Ux.DryRun && changes.Count > 0)
            {
                Ux.Info("Running dotnet restore...");
                var exitCode = Ux.RunProcess("dotnet", "restore", inventory.SolutionDir, "would run dotnet restore");
                if (exitCode != 0)
                {
                    Ux.Error("dotnet restore failed. Rolling back changes...");
                    if (s.FrameworkOnly)
                        Ux.Info("The new framework packages may need newer third-party packages: run modulus update without --framework-only.");
                    foreach (var file in changed)
                        ProjectFileService.RestoreFromBackup(file);
                    return 1;
                }

                foreach (var file in changed)
                    ProjectFileService.DeleteBackup(file);
            }

            // 9. Summary.
            AnsiConsole.WriteLine();
            if (Ux.DryRun)
            {
                Ux.Info($"DRY-RUN complete. {updated.Count} package(s) would be updated.");
                AnsiConsole.MarkupLine("[grey]Run without[/] --dry-run [grey]to apply changes.[/]");
            }
            else
            {
                Ux.Success($"Updated {updated.Count} package(s) successfully.");
                if (changes.Count > 0)
                {
                    AnsiConsole.WriteLine();
                    AnsiConsole.MarkupLine("[grey]Run[/] dotnet build [grey]to verify the project compiles.[/]");
                }
            }

            return 0;
        });
    }
}
