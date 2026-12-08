namespace Modulus.Cli.Services;

/// <summary>
/// The framework NuGet package version that generated apps reference.
/// Bump this (and the matching entry in build/Modulus.Packaging.props)
/// when releasing a new framework version.
/// </summary>
internal static class FrameworkVersion
{
    // Keep in sync with <VersionPrefix> in build/Modulus.Packaging.props —
    // generated apps pin Modulus.* packages at this version.
    // MODULUS_FRAMEWORK_VERSION points generated apps at another build, e.g. a local pack (2.0.0-dev.<sha>).
    public static string Current { get; } =
        Environment.GetEnvironmentVariable("MODULUS_FRAMEWORK_VERSION") is { Length: > 0 } v ? v : "3.2.0";

    // Keep in sync with Microsoft.Extensions.Telemetry.Abstractions in Directory.Packages.props: every project of a generated
    // app references it so classified [LoggerMessage] parameters are redacted (RedactionTemplateTests checks it).
    public const string TelemetryAbstractions = "10.11.0";
}

/// <summary>
/// Provider metadata shared by <see cref="AppModel"/> and <see cref="ModuleModel"/>,
/// so the EF Core package / extension method / connection-string logic is not duplicated.
/// </summary>
internal static class DbProviderInfo
{
    // Source of truth: Directory.Packages.props (EF Core group).
    // Keep Package()/Version() below in sync when bumping EF provider versions.
    public static string Package(string provider) => provider switch
    {
        "SqlServer" => "Microsoft.EntityFrameworkCore.SqlServer",
        "PostgreSQL" => "Npgsql.EntityFrameworkCore.PostgreSQL",
        "MySQL" => "MySql.EntityFrameworkCore",
        _ => "Microsoft.EntityFrameworkCore.Sqlite",
    };

    /// <summary>The EF Core provider version: the same versions as the framework's Directory.Packages.props.</summary>
    public static string Version(string provider) => provider switch
    {
        "SqlServer" => "10.0.13",
        "PostgreSQL" => "10.0.3",
        "MySQL" => "10.0.12",
        _ => "10.0.13",
    };

    public static string UseMethod(string provider) => provider switch
    {
        "SqlServer" => "UseSqlServer",
        "PostgreSQL" => "UseNpgsql",
        "MySQL" => "UseMySQL",
        _ => "UseSqlite",
    };

    /// <summary>
    /// A per-module connection string (e.g. <c>Data Source=catalog.db</c>).
    /// Each module gets its own database so <c>EnsureCreated</c> works per-context.
    /// </summary>
    public static string ConnectionString(string provider, string moduleName, string? scope = null)
    {
        // A service's databases carry its name (modulus_catalog_authorization), so they never meet the main app's on one server.
        var db = (string.IsNullOrEmpty(scope) ? "" : scope + "_") + moduleName.ToLowerInvariant();
        return provider switch
        {
            "SqlServer" => $"Server=localhost;Database=modulus_{db};Trusted_Connection=True;TrustServerCertificate=True",
            "PostgreSQL" => $"Host=localhost;Database=modulus_{db};Username=postgres;Password=postgres",
            "MySQL" => $"Server=localhost;Database=modulus_{db};User=root;Password=root",
            _ => $"Data Source={db}.db",
        };
    }

    /// <summary>The database scope of the app at <paramref name="solutionDir"/>: a service's lower-case name, else null.</summary>
    public static string? ScopeOf(string? solutionDir)
        => solutionDir is not null && Commands.AddServiceCommand.IsServiceFolder(solutionDir)
            ? Path.GetFileName(Path.GetFullPath(solutionDir).TrimEnd(Path.DirectorySeparatorChar)).ToLowerInvariant()
            : null;

    /// <summary>
    /// The dbsh provider id for an EF provider name (dbsh uses lower-case
    /// ids: sqlite, sqlserver, postgresql, mysql, ...).
    /// </summary>
    public static string DbshProvider(string provider) => provider switch
    {
        "SqlServer" => "sqlserver",
        "PostgreSQL" => "postgresql",
        "MySQL" => "mysql",
        _ => "sqlite",
    };
}

/// <summary>
/// Model passed to Scriban templates when generating an application.
/// </summary>
internal sealed class AppModel
{
    /// <summary>The scope of the app's database names: a service's name (see <c>DbProviderInfo.ScopeOf</c>), else null.</summary>
    public string? DatabaseScope { get; set; }

