using System.Reflection;
using System.Text.Json;

namespace Modulus.Cli.Services;

/// <summary>
/// Tells the developer when a newer <c>modulus</c> CLI is on NuGet. The check runs in the background while the command
/// runs, asks nuget.org at most once a day (the answer is cached in <c>~/.modulus/update-check.json</c>), and never
/// delays or fails a command. The notice is skipped for <c>--json</c>, <c>--quiet</c>, redirected output and CI, and it
/// can be turned off with <c>MODULUS_NO_UPDATE_CHECK=1</c>. Inside an app it also tells when newer framework packages
/// (<c>Synvro.Modulus.*</c>) exist than the ones the app references.
/// </summary>
internal static class CliUpdateNotifier
{
    private const string CliPackageId = "Synvro.Modulus.Cli";
    private const string FrameworkPackageId = "Synvro.Modulus.Core";

    /// <summary>Commands that report package versions themselves, or create the app, so the framework notice would repeat them.</summary>
    private static readonly HashSet<string> NoFrameworkNotice = new(StringComparer.Ordinal) { "app", "update", "outdated", "version" };

    /// <summary>What the background check found: the newest CLI and, inside an app, the newest framework and the app's version.</summary>
    internal sealed record Check(string? LatestCli, string? LatestFramework, string? AppFramework);
    private const string DisableVariable = "MODULUS_NO_UPDATE_CHECK";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan CheckBudget = TimeSpan.FromSeconds(1);

    /// <summary>The folder that holds the cached update check (<c>~/.modulus</c>); tests point it elsewhere.</summary>
    internal static string CacheRoot { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".modulus");

    private static string CachePath => Path.Combine(CacheRoot, "update-check.json");

    /// <summary>Starts the check, or returns a completed task with no result when it is switched off for this run.</summary>
    public static Task<Check?> Start(string[] args)
    {
        if (IsDisabled(args)) return Task.FromResult<Check?>(null);
        var directory = Environment.CurrentDirectory;
        var frameworkToo = args.Length > 0 && !NoFrameworkNotice.Contains(args[0]);
        return Task.Run(async () => (Check?)await RunAsync(directory, frameworkToo));
    }

    private static async Task<Check> RunAsync(string directory, bool frameworkToo)
    {
        // One after the other: both write the same cache file.
        var cli = await LatestVersionAsync();
        var appFramework = frameworkToo ? AppFrameworkVersion(directory) : null;
        var framework = appFramework is null ? null : await LatestFrameworkVersionAsync();
        return new Check(cli, framework, appFramework);
    }

    public static void Finish(Task<Check?> check, string[] args)
    {
        if (IsDisabled(args)) return;
        try
        {
            // Wait briefly for the check; a slow network must not hold up the command's exit.
            if (!check.Wait(CheckBudget) || check.Result is not { } result) return;
            foreach (var notice in new[]
                     {
                         BuildNotice(result.LatestCli, InstalledVersion()),
                         BuildFrameworkNotice(result.LatestFramework, result.AppFramework),
                     })
            {
                if (notice is null) continue;
                Spectre.Console.AnsiConsole.WriteLine();
                Spectre.Console.AnsiConsole.MarkupLine(notice);
            }
        }
        catch
        {
            // The notice is best effort.
        }
    }

    /// <summary>The notice for an app whose framework packages are older than the newest release, or null.</summary>
    internal static string? BuildFrameworkNotice(string? latest, string? app)
    {
        if (latest is null || app is null || !NuGetVersionService.IsNewer(latest, app)) return null;
        return
            $"[yellow]Newer Modulus framework packages are available:[/] [green]{latest}[/] [grey](this app uses {Spectre.Console.Markup.Escape(app)})[/]\n" +
            "[grey]Update with:[/] modulus update --framework-only [grey](see the changes first with modulus outdated)[/]";
    }

    /// <summary>The <c>Synvro.Modulus.*</c> version of the app around <paramref name="directory"/>, or null outside an app.</summary>
    private static string? AppFrameworkVersion(string directory)
    {
        try
        {
            return SolutionHelper.FindSolution(directory) is { } solution
                ? ProjectFileService.DetectCurrentFrameworkVersion(Path.GetDirectoryName(solution)!)
                : null;
        }
        catch
        {
            return null;
        }
    }

    internal static string? BuildNotice(string? latest, string? installed)
    {
        if (latest is null || installed is null || !NuGetVersionService.IsNewer(latest, installed)) return null;
        return
            $"[yellow]A new version of the Modulus CLI is available:[/] [green]{latest}[/] [grey](you have {installed})[/]\n" +
            $"[grey]Update with:[/] dotnet tool update -g {CliPackageId}";
    }

    private static bool IsDisabled(string[] args)
    {
        if (Environment.GetEnvironmentVariable(DisableVariable) is { Length: > 0 } flag && flag != "0") return true;
        if (Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci && ci != "false" && ci != "0") return true;
        if (Console.IsOutputRedirected) return true;
        if (Ux.Json || Ux.Quiet) return true;
        // "modulus version" reports the latest version itself.
        if (args is ["version", ..])
            return true;
        return args.Any(a => a is "--json" or "-q" or "--quiet");
    }

    /// <summary>The version of the running CLI, from its informational version (for example <c>1.5.2</c>).</summary>
    internal static string? InstalledVersion()
    {
        var info = typeof(CliUpdateNotifier).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info)) return null;
        // Drop build metadata such as "+<commit>" that the SDK appends.
        var plus = info.IndexOf('+');
        return plus >= 0 ? info[..plus] : info;
    }

    /// <summary>The latest stable version: from the cache when it is fresh, otherwise from nuget.org (and the cache is refreshed).</summary>
    internal static async Task<string?> LatestVersionAsync()
    {
        var cached = ReadCache();
        if (cached is { Latest.Length: > 0 } c && DateTimeOffset.UtcNow - c.CheckedAt < CacheLifetime)
            return c.Latest;

        var latest = await NuGetVersionService.GetLatestVersionAsync(CliPackageId);
        if (latest is not null)
            WriteCache(new Cache(DateTimeOffset.UtcNow, latest, cached?.Framework, cached?.FrameworkCheckedAt));
        return latest ?? (cached?.Latest is { Length: > 0 } known ? known : null);
    }

    /// <summary>The newest framework release (<c>Synvro.Modulus.Core</c>), from the same daily cache.</summary>
    internal static async Task<string?> LatestFrameworkVersionAsync()
    {
        var cached = ReadCache();
        if (cached is { Framework: { } f, FrameworkCheckedAt: { } at } && DateTimeOffset.UtcNow - at < CacheLifetime)
            return f;

        var latest = await NuGetVersionService.GetLatestVersionAsync(FrameworkPackageId);
        if (latest is not null)
        {
            var current = ReadCache();
            WriteCache(new Cache(current?.CheckedAt ?? DateTimeOffset.MinValue, current?.Latest ?? "", latest, DateTimeOffset.UtcNow));
        }

        return latest ?? cached?.Framework;
    }

    private sealed record Cache(DateTimeOffset CheckedAt, string Latest, string? Framework = null, DateTimeOffset? FrameworkCheckedAt = null);

    private static Cache? ReadCache()
    {
        try
        {
            return File.Exists(CachePath)
                ? JsonSerializer.Deserialize<Cache>(File.ReadAllText(CachePath))
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static void WriteCache(Cache cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(cache));
        }
        catch
        {
            // A read-only home folder only means the check runs again next time.
        }
    }
}
