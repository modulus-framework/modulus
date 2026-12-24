using Spectre.Console;

namespace Modulus.Cli.Services;

/// <summary>
/// Every command, grouped as <c>modulus help</c> shows them. <c>CommandCatalogTests</c> checks it lists exactly the commands
/// <c>Program</c> registers, so a new command cannot be left out of the help.
/// </summary>
internal static class CommandCatalog
{
    internal sealed record Entry(string Name, string Arguments, string Description);

    internal sealed record Group(string Title, IReadOnlyList<Entry> Commands);

    public static readonly IReadOnlyList<Group> Groups =
    [
        new("Create", [
            new("app", "[name]", "Create an API app: a modular monolith, or microservices with --bff and --services"),
            new("module", "<name>", "Create a standalone business module"),
            new("add-module", "<name>", "Add a business module to this app"),
            new("add-service", "<name>", "Add a microservice with its own API, module, database and port"),
            new("add-bff", "<client>", "Add a web, mobile or partner backend for frontend"),
        ]),
        new("Generate code", [
            new("generate-crud", "<Entity>", "Entity, repository, commands, queries and endpoints"),
            new("generate-command", "<Name>", "One command and its handler"),
            new("generate-query", "<Name>", "One query and its handler"),
            new("generate-grpc", "<Entity>", "Expose an entity's CRUD over gRPC"),
            new("generate-graphql", "<Entity>", "Expose an entity's CRUD over GraphQL"),
            new("generate-bff-endpoint", "<Name>", "An aggregate endpoint in a BFF"),
        ]),
        new("Add features", [
            new("add-messaging", "", "Messaging bus and transport (outbox and inbox)"),
            new("add-webhooks", "", "Signed outgoing webhooks for integration events"),
            new("add-realtime", "", "Push integration events to clients (SSE, SignalR)"),
            new("add-analytics", "", "Analytics layer (ClickHouse, OpenLineage)"),
            new("add-ai", "", "The AI platform's read-only connector"),
            new("add-search", "", "Full-text search (OpenSearch or Solr)"),
            new("add-storage", "", "File storage on S3, Azure Blob or Google Cloud"),
            new("add-jobs", "", "Quartz job scheduler"),
            new("add-keyvault", "", "Secrets from Azure Key Vault"),
            new("add-openbao", "", "Secrets from OpenBao"),
            new("add-media", "", "Media library"),
            new("add-notifications", "", "Notification inbox and channel preferences"),
            new("add-localization", "", "Translations in the database"),
            new("add-tenant-lifecycle", "", "Company data export, offboarding and retention"),
            new("add-audit-store", "", "Business and security audit logs in a database"),
            new("add-authorization-store", "", "Authorization store with its own migrations"),
            new("add-deployment", "", "Production container files (Dockerfile, compose, TLS)"),
        ]),
        new("Database", [
            new("migrate add", "<Name>", "Scaffold a migration in each module"),
            new("migrate update", "", "Apply pending migrations to each module's database"),
        ]),
        new("Inspect", [
            new("list", "", "Modules, entities and migrations of this app"),
            new("describe", "", "Hosts, modules, BFFs and features (--json for tools)"),
            new("info", "", "Overview of the host, features and modules"),
            new("doctor", "", "Check the .NET SDK, tools and the app's structure"),
        ]),
        new("Packages and CLI", [
            new("outdated", "", "Packages with a newer version"),
            new("update", "", "Update packages (with backup and rollback)"),
            new("version", "", "CLI, framework and runtime versions; checks for a newer CLI"),
            new("help", "[command]", "This list, or a command's options"),
        ]),
    ];

    /// <summary>Writes the usage and the command list (<c>modulus</c>, <c>modulus help</c>).</summary>
    public static void WriteHelp()
    {
        AnsiConsole.MarkupLine($"[bold cyan]{Markup.Escape(CliInfo.Header)}[/]");
        AnsiConsole.MarkupLine("[grey]The modular-monolith and microservices framework for .NET[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]Usage:[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("    modulus [green]<command>[/] [grey]<target>[/] [[options]]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]Command List:[/]");

        // One grid for every group, so the descriptions line up and a wrapped one stays in its column on a narrow terminal.
        var grid = new Grid()
            .AddColumn(new GridColumn().PadLeft(2).PadRight(2).NoWrap())
            .AddColumn(new GridColumn());
        foreach (var group in Groups)
        {
            grid.AddEmptyRow();
            grid.AddRow($"[bold]{Markup.Escape(group.Title)}[/]", "");
            foreach (var command in group.Commands)
            {
                var arguments = command.Arguments.Length > 0 ? " " + command.Arguments : "";
                grid.AddRow($"  [green]{Markup.Escape(command.Name)}[/][grey]{Markup.Escape(arguments)}[/]", Markup.Escape(command.Description));
            }
        }

        AnsiConsole.Write(grid);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]Options for every command:[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("    [green]--dry-run[/]         Show what would change without writing anything");
        AnsiConsole.MarkupLine("    [green]--force[/]           Overwrite files and skip confirmations");
        AnsiConsole.MarkupLine("    [green]-v, --verbose[/]     Detailed output");
        AnsiConsole.MarkupLine("    [green]-q, --quiet[/]       Only errors and the summary");
        AnsiConsole.MarkupLine("    [green]--json[/]            One JSON document for tools");
        AnsiConsole.MarkupLine("    [green]-h, --help[/]        A command's options and examples");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]Without a command:[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("    [green]-v, -V, --version[/] CLI, framework and .NET versions");
        AnsiConsole.MarkupLine("    [green]-h, --help[/]        This list");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]Aliases:[/] [green]new[/] = app, [green]ls[/] = list");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]Get started:[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("    modulus [green]app[/] MyApp       [grey]create an application (asks for the options)[/]");
        AnsiConsole.MarkupLine("    modulus [green]doctor[/]          [grey]check your SDK, tools and app[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("For detailed help on a command, type [green]modulus help <command>[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"See the documentation for more info: [link]{CliInfo.DocsUrl}[/]");
    }

    /// <summary>
    /// Rewrites the ABP-style forms Spectre does not know: <c>help</c> (the list), <c>help &lt;command&gt;</c> (that command's
    /// <c>--help</c>) and <c>--version</c> / <c>-V</c> / a lone <c>-v</c> (the <c>version</c> command).
    /// </summary>
    public static string[] Normalize(string[] args)
    {
        if (args.Length == 0)
            return args;
        // "-v" alone is the version (with a command it is --verbose).
        if (args[0] is "--version" or "-V" || args is ["-v"])
            return ["version", .. args[1..]];
        if (args[0] is "help" or "--help" or "-h" or "-?")
            return args.Length == 1 ? [] : [.. args[1..], "--help"];
        return args;
    }

    /// <summary>Whether a command prints the <c>Modulus CLI x.y.z</c> header line first (not for help, version or machine output).</summary>
    public static bool ShowsHeader(string[] args)
        => args.Length > 0
            && args[0] is not ("version" or "help")
            && !args.Any(a => a is "--json" or "-q" or "--quiet" or "--help" or "-h" or "-?");
}