    /// <summary>Full root namespace, e.g. "MyCompany.MyApp".</summary>
    public string RootNamespace { get; set; } = "";

    /// <summary>Framework NuGet package version stamped into generated csproj files.</summary>
    public string FrameworkVersion => Services.FrameworkVersion.Current;

    /// <summary>The logging generator package that honours classification attributes (generated Directory.Build.props).</summary>
    public string TelemetryAbstractionsVersion => Services.FrameworkVersion.TelemetryAbstractions;

    /// <summary>Last segment of the namespace, e.g. "MyApp".</summary>
    public string AppName { get; set; } = "";

    /// <summary>When true, skip generating the example module.</summary>
    public bool NoExample { get; set; }

    /// <summary>Name of the example module generated by default.</summary>
    public string ExampleModule { get; set; } = "Catalog";

    /// <summary>Lower-cased example module name, used for route prefixes.</summary>
    public string ExampleModuleLower => ExampleModule.ToLowerInvariant();

    /// <summary>Aggregate entity generated inside the example module.</summary>
    public string ExampleEntity { get; set; } = "Product";

    /// <summary>"SQLite", "SqlServer", "PostgreSQL", or "MySQL".</summary>
    public string DbProvider { get; set; } = "SQLite";
    /// <summary>The .NET target the app is generated for; decides the EF Core provider version.</summary>
    public string TargetFramework { get; set; } = AppFramework.Default;

    /// <summary>
    /// Path to a local NuGet feed containing the Modulus.* packages
    /// (from <c>--package-source</c>). When set, the generated NuGet.config
    /// registers it as an ACTIVE <c>modulus-local</c> source; when null only
    /// nuget.org is configured and a restore of the framework packages will
    /// fail until one is wired (flagged in the command's next-steps output).
    /// </summary>
    public string? LocalPackageSource { get; set; }

    /// <summary>
    /// Migration engine for generated modules: "efcore" (default, EF Core
    /// migrations) or "dbsh" (SQL-first migrations managed by the external
    /// dbsh tool). Propagates to every module the app generates.
    /// </summary>
    public string MigrationEngine { get; set; } = "efcore";

    /// <summary>True when modules manage their schema with dbsh SQL migrations.</summary>
    public bool UseDbsh => MigrationEngine == "dbsh";

    /// <summary>
    /// Auth provider key: "none" (default), "openiddict", or one of the six
    /// external IdPs ("auth0", "authentik", "casdoor", "azuread", "duende", "keycloak", "okta").
    /// </summary>
    public string Auth { get; set; } = "none";

    /// <summary>True when any auth provider is selected.</summary>
    public bool UseAuth => Auth != "none";

    /// <summary>True when the local OpenIddict token server is selected.</summary>
    public bool UseOpenIddict => Auth == "openiddict";

    /// <summary>Lower-cased app name (the seeded development administrator is <c>admin@{name}.local</c>).</summary>
    public string AppNameLower => AppName.ToLowerInvariant();

    /// <summary>
    /// Namespace of the generated identity backend module (<c>{Root}.Modules.Identity</c>), generated with
    /// <c>--auth openiddict</c>: a local token server needs users, so it comes with an identity database.
    /// </summary>
    public string IdentityNamespace => $"{RootNamespace}.Modules.Identity";

    /// <summary>Connection string for the identity database (its own database, like every module).</summary>
    public string IdentityConnectionString => DbProviderInfo.ConnectionString(DbProvider, "Identity", DatabaseScope);

    /// <summary>
    /// Company = tenant (<c>--multi-tenancy</c>): tenant resolution with membership, the tenant store module
    /// (<see cref="TenancyNamespace"/>), tenant-owned business entities and isolation tests. API hosts with the local
    /// token server only (see <c>NewAppCommand.ResolveMultiTenancy</c>).
    /// </summary>
    public bool MultiTenancy { get; set; }

    /// <summary>Namespace of the generated tenant store module (<c>{Root}.Modules.Tenancy</c>).</summary>
    public string TenancyNamespace => $"{RootNamespace}.Modules.Tenancy";

    /// <summary>Connection string for the tenant store (companies and memberships).</summary>
    public string TenancyConnectionString => DbProviderInfo.ConnectionString(DbProvider, "Tenancy", DatabaseScope);

