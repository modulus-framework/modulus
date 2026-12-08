using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modulus.Cli.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Modulus.Cli.Commands;

/// <summary>
/// <c>modulus add-service &lt;Name&gt;</c>: a microservice beside the API host. The service is a Modulus app of its own under
/// <c>src/Services/{Name}</c> (API host, shared kernel, a <c>{Name}</c> module, tests, its own <c>.slnx</c>, so every command works inside
/// that folder), with its own database and port. Its users sign in where the main API's users do: with the local OpenIddict server it
/// validates that server's tokens (<c>--auth modulus</c>), with an external provider it validates that provider's. Every BFF gets it as
/// an upstream (<c>/api/{name}</c>), and its projects join the root solution.
/// </summary>
internal sealed partial class AddServiceCommand : Command<AddServiceCommand.Settings>
{
    internal sealed class Settings : ModulusSettings
    {
        [Description("Name of the service (PascalCase, e.g. Catalog). Its module has the same name, so its routes are /api/{name}/...")]
        [CommandArgument(0, "<name>")]
        public string Name { get; init; } = "";
    }

    /// <summary>The first service's port in Development; each further service takes the next one (API 5180, BFFs 5190+).</summary>
    internal const int FirstPort = 5201;

    public override int Execute(CommandContext ctx, Settings s)
    {
        s.Apply();
        return CommandRunner.Run(() =>
        {
            var path = Add(Environment.CurrentDirectory, s.Name, explicitAddress: null);
            Ux.Success($"Added service [cyan]{Markup.Escape(ToServiceName(s.Name))}[/] at [grey]{Markup.Escape(path)}[/]");
            AnsiConsole.MarkupLine("  [grey]Add entities inside it:[/] cd {0} && modulus generate-crud <Entity> --module {1}",
                Markup.Escape(Path.GetRelativePath(Environment.CurrentDirectory, path)), Markup.Escape(ToServiceName(s.Name)));
            return 0;
        });
    }

    /// <summary>The service needs a sign-in to trust.</summary>
    internal static void EnsureSupported(string auth)
    {
        if (auth == "none")
            throw new ArgumentException("A service validates the tokens its callers bring: the app needs an auth server (--auth openiddict or an external provider).");
    }

