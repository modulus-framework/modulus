using System.ComponentModel;
using Modulus.Cli.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Modulus.Cli.Commands;

/// <summary>
/// <c>modulus add-webhooks [--events a,b]</c>: adds outgoing webhooks to an app. It generates the store module
/// (<c>src/Modules/{App}.Modules.Webhooks/{App}.Modules.Webhooks.Infrastructure</c>: <c>AppWebhooksDbContext</c>, its
/// design-time factory and <c>WebhooksModule</c>), wires the API host (the module, <c>AddModulusWebhooks</c> with one
/// <c>AddEvent</c> per integration event, the Admin grant, <c>MapModulusWebhooks</c>, settings) and adds a test class.
/// Existing files are never overwritten and edits are idempotent, so running it again only adds events created since.
/// </summary>
internal sealed class AddWebhooksCommand : Command<AddWebhooksCommand.Settings>
{
    private readonly TemplateEngine _templates = new();

    internal sealed class Settings : ModulusSettings
    {
        [Description("Integration events to expose, by event name or type name (comma-separated). Default: every [[IntegrationEventName]] event in the modules' IntegrationEvents projects.")]
        [CommandOption("--events")]
        public string? Events { get; init; }
    }

    public override int Execute(CommandContext ctx, Settings s)
    {
        s.Apply();
        return CommandRunner.Run(() => new AddWebhooksCommand().ExecuteCore(s, Environment.CurrentDirectory));
    }