    /// <summary>
    /// Connection string for the authorization store (the durable permission grants of an <c>Admin</c>-role host). The provisioning
    /// host reads the same database, so its grants are the API's grants.
    /// </summary>
    public string AuthorizationConnectionString => DbProviderInfo.ConnectionString(DbProvider, "Authorization", DatabaseScope);

    /// <summary>
    /// Namespace of the application's authorization store module (<c>{Root}.Modules.Authorization</c>): its own context, design-time
    /// factory and migrations, generated with the example module (the API host's permission grants live there).
    /// </summary>
    public string AuthorizationNamespace => $"{RootNamespace}.Modules.Authorization";

    /// <summary>True when an external identity provider is selected.</summary>
    public bool UseExternalProvider => AuthProviders.IsExternalProvider(Auth);

    /// <summary>Display name of the selected external provider (empty when N/A).</summary>
    public string ExternalProviderName =>
        UseExternalProvider ? AuthProviders.Find(Auth)?.DisplayName ?? "" : "";

    /// <summary>Extension method name, e.g. "AddKeycloak" (empty when N/A).</summary>
    public string ExternalProviderAddMethod =>
        UseExternalProvider ? AuthProviders.Find(Auth)?.AddMethod ?? "" : "";

    /// <summary>C# namespace for the external provider's Add method (empty when N/A).</summary>
    public string ExternalProviderNamespace =>
        UseExternalProvider ? AuthProviders.Find(Auth)?.Namespace ?? "" : "";

    /// <summary>Config key path, e.g. "Identity:ExternalProviders:Keycloak" (empty when N/A).</summary>
    public string ExternalBearerProvider =>
        UseExternalProvider && AuthProviders.Find(Auth) is { } provider ? AuthProviders.BearerProviderName(provider) ?? "" : "";

    /// <summary>The issuer a <c>--auth modulus</c> host trusts (the issuing API's address); set by <c>modulus add-service</c>.</summary>
    public string ModulusAuthority { get; set; } = "http://localhost:5180/";

    /// <summary>Config key path, e.g. "Identity:ExternalProviders:Keycloak" (empty when N/A).</summary>
    public string ExternalProviderConfigKey =>
        UseExternalProvider ? AuthProviders.Find(Auth)?.ConfigKey ?? "" : "";

    /// <summary>JSON block for the Identity config section in appsettings.json (empty when no auth).</summary>
    public string IdentityConfigJson =>
        UseAuth ? AuthProviders.Find(Auth)?.ConfigJson ?? "" : "";

    /// <summary>EF Core DbContextOptions extension method name.</summary>
    public string UseDbMethod => DbProviderInfo.UseMethod(DbProvider);

    /// <summary>EF Core package name for the provider.</summary>
    public string EfProviderPackage => DbProviderInfo.Package(DbProvider);

    /// <summary>EF Core package version for the provider.</summary>
    public string EfProviderVersion => DbProviderInfo.Version(DbProvider);


    /// <summary>
    /// Per-app User Secrets id, stamped into the host .csproj so
    /// <c>dotnet user-secrets</c> and the Development configuration provider have a
    /// stable store to keep secrets out of committed appsettings files.
    /// </summary>
    public string UserSecretsId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Connection string for the example module (per-module DB).</summary>
    public string ConnectionString =>
        DbProviderInfo.ConnectionString(DbProvider, ExampleModule, DatabaseScope);

    /// <summary>
    /// REST route for the example entity (e.g. "products"). Must match the
    /// module generator's route (<c>CodeGen.Pluralize(entity).ToLowerInvariant()</c>)
    /// so the generated integration test hits the real endpoint.
    /// </summary>
    public string ExampleRoute =>
        CodeGen.Pluralize(ExampleEntity).ToLowerInvariant();

    // ── Module-level aliases ───────────────────────────────────────
    // Module templates are rendered against ModuleModel by `generate-crud`, with
    // variables like `module_name` / `module_namespace` / `entity_name` /
    // `route_name`. At `modulus app` time the app model renders templates for the
    // example module — these aliases supply the same names.

    /// <summary>Alias of <see cref="ExampleModule"/>: the module-level template variable name.</summary>
    public string ModuleName => ExampleModule;

    /// <summary>Lower-cased module name for route prefixes.</summary>
    public string ModuleNameLower => ExampleModuleLower;

