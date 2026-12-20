namespace Modulus.Cli.Services;

/// <summary>Shared rules for the Admin role and the per-entity CRUD permission (<c>{module}:{route}:manage</c>) that generated API endpoints use.</summary>
internal static class ApiPermissions
{
    /// <summary>The role the generated identity backend seeds the first administrator into (<c>IdentitySeeding.AdminRole</c>).</summary>
    public const string AdminRole = "Admin";

    /// <summary>Resolves <c>ICurrentUser.HasPermission</c> from the grant store, so menus and handlers see the Admin role's grants.</summary>
    public const string GrantCheckerCall = "builder.Services.AddGrantStorePermissionChecker();";

    /// <summary>Namespace of <see cref="GrantCheckerCall"/>'s extension.</summary>
    public const string GrantCheckerNamespace = "Modulus.Identity.Extensions";

    /// <summary>
    /// True when this <c>Program.cs</c> belongs to a host whose identity backend seeds the <c>Admin</c> role (an app generated with
    /// <c>--auth openiddict</c>), so granting a permission to that role means something.
    /// </summary>
    public static bool HasAdminRole(string programContent)
    {
        ArgumentNullException.ThrowIfNull(programContent);
        return programContent.Contains("SeedIdentityAsync(", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the administrator roles hold the permissions this host grants: every host with <c>AddModulusAuthorization</c>
    /// checks permissions against grants (a <c>permission</c> claim alone confers nothing), whoever signs its users in.
    /// </summary>
    public static bool GrantsAdministrators(string programContent)
    {
        ArgumentNullException.ThrowIfNull(programContent);
        return HasAdminRole(programContent) || programContent.Contains("AddModulusAuthorization(", StringComparison.Ordinal);
    }

    /// <summary>What a CRUD permission's registry entry says (listed with the permission).</summary>
    public static string CrudPermissionDescription(string entityPlural)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityPlural);
        return $"Manage {entityPlural}.";
    }

    /// <summary>
    /// The permission that guards a generated CRUD API: <c>{module}:{route}:manage</c> (e.g. <c>catalog:products:manage</c>),
    /// so <c>catalog:*</c> covers a whole module and <c>IPermissionRegistry.GetByModule("catalog")</c> lists it.
    /// </summary>
    public static string CrudPermission(string moduleName, string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        return $"{moduleName.ToLowerInvariant()}:{route.ToLowerInvariant()}:manage";
    }

    /// <summary>
    /// The configuration key that names the administrator roles of the host (default <c>Admin</c>). A host whose users come from an
    /// external provider sets its own role names here; the grant reads the roles from the token at request time.
    /// </summary>
    public const string AdministratorRolesKey = "Authorization:AdministratorRoles";

    /// <summary>
    /// The line that grants <paramref name="permission"/> to each administrator role of the host. One line, so the wiring can insert
    /// it like the others.
    /// </summary>
    public static string GrantCall(string permission)
        => "builder.Services.AddPermissionGrants(grants => { foreach (var role in builder.Configuration.GetSection(\""
           + AdministratorRolesKey + "\").Get<string[]>() ?? [\"" + AdminRole + "\"]) grants.GrantToRole(role, \""
           + permission + "\"); });";

    /// <summary>What to look for in <c>Program.cs</c> to see the grant is already there (even inside a hand-written call).</summary>
    public static string GrantMarker(string permission)
        => $"GrantToRole(role, \"{permission}\")";

    /// <summary>The grant written by earlier generators, which named the <c>Admin</c> role directly.</summary>
    public static string LegacyGrantMarker(string permission)
        => $"GrantToRole(\"{AdminRole}\", \"{permission}\")";
}