    internal int ExecuteCore(Settings s, string startDir)
    {
        var app = ModuleDiscovery.Inventory(startDir)
            ?? throw new InvalidOperationException("No .slnx file found in the current directory tree. Run this command from within a Modulus application.");
        if (!File.Exists(app.ProgramCsPath))
            throw new InvalidOperationException($"Program.cs not found at {app.ProgramCsPath}.");

        var events = SelectEvents(WebhooksWiring.FindIntegrationEvents(app.SolutionDir), s.Events);
        var host = ApiHostFiles.ReadAll(app.ProgramCsPath);
        var hasAdminRole = ApiPermissions.HasAdminRole(host);
        var grantsAdmin = hasAdminRole && host.Contains("AddModulusAuthorization(", StringComparison.Ordinal);
        var provider = app.Modules.Select(m => m.DatabaseProvider).FirstOrDefault(p => NewAppCommand.KnownProviders.Contains(p)) ?? "SQLite";
        var model = new WebhooksModel
        {
            RootNamespace = app.RootNamespace,
            DbProvider = provider,
            DatabaseScope = DbProviderInfo.ScopeOf(app.SolutionDir),
            Events = events,
            TargetFramework = AppFramework.Resolve(app.ProgramCsPath),
            HasAdminRole = hasAdminRole,
            MultiTenancy = host.Contains("AddMultiTenancy(", StringComparison.Ordinal),
        };

        var written = new List<string>();
        var hints = new List<string>();

        // ── Store module ────────────────────────────────────────────
        var moduleDir = Path.Combine(app.SolutionDir, "src", "Modules", model.WebhooksNamespace);
        var infraName = $"{model.WebhooksNamespace}.Infrastructure";
        var infraDir = Path.Combine(moduleDir, infraName);
        var infraCsproj = Path.Combine(infraDir, $"{infraName}.csproj");
        Write("webhooks/infrastructure.csproj", model, infraCsproj, written, app);
        Write("webhooks/AppWebhooksDbContext", model, Path.Combine(infraDir, "AppWebhooksDbContext.cs"), written, app);
        Write("webhooks/AppWebhooksDbContextFactory", model, Path.Combine(infraDir, "AppWebhooksDbContextFactory.cs"), written, app);
        Write("webhooks/WebhooksModule", model, Path.Combine(infraDir, "WebhooksModule.cs"), written, app);
        if (!Ux.DryRun)
            SolutionHelper.AddProject(app.SolutionPath, Path.GetRelativePath(app.SolutionDir, infraCsproj));

        // ── API host ────────────────────────────────────────────────
        var apiDir = Path.GetDirectoryName(app.ApiProjectPath)!;
        var reference = Path.GetRelativePath(apiDir, infraCsproj).Replace('\\', '/');
        Edit(app.ApiProjectPath, t => WebhooksWiring.EnsureApiProjectReference(t, reference), written, app);
        var changed = Edit(ApiHostFiles.ModulesFile(app.ProgramCsPath), t => WebhooksWiring.EnsureApiModule(t, model.WebhooksNamespace), written, app);
        changed |= Edit(ApiHostFiles.FeatureServicesFile(app.ProgramCsPath), t => WebhooksWiring.EnsureApiServices(t, events, grantsAdmin ? ApiPermissions.AdminRole : null), written, app);
        changed |= Edit(ApiHostFiles.FeatureEndpointsFile(app.ProgramCsPath), WebhooksWiring.EnsureApiEndpoints, written, app);
        if (!changed && !host.Contains("MapModulusWebhooks(", StringComparison.Ordinal))
        {
            hints.Add("Add modules.AddModule<WebhooksModule>() to the AddModulus callback (Composition/ModuleRegistration.cs), builder.Services.AddModulusWebhooks(builder.Configuration, webhooks => { webhooks.AddEvent<...>(); }) to Configuration/FeatureServicesSetup.cs and app.MapModulusWebhooks() to Endpoints/FeatureEndpoints.cs.");
        }

        if (hasAdminRole && !grantsAdmin)
            hints.Add("Grant webhooks:manage to the administrators: builder.Services.AddModulusAuthorization() and AddPermissionGrants(grants => grants.GrantToRole(\"Admin\", \"webhooks:manage\")).");
        else if (!hasAdminRole)
            hints.Add("No Admin role in this host: callers need a \"permission\" claim of webhooks:manage (or a grant through AddModulusAuthorization) to manage subscriptions.");

        Edit(Path.Combine(apiDir, "appsettings.json"), t => WebhooksWiring.EnsureSettings(t, "Production", model.WebhooksConnectionString), written, app);
        Edit(Path.Combine(apiDir, "appsettings.Development.json"), t => WebhooksWiring.EnsureSettings(t, "Development", null), written, app);
        if (model.MultiTenancy && grantsAdmin)
        {
            // Grants belong to a company: the first-boot grant is written in the host context, which no company sees, so the administrators
            // of each new company get the permission from their starting grants.
            Edit(Path.Combine(apiDir, "appsettings.json"), t => TenantLifecycleWiring.EnsureCompanyGrant(t, ApiPermissions.AdminRole, "webhooks:manage"), written, app);
            hints.Add("New companies get webhooks:manage from CompanyProvisioning:Grants. Companies that already exist get it at the next start when the host calls TopUpCompanyGrantsAsync() (apps generated by this CLI version do); otherwise give their administrators webhooks:manage through the authorization API (POST grants).");
        }

        // ── Tests ───────────────────────────────────────────────────
        var testsDir = Path.Combine(app.SolutionDir, "tests", $"{app.RootNamespace}.Tests");
        if (Directory.Exists(testsDir))
        {
            var testingSettings = Path.Combine(apiDir, "appsettings.Testing.json");
            if (!File.Exists(testingSettings))
            {
                Ux.WriteFile(testingSettings, "{\n}\n");
                written.Add(Path.GetRelativePath(app.SolutionDir, testingSettings).Replace('\\', '/'));
            }

            Edit(testingSettings, t => WebhooksWiring.EnsureSettings(t, "Testing", null), written, app);
            Write("webhooks/WebhookTests", model, Path.Combine(testsDir, "WebhookTests.cs"), written, app);
        }

        AnsiConsole.MarkupLine("[green]✓[/] Webhooks with {0} event(s)", events.Count);
        foreach (var e in events)
            AnsiConsole.MarkupLine("  [cyan]{0}[/] [grey]({1})[/]", Markup.Escape(e.Name), Markup.Escape(e.TypeName));
        foreach (var f in written.Distinct())
            AnsiConsole.MarkupLine("  [green]→[/] [grey]{0}[/]", Markup.Escape(f));
        foreach (var hint in hints)
            AnsiConsole.MarkupLine("  [yellow]![/] {0}", Markup.Escape(hint));
        if (events.Count == 0)
            AnsiConsole.MarkupLine("  [yellow]![/] No [[IntegrationEventName]] event found: declare one in a module's IntegrationEvents project and run modulus add-webhooks again.");
        AnsiConsole.MarkupLine("  [grey]An event reaches subscribers once a module publishes it (IModuleBus, or the outbox). Manage subscriptions at /api/webhooks.[/]");
        AnsiConsole.MarkupLine("  [grey]Signing secrets are encrypted with ASP.NET Data Protection: persist and share its key ring in production.[/]");
        return 0;
    }