    /// <summary>The example module's root namespace (e.g. "MyApp.Modules.Catalog").</summary>
    public string ModuleNamespace => $"{RootNamespace}.Modules.{ExampleModule}";

    /// <summary>Alias of <see cref="ExampleEntity"/>.</summary>
    public string EntityName => ExampleEntity;

    /// <summary>Lower-cased example entity name.</summary>
    public string EntityNameLower => ExampleEntity.ToLowerInvariant();

    /// <summary>Alias of <see cref="ExampleRoute"/>.</summary>
    public string RouteName => ExampleRoute;

    /// <summary>
    /// The permission that guards the example entity's API: the same <c>{module}:{route}:manage</c> a later <c>generate-crud</c> picks.
    /// It is granted to the configured administrator roles (<c>Authorization:AdministratorRoles</c>), whatever the identity backend;
    /// null only without the example module.
    /// </summary>
    public string? ExamplePermission =>
        !NoExample ? ApiPermissions.CrudPermission(ExampleModule, ExampleRoute) : null;

    /// <summary>
    /// True when the host wires the startup security guard (<c>AddModulusSecurityGuard</c>): every endpoint must resolve to a
    /// policy and every anonymous one needs a reason and an allow-list entry. Needs a sign-in to enforce anything, so not with
    /// <c>--auth none</c>.
    /// </summary>
    public bool UseSecurityGuard => UseAuth;

    /// <summary>
    /// True when the API host calls <c>AddModulusAuthorization</c> only for its fallback policy (endpoints closed by default):
    /// the guard is on and no example permission already registers it.
    /// </summary>
    public bool NeedsFallbackAuthorization => UseSecurityGuard && !AuthorizationStore;

    /// <summary>
    /// True when the app gets its own durable authorization store (the Authorization module: grants, scoped grants, approval limits,
    /// assignments, organization, entitlements) and the authorization administration API: every host with a sign-in, and a host whose
    /// example module needs a permission. Without it those stores live in memory and an administrator's changes are lost on restart.
    /// </summary>
    public bool AuthorizationStore => UseSecurityGuard || ExamplePermission is not null;

    /// <summary>
    /// The framework stores this app keeps in memory on purpose, listed under <c>Security:InMemoryStores:Allow</c>; any other store
    /// still in memory outside Development stops the app (<c>Mode: Fail</c>). The Idempotency-Key store is in memory only on a single
    /// node (no Redis); settings are durable only in the tenant store, so a single-company app keeps code-defined settings in memory.
    /// </summary>
    public IReadOnlyList<string> InMemoryStoreAllow =>
    [
        .. EnableIdempotency && !UseRedisCache ? new[] { "IIdempotencyStore" } : [],
        .. MultiTenancy ? [] : new[] { "ISettingStore" },
    ];

    /// <summary>BFF clients to generate (<c>--bff web,mobile,partner</c>), each its own project under <c>src/Bff</c>.</summary>
    public IReadOnlyList<string> Bff { get; set; } = [];

    /// <summary>True when the app has at least one BFF.</summary>
    public bool HasBff => Bff.Count > 0;

    /// <summary>Upstream services besides <c>api</c> the BFFs proxy to and call (<c>--services catalog=http://...,orders</c>).</summary>
    public IReadOnlyList<BffServiceModel> BffServices { get; set; } = [];

    /// <summary>
    /// True when a BFF (mobile, partner) or a service (<c>--services</c>) validates bearer tokens itself: the local token server
    /// then issues signed, unencrypted JWT access tokens (<c>Identity:EncryptAccessTokens=false</c>) so they can be checked against its JWKS.
    /// </summary>
    public bool HasBearerBff => Bff.Any(c => c is "mobile" or "partner") || BffServices.Count > 0;

    /// <summary>
    /// A service of a multi-company app (<c>modulus add-service</c>): its companies and memberships are the main API's, read from that
    /// API's tenant store database (<c>ConnectionStrings:Tenancy</c>), which this host neither migrates nor seeds (except in Testing,
    /// where <c>Tenancy:SharedStore</c> is false and the test database is its own).
    /// </summary>
    public bool SharedTenantStore { get; set; }

    /// <summary>The API host's HTTP port in Development (<c>launchSettings.json</c>): 5180, a service's own (5201+).</summary>
    public int ApiPort { get; set; } = 5180;

    /// <summary>True when a partner BFF exists: the token server then allows the client-credentials grant.</summary>
    public bool HasPartnerBff => Bff.Contains("partner");

