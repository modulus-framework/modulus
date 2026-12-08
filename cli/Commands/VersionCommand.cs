using System.ComponentModel;
using System.Runtime.InteropServices;
using Modulus.Cli.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Modulus.Cli.Commands;

/// <summary>
/// <c>modulus version</c> (also <c>modulus --version</c>): the installed CLI, the framework version new apps reference, the .NET runtime,
/// and whether NuGet has a newer CLI (skipped with <c>--offline</c>).
/// </summary>
internal sealed class VersionCommand : Command<VersionCommand.Settings>
{
    internal sealed class Settings : ModulusSettings
    {
        [Description("Do not ask NuGet for the latest version.")]
        [CommandOption("--offline")]
        [DefaultValue(false)]
        public bool Offline { get; init; }
    }

    public override int Execute(CommandContext ctx, Settings s)
    {
        s.Apply();
        return CommandRunner.Run(() =>
        {
            var installed = CliInfo.Version;
            string? latest = null;
            if (!s.Offline)
            {
                try
                {
                    var check = Task.Run(CliUpdateNotifier.LatestVersionAsync);
                    latest = check.Wait(TimeSpan.FromSeconds(5)) ? check.Result : null;
                }
                catch (AggregateException)
                {
                    // Offline or NuGet unreachable: the version is still shown.
                }
            }

            var updateAvailable = latest is not null && NuGetVersionService.IsNewer(latest, installed);
            Ux.Result = new
            {
                cli = installed,
                framework = FrameworkVersion.Current,
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                latest,
                updateAvailable,
            };

            if (Ux.Quiet)
                return 0;

            var grid = new Grid().AddColumn(new GridColumn().PadRight(4)).AddColumn();
            grid.AddRow("[grey]Modulus CLI[/]", $"[cyan]{Markup.Escape(installed)}[/]");
            grid.AddRow("[grey]Framework packages[/]", $"{Markup.Escape(FrameworkVersion.Current)} [grey](new apps reference this version)[/]");
            grid.AddRow("[grey].NET runtime[/]", Markup.Escape(RuntimeInformation.FrameworkDescription));
            grid.AddRow("[grey]OS[/]", Markup.Escape(RuntimeInformation.OSDescription));
            if (s.Offline)
                grid.AddRow("[grey]Latest on NuGet[/]", "[grey]not checked (--offline)[/]");
            else if (latest is null)
                grid.AddRow("[grey]Latest on NuGet[/]", "[grey]unknown (NuGet could not be reached)[/]");
            else
                grid.AddRow("[grey]Latest on NuGet[/]", updateAvailable
                    ? $"[yellow]{Markup.Escape(latest)}[/] [grey]update with:[/] dotnet tool update -g {CliInfo.PackageId}"
                    : $"[green]{Markup.Escape(latest)}[/] [grey](up to date)[/]");
            AnsiConsole.Write(grid);
            return 0;
        });
    }
}
