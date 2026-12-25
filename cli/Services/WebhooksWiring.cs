using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Modulus.Cli.Services;

/// <summary>
/// The edits <c>modulus add-webhooks</c> makes to existing files of the API host: Program.cs (the store module,
/// <c>AddModulusWebhooks</c> with one <c>AddEvent</c> per exposed integration event, the Admin grant and
/// <c>MapModulusWebhooks</c>), the project reference to the store module, and the settings. Every edit is idempotent and
/// keeps the file's own line endings; re-running adds events created since. An edit whose anchor is missing leaves the
/// file alone and the command prints what to add by hand.
/// </summary>
internal static partial class WebhooksWiring
{
    /// <summary>An integration event found in a module's <c>IntegrationEvents</c> project (or a legacy <c>Application/IntegrationEvents</c>).</summary>
    /// <param name="Name">The <c>[IntegrationEventName]</c>.</param>
    /// <param name="TypeName">The record or class name.</param>
    /// <param name="Namespace">The file's namespace.</param>
    /// <param name="IdOnly">The event's only parameter is <c>Guid Id</c> (the shape <c>generate-crud</c> emits).</param>
    internal sealed record IntegrationEventInfo(string Name, string TypeName, string Namespace, bool IdOnly = false);

    /// <summary>The <c>[IntegrationEventName]</c> events declared under every module's <c>IntegrationEvents</c> folder.</summary>
    public static IReadOnlyList<IntegrationEventInfo> FindIntegrationEvents(string solutionDir)
    {
        var modules = Path.Combine(solutionDir, "src", "Modules");
        if (!Directory.Exists(modules))
            return [];

        var events = new List<IntegrationEventInfo>();
        foreach (var file in Directory.EnumerateFiles(modules, "*.cs", SearchOption.AllDirectories)
                     .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "IntegrationEvents"
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            events.AddRange(ParseIntegrationEvents(File.ReadAllText(file)));
        }

        return events.DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    public static IEnumerable<IntegrationEventInfo> ParseIntegrationEvents(string source)
    {
        var ns = FileNamespace().Match(source);
        if (!ns.Success)
            yield break;
        foreach (Match m in NamedEvent().Matches(source))
        {
            var typeName = m.Groups[4].Value;
            var name = m.Groups[1].Success
                ? m.Groups[1].Value
                : IntegrationEventNames.Derive(m.Groups[2].Value, typeName, m.Groups[3].Success ? int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : 1);
            var idOnly = Regex.IsMatch(source, $@"\b{typeName}\(\s*Guid\s+Id\s*\)");
            yield return new IntegrationEventInfo(name, typeName, ns.Groups[1].Value, idOnly);
        }
    }

    /// <summary>
    /// The API host's module registration (<c>Composition/ModuleRegistration.cs</c>): the store module, registered last in the
    /// <c>AddModulus</c> callback, with its namespace.
    /// </summary>
    public static string EnsureApiModule(string text, string webhooksNamespace)
        => EnsureModuleRegistration(text, "WebhooksModule", $"{webhooksNamespace}.Infrastructure");

    /// <summary>
    /// Registers <paramref name="moduleType"/> as the last module of the <c>AddModulus</c> callback and imports its namespace.
    /// Shared by every command that adds a store module to the host.
    /// </summary>
    internal static string EnsureModuleRegistration(string text, string moduleType, string moduleNamespace)
    {
        var nl = NewLine(text);
        if (!text.Contains($"AddModule<{moduleType}>()", StringComparison.Ordinal))
        {
            var call = text.IndexOf("AddModulus(", StringComparison.Ordinal);
            var close = call < 0 ? -1 : text.IndexOf("});", call, StringComparison.Ordinal);
            if (close < 0)
                return text;
            var lineStart = text.LastIndexOf('\n', close) + 1;
            var lastRegistration = text.LastIndexOf("modules.AddModule<", close, StringComparison.Ordinal);
            var indent = "    ";
            if (lastRegistration > call)
            {
                var regLine = text.LastIndexOf('\n', lastRegistration) + 1;
                indent = text[regLine..lastRegistration];
            }

            text = text[..lineStart] + indent + $"modules.AddModule<{moduleType}>();" + nl + text[lineStart..];
        }

        return EnsureUsing(text, $"using {moduleNamespace};");
    }

    /// <summary>
    /// The optional features' services (<c>Configuration/FeatureServicesSetup.cs</c>): <c>AddModulusWebhooks</c> with every event
    /// not yet added, and the Admin grant when the host has the Admin role.
    /// </summary>
    public static string EnsureApiServices(string text, IReadOnlyList<IntegrationEventInfo> events, string? adminRole)
    {
        var nl = NewLine(text);
        if (!text.Contains("AddModulusWebhooks(", StringComparison.Ordinal))
        {
            var block =
                "        // ── Webhooks ───────────────────────────────────────────────────" + nl +
                "        // Integration events subscribers can receive (modulus add-webhooks; re-run it to add events" + nl +
                "        // created since). Each is POSTed, signed per Standard Webhooks, to the matching subscriptions" + nl +
                "        // of the event's tenant, with retries. Settings live under \"Webhooks\"; manage subscriptions" + nl +
                "        // at /api/webhooks (permission webhooks:manage)." + nl +
                "        builder.Services.AddModulusWebhooks(builder.Configuration, webhooks =>" + nl +
                "        {" + nl +
                "        });" + nl;
            if (adminRole is not null)
                block += "        " + ApiPermissions.GrantCall("webhooks:manage") + nl;
            var inserted = ApiHostFiles.InsertFeatureServices(text, block, nl);
            if (inserted == text)
                return text;
            text = inserted;
            if (adminRole is not null)
                text = EnsureUsing(text, "using Modulus.Authorization.Extensions;");
        }

        text = EnsureEvents(text, events);
        text = EnsureUsing(text, "using Modulus.Webhooks;");
        foreach (var ns in events.Select(e => e.Namespace).Distinct(StringComparer.Ordinal))
            text = EnsureUsing(text, $"using {ns};");
        return text;
    }

    /// <summary>The optional features' endpoints (<c>Endpoints/FeatureEndpoints.cs</c>): <c>MapModulusWebhooks()</c>.</summary>
    public static string EnsureApiEndpoints(string text)
    {
        var nl = NewLine(text);
        if (!text.Contains("MapModulusWebhooks(", StringComparison.Ordinal))
        {
            var block = "        // Webhook management API (subscriptions, deliveries, test and retry), behind webhooks:manage." + nl +
                        "        app.MapModulusWebhooks();" + nl;
            var inserted = ApiHostFiles.InsertFeatureEndpoints(text, block, nl);
            if (inserted is null)
                return text;
            text = inserted;
        }

        return EnsureUsing(text, "using Modulus.Webhooks;");
    }

    // Adds `webhooks.AddEvent<T>();` for each event not yet in the AddModulusWebhooks callback (its `{ ... });` body).
    private static string EnsureEvents(string text, IReadOnlyList<IntegrationEventInfo> events)
    {
        var call = text.IndexOf("AddModulusWebhooks(", StringComparison.Ordinal);
        if (call < 0)
            return text;
        var open = text.IndexOf("webhooks =>", call, StringComparison.Ordinal);
        var close = open < 0 ? -1 : text.IndexOf("});", open, StringComparison.Ordinal);
        if (close < 0)
            return text;

        var nl = NewLine(text);
        // Scoped to this callback's variable: a realtime.AddEvent<T> of the same event is not a webhook registration.
        var missing = events.Where(e => !text.Contains($"webhooks.AddEvent<{e.TypeName}>", StringComparison.Ordinal)).ToList();
        if (missing.Count == 0)
            return text;

        var lineStart = text.LastIndexOf('\n', close) + 1;
        var indent = new string(' ', text[lineStart..].TakeWhile(c => c == ' ').Count()) + "    ";
        var lines = string.Concat(missing.Select(e => $"{indent}webhooks.AddEvent<{e.TypeName}>();{nl}"));
        return text[..lineStart] + lines + text[lineStart..];
    }

    /// <summary>The API project references the store module's Infrastructure project.</summary>
    public static string EnsureApiProjectReference(string csproj, string relativePath)
    {
        if (csproj.Contains(relativePath, StringComparison.Ordinal))
            return csproj;
        var end = csproj.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (end < 0)
            return csproj;
        var nl = NewLine(csproj);
        var head = csproj[..end].TrimEnd();
        return head + nl + nl +
               $"  <ItemGroup>{nl}" +
               $"    <ProjectReference Include=\"{relativePath}\" />{nl}" +
               $"  </ItemGroup>{nl}" + nl + csproj[end..];
    }

    /// <summary>
    /// <c>appsettings.json</c> gets the <c>Webhooks</c> connection string (when it has a <c>ConnectionStrings</c> section) and a
    /// <c>Webhooks</c> section; the Development file allows http and local endpoints, the Testing file turns delivery off.
    /// </summary>
    public static string EnsureSettings(string json, string environment, string? connectionString)
    {
        var text = json;
        if (connectionString is not null)
            text = EnsureConnectionString(text, "Webhooks", connectionString);

        IReadOnlyList<string> body = environment switch
        {
            "Development" =>
            [
                "\"AllowHttp\": true,",
                "\"AllowPrivateNetworks\": true",
            ],
            "Testing" => ["\"EnableDelivery\": false"],
            _ =>
            [
                "\"EnableDelivery\": true,",
                "\"AllowHttp\": false,",
                "\"AllowPrivateNetworks\": false",
            ],
        };
        return EnsureTopLevelSection(text, "Webhooks", body);
    }

    internal static string EnsureConnectionString(string json, string name, string value)
    {
        var match = ConnectionStringsSection().Match(json);
        if (!match.Success || HasConnectionString(json, name))
            return json;

        var nl = NewLine(json);
        var after = match.Index + match.Length;
        var close = json.IndexOf('}', after);
        var isEmpty = close >= 0 && json[after..close].Trim().Length == 0;
        var entry = $"    \"{name}\": {JsonSerializer.Serialize(value)}{(isEmpty ? string.Empty : ",")}";
        var lineEnd = json.IndexOf('\n', after);
        if (lineEnd < 0)
            return json;
        var result = json[..(lineEnd + 1)] + entry + nl + json[(lineEnd + 1)..];
        return IsJsonObject(result) ? result : json;
    }

    private static bool HasConnectionString(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            return document.RootElement.TryGetProperty("ConnectionStrings", out var section)
                   && section.ValueKind == JsonValueKind.Object
                   && section.TryGetProperty(name, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string EnsureTopLevelSection(string json, string section, IReadOnlyList<string> bodyLines)
    {
        if (HasTopLevelSection(json, section) || !IsJsonObject(json))
            return json;
        var close = json.LastIndexOf('}');
        if (close < 0)
            return json;

        var nl = NewLine(json);
        var head = json[..close].TrimEnd();
        var comma = head.EndsWith('{') ? string.Empty : ",";
        var body = string.Concat(bodyLines.Select(l => "    " + l + nl));
        var result = $"{head}{comma}{nl}  \"{section}\": {{{nl}{body}  }}{nl}{json[close..]}";
        return IsJsonObject(result) ? result : json;
    }

    /// <summary>
    /// <see cref="EnsureTopLevelSection"/>, and when the section is already there for something else (<c>Storage:IsolateTenants</c>,
    /// say) adds the keys of <paramref name="bodyLines"/> that it lacks. Values already set are never changed.
    /// </summary>
    internal static string EnsureSectionKeys(string json, string section, IReadOnlyList<string> bodyLines)
    {
        if (!HasTopLevelSection(json, section))
            return EnsureTopLevelSection(json, section, bodyLines);

        JsonObject? existing;
        try
        {
            existing = JsonNode.Parse(json, documentOptions: JsonOptions)?[section] as JsonObject;
        }
        catch (JsonException)
        {
            return json;
        }

        var wanted = JsonNode.Parse($"{{{string.Join('\n', bodyLines)}}}", documentOptions: JsonOptions)!.AsObject();
        var missing = wanted.Where(p => existing is not null && !existing.ContainsKey(p.Key)).ToList();
        var open = Regex.Match(json, $"^  \"{Regex.Escape(section)}\"\\s*:\\s*\\{{", RegexOptions.Multiline);
        if (missing.Count == 0 || !open.Success)
            return json;

        var nl = NewLine(json);
        var entries = string.Join(",", missing.Select(p => $"{nl}    \"{p.Key}\": {Indented(p.Value, nl)}"));
        var after = open.Index + open.Length;
        var rest = json[after..];
        var separator = existing!.Count == 0 ? string.Empty : ",";
        if (!rest.StartsWith('\n') && !rest.StartsWith('\r'))
            rest = nl + (existing.Count == 0 ? "  " : "    ") + rest.TrimStart(' ');

        var result = json[..after] + entries + separator + rest;
        return IsJsonObject(result) ? result : json;
    }

    private static string Indented(JsonNode? value, string nl)
        => (value?.ToJsonString(IndentedJson) ?? "null").ReplaceLineEndings(nl + "    ");

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static bool HasTopLevelSection(string json, string section)
    {
        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.EnumerateObject().Any(p => string.Equals(p.Name, section, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Adds the using after the file's leading using block (only usings, comments and blank lines before it).
    internal static string EnsureUsing(string text, string usingLine)
    {
        if (text.Contains(usingLine, StringComparison.Ordinal))
            return text;
        var nl = NewLine(text);
        var insertAt = 0;
        var position = 0;
        while (position < text.Length)
        {
            var lineEnd = text.IndexOf('\n', position);
            var next = lineEnd < 0 ? text.Length : lineEnd + 1;
            var line = text[position..next].Trim();
            if (line.StartsWith("using ", StringComparison.Ordinal) && line.EndsWith(';')
                && !line.StartsWith("using var ", StringComparison.Ordinal) && !line.Contains('(', StringComparison.Ordinal))
            {
                insertAt = next;
            }
            else if (line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
            {
                break;
            }

            position = next;
        }

        return text[..insertAt] + usingLine + nl + text[insertAt..];
    }

    internal static string NewLine(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    [GeneratedRegex(@"^namespace\s+([\w.]+)\s*;", RegexOptions.Multiline)]
    private static partial Regex FileNamespace();

    [GeneratedRegex(@"\[(?:IntegrationEventName\(""([^""]+)""\)|IntegrationEvent<(\w+)>(?:\(\s*Version\s*=\s*(\d+)\s*\))?)\]\s*(?:\[[^\]]*\]\s*)*public\s+(?:sealed\s+)?(?:partial\s+)?(?:record|class)\s+(\w+)")]
    private static partial Regex NamedEvent();

    [GeneratedRegex(@"^  ""ConnectionStrings""\s*:\s*\{[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex ConnectionStringsSection();
}
