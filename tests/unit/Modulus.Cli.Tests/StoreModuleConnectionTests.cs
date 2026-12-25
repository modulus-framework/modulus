using System.Text.Json;
using FluentAssertions;
using Modulus.Cli.Commands;
using Xunit;

namespace Modulus.Cli.Tests;

[Trait("Category", "Unit")]
public sealed class StoreModuleConnectionTests
{
    [Fact]
    public void A_settings_section_with_the_same_name_does_not_hide_the_missing_connection_string()
    {
        const string json = """
            {
              "ConnectionStrings": {
                "Catalog": "Data Source=catalog.db"
              },
              "Localization": {
                "DefaultCulture": "en"
              }
            }
            """;

        var result = StoreModuleInstaller.EnsureConnection(json, "Localization", "Data Source=localization.db");

        using var document = JsonDocument.Parse(result);
        document.RootElement.GetProperty("ConnectionStrings").GetProperty("Localization").GetString()
            .Should().Be("Data Source=localization.db");
        StoreModuleInstaller.EnsureConnection(result, "Localization", "other").Should().Be(result);
    }

    [Fact]
    public void The_section_is_created_when_the_file_has_none()
    {
        var result = StoreModuleInstaller.EnsureConnection("{\n  \"Media\": {}\n}\n", "Media", "Data Source=media.db");

        using var document = JsonDocument.Parse(result);
        document.RootElement.GetProperty("ConnectionStrings").GetProperty("Media").GetString().Should().Be("Data Source=media.db");
    }
}
