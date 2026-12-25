using System.Text.Json;
using FluentAssertions;
using Modulus.Cli.Services;
using Xunit;

namespace Modulus.Cli.Tests;

// A multi-company app already has a Storage section (IsolateTenants): add-storage used to leave its settings out,
// and the generated host then refused to start for want of Storage:Region.
[Trait("Category", "Unit")]
public sealed class FeatureSettingsMergeTests
{
    [Theory]
    [InlineData("{\n  \"Storage\": {\n    \"IsolateTenants\": true\n  }\n}\n")]
    [InlineData("{\n  \"Storage\": { \"IsolateTenants\": true }\n}\n")]
    [InlineData("{\n  \"Storage\": {}\n}\n")]
    public void Storage_settings_join_an_existing_section(string json)
    {
        var result = FeaturePackageWiring.EnsureSettings(json, FeaturePackageWiring.Storage("s3"), development: false);

        using var document = JsonDocument.Parse(result);
        var storage = document.RootElement.GetProperty("Storage");
        storage.GetProperty("Region").GetString().Should().Be("us-east-1");
        storage.GetProperty("Provider").GetString().Should().Be("S3");
        FeaturePackageWiring.EnsureSettings(result, FeaturePackageWiring.Storage("s3"), development: false).Should().Be(result);
    }

    [Fact]
    public void Azure_storage_gets_the_emulator_for_local_runs_and_tests_but_not_for_production()
    {
        var azure = FeaturePackageWiring.Storage("azure");

        FeaturePackageWiring.EnsureSettings("{}\n", azure, development: true).Should().Contain("UseDevelopmentStorage=true");
        FeaturePackageWiring.EnsureSettings("{}\n", azure, azure.TestingSettings).Should().Contain("UseDevelopmentStorage=true");
        FeaturePackageWiring.EnsureSettings("{}\n", azure, development: false).Should().NotContain("ConnectionString");
    }

    [Fact]
    public void A_value_already_set_is_kept()
    {
        const string json = "{\n  \"Storage\": {\n    \"Region\": \"eu-west-1\"\n  }\n}\n";

        var result = FeaturePackageWiring.EnsureSettings(json, FeaturePackageWiring.Storage("s3"), development: false);

        using var document = JsonDocument.Parse(result);
        document.RootElement.GetProperty("Storage").GetProperty("Region").GetString().Should().Be("eu-west-1");
    }

    [Fact]
    public void OpenBao_joins_the_Secrets_section_another_provider_created()
    {
        const string json = "{\n  \"Secrets\": {\n    \"AzureKeyVault\": {\n      \"VaultUri\": \"https://v.vault.azure.net/\"\n    }\n  }\n}\n";

        var result = OpenBaoWiring.EnsureProductionSettings(json, "kubernetes");

        using var document = JsonDocument.Parse(result);
        var secrets = document.RootElement.GetProperty("Secrets");
        secrets.GetProperty("OpenBao").GetProperty("Auth").GetProperty("Method").GetString().Should().Be("Kubernetes");
        secrets.GetProperty("AzureKeyVault").GetProperty("VaultUri").GetString().Should().Be("https://v.vault.azure.net/");
    }
}