    /// <summary>
    /// Adds service <paramref name="name"/> to the app found from <paramref name="startDir"/> and returns its folder.
    /// <paramref name="explicitAddress"/> is the address the BFFs use when <c>--services</c> named one (else the service's own port).
    /// </summary>
    internal static string Add(string startDir, string name, string? explicitAddress)
    {
        var app = ModuleDiscovery.Inventory(startDir)
            ?? throw new InvalidOperationException("No .slnx found in the current directory tree. Run from inside a Modulus application.");
        var root = app.SolutionDir;
        if (IsServiceFolder(root))
            throw new InvalidOperationException("This is a service; run add-service from the main application's folder.");

        var serviceName = ToServiceName(name);
        var lower = serviceName.ToLowerInvariant();
        var serviceDir = Path.Combine(root, "src", "Services", serviceName);
        if (Directory.Exists(serviceDir) && Directory.EnumerateFileSystemEntries(serviceDir).Any())
            throw new InvalidOperationException($"Service '{serviceName}' already exists ({Path.GetRelativePath(root, serviceDir)}).");

        var program = ApiHostFiles.ReadAll(app.ProgramCsPath);
        var auth = AuthProviders.Detect(program)?.Key ?? "none";
        EnsureSupported(auth);
        var multiTenancy = program.Contains("AddMultiTenancy(", StringComparison.Ordinal);

        var apiDir = Path.GetDirectoryName(app.ApiProjectPath)!;
        var rootPort = GrpcWiring.ReadLaunchPort(apiDir) ?? 5180;
        var port = ExplicitLocalPort(explicitAddress) ?? NextPort(root);
        var database = app.Modules.Select(m => m.DatabaseProvider).FirstOrDefault(p => NewAppCommand.KnownProviders.Contains(p)) ?? "SQLite";
        bool Has(string call) => program.Contains(call + "(", StringComparison.Ordinal);

        var settings = new NewAppCommand.Settings
        {
            Name = $"{app.RootNamespace}.{serviceName}",
            Output = Path.Combine(root, "src", "Services"),
            Database = database,
            Auth = auth == "openiddict" ? "modulus" : auth,
            NoExample = true,
            MessageBroker = "none",
            Caching = Has("AddRedisFusionCache") ? "redis" : "inmemory",
            Storage = "local",
            SignalR = "none",
            EnableApiVersioning = Has("AddModulusApiVersioning"),
            EnableRateLimiting = Has("AddModulusRateLimiting"),
            EnableHealthChecks = Has("MapModulusHealthChecks"),
            EnableFeatureFlags = Has("AddModulusFeatureFlags"),
            EnableCors = Has("AddModulusCors"),
            EnableSecurityHeaders = Has("UseModulusSecurityHeaders"),
            EnableIdempotency = Has("AddModulusIdempotency"),
            EnableCorrelation = Has("AddModulusCorrelation"),
            EnableSecretsGuard = Has("AddModulusSecretsGuard"),
            EnablePersonalDataProtection = Has("AddModulusPersonalDataProtection"),
            MigrationEngine = MigrateSupport.DetectEngine(root),
            PackageSource = LocalPackageSource(root),
            ApiPort = port,
            ModulusAuthority = $"http://localhost:{rootPort}/",
            IsService = true,
            MultiTenancy = multiTenancy,
            SharedTenantStore = multiTenancy,
        };
        new NewAppCommand().Create(settings);
        if (Ux.DryRun)
            return serviceDir;

        // The module that gives the service its routes (/api/{name}/...).
        new AddModuleCommand().ExecuteCore(new AddModuleCommand.Settings { Name = serviceName, Database = database }, serviceDir);

        if (multiTenancy)
            ShareTenantStore(apiDir, Path.GetDirectoryName(ServiceApiSettings(serviceDir))!);

        if (auth == "openiddict")
            UpdateFile(Path.Combine(apiDir, "appsettings.json"), EnsureUnencryptedAccessTokens);
        else
            CopyProviderSettings(Path.Combine(apiDir, "appsettings.json"), ServiceApiSettings(serviceDir), auth);

        var address = explicitAddress ?? $"http://localhost:{port}";
        foreach (var bff in BffApiClients.Discover(root))
        {
            var settingsPath = Path.Combine(bff.Directory, "appsettings.json");
            UpdateFile(settingsPath, json => EnsureBffService(json, lower, address));
            // A service the BFF finds through service discovery (--services catalog) runs on its own port in Development.
            var configured = BffApiClients.ReadServiceAddresses(settingsPath).FirstOrDefault(x => x.Name == lower)?.Address ?? address;
            if (configured.StartsWith("https+http://", StringComparison.Ordinal))
                UpdateFile(Path.Combine(bff.Directory, "appsettings.Development.json"), json => EnsureBffDevelopmentAddress(json, lower, $"http://localhost:{port}"));
        }

        foreach (var csproj in Directory.EnumerateFiles(serviceDir, "*.csproj", SearchOption.AllDirectories)
                     .Where(p => !IsBuildOutput(p))
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            SolutionHelper.AddProject(app.SolutionPath, Path.GetRelativePath(root, csproj), $"src/Services/{serviceName}");
        }

        return serviceDir;
    }

