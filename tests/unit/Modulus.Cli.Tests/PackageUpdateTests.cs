using FluentAssertions;
using Modulus.Cli.Services;
using Xunit;

namespace Modulus.Cli.Tests;

/// <summary><c>modulus update</c>: which version it picks, and that it reaches every file that names one.</summary>
[Trait("Category", "Unit")]
[Collection(UxStateCollection.Name)]
public sealed class PackageUpdateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modulus-update-" + Guid.NewGuid().ToString("N"));

    public PackageUpdateTests() => Directory.CreateDirectory(Path.Combine(_dir, "src", "Api"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_third_party_update_stays_within_the_current_major()
    {
        string[] versions = ["10.0.13", "10.0.16", "11.0.1", "12.0.0-preview.1"];

        NuGetVersionService.PickLatest(versions, withinMajorOf: "10.0.13").Should().Be("10.0.16");
        NuGetVersionService.PickLatest(versions, withinMajorOf: null).Should().Be("11.0.1");
        NuGetVersionService.PickLatest(versions, withinMajorOf: "9.0.0").Should().BeNull();
    }

    [Fact]
    public void Versions_are_read_and_written_in_project_files_and_build_props_even_beside_a_central_file()
    {
        File.WriteAllText(Path.Combine(_dir, "Directory.Packages.props"), "<Project />");
        var buildProps = Path.Combine(_dir, "Directory.Build.props");
        File.WriteAllText(buildProps, "<Project>\n  <!-- keep me -->\n  <ItemGroup>\n    <PackageReference Include=\"System.Formats.Cbor\" Version=\"10.0.15\" />\n  </ItemGroup>\n</Project>\n");
        var csproj = Path.Combine(_dir, "src", "Api", "Api.csproj");
        File.WriteAllText(csproj, "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Synvro.Modulus.Core\" Version=\"3.2.0\" />\n    <PackageReference Include=\"Pinned\" Version=\"$(PinnedVersion)\" />\n  </ItemGroup>\n</Project>\n");

        var current = ProjectFileService.ReadVersions(_dir);
        current.Should().Contain("System.Formats.Cbor", "10.0.15").And.Contain("Synvro.Modulus.Core", "3.2.0").And.NotContainKey("Pinned");

        var changes = ProjectFileService.ApplyVersions(_dir, new Dictionary<string, string>
        {
            ["System.Formats.Cbor"] = "10.0.16",
            ["Synvro.Modulus.Core"] = "3.2.1",
        });

        changes.Should().HaveCount(2);
        File.ReadAllText(buildProps).Should().Contain("Version=\"10.0.16\"").And.Contain("<!-- keep me -->");
        File.ReadAllText(csproj).Should().Contain("Version=\"3.2.1\"").And.Contain("$(PinnedVersion)");
    }
}
