using Modulus.Cli.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Modulus.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        UseUtf8Output();
        args = CommandCatalog.Normalize(args);
        var app = new CommandApp<DefaultCommand>();
        app.Configure(config =>
        {
            config.SetApplicationName("modulus");
            config.SetApplicationVersion(CliInfo.Version);
            config.ValidateExamples();
            // A mistyped option must fail, not be ignored ('--databse PostgreSQL' would otherwise create a SQLite app).
            config.UseStrictParsing();
            // A wrong command line reads like every other failure, and says where the right one is described.
            config.SetExceptionHandler((ex, _) =>
            {
                if (ex is CommandAppException { Pretty: { } pretty })
                    AnsiConsole.Write(pretty);
                else
                    Ux.Error(Markup.Escape(ex.Message));
                AnsiConsole.MarkupLine("[grey]Run[/] modulus help [grey]for the commands, or[/] modulus help <command> [grey]for one command's options.[/]");
                return -1;
            });

            // ── Scaffolding ────────────────────────────────────────────
            config.AddCommand<Commands.NewAppCommand>("app")
                .WithAlias("new")
                .WithDescription("Create a new Modulus application with comprehensive interactive configuration.")
                .WithExample("app", "MyCompany.MyApp")
                .WithExample("app", "MyApp", "--database", "SqlServer")
                .WithExample("app", "MyApp")
                .WithExample("app", "MyApp", "--with-example")
                .WithExample("app", "MyApp", "--message-broker", "rabbitmq", "--caching", "redis")
                .WithExample("app", "MyApp", "--storage", "s3", "--enable-feature-flags")
                .WithExample("app") // interactive wizard
                ;

            config.AddCommand<Commands.NewModuleCommand>("module")
                .WithDescription("Create a new standalone business module.")
                .WithExample("module", "Catalog", "--app", "MyApp");

            config.AddCommand<Commands.AddModuleCommand>("add-module")
                .WithDescription("Add a business module to an existing application.")
                .WithExample("add-module", "Orders");

            config.AddCommand<Commands.AddServiceCommand>("add-service")
                .WithDescription("Add a microservice (its own API, module, database and port under src/Services) that trusts the app's sign-in; every BFF routes /api/{name} to it.")
                .WithExample("add-service", "Catalog");

            config.AddCommand<Commands.AddBffCommand>("add-bff")
                .WithDescription("Add a Backend for Frontend (web, mobile or partner) to an existing application.")
                .WithExample("add-bff", "mobile");
            config.AddCommand<Commands.GenerateBffEndpointCommand>("generate-bff-endpoint")
                .WithDescription("Scaffold an aggregate endpoint in a BFF that composes several modules' data for one screen.")
                .WithExample("generate-bff-endpoint", "Dashboard", "--bff", "mobile", "--modules", "Catalog,Orders");
            config.AddCommand<Commands.GenerateGrpcCommand>("generate-grpc")
                .WithDescription("Expose an entity's CRUD commands and queries over gRPC (contract, service, host wiring, optional BFF clients).")
                .WithExample("generate-grpc", "Product", "--module", "Catalog", "--bff", "mobile");
            config.AddCommand<Commands.GenerateGraphQLCommand>("generate-graphql")
                .WithDescription("Expose an entity's CRUD commands and queries over GraphQL (graph type, module fields, host wiring, optional BFF route).")
                .WithExample("generate-graphql", "Product", "--module", "Catalog", "--bff", "mobile");
            config.AddCommand<Commands.AddAnalyticsCommand>("add-analytics")
                .WithDescription("Add the analytics layer: ClickHouse sink and OpenLineage emitter wiring, settings, and a local ClickHouse and RabbitMQ compose file.")
                .WithExample("add-analytics")
                .WithExample("add-analytics", "--no-compose");
            config.AddCommand<Commands.AddMessagingCommand>("add-messaging")
                .WithDescription("Add the messaging bus to the API host: packages, bus and transport (PostgreSQL with the transactional outbox and inbox, RabbitMQ or in-memory), settings.")
                .WithExample("add-messaging")
                .WithExample("add-messaging", "--transport", "rabbitmq");
            config.AddCommand<Commands.AddWebhooksCommand>("add-webhooks")
                .WithDescription("Add outgoing webhooks: integration events delivered, signed, to tenant subscriptions (store module, host wiring, management API).")
                .WithExample("add-webhooks")
                .WithExample("add-webhooks", "--events", "catalog.product-created.v1");
            config.AddCommand<Commands.AddTenantLifecycleCommand>("add-tenant-lifecycle")
                .WithDescription("Add the tenant data lifecycle: exports of a company's data, offboarding, legal holds, retention (store module, host wiring, export endpoints). Needs multi-tenancy.")
                .WithExample("add-tenant-lifecycle");
            config.AddCommand<Commands.AddAuditStoreCommand>("add-audit-store")
                .WithDescription("Keep the business audit log and the hash-chained security audit in a database (store module, host wiring, settings).")
                .WithExample("add-audit-store");
            config.AddCommand<Commands.AddDeploymentCommand>("add-deployment")
                .WithDescription("Write the production container files: Dockerfile, docker-compose with Traefik and automatic TLS, a documented .env.example, and the token server's certificate folder.")
                .WithExample("add-deployment", "--host", "shop.example.com", "--email", "ops@example.com");
            config.AddCommand<Commands.AddAuthorizationStoreCommand>("add-authorization-store")
                .WithDescription("Move an app's authorization store to its own context with migrations (Authorization module), so production can create its schema.")
                .WithExample("add-authorization-store");
            config.AddCommand<Commands.AddOpenBaoCommand>("add-openbao")
                .WithDescription("Keep secrets in OpenBao (read-only in the API host), with --tenant-databases for per-tenant connection strings; settings and dev bootstrap.")
                .WithExample("add-openbao")
                .WithExample("add-openbao", "--auth", "approle", "--tenant-databases");
            config.AddCommand<Commands.AddRealtimeCommand>("add-realtime")
                .WithDescription("Push integration events to connected clients over SSE (and SignalR with --signalr), filtered by tenant and permission; relays /realtime through BFFs.")
                .WithExample("add-realtime")
                .WithExample("add-realtime", "--bff", "web,mobile")
                .WithExample("add-realtime", "--signalr");
            config.AddCommand<Commands.AddSearchCommand>("add-search")
                .WithDescription("Add full-text search (OpenSearch or Solr) behind ISearchIndex: package, registration and the Search settings.")
                .WithExample("add-search")
                .WithExample("add-search", "--provider", "solr");
            config.AddCommand<Commands.AddStorageCommand>("add-storage")
                .WithDescription("Move file storage to the cloud (S3, Azure Blob Storage or Google Cloud Storage): package, registration and the Storage settings.")
                .WithExample("add-storage")
                .WithExample("add-storage", "--provider", "azure");
            config.AddCommand<Commands.AddJobsCommand>("add-jobs")
                .WithDescription("Add the Quartz job scheduler behind IJobScheduler (enqueue, schedule and recurring jobs).")
                .WithExample("add-jobs");
            config.AddCommand<Commands.AddKeyVaultCommand>("add-keyvault")
                .WithDescription("Read secrets from Azure Key Vault (DefaultAzureCredential, read-only): package, registration and the Secrets settings.")
                .WithExample("add-keyvault");
            config.AddCommand<Commands.AddMediaCommand>("add-media")
                .WithDescription("Add the media library: validated uploads with tenant-scoped metadata in a store module of its own, and the /api/media endpoints.")
                .WithExample("add-media");
            config.AddCommand<Commands.AddNotificationsCommand>("add-notifications")
                .WithDescription("Add the notification inbox and channel preferences: a store module of its own and the /api/notifications endpoints.")
                .WithExample("add-notifications");
            config.AddCommand<Commands.AddLocalizationCommand>("add-localization")
                .WithDescription("Keep translations in the database (runtime-edited) instead of memory: a store module of its own.")
                .WithExample("add-localization");
            config.AddCommand<Commands.AddAiCommand>("add-ai")
                .WithDescription("Host the AI platform's connector (wire contract v1) in the API host: read-only capabilities, record lookups, extraction and the change feed, behind the platform's API key and signed user envelope.")
                .WithExample("add-ai");

            // ── Code generation ────────────────────────────────────────
            config.AddCommand<Commands.GenerateCrudCommand>("generate-crud")
                .WithDescription("Generate CRUD endpoints, handlers, and entity for a domain object.")
                .WithExample("generate-crud", "Product", "--module", "Catalog");

            config.AddCommand<Commands.GenerateCommandCommand>("generate-command")
                .WithDescription("Generate a single command handler in a module.")
                .WithExample("generate-command", "PublishOrder", "--module", "Orders");

            config.AddCommand<Commands.GenerateQueryCommand>("generate-query")
                .WithDescription("Generate a single query handler in a module.")
                .WithExample("generate-query", "GetOrderDetails", "--module", "Orders");

            // ── EF Core migrations (per-module) ────────────────────────
            config.AddBranch("migrate", migrate =>
            {
                migrate.SetDescription("Author and apply EF Core migrations per module.");

                migrate.AddCommand<Commands.MigrateAddCommand>("add")
                    .WithDescription("Scaffold a migration in each module's Infrastructure project.")
                    .WithExample("migrate", "add", "InitialCreate")
                    .WithExample("migrate", "add", "AddOrderTotals", "--module", "Orders");

                migrate.AddCommand<Commands.MigrateUpdateCommand>("update")
                    .WithDescription("Apply pending migrations to each module's database.")
                    .WithExample("migrate", "update")
                    .WithExample("migrate", "update", "--module", "Orders");
            });

            // ── Introspection ──────────────────────────────────────────
            config.AddCommand<Commands.ListCommand>("list")
                .WithAlias("ls")
                .WithDescription("List every business module in this app (provider, entities, migrations).")
                .WithExample("list");
            config.AddCommand<Commands.DescribeCommand>("describe")
                .WithDescription("Describe the app (hosts, modules and entities, BFFs, wired features); with --json, for tools that drive the CLI.")
                .WithExample("describe")
                .WithExample("describe", "--json");

            config.AddCommand<Commands.InfoCommand>("info")
                .WithDescription("Show an overview of this Modulus app (host, features, modules).")
                .WithExample("info");

            config.AddCommand<Commands.DoctorCommand>("doctor")
                .WithDescription("Check the .NET SDK, dotnet-ef tool, and that this app is well-formed.")
                .WithExample("doctor");

            // ── Version management ─────────────────────────────────────
            config.AddCommand<Commands.OutdatedCommand>("outdated")
                .WithDescription("Show outdated packages in the current application.")
                .WithExample("outdated")
                .WithExample("outdated", "--framework-only");

            config.AddCommand<Commands.VersionCommand>("version")
                .WithDescription("Show the CLI, framework and .NET versions, and whether a newer CLI is on NuGet.")
                .WithExample("version")
                .WithExample("version", "--offline");

            config.AddCommand<Commands.UpdateCommand>("update")
                .WithDescription("Update packages to latest versions.")
                .WithExample("update")
                .WithExample("update", "--dry-run")
                .WithExample("update", "--framework-only")
                .WithExample("update", "--force");
        });

        // The update check runs alongside the command; its notice prints after the command's own output.
        // Like "ABP CLI 9.0.0": every command starts with the CLI's name and version.
        if (CommandCatalog.ShowsHeader(args))
        {
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(CliInfo.Header)}[/]");
            AnsiConsole.WriteLine();
        }

        var updateCheck = CliUpdateNotifier.Start(args);
        var exitCode = app.Run(args);
        CliUpdateNotifier.Finish(updateCheck, args);
        return exitCode;
    }

    /// <summary>UTF-8 (no byte-order mark) so symbols and box lines are not garbled by the console's code page.</summary>
    private static void UseUtf8Output()
    {
        try
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (IOException)
        {
            // No console to configure; the default encoding stays.
        }
    }
}

/// <summary><c>modulus</c> with no command, and <c>modulus help</c>: usage and the command list, in the ABP CLI's layout.</summary>
internal sealed class DefaultCommand : Command
{
    public override int Execute(CommandContext context)
    {
        CommandCatalog.WriteHelp();
        return 0;
    }
}