    /// <summary>The BFF clients as the API's identity seeding registers them (client ids, Development redirect URIs).</summary>
    public IReadOnlyList<BffClientModel> BffClientModels => Bff.Select((client, i) =>
    {
        var port = BffClients.FirstPort + i;
        return new BffClientModel { Name = client, ClientId = $"{AppNameLower}-{client}", Port = port };
    }).ToList();

    /// <summary>What the example permission's registry entry says.</summary>
    public string ExamplePermissionDescription =>
        ApiPermissions.CrudPermissionDescription(CodeGen.Pluralize(ExampleEntity));

    /// <summary>The role that holds the example permission (the one the identity backend seeds the first administrator into).</summary>
    public string AdminRole => ApiPermissions.AdminRole;

    // ── Message Broker Configuration ────────────────────────────────
    /// <summary>Message broker: "none", "rabbitmq", or "kafka".</summary>
    public string MessageBroker { get; set; } = "none";

    /// <summary>True when any message broker is selected.</summary>
    public bool UseMessageBroker => MessageBroker != "none";

    /// <summary>True when RabbitMQ is selected.</summary>
    public bool UseRabbitMq => MessageBroker == "rabbitmq";

    /// <summary>True when Kafka is selected.</summary>
    public bool UseKafka => MessageBroker == "kafka";

    // ── Caching Configuration ───────────────────────────────────────
    /// <summary>Caching provider: "inmemory" or "redis".</summary>
    public string CachingProvider { get; set; } = "inmemory";

    /// <summary>True when Redis caching is selected.</summary>
    public bool UseRedisCache => CachingProvider == "redis";

    // ── Storage Configuration ───────────────────────────────────────
    /// <summary>Storage provider: "local", "s3", or "azureblobs".</summary>
    public string StorageProvider { get; set; } = "local";

    /// <summary>True when S3 storage is selected.</summary>
    public bool UseS3Storage => StorageProvider == "s3";

    /// <summary>
    /// The S3-compatible service the app stores files in: aws, wasabi, b2, r2 or minio. It sets the endpoint, region and addressing style
    /// the generated settings start with; the developer replaces the placeholders (<c>your-region</c>, <c>your-account-id</c>) and sets the
    /// keys (environment variables, never the settings file).
    /// </summary>
    public string S3Provider { get; set; } = "aws";

    /// <summary>The bucket name placeholder in the generated settings.</summary>
    public string S3BucketName => "your-bucket-name";

    /// <summary>The endpoint the generated settings start with ("" for AWS: the SDK picks the regional endpoint).</summary>
    public string S3Endpoint => S3Provider switch
    {
        "wasabi" => "https://s3.your-region.wasabisys.com",
        "b2" => "https://s3.your-region.backblazeb2.com",
        "r2" => "https://your-account-id.r2.cloudflarestorage.com",
        "minio" => "http://localhost:9000",
        _ => "",
    };

    /// <summary>The signing region the generated settings start with.</summary>
    public string S3Region => S3Provider switch
    {
        "wasabi" or "b2" => "your-region",
        "r2" => "auto",
        _ => "us-east-1",
    };

    /// <summary>"true" for a self-hosted server that needs bucket-in-path addressing (MinIO), else "false". JSON literal.</summary>
    public string S3ForcePathStyle => S3Provider == "minio" ? "true" : "false";

    /// <summary>True when Azure Blob storage is selected.</summary>
    public bool UseAzureStorage => StorageProvider == "azureblobs";

    // ── SignalR Configuration ───────────────────────────────────────
    /// <summary>SignalR backplane: "none", "redis", or "azure".</summary>
    public string SignalRBackplane { get; set; } = "none";

    /// <summary>True when Redis SignalR backplane is selected.</summary>
    public bool UseRedisSignalR => SignalRBackplane == "redis";

    /// <summary>True when Azure SignalR backplane is selected.</summary>
    public bool UseAzureSignalR => SignalRBackplane == "azure";

    // ── Production Hardening Features ───────────────────────────────
    /// <summary>Enable API versioning.</summary>
    public bool EnableApiVersioning { get; set; } = true;

    /// <summary>Enable rate limiting.</summary>
    public bool EnableRateLimiting { get; set; } = true;

    /// <summary>Enable health checks.</summary>
    public bool EnableHealthChecks { get; set; } = true;

