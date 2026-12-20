using System.Text.Json;
using FluentAssertions;
using Modulus.Cli.Commands;
using Modulus.Cli.Services;
using Spectre.Console.Cli;
using Xunit;

namespace Modulus.Cli.Tests;

/// <summary><c>modulus add-service</c>: a microservice beside the API host that trusts the app's sign-in and sits behind every BFF.</summary>
[Collection(UxStateCollection.Name)]
[Trait("Category", "Unit")]
public sealed class AddServiceCommandTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modulus-addsvc-" + Guid.NewGuid().ToString("N"));

    private string AppDir => Path.Combine(_dir, "Shop");

    private void GenerateApp(string auth = "openiddict", string[]? bff = null, bool multiTenancy = false)
    {
        Ux.Quiet = true;
        new NewAppCommand().GenerateAll(AppDir, new AppModel
        {
            RootNamespace = "Shop",
            AppName = "Shop",
            Auth = auth,
            Bff = bff ?? ["web"],
            MultiTenancy = multiTenancy,
            EnableCorrelation = true,
            EnableSecurityHeaders = true,
            EnableSecretsGuard = true,
        });
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(AppDir, relative));

    private static JsonElement Json(string text)
        => JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement;

    [Fact]
    public void A_service_is_its_own_app_that_trusts_the_main_apis_token_server()
    {
        GenerateApp();

        var path = AddServiceCommand.Add(AppDir, "catalog", explicitAddress: null);

        path.Should().Be(Path.Combine(AppDir, "src", "Services", "Catalog"));
        File.Exists(Path.Combine(path, "Catalog.slnx")).Should().BeTrue("commands run inside the service folder find its own solution");
        Directory.Exists(Path.Combine(path, "src", "Modules", "Shop.Catalog.Modules.Catalog")).Should().BeTrue("the module gives the service its /api/catalog routes");
        Read("src/Services/Catalog/src/API/Shop.Catalog.Api/Properties/launchSettings.json").Should().Contain("http://localhost:5201");
        Read("src/Services/Catalog/src/API/Shop.Catalog.Api/Security/AuthenticationSetup.cs")
            .Should().Contain("AddExternalProviderBearer(builder.Configuration, ExternalBearerProvider.Modulus)");
        Json(Read("src/Services/Catalog/src/API/Shop.Catalog.Api/appsettings.json"))
            .GetProperty("Identity").GetProperty("ExternalProviders").GetProperty("Modulus").GetProperty("Authority").GetString()
            .Should().Be("http://localhost:5180/");
        Json(Read("src/API/Shop.Api/appsettings.json")).GetProperty("Identity").GetProperty("EncryptAccessTokens").GetBoolean()
            .Should().BeFalse("the service validates the API's access tokens against its signing keys");
        Read("Shop.slnx").Should().Contain("src/Services/Catalog/src/API/Shop.Catalog.Api/Shop.Catalog.Api.csproj")
            .And.Contain("<Folder Name=\"/src/Services/Catalog/\">");
    }

    [Fact]
    public void Every_bff_routes_the_services_prefix_to_it_before_the_api_catch_all()
    {
        GenerateApp(bff: ["web", "mobile"]);

        AddServiceCommand.Add(AppDir, "Catalog", explicitAddress: null);
        AddServiceCommand.Add(AppDir, "order-history", explicitAddress: null);

        Read("src/Services/OrderHistory/src/API/Shop.OrderHistory.Api/Properties/launchSettings.json").Should().Contain("http://localhost:5202");
        foreach (var client in new[] { "Web", "Mobile" })
        {
            var settings = Json(Read($"src/Bff/Shop.Bff.{client}/appsettings.json")).GetProperty("Bff");
            settings.GetProperty("Services").GetProperty("catalog").GetProperty("Address").GetString().Should().Be("http://localhost:5201");
            settings.GetProperty("Services").GetProperty("orderhistory").GetProperty("Address").GetString().Should().Be("http://localhost:5202");
            var routes = settings.GetProperty("Clients").EnumerateObject().Single().Value.GetProperty("RemoteApis")
                .EnumerateArray().Select(r => r.GetProperty("LocalPath").GetString()).ToList();
            routes.IndexOf("/api/catalog").Should().BeLessThan(routes.IndexOf("/api"));
            routes.IndexOf("/api/orderhistory").Should().BeLessThan(routes.IndexOf("/api"));
        }
    }

    [Fact]
    public void With_an_external_provider_the_service_trusts_the_same_provider()
    {
        GenerateApp(auth: "keycloak");

        AddServiceCommand.Add(AppDir, "Catalog", explicitAddress: null);

        Read("src/Services/Catalog/src/API/Shop.Catalog.Api/Security/AuthenticationSetup.cs")
            .Should().Contain("ExternalBearerProvider.Keycloak");
        var keycloak = Json(Read("src/Services/Catalog/src/API/Shop.Catalog.Api/appsettings.json"))
            .GetProperty("Identity").GetProperty("ExternalProviders").GetProperty("Keycloak");
        keycloak.GetProperty("Realm").GetString().Should().Be("master");
        keycloak.TryGetProperty("ClientSecret", out _).Should().BeFalse("a service validates tokens and holds no client secret");
    }

    [Fact]
    public void Apps_without_a_sign_in_and_services_themselves_are_refused()
    {
        GenerateApp(auth: "none", bff: []);
        FluentActions.Invoking(() => AddServiceCommand.Add(AppDir, "Catalog", null)).Should().Throw<ArgumentException>().WithMessage("*auth server*");

        Directory.Delete(AppDir, recursive: true);
        GenerateApp();
        var service = AddServiceCommand.Add(AppDir, "Catalog", null);
        FluentActions.Invoking(() => AddServiceCommand.Add(AppDir, "Catalog", null)).Should().Throw<InvalidOperationException>().WithMessage("*already exists*");
        FluentActions.Invoking(() => AddServiceCommand.Add(service, "Orders", null)).Should().Throw<InvalidOperationException>().WithMessage("*is a service*");
    }

    [Fact]
    public void A_service_of_a_multi_company_app_reads_the_main_apis_companies_and_seeds_none()
    {
        GenerateApp(multiTenancy: true);

        AddServiceCommand.Add(AppDir, "Catalog", explicitAddress: null);

        const string api = "src/Services/Catalog/src/API/Shop.Catalog.Api";
        Read($"{api}/Security/AuthenticationSetup.cs").Should().Contain("AddMultiTenancy(").And.Contain(".RequireMembership()");
        var startup = Read($"{api}/Hosting/DatabaseStartup.cs");
        startup.Should().NotContain("SeedTenancyAsync", "the companies and memberships are the main API's")
            .And.Contain("Tenancy:SharedStore").And.Contain("TopUpCompanyGrantsAsync");
        File.Exists(Path.Combine(AppDir, "src/Services/Catalog/src/Modules/Shop.Catalog.Modules.Tenancy/Shop.Catalog.Modules.Tenancy.Infrastructure/TenancySeeding.cs"))
            .Should().BeFalse();

        var settings = Json(Read($"{api}/appsettings.json"));
        settings.GetProperty("ConnectionStrings").GetProperty("Tenancy").GetString()
            .Should().Be("Data Source=../../../../../API/Shop.Api/tenancy.db", "the main API's file, seen from the service's folder");
        Read("src/Services/Catalog/src/Modules/Shop.Catalog.Modules.Catalog/Shop.Catalog.Modules.Catalog.Infrastructure/CatalogModule.cs")
            .Should().Contain("Data Source=catalog_catalog.db", "a service's databases carry its name, so they never meet the main app's on one server");
        settings.GetProperty("Tenancy").GetProperty("SharedStore").GetBoolean().Should().BeTrue();
        settings.GetProperty("CompanyProvisioning").GetProperty("TopUpInterval").GetString().Should().Be("00:01:00");
        Json(Read($"{api}/appsettings.Testing.json")).GetProperty("Tenancy").GetProperty("SharedStore").GetBoolean()
            .Should().BeFalse("the test host's database is its own");
    }

    [Theory]
    [InlineData("Data Source=tenancy.db", "Data Source=../../../../../API/Shop.Api/tenancy.db")]
    [InlineData("Data Source=/data/tenancy.db", "Data Source=/data/tenancy.db")]
    [InlineData("Host=db;Database=modulus_tenancy;Username=app", "Host=db;Database=modulus_tenancy;Username=app")]
    public void The_shared_tenancy_connection_is_rebased_only_for_a_relative_sqlite_file(string connection, string expected)
    {
        var root = Path.Combine(_dir, "Shop", "src", "API", "Shop.Api");
        var service = Path.Combine(_dir, "Shop", "src", "Services", "Catalog", "src", "API", "Shop.Catalog.Api");
        AddServiceCommand.SharedConnection(connection, root, service).Should().Be(expected);
    }

    [Fact]
    public void A_bff_endpoint_composes_a_services_module_through_that_service()
    {
        GenerateApp();
        var service = AddServiceCommand.Add(AppDir, "Inventory", explicitAddress: null);
        InDirectory(service, () => new GenerateCrudCommand().Execute(NoArguments("generate-crud"), new GenerateCrudCommand.Settings { Entity = "Product" }).Should().Be(0));

        new GenerateBffEndpointCommand()
            .ExecuteCore(new GenerateBffEndpointCommand.Settings { Name = "Dashboard", Modules = "inventory" }, AppDir)
            .Should().Be(0);

        Read("src/Bff/Shop.Bff.Web/Endpoints/DashboardEndpoints.cs").Should().Contain("InventoryApi inventoryApi").And.Contain("GetProductsAsync");
        Read("src/Bff/Shop.Bff.Web/ApiClients/ApiClientRegistration.cs").Should().Contain("AddBffApiClient<InventoryApi>(\"inventory\")");
    }

    [Theory]
    [InlineData("keycloak")]
    [InlineData("openiddict")]
    public void Webhooks_grant_the_administrators_on_a_service_and_on_an_external_provider(string auth)
    {
        GenerateApp(auth);
        var service = AddServiceCommand.Add(AppDir, "Inventory", explicitAddress: null);
        InDirectory(service, () => new GenerateCrudCommand().Execute(NoArguments("generate-crud"), new GenerateCrudCommand.Settings { Entity = "Product" }).Should().Be(0));

        new AddWebhooksCommand().ExecuteCore(new AddWebhooksCommand.Settings(), service).Should().Be(0);

        Read("src/Services/Inventory/src/API/Shop.Inventory.Api/Configuration/FeatureServicesSetup.cs")
            .Should().Contain("grants.GrantToRole(role, \"webhooks:manage\")");
    }

    [Fact]
    public void An_entity_added_inside_a_service_gets_a_typed_client_in_the_main_apps_bffs()
    {
        GenerateApp(bff: ["web", "mobile"]);
        var service = AddServiceCommand.Add(AppDir, "Inventory", explicitAddress: null);

        InDirectory(service, () => new GenerateCrudCommand().Execute(NoArguments("generate-crud"), new GenerateCrudCommand.Settings { Entity = "Product" }).Should().Be(0));

        foreach (var client in new[] { "Web", "Mobile" })
        {
            var api = Read($"src/Bff/Shop.Bff.{client}/ApiClients/InventoryApi.cs");
            api.Should().Contain("GetProductsAsync(").And.Contain("GetProductAsync(");
            Read($"src/Bff/Shop.Bff.{client}/ApiClients/ApiClientRegistration.cs")
                .Should().Contain("AddBffApiClient<InventoryApi>(\"inventory\")", "the client calls the service, not the main API");
        }
    }

    [Fact]
    public void Grpc_inside_a_service_gets_its_own_port_and_reaches_the_main_apps_bffs()
    {
        GenerateApp(bff: ["mobile"]);
        var service = AddServiceCommand.Add(AppDir, "Catalog", explicitAddress: null);
        InDirectory(service, () => new GenerateCrudCommand().Execute(NoArguments("generate-crud"), new GenerateCrudCommand.Settings { Entity = "Product" }).Should().Be(0));

        new GenerateGrpcCommand().ExecuteCore(new GenerateGrpcCommand.Settings { Entity = "Product", Bff = "mobile" }, service).Should().Be(0);

        Read("src/Services/Catalog/src/API/Shop.Catalog.Api/appsettings.Development.json")
            .Should().Contain("http://localhost:5301").And.NotContain(":5189", "5189 is the main API's gRPC port");
        Json(Read("src/Bff/Shop.Bff.Mobile/appsettings.json")).GetProperty("Bff").GetProperty("Services").GetProperty("catalog")
            .GetProperty("GrpcAddress").GetString().Should().Be("http://localhost:5301");
        Read("src/Bff/Shop.Bff.Mobile/Shop.Bff.Mobile.csproj").Should().Contain("Shop.Catalog.Modules.Catalog.Presentation/Protos");
    }

    [Theory]
    [InlineData(5180, 5189)]
    [InlineData(5201, 5301)]
    [InlineData(5215, 5315)]
    public void Each_host_has_its_own_development_grpc_port(int http, int grpc)
        => GrpcWiring.DevelopmentGrpcPortFor(http).Should().Be(grpc);

    private static void InDirectory(string directory, Action action)
    {
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = directory;
        try
        {
            action();
        }
        finally
        {
            Environment.CurrentDirectory = previous;
        }
    }

    private static CommandContext NoArguments(string name)
        => new([], new NoRemaining(), name, null);

    private sealed class NoRemaining : IRemainingArguments
    {
        public ILookup<string, string?> Parsed { get; } = Array.Empty<(string, string?)>().ToLookup(x => x.Item1, x => x.Item2);
        public IReadOnlyList<string> Raw { get; } = [];
    }

    [Theory]
    [InlineData("catalog", "Catalog")]
    [InlineData("order-history", "OrderHistory")]
    [InlineData("Billing", "Billing")]
    public void Service_names_are_pascal_case(string input, string expected)
        => AddServiceCommand.ToServiceName(input).Should().Be(expected);

    [Fact]
    public void Bff_and_token_settings_edits_are_idempotent()
    {
        const string bff = """
            {
              "Bff": {
                "Services": {
                  "api": { "Address": "http://localhost:5180" }
                },
                "Clients": {
                  "web": {
                    "RemoteApis": [
                      { "LocalPath": "/api", "Service": "api" }
                    ]
                  }
                }
              }
            }
            """;
        var once = AddServiceCommand.EnsureBffService(bff, "catalog", "http://localhost:5201");
        AddServiceCommand.EnsureBffService(once, "catalog", "http://localhost:5201").Should().Be(once);
        Json(once).GetProperty("Bff").GetProperty("Services").GetProperty("catalog").GetProperty("Address").GetString().Should().Be("http://localhost:5201");

        const string api = "{\n  \"Identity\": {\n    \"AllowPasswordFlow\": true\n  }\n}\n";
        var unencrypted = AddServiceCommand.EnsureUnencryptedAccessTokens(api);
        AddServiceCommand.EnsureUnencryptedAccessTokens(unencrypted).Should().Be(unencrypted);
        Json(unencrypted).GetProperty("Identity").GetProperty("EncryptAccessTokens").GetBoolean().Should().BeFalse();
    }

    public void Dispose()
    {
        Ux.Quiet = false;
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
