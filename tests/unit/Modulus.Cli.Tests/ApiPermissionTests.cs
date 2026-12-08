using System.Text.Json;
using FluentAssertions;
using Modulus.Cli.Services;
using Xunit;

namespace Modulus.Cli.Tests;

/// <summary>
/// A generated CRUD set's API is guarded by the same <c>{module}:{route}:manage</c> permission, in an app
/// whose identity backend seeds the <c>Admin</c> role that holds it. Without one the endpoints stay as open as the host.
/// </summary>
[Trait("Category", "Unit")]
[Collection(UxStateCollection.Name)]
public sealed class ApiPermissionTests
{
    private readonly TemplateEngine _engine = new();

    private static ModuleModel Crud(string? permission) => new()
    {
        RootNamespace = "Shop",
        ModuleNamespace = "Shop.Modules.Catalog",
        ModuleName = "Catalog",
        EntityName = "Product",
        EntityNameLower = "product",
        RouteName = "products",
        RequiredPermission = permission,
    };

    private static AppModel App(string auth = "openiddict", bool noExample = false) => new()
    {
        RootNamespace = "Shop",
        AppName = "Shop",
        Auth = auth,
        NoExample = noExample,
    };

    // ── Endpoints ────────────────────────────────────────────────

    [Fact]
    public void Every_endpoint_declares_the_permission()
    {
        var endpoints = _engine.Render("module/Presentation/Endpoint", Crud("catalog:products:manage"));

        endpoints.Split("Permissions(\"catalog:products:manage\");").Length.Should().Be(6, "list, get, create, update and delete each declare it");
        endpoints.Should().Contain("Every endpoint below needs the \"catalog:products:manage\" permission");
    }

    [Fact]
    public void Endpoints_stay_open_to_any_signed_in_caller_without_a_permission()
    {
        var endpoints = _engine.Render("module/Presentation/Endpoint", Crud(null));

        endpoints.Should().NotContain("Permissions(").And.NotContain("Every endpoint below needs");
    }

    // ── The commands carry the same permission, so a job or a handler call is guarded too ──

    [Theory]
    [InlineData("module/Application/CreateCommand", "CreateProductCommand")]
    [InlineData("module/Application/UpdateCommand", "UpdateProductCommand")]
    [InlineData("module/Application/DeleteCommand", "DeleteProductCommand")]
    public void Write_commands_require_the_permission_the_endpoints_declare(string template, string record)
    {
        var source = _engine.Render(template, Crud("catalog:products:manage"));

        source.Should().Contain("[RequirePermission(\"catalog:products:manage\")]");
        source.Should().Contain($"public sealed record {record}(");
    }

    [Theory]
    [InlineData("module/Application/GetAllQuery")]
    [InlineData("module/Application/GetByIdQuery")]
    [InlineData("module/Application/GetCursorQuery")]
    public void Read_queries_require_the_same_permission(string template)
    {
        var source = _engine.Render(template, Crud("catalog:products:manage"));

        source.Should().Contain("[RequirePermission(\"catalog:products:manage\")]");
        source.Should().Contain("using Modulus.Mediator.Abstractions.Attributes;");
    }

    [Theory]
    [InlineData("module/Application/GetAllQuery")]
    [InlineData("module/Application/GetByIdQuery")]
    [InlineData("module/Application/GetCursorQuery")]
    public void Read_queries_have_no_permission_attribute_without_a_permission(string template)
    {
        _engine.Render(template, Crud(null)).Should().NotContain("RequirePermission");
    }

    [Theory]
    [InlineData("module/Application/CreateCommand")]
    [InlineData("module/Application/UpdateCommand")]
    [InlineData("module/Application/DeleteCommand")]
    public void Write_commands_have_no_permission_attribute_without_a_permission(string template)
    {
        _engine.Render(template, Crud(null)).Should().NotContain("RequirePermission");
    }

    // ── Which hosts have a role to hold it ───────────────────────

    [Fact]
    public void A_host_with_the_identity_seeder_has_an_admin_role()
        => ApiPermissions.HasAdminRole(ApiHostSource.Render(_engine, App())).Should().BeTrue("the API seeds the Admin role");

    [Fact]
    public void A_host_with_no_identity_backend_has_no_admin_role()
    {
        ApiPermissions.HasAdminRole(ApiHostSource.Render(_engine, App(auth: "none"))).Should().BeFalse();
        ApiPermissions.HasAdminRole(ApiHostSource.Render(_engine, App(auth: "keycloak"))).Should().BeFalse();
    }

    // ── The example app ──────────────────────────────────────────