    /// <summary>Enable feature flags.</summary>
    public bool EnableFeatureFlags { get; set; } = false;

    /// <summary>Enable CORS.</summary>
    public bool EnableCors { get; set; } = true;

    /// <summary>Enable security headers.</summary>
    public bool EnableSecurityHeaders { get; set; } = true;

    /// <summary>Enable HTTP idempotency.</summary>
    public bool EnableIdempotency { get; set; } = false;

    /// <summary>Enable request correlation.</summary>
    public bool EnableCorrelation { get; set; } = true;

    /// <summary>Enable secrets guard.</summary>
    public bool EnableSecretsGuard { get; set; } = true;

    /// <summary>Enable personal data protection.</summary>
    public bool EnablePersonalDataProtection { get; set; } = false;
}

/// <summary>
/// Model for generating a module project.
/// </summary>
/// <remarks>
/// The layout produces five projects per module: <c>Domain</c>, <c>Application</c>,
/// <c>IntegrationEvents</c>, <c>Infrastructure</c>, <c>Presentation</c>. Application references
/// IntegrationEvents, so other modules reference only that project's contracts. DTOs live under
/// <c>Application/Dtos</c>. There is no per-module Tests project; tests live at the solution root.
/// </remarks>
internal sealed class ModuleModel
{
    /// <summary>The scope of the module's database name: a service's name, else null.</summary>
    public string? DatabaseScope { get; set; }

    public string RootNamespace { get; set; } = "";
    public string ModuleName { get; set; } = "";        // "Catalog"
    public string ModuleNamespace { get; set; } = "";   // "MyApp.Modules.Catalog"

    /// <summary>Framework NuGet package version stamped into generated csproj files.</summary>
    public string FrameworkVersion => Services.FrameworkVersion.Current;

    // ── Database provider ──────────────────────────────────────────
    /// <summary>"SQLite", "SqlServer", "PostgreSQL", or "MySQL".</summary>
    public string DbProvider { get; set; } = "SQLite";
    /// <summary>The .NET target the app is generated for; decides the EF Core provider version.</summary>
    public string TargetFramework { get; set; } = AppFramework.Default;

    /// <summary>
    /// Keyset (cursor) paging is generated only where the framework can order a Guid v7 key by position: PostgreSQL on .NET 10.
    /// Other engines and targets get offset paging only.
    /// </summary>
    public bool CursorPaging => DbProvider == "PostgreSQL" && TargetFramework == "net10.0";

    /// <summary>The host runs the AI connector, so the module's design-time factory passes the change-journal contributor (migrations then include <c>ai_changes</c>).</summary>
    public bool AiJournal { get; set; }

    /// <summary>
    /// The app signs users in, as the generated endpoints need it. <c>app</c> sets it from its own model (the host files do not
    /// exist yet when the module is generated); left null, the templates read it from the host (<see cref="AppAuth"/>).
    /// </summary>
    public bool? UseAuth { get; set; }

    /// <summary>
    /// The entity's properties that the generated DTOs, commands, endpoints and endpoints carry, <c>Name</c> first. Name only
    /// unless generate-crud reads the entity class (<see cref="CrudFields.Resolve"/>).
    /// </summary>
    public IReadOnlyList<CrudField> Fields { get; set; } = CrudFields.NameOnly;

    /// <summary>EF Core DbContextOptions extension method name.</summary>
    public string UseDbMethod => DbProviderInfo.UseMethod(DbProvider);

    /// <summary>EF Core package name for the provider.</summary>
    public string EfProviderPackage => DbProviderInfo.Package(DbProvider);

    /// <summary>EF Core package version for the provider.</summary>
    public string EfProviderVersion => DbProviderInfo.Version(DbProvider);

    /// <summary>Per-module connection string (fallback if not in appsettings).</summary>
    public string ConnectionString =>
        DbProviderInfo.ConnectionString(DbProvider, ModuleName, DatabaseScope);

    // ── Migration engine ───────────────────────────────────────────
    /// <summary>
    /// Migration engine: "efcore" (default, EF Core migrations authored in
    /// Infrastructure/Migrations) or "dbsh" (SQL-first migrations under
    /// Infrastructure/Database, applied by the external dbsh tool).
    /// </summary>
    public string MigrationEngine { get; set; } = "efcore";