    /// <summary>True for an app that is itself a service (<c>.../src/Services/{Name}</c>).</summary>
    internal static bool IsServiceFolder(string solutionDir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(solutionDir).TrimEnd(Path.DirectorySeparatorChar));
        return parent is not null
            && Path.GetFileName(parent) == "Services"
            && Path.GetFileName(Path.GetDirectoryName(parent)) == "src";
    }

    /// <summary>A PascalCase service name from <c>catalog</c>, <c>Catalog</c> or <c>order-history</c>.</summary>
    internal static string ToServiceName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Pass the service's name, e.g. `modulus add-service Catalog`.");
        var pascal = string.Concat(name.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        if (pascal is "Api" or "Shared" or "Modules")
            throw new ArgumentException($"'{name}' names a part of the application; pick a business name for the service.");
        return CodeGen.ValidateIdentifier(pascal, "Service");
    }

    /// <summary>The next free Development port: after <see cref="FirstPort"/> and every existing service's.</summary>
    internal static int NextPort(string root)
    {
        var services = Path.Combine(root, "src", "Services");
        var used = Directory.Exists(services)
            ? Directory.EnumerateDirectories(services)
                .SelectMany(service => Directory.Exists(Path.Combine(service, "src", "API"))
                    ? Directory.EnumerateDirectories(Path.Combine(service, "src", "API"), "*.Api")
                    : [])
                .Select(GrpcWiring.ReadLaunchPort)
                .OfType<int>()
                .ToList()
            : [];
        return used.Count == 0 ? FirstPort : Math.Max(FirstPort, used.Max() + 1);
    }

    private static int? ExplicitLocalPort(string? address)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback && !uri.IsDefaultPort ? uri.Port : null;

    private static string? LocalPackageSource(string root)
    {
        var config = Path.Combine(root, "NuGet.config");
        if (!File.Exists(config))
            return null;
        var match = LocalFeed().Match(File.ReadAllText(config));
        if (!match.Success)
            return null;
        var value = match.Groups[1].Value;
        // A relative feed is relative to the root's NuGet.config; the service's own config sits three folders deeper.
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile ? value : Path.GetFullPath(value, root);
    }

    private static string ServiceApiSettings(string serviceDir)
    {
        var api = Directory.EnumerateDirectories(Path.Combine(serviceDir, "src", "API"), "*.Api").First();
        return Path.Combine(api, "appsettings.json");
    }

    private static bool IsBuildOutput(string path)
    {
        var sep = Path.DirectorySeparatorChar;
        return path.Contains($"{sep}bin{sep}", StringComparison.Ordinal) || path.Contains($"{sep}obj{sep}", StringComparison.Ordinal);
    }

    private static void UpdateFile(string path, Func<string, string> change)
    {
        if (!File.Exists(path))
            return;
        var text = File.ReadAllText(path);
        var updated = change(text);
        if (!string.Equals(text, updated, StringComparison.Ordinal))
            Ux.WriteFile(path, updated);
    }

    /// <summary>
    /// The services validate the main API's access tokens against its signing keys, so the token server issues them unencrypted
    /// (<c>Identity:EncryptAccessTokens=false</c>). An existing setting is kept.
    /// </summary>
    internal static string EnsureUnencryptedAccessTokens(string json)
    {
        if (json.Contains("\"EncryptAccessTokens\"", StringComparison.Ordinal))
            return json;
        var match = IdentitySection().Match(json);
        if (!match.Success)
            return json;
        var nl = GrpcWiring.NewLine(json);
        var at = match.Index + match.Length;
        return json[..at] + nl + "    \"EncryptAccessTokens\": false," + json[at..];
    }

    /// <summary>A BFF's upstream <c>Bff:Services:{name}</c> and the <c>/api/{name}</c> route in its client, before the <c>/api</c> catch-all.</summary>
    internal static string EnsureBffService(string json, string name, string address)
    {
        var nl = GrpcWiring.NewLine(json);
        if (!json.Contains($"\"{name}\": {{ \"Address\"", StringComparison.Ordinal))
        {
            var api = BffApiService().Match(json);
            if (api.Success)
                json = json[..(api.Index + api.Length)] + "," + nl + api.Groups[1].Value + $"\"{name}\": {{ \"Address\": \"{address}\" }}" + json[(api.Index + api.Length)..];
        }

        if (!json.Contains($"\"LocalPath\": \"/api/{name}\"", StringComparison.Ordinal))
        {
            var route = BffApiRoute().Match(json);
            if (route.Success)
                json = json[..route.Index] + route.Groups[1].Value + $"{{ \"LocalPath\": \"/api/{name}\", \"Service\": \"{name}\" }}," + nl + json[route.Index..];
        }

        return json;
    }

    /// <summary>Development address of a service the BFF otherwise finds through service discovery.</summary>
    internal static string EnsureBffDevelopmentAddress(string json, string name, string address)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject();
        if (root is null)
            return json;
        var bff = root["Bff"] as JsonObject ?? new JsonObject();
        root["Bff"] = bff;
        var services = bff["Services"] as JsonObject ?? new JsonObject();
        bff["Services"] = services;
        if (services.ContainsKey(name))
            return json;
        services[name] = new JsonObject { ["Address"] = address };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + GrpcWiring.NewLine(json);
    }

    /// <summary>
    /// A service of a multi-company app reads the main API's companies and memberships: its <c>Tenancy</c> connection is the API's
    /// (a relative SQLite file is re-based on the service's folder), <c>Tenancy:SharedStore</c> keeps it from migrating or seeding that
    /// store (off in Testing, whose database is the service's own), and the company grant top-up repeats every minute so a company the
    /// API creates later gets the service's permissions without a restart.
    /// </summary>
    private static void ShareTenantStore(string rootApiDir, string serviceApiDir)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var rootConnection = JsonNode.Parse(File.ReadAllText(Path.Combine(rootApiDir, "appsettings.json")), documentOptions: options)?["ConnectionStrings"]?["Tenancy"]?.GetValue<string>();

        UpdateJson(Path.Combine(serviceApiDir, "appsettings.json"), settings =>
        {
            if (rootConnection is not null)
                Section(settings, "ConnectionStrings")["Tenancy"] = SharedConnection(rootConnection, rootApiDir, serviceApiDir);
            Section(settings, "Tenancy")["SharedStore"] = true;
            Section(settings, "CompanyProvisioning")["TopUpInterval"] = "00:01:00";
        });
        UpdateJson(Path.Combine(serviceApiDir, "appsettings.Testing.json"), settings => Section(settings, "Tenancy")["SharedStore"] = false);
    }

    /// <summary>The API's connection as the service sees it: a relative SQLite file is re-based on the service's folder.</summary>
    internal static string SharedConnection(string connection, string rootApiDir, string serviceApiDir)
    {
        var match = SqliteFile().Match(connection);
        if (!match.Success || Path.IsPathRooted(match.Groups[1].Value) || match.Groups[1].Value.StartsWith(':'))
            return connection;
        var file = Path.GetRelativePath(serviceApiDir, Path.Combine(rootApiDir, match.Groups[1].Value)).Replace('\\', '/');
        return connection[..match.Groups[1].Index] + file + connection[(match.Groups[1].Index + match.Groups[1].Length)..];
    }

    private static JsonObject Section(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject existing)
            return existing;
        var created = new JsonObject();
        parent[name] = created;
        return created;
    }

    private static void UpdateJson(string path, Action<JsonObject> change)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var settings = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: options)?.AsObject() ?? [] : [];
        change(settings);
        Ux.WriteFile(path, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    }

    /// <summary>The service trusts the same external provider as the API: its settings section is copied over the placeholder.</summary>
    private static void CopyProviderSettings(string rootSettings, string serviceSettings, string auth)
    {
        if (AuthProviders.Find(auth) is not { } provider || AuthProviders.BearerProviderName(provider) is not { } section)
            return;
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var source = JsonNode.Parse(File.ReadAllText(rootSettings), documentOptions: options)?["Identity"]?["ExternalProviders"]?[section];
        var target = JsonNode.Parse(File.ReadAllText(serviceSettings), documentOptions: options)?.AsObject();
        if (source is null || target?["Identity"]?["ExternalProviders"] is not JsonObject providers)
            return;
        var copy = source.DeepClone().AsObject();
        copy.Remove("ClientSecret");
        providers[section] = copy;
        Ux.WriteFile(serviceSettings, target.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    }

    [GeneratedRegex(@"^  ""Identity""\s*:\s*\{", RegexOptions.Multiline)]
    private static partial Regex IdentitySection();

    [GeneratedRegex(@"^([ \t]*)""api""\s*:\s*\{\s*""Address""\s*:\s*""[^""]*""\s*\}", RegexOptions.Multiline)]
    private static partial Regex BffApiService();

    [GeneratedRegex(@"^([ \t]*)\{\s*""LocalPath""\s*:\s*""/api""\s*,\s*""Service""\s*:\s*""api""\s*\}", RegexOptions.Multiline)]
    private static partial Regex BffApiRoute();

    [GeneratedRegex(@"Data Source=([^;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SqliteFile();

    [GeneratedRegex(@"key=""modulus-local""\s+value=""([^""]+)""")]
    private static partial Regex LocalFeed();
}