    [Fact]
    public void The_example_app_grants_its_permission_to_the_admin_role()
    {
        var model = App();
        var program = ApiHostSource.Render(_engine, model);

        model.ExamplePermission.Should().Be("catalog:products:manage");
        program.Should().Contain("using Modulus.Authorization.Extensions;")
            .And.Contain("builder.Services.AddModulusAuthorization();")
            .And.Contain("builder.Services.AddGrantStorePermissionChecker();")
            .And.Contain("AddPermissions(\"catalog\", permissions => permissions.Add(\"catalog:products:manage\", \"Manage Products.\"));")
            .And.Contain("GrantToRole(role, \"catalog:products:manage\")")
            .And.Contain("builder.Configuration.GetSection(\"Authorization:AdministratorRoles\").Get<string[]>() ?? [\"Admin\"]");
        program.IndexOf("builder.AddApiAuthentication();", StringComparison.Ordinal)
            .Should().BeLessThan(program.IndexOf("builder.Build()", StringComparison.Ordinal), "services are registered before the host is built");
    }

    [Fact]
    public void The_example_app_requires_the_mfa_step_up_for_privileged_permissions_only_in_production()
    {
        // D10: privileged (Critical) permissions need a fresh multi-factor sign-in in production; development and tests keep password sign-in.
        var program = ApiHostSource.Render(_engine, App());

        program.Should().Contain("options.StepUp.RequireForCritical = builder.Environment.IsProduction();");
    }

    [Fact]
    public void A_second_generate_crud_finds_the_example_permission_already_wired()
    {
        // generate-crud Product on a fresh web app must not add the same lines again.
        var program = ApiHostSource.Render(_engine, App());

        ApiPermissionWiring.EnsurePermission(program, "Catalog", "catalog:products:manage", "Manage Products.")
            .Should().Be(program);
    }

    [Fact]
    public void A_later_crud_set_in_an_api_host_adds_its_lines_in_order_before_the_host_is_built()
    {
        var program = ApiHostSource.Render(_engine, App(noExample: true));

        var wired = ApiPermissionWiring.EnsurePermission(program, "Orders", "orders:orders:manage", "Manage Orders.");

        // The template already registers AddModulusAuthorization (the security guard's fallback policy), so it is
        // not added a second time.
        wired.Split("builder.Services.AddModulusAuthorization();").Should().HaveCount(2);
        // The lines go into the feature services method (FeatureServicesSetup.cs) before its `return builder;`, in order.
        var lines = wired.ReplaceLineEndings("\n");
        // The authorization store already registers the grant-store checker, so it is not added again.
        wired.Split("builder.Services.AddGrantStorePermissionChecker();").Should().HaveCount(2);
        var permissions = lines.IndexOf("builder.Services.AddPermissions(\"orders\", permissions => permissions.Add(\"orders:orders:manage\", \"Manage Orders.\"));", StringComparison.Ordinal);
        var grants = lines.IndexOf("GrantToRole(role, \"orders:orders:manage\")", StringComparison.Ordinal);
        permissions.Should().BeGreaterThan(0);
        grants.Should().BeGreaterThan(permissions);
        lines.IndexOf("return builder;", StringComparison.Ordinal).Should().BeGreaterThan(grants, "the services are registered before the host is built");
        ApiPermissionWiring.EnsurePermission(wired, "Orders", "orders:orders:manage", "Manage Orders.").Should().Be(wired);
    }

    [Fact]
    public void The_example_app_keeps_its_grants_in_the_authorization_database_seeded_once_at_startup()
    {
        var model = App();
        var program = ApiHostSource.Render(_engine, model);
        var startup = _engine.Render("app/api/DatabaseStartup", model);
        var settings = _engine.Render("app/appsettings.json", model);

        // The store is the application's own context, registered by its Authorization module (its migrations live there).
        program.Should().Contain("builder.Services.AddAuthorizationStore(builder.Configuration);")
            .And.Contain(".Modules.Authorization.Infrastructure;");
        startup.Should().Contain("MigrateAuthorizationStoreAsync(ensureCreatedIfNoMigrations: !app.Environment.IsProduction());")
            .And.Contain("await app.Services.SeedPermissionGrantsAsync();");
        startup.IndexOf("SeedPermissionGrantsAsync", StringComparison.Ordinal)
            .Should().BeGreaterThan(startup.IndexOf("MigrateModulusDatabasesAsync", StringComparison.Ordinal), "the grants are seeded after the schema exists");
        settings.Should().Contain("\"Authorization\": \"Data Source=authorization.db\"");
    }

