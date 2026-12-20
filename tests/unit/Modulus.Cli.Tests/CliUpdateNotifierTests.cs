using FluentAssertions;
using Modulus.Cli.Services;
using Xunit;

namespace Modulus.Cli.Tests;

[Trait("Category", "Unit")]
public sealed class CliUpdateNotifierTests
{
    [Fact]
    public void BuildNotice_names_both_versions_and_the_update_command_when_a_newer_version_exists()
    {
        var notice = CliUpdateNotifier.BuildNotice(latest: "1.5.2", installed: "1.5.1");

        notice.Should().NotBeNull();
        notice.Should().Contain("1.5.2").And.Contain("you have 1.5.1");
        notice.Should().Contain("dotnet tool update -g Synvro.Modulus.Cli");
    }

    [Theory]
    [InlineData("1.5.1", "1.5.1")]
    [InlineData("1.5.0", "1.5.1")]
    public void BuildNotice_is_silent_when_the_installed_version_is_current_or_newer(string latest, string installed)
    {
        CliUpdateNotifier.BuildNotice(latest, installed).Should().BeNull();
    }

    [Fact]
    public void BuildNotice_is_silent_when_either_version_is_unknown()
    {
        CliUpdateNotifier.BuildNotice(latest: null, installed: "1.5.1").Should().BeNull();
        CliUpdateNotifier.BuildNotice(latest: "1.5.2", installed: null).Should().BeNull();
    }

    [Fact]
    public async Task LatestVersionAsync_answers_from_a_fresh_cache_without_asking_nuget()
    {
        var root = Path.Combine(Path.GetTempPath(), "modulus-update-" + Guid.NewGuid().ToString("N"));
        var previous = CliUpdateNotifier.CacheRoot;
        try
        {
            CliUpdateNotifier.CacheRoot = root;
            Directory.CreateDirectory(root);
            var checkedAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O");
            await File.WriteAllTextAsync(Path.Combine(root, "update-check.json"),
                $$"""{"CheckedAt":"{{checkedAt}}","Latest":"9.9.9"}""");

            var latest = await CliUpdateNotifier.LatestVersionAsync();

            latest.Should().Be("9.9.9");
        }
        finally
        {
            CliUpdateNotifier.CacheRoot = previous;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void An_app_on_older_framework_packages_is_told_how_to_update()
    {
        var notice = CliUpdateNotifier.BuildFrameworkNotice(latest: "3.2.0", app: "3.1.0");

        notice.Should().Contain("3.2.0").And.Contain("this app uses 3.1.0").And.Contain("modulus update").And.NotContain("--framework-only");
    }

    [Theory]
    [InlineData("3.2.0", "3.2.0")]
    [InlineData("3.1.0", "3.2.0")]
    [InlineData(null, "3.1.0")]
    [InlineData("3.2.0", null)]
    public void No_framework_notice_when_the_app_is_current_or_unknown(string? latest, string? app)
        => CliUpdateNotifier.BuildFrameworkNotice(latest, app).Should().BeNull();

    [Fact]
    public async Task LatestFrameworkVersionAsync_answers_from_a_fresh_cache_and_keeps_the_cli_entry()
    {
        var root = Path.Combine(Path.GetTempPath(), "modulus-update-" + Guid.NewGuid().ToString("N"));
        var previous = CliUpdateNotifier.CacheRoot;
        try
        {
            CliUpdateNotifier.CacheRoot = root;
            Directory.CreateDirectory(root);
            var checkedAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O");
            await File.WriteAllTextAsync(Path.Combine(root, "update-check.json"),
                $$"""{"CheckedAt":"{{checkedAt}}","Latest":"9.9.9","Framework":"8.8.8","FrameworkCheckedAt":"{{checkedAt}}"}""");

            (await CliUpdateNotifier.LatestFrameworkVersionAsync()).Should().Be("8.8.8");
            (await CliUpdateNotifier.LatestVersionAsync()).Should().Be("9.9.9");
        }
        finally
        {
            CliUpdateNotifier.CacheRoot = previous;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