    /// <summary>True when the module's schema is managed by dbsh SQL migrations.</summary>
    public bool UseDbsh => MigrationEngine == "dbsh";

    /// <summary>dbsh provider id for the module's database ("sqlite", ...).</summary>
    public string DbshProvider => DbProviderInfo.DbshProvider(DbProvider);

    /// <summary>
    /// Environment variable dbsh expands for the module's connection string
    /// (e.g. <c>CATALOG_CONNECTION</c> — referenced as <c>${CATALOG_CONNECTION}</c>
    /// in the generated migration.json so no secret is ever committed).
    /// </summary>
    public string DbshConnectionEnvVar => $"{ModuleName.ToUpperInvariant()}_CONNECTION";

    /// <summary>
    /// The <c>${MODULE_CONNECTION}</c> expansion token for the generated
    /// migration.json (dbsh expands <c>${VAR}</c> tokens from the environment).
    /// Pre-built as one value because Scriban would treat a literal <c>{</c>
    /// before a <c>{{ }}</c> block as part of the tag delimiter.
    /// </summary>
    public string DbshConnectionStringToken => "${" + DbshConnectionEnvVar + "}";

    // ── Layer project names (5-project layout) ────────────────────
    public string DomainProject => $"{ModuleNamespace}.Domain";
    public string ApplicationProject => $"{ModuleNamespace}.Application";
    public string IntegrationEventsProject => $"{ModuleNamespace}.IntegrationEvents";
    public string InfrastructureProject => $"{ModuleNamespace}.Infrastructure";
    public string PresentationProject => $"{ModuleNamespace}.Presentation";

    /// <summary>
    /// True for a module generated before the separate IntegrationEvents project: its events stay in
    /// <c>Application/IntegrationEvents</c> under the old namespace, so <c>generate-crud</c> keeps writing there.
    /// </summary>
    public bool LegacyIntegrationEvents { get; set; }

    /// <summary>The namespace of the module's integration events (<c>{Module}.IntegrationEvents</c>).</summary>
    public string IntegrationEventsNamespace => LegacyIntegrationEvents
        ? $"{ModuleNamespace}.Application.IntegrationEvents"
        : $"{ModuleNamespace}.IntegrationEvents";

    // Lower-cased module name, used for table prefix + integration event type strings.
    public string ModuleNameLower => ModuleName.ToLowerInvariant();

    // ── Entity being scaffolded (null when generating a blank module) ──
    // Scriban treats "" as truthy, so blank modules must leave these null.
    public string? EntityName { get; set; }       // "Product"
    public string? EntityNameLower { get; set; }  // "product"
    public string? RouteName { get; set; }        // "products"

    /// <summary>
    /// The permission (e.g. <c>catalog:products:manage</c>) the generated API endpoints require, or null when the host
    /// has no identity backend whose <c>Admin</c> role could hold it (then they are as open as the rest of that host). See
    /// <see cref="ApiPermissions.CrudPermission"/>.
    /// </summary>
    public string? RequiredPermission { get; set; }

    /// <summary>
    /// The host keeps companies apart (<c>modulus app --multi-tenancy</c>, detected by <c>AddMultiTenancy(</c> in Program.cs):
    /// the entity implements <c>IHasTenantId</c> and gets a tenant-isolation test.
    /// </summary>
    public bool MultiTenant { get; set; }

    /// <summary>Pascal-case plural of <see cref="EntityName"/> (e.g. "Products").</summary>
    public string? EntityPlural => string.IsNullOrEmpty(EntityName)
        ? null
        : CodeGen.Pluralize(EntityName);
}

/// <summary>
/// Model for generating a single command or query handler within an existing module,
/// without creating a full CRUD set.
/// </summary>
internal sealed class FeatureModel
{
    public string RootNamespace { get; set; } = "";
    public string ModuleName { get; set; } = "";        // "Catalog"
    public string ModuleNamespace { get; set; } = "";   // "MyApp.Modules.Catalog"

    // Feature name: "CreateOrder", "PublishEvent", etc.
    public string FeatureName { get; set; } = "";

    // Lowercase first letter: "createOrder", "publishEvent"
    public string FeatureNameLower { get; set; } = "";

    // 4-layer project names
    public string ApplicationProject => $"{ModuleNamespace}.Application";
    public string InfrastructureProject => $"{ModuleNamespace}.Infrastructure";

    public string ModuleNameLower => ModuleName.ToLowerInvariant();
}