    /// <summary>Every event, or the ones <paramref name="option"/> names (by event name or type name).</summary>
    internal static IReadOnlyList<WebhooksWiring.IntegrationEventInfo> SelectEvents(
        IReadOnlyList<WebhooksWiring.IntegrationEventInfo> events, string? option)
    {
        if (string.IsNullOrWhiteSpace(option))
            return events;

        var selected = new List<WebhooksWiring.IntegrationEventInfo>();
        foreach (var wanted in option.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = events.FirstOrDefault(e => string.Equals(e.Name, wanted, StringComparison.OrdinalIgnoreCase)
                                                   || string.Equals(e.TypeName, wanted, StringComparison.Ordinal))
                ?? throw new ArgumentException(events.Count == 0
                    ? $"Unknown event '{wanted}': the modules declare no [IntegrationEventName] event."
                    : $"Unknown event '{wanted}'. Events: {string.Join(", ", events.Select(e => e.Name))}.");
            if (!selected.Contains(match))
                selected.Add(match);
        }

        return selected;
    }

    internal sealed class WebhooksModel
    {
        public string? DatabaseScope { get; init; }

        public string RootNamespace { get; init; } = "";
        public string DbProvider { get; init; } = "SQLite";
        public string TargetFramework { get; init; } = AppFramework.Default;
        public IReadOnlyList<WebhooksWiring.IntegrationEventInfo> Events { get; init; } = [];
        public bool HasAdminRole { get; init; }
        public bool MultiTenancy { get; init; }
        public string AdminRole => ApiPermissions.AdminRole;
        public string WebhooksNamespace => $"{RootNamespace}.Modules.Webhooks";
        public string FrameworkVersion => Services.FrameworkVersion.Current;
        public string EfProviderPackage => DbProviderInfo.Package(DbProvider);
        public string EfProviderVersion => DbProviderInfo.Version(DbProvider);
        public string UseDbMethod => DbProviderInfo.UseMethod(DbProvider);
        public string WebhooksConnectionString => DbProviderInfo.ConnectionString(DbProvider, "Webhooks", DatabaseScope);
    }

    private void Write(string template, WebhooksModel model, string path, List<string> written, ModuleDiscovery.AppInventory app)
    {
        var display = Path.GetRelativePath(app.SolutionDir, path).Replace('\\', '/');
        if (File.Exists(path))
        {
            AnsiConsole.MarkupLine("  [yellow]•[/] [grey]{0}[/] [yellow](exists, skipped)[/]", Markup.Escape(display));
            return;
        }

        _templates.RenderToFile(template, model, path);
        written.Add(display);
    }

    // Applies a pure text edit; true when the file changed (and was written, unless --dry-run).
    private static bool Edit(string path, Func<string, string> edit, List<string> written, ModuleDiscovery.AppInventory app)
    {
        if (!File.Exists(path))
            return false;
        var before = File.ReadAllText(path);
        var after = edit(before);
        if (after == before)
            return false;
        Ux.WriteFile(path, after);
        written.Add(Path.GetRelativePath(app.SolutionDir, path).Replace('\\', '/') + " (updated)");
        return true;
    }
}
