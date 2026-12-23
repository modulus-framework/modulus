using System.Diagnostics;
using System.Text;
using FluentAssertions;
using Xunit;

namespace Modulus.Cli.Integration.Tests;

/// <summary>
/// H15 — the highest-value missing test in the repo: nothing anywhere
/// verified that a solution scaffolded by <c>modulus app</c> actually
/// compiles. <c>Modulus.Cli.Tests</c> has 269 tests, none of which shell out
/// to <c>dotnet</c>; every assertion is against generated text. This test
/// packs the framework, builds the CLI, runs it end-to-end against a fresh
/// local NuGet feed, then builds the app it scaffolds -- the same sequence a
/// new user follows from the README.
///
/// Slow (multi-minute: packs 40+ projects) and needs network access for the
/// generated app's non-Modulus package restore, so this runs in CI's
/// `integration` job (`Category=Integration`), not the fast `Category=Unit`
/// suite used for local iteration.
/// </summary>
[Trait("Category", "Integration")]
public sealed class CliScaffoldBuildTests
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task ModulusApp_ScaffoldedSolution_BuildsSuccessfully()
    {
        var repoRoot = FindRepoRoot();
        var work = Directory.CreateTempSubdirectory("modulus-cli-e2e-");
        try
        {
            var nupkgDir = Path.Combine(work.FullName, "nupkg");
            var cliBinDir = Path.Combine(work.FullName, "cli-bin");
            var outputDir = Path.Combine(work.FullName, "output");
            // The packed version number does not change between runs, so a machine-wide package cache would serve the
            // Modulus.* packages of an earlier pack (and hide every framework change since). The generated
            // app restores into its own cache instead.
            var isolatedCache = new Dictionary<string, string>
            {
                ["NUGET_PACKAGES"] = Path.Combine(work.FullName, "packages"),
                // The generated app builds in its own folder; a shared redirected output folder would collide between apps.
                ["ArtifactsPath"] = string.Empty,
            };
            Directory.CreateDirectory(nupkgDir);
            Directory.CreateDirectory(outputDir);

            // Generated apps target net10.0, so only that target is packed (two targets double the time).
            // 1. Pack every Modulus.* package into a throwaway
            // local feed. CI's `integration` job does not receive the
            // `build` job's packed artifacts (separate jobs, no shared
            // artifact download), so this test must produce its own.
            await RunAsync(
                "dotnet",
                $"pack \"{Path.Combine(repoRoot, "modulus.slnx")}\" -c Release -o \"{nupkgDir}\" --nologo -p:ModulusTargetFrameworks=net10.0",
                repoRoot);

            // 2. Build the CLI itself.
            await RunAsync(
                "dotnet",
                $"build \"{Path.Combine(repoRoot, "cli", "Modulus.Cli.csproj")}\" -c Release -o \"{cliBinDir}\" --nologo",
                repoRoot);
            var cliDll = Path.Combine(cliBinDir, "Modulus.Cli.dll");
            File.Exists(cliDll).Should().BeTrue($"the CLI build should have produced {cliDll}");

            // 3. Scaffold a fresh app, pointed at the local feed.
            // --with-example includes the example Catalog module so this
            // exercises real generated 4-layer module code, not just the
            // bare host. --auth none avoids OpenIddict cert/seed complexity
            // for this first smoke test.
            var scaffoldArgs = string.Join(' ',
                "app", "TestApp",
                "--with-example",
                "--database", "SQLite",
                "--auth", "none",
                "--message-broker", "none",
                "--caching", "inmemory",
                "--storage", "local",
                "--signalr", "none",
                "--migration-engine", "efcore",
                "--package-source", $"\"{nupkgDir}\"",
                "-o", $"\"{outputDir}\"");
            await RunAsync("dotnet", $"\"{cliDll}\" {scaffoldArgs}", work.FullName, isolatedCache);

            var appSlnx = Path.Combine(outputDir, "TestApp", "TestApp.slnx");
            File.Exists(appSlnx).Should().BeTrue($"the CLI should have scaffolded {appSlnx}");

            // 4. Build what the CLI generated. This is the actual claim
            // under test: "modulus app gives you a working solution."
            await RunAsync("dotnet", $"build \"{appSlnx}\" -c Release --nologo", Path.Combine(outputDir, "TestApp"), isolatedCache);
        }
        finally
        {
            try { work.Delete(recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(SourceDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "modulus.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate modulus.slnx by walking up from {AppContext.BaseDirectory}");
    }

    [Fact]
    public async Task ModulusApp_ScaffoldedWithOpenIddict_BuildsAndItsTestsPass()
    {
        var repoRoot = FindRepoRoot();
        var work = Directory.CreateTempSubdirectory("modulus-cli-oidc-");
        try
        {
            var nupkgDir = Path.Combine(work.FullName, "nupkg");
            var cliBinDir = Path.Combine(work.FullName, "cli-bin");
            var outputDir = Path.Combine(work.FullName, "output");
            var isolatedCache = new Dictionary<string, string>
            {
                ["NUGET_PACKAGES"] = Path.Combine(work.FullName, "packages"),
                ["ArtifactsPath"] = string.Empty,
            };
            Directory.CreateDirectory(nupkgDir);
            Directory.CreateDirectory(outputDir);

            // 1. Pack every Modulus.* package into a local feed of this test run.
            await RunAsync(
                "dotnet",
                $"pack \"{Path.Combine(repoRoot, "modulus.slnx")}\" -c Release -o \"{nupkgDir}\" --nologo -p:ModulusTargetFrameworks=net10.0",
                repoRoot);

            // 2. Build the CLI.
            await RunAsync(
                "dotnet",
                $"build \"{Path.Combine(repoRoot, "cli", "Modulus.Cli.csproj")}\" -c Release -o \"{cliBinDir}\" --nologo",
                repoRoot);
            var cliDll = Path.Combine(cliBinDir, "Modulus.Cli.dll");
            File.Exists(cliDll).Should().BeTrue($"the CLI build should have produced {cliDll}");

            // 3. Scaffold an API with the local OpenIddict token server (the identity module, seeding and the token endpoint).
            var scaffoldArgs = string.Join(' ',
                "app", "TestOidc",
                "--database", "SQLite",
                "--auth", "openiddict",
                "--message-broker", "none",
                "--caching", "inmemory",
                "--storage", "local",
                "--signalr", "none",
                "--migration-engine", "efcore",
                "--package-source", $"\"{nupkgDir}\"",
                "-o", $"\"{outputDir}\"");
            await RunAsync("dotnet", $"\"{cliDll}\" {scaffoldArgs}", work.FullName, isolatedCache);

            var appSlnx = Path.Combine(outputDir, "TestOidc", "TestOidc.slnx");
            File.Exists(appSlnx).Should().BeTrue($"the CLI should have scaffolded {appSlnx}");

            // 4. Build the generated solution, then run its tests: the sign-in, the token endpoint and the generated tests.
            await RunAsync("dotnet", $"build \"{appSlnx}\" -c Release --nologo", Path.Combine(outputDir, "TestOidc"), isolatedCache);
            await RunAsync("dotnet", $"test \"{appSlnx}\" -c Release --no-build --nologo", Path.Combine(outputDir, "TestOidc"), isolatedCache);
        }
        finally
        {
            try { work.Delete(recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private static async Task RunAsync(
        string fileName, string arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment = null)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // A build server left behind would keep the output pipes open, so the wait below would never end; MSBuild paths
        // inherited from this test run would point a child at another SDK than its global.json names.
        foreach (var name in new[] { "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "DOTNET_HOST_PATH" })
            psi.Environment.Remove(name);
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        psi.Environment["UseSharedCompilation"] = "false";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            psi.Environment[name] = value;

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        process.Start();
        process.StandardInput.Close(); // never let a stray prompt block the pipeline
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var cts = new CancellationTokenSource(ProcessTimeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best-effort */ }
            throw new TimeoutException(
                $"'{fileName} {arguments}' in {workingDirectory} did not exit within {ProcessTimeout}.\n" +
                $"--- stdout ---\n{stdout}\n--- stderr ---\n{stderr}");
        }

        process.ExitCode.Should().Be(0,
            $"'{fileName} {arguments}' in {workingDirectory} should succeed.\n" +
            $"--- stdout ---\n{stdout}\n--- stderr ---\n{stderr}");
    }

    // The repository is found from this source file, not the build output, which can live outside the repository.
    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string source = "") => Path.GetDirectoryName(source)!;

}