    [Fact]
    public void A_single_tenant_app_with_the_example_does_not_import_the_tenancy_module()
    {
        // The example permission needs the core tenancy abstractions only; the Tenancy module and the EF multi-tenancy
        // package exist only in a multi-tenant app, so importing them here would not compile.
        var startup = _engine.Render("app/api/DatabaseStartup", App());

        startup.Should().NotContain(".Modules.Tenancy.Infrastructure;").And.NotContain("Modulus.MultiTenancy.EntityFrameworkCore;");
        startup.Should().Contain("using Modulus.Core.Abstractions.Tenancy;");
    }

    [Fact]
    public void An_app_without_the_example_module_still_keeps_its_grants_in_the_authorization_database()
    {
        var model = App(noExample: true);

        model.AuthorizationStore.Should().BeTrue();
        _engine.Render("app/api/DatabaseStartup", model).Should().Contain("SeedPermissionGrantsAsync");
        ApiHostSource.Render(_engine, model).Should().Contain("builder.Services.AddAuthorizationStore(builder.Configuration);");
        using var settings = JsonDocument.Parse(_engine.Render("app/appsettings.json", model));
        settings.RootElement.GetProperty("ConnectionStrings").TryGetProperty("Authorization", out _).Should().BeTrue();
    }

    [Fact]
    public void An_app_with_no_sign_in_and_no_example_has_no_authorization_database()
    {
        var model = App(auth: "none", noExample: true);

        model.AuthorizationStore.Should().BeFalse();
        using var settings = JsonDocument.Parse(_engine.Render("app/appsettings.json", model));
        settings.RootElement.GetProperty("ConnectionStrings").TryGetProperty("Authorization", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("keycloak")]
    [InlineData("openiddict")]
    [InlineData("none")]
    public void Every_identity_backend_gets_the_example_permission(string auth)
    {
        var model = App(auth: auth);

        model.ExamplePermission.Should().Be("catalog:products:manage");
        ApiHostSource.Render(_engine, model).Should().Contain("GrantToRole(role, \"catalog:products:manage\")");
    }

    [Fact]
    public void An_app_without_the_example_module_has_no_permission_to_grant()
    {
        var model = App(noExample: true);

        model.ExamplePermission.Should().BeNull();
        // The only grants left are the Tenant Owner's account permissions (identity, not the example module); none goes to Admin.
        ApiHostSource.Render(_engine, model).Should().NotContain("GrantToRole(\"Admin\"");
    }

    [Fact]
    public void The_generated_test_signs_in_as_the_admin_and_checks_the_gate()
    {
        var tests = _engine.Render("app/AppTests", App());

        tests.Should().Contain("factory.CreateAuthenticatedClient(roles: [\"Admin\"])");
        tests.Should().Contain("HttpStatusCode.Unauthorized").And.Contain("HttpStatusCode.Forbidden");
    }

    [Fact]
    public void A_generated_test_signs_in_as_the_administrator_role_when_there_is_an_identity_backend()
    {
        _engine.Render("app/AppTests", App(auth: "keycloak")).Should().Contain("CreateAuthenticatedClient(roles: [\"Admin\"]");
        _engine.Render("app/AppTests", App(auth: "openiddict")).Should().Contain("CreateAuthenticatedClient(roles: [\"Admin\"]");
    }

    [Fact]
    public void Without_an_identity_backend_the_generated_tests_only_check_the_anonymous_challenge()
    {
        // No identity package and no user: nothing can be signed in as the administrator, so the round trip and the grant check are not generated.
        var tests = _engine.Render("app/AppTests", App(auth: "none"));

        tests.Should().NotContain("CreateAuthenticatedClient(roles: [\"Admin\"]");
        tests.Should().Contain("Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);");
    }

    [Fact]
    public void The_integration_tests_boot_the_token_server_with_throwaway_certificates()
    {
        // The tests run the host in the Testing environment; without these the token server has no keys and every request is a 500.
        var settings = _engine.Render("app/appsettings.Testing.json", App());

        settings.Should().Contain("\"UseDevelopmentCertificates\": true").And.Contain("\"AllowPasswordFlow\": true");
        _engine.Render("app/gitignore", App()).Should().Contain("!appsettings.Testing.json", "appsettings.*.json is ignored otherwise");
    }

    [Fact]
    public void The_generated_boundary_tests_load_the_apps_assemblies_first()
    {
        _engine.Render("app/AppTests", App()).Should().Contain("static ModuleBoundaryTests()")
            .And.Contain("Directory.GetFiles(AppContext.BaseDirectory, \"Shop.*.dll\")");
    }

    [Fact]
    public void The_example_integration_event_carries_its_stable_name()
    {
        _engine.Render("module/Application/IntegrationEvent", Crud(null))
            .Should().Contain("[IntegrationEvent<CatalogArea>]")
            .And.Contain(": IntegrationEventBase;");
    }
}
