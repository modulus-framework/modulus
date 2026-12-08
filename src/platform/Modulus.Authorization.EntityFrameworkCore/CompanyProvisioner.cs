using Microsoft.Extensions.Options;
using Modulus.Authorization;
using Modulus.Authorization.Grants;
using Modulus.Core.Abstractions;
using Modulus.Core.Abstractions.Security;
using Modulus.Core.Null;

namespace Modulus.Authorization.EntityFrameworkCore;

/// <summary>
/// The starting grants of every new company, read from <c>CompanyProvisioning:Grants</c>: role name to the permissions the role holds
/// inside the company. Absent means no baseline (a new company has no grants). The baseline is configuration only; it is never copied
/// from another company's live grants.
/// </summary>
public sealed class CompanyProvisioningOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "CompanyProvisioning";

    /// <summary>Role name to permission names, applied to each new company.</summary>
    public Dictionary<string, string[]> Grants { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The role that holds <see cref="OwnerPermissions"/> in each company.</summary>
    public const string OwnerRole = "TenantOwner";

    /// <summary>
    /// The permissions the <c>TenantOwner</c> role holds in each company (owner decision, 2026-10-24). Unlike <see cref="Grants"/> this list
    /// may name Critical permissions (the account administration permissions are Critical); it may not name a wildcard or an unregistered
    /// permission. Empty means no owner baseline.
    /// </summary>
    public string[] OwnerPermissions { get; set; } = [];

    /// <summary>
    /// Whether <see cref="CompanyProvisioningExtensions.TopUpCompanyGrantsAsync"/> does its work (default <see langword="true"/>). Set it to
    /// <see langword="false"/> on the replicas of a deployment where a migrator job or an operator runs the top-up instead.
    /// </summary>
    public bool TopUpOnStartup { get; set; } = true;

    /// <summary>
    /// How often the top-up runs again while the host is up (default <see langword="null"/>: only at startup). Set it on a host whose
    /// companies are created elsewhere, such as a service that shares another API's tenant store: a company created after this host
    /// started then gets the baseline grants within one interval instead of at the next restart. <see cref="TopUpOnStartup"/> set to
    /// <see langword="false"/> turns this off too.
    /// </summary>
    public TimeSpan? TopUpInterval { get; set; }
}

/// <summary>
/// Applies <see cref="CompanyProvisioningOptions"/> to a company. A baseline that names an unregistered permission, a Critical permission,
/// a wildcard, or a reserved <c>integration:</c> role is refused with <see cref="InvalidOperationException"/>, so a misconfigured baseline
/// stops the caller (the company API returns an error; the startup seed fails the boot) instead of granting something unintended.
/// A role that already holds grants in the company is left alone, so the call is safe to repeat.
/// </summary>
internal sealed class CompanyProvisioner(
    EfPermissionGrantStore grants,
    IPermissionRegistry registry,
    IEnumerable<IPermissionRegistration> declarations,
    ICurrentTenant tenant,
    IServiceProvider services,
    IOptions<CompanyProvisioningOptions> options) : ICompanyProvisioner
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ProvisionAsync(TenantInfo company, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(company);
        var baseline = Validate(options.Value.Grants);
        var owner = ValidateOwner(options.Value.OwnerPermissions);
        if (baseline.Count == 0 && owner.Length == 0)
            return [];

        var granted = new List<string>();
        using (tenant.Change(company))
        {
            foreach (var (role, permissions) in baseline)
            {
                if ((await grants.GetGrantsForHolderAsync(GrantHolderType.Role, role, ct)).Count > 0)
                    continue;
                await grants.GrantToRoleAsync(role, permissions, ct);
                granted.Add(role);
            }

            if (owner.Length > 0 && (await grants.GetGrantsForHolderAsync(GrantHolderType.Role, CompanyProvisioningOptions.OwnerRole, ct)).Count == 0)
            {
                await grants.GrantToRoleAsync(CompanyProvisioningOptions.OwnerRole, owner, ct);
                granted.Add(CompanyProvisioningOptions.OwnerRole);
            }
        }

        // Every run is audited, including one that granted nothing, so a re-application leaves a record of who ran it and what it changed.
        (services.GetService(typeof(ISecurityAuditLog)) as ISecurityAuditLog ?? NullSecurityAuditLog.Instance).Record(new SecurityAuditEvent
        {
            Category = SecurityAuditCategories.Authorization,
            Action = "company.provisioned",
            TenantId = company.TenantId,
            Target = $"tenant:{company.TenantId:D}",
            Outcome = SecurityAuditOutcomes.Success,
            Details = new Dictionary<string, string?> { ["grantedRoles"] = granted.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        });
        return granted;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> TopUpAsync(TenantInfo company, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(company);
        var baseline = Validate(options.Value.Grants);
        var owner = ValidateOwner(options.Value.OwnerPermissions);
        var wanted = baseline.ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        if (owner.Length > 0)
            wanted[CompanyProvisioningOptions.OwnerRole] = owner;

        var added = new List<string>();
        using (tenant.Change(company))
        {
            foreach (var (role, permissions) in wanted)
            {
                var held = (await grants.GetGrantsForHolderAsync(GrantHolderType.Role, role, ct)).Select(g => g.Permission).ToHashSet(StringComparer.Ordinal);
                var missing = permissions.Where(p => !held.Contains(p)).ToArray();
                if (missing.Length == 0)
                    continue;
                await grants.GrantToRoleAsync(role, missing, ct);
                added.AddRange(missing.Select(p => $"{role}:{p}"));
            }
        }

        (services.GetService(typeof(ISecurityAuditLog)) as ISecurityAuditLog ?? NullSecurityAuditLog.Instance).Record(new SecurityAuditEvent
        {
            Category = SecurityAuditCategories.Authorization,
            Action = "company.topped-up",
            TenantId = company.TenantId,
            Target = $"tenant:{company.TenantId:D}",
            Outcome = SecurityAuditOutcomes.Success,
            Details = new Dictionary<string, string?> { ["addedGrants"] = added.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        });
        return added;
    }

    // The owner list: registered permissions only, Critical allowed (the owner role is the one place a Critical permission is granted to a company).
    private string[] ValidateOwner(string[] permissions)
    {
        if (permissions.Length == 0)
            return [];

        foreach (var declaration in declarations)
            declaration.Apply(registry);

        var known = registry.GetAll().ToDictionary(p => p.Permission, StringComparer.Ordinal);
        foreach (var permission in permissions)
        {
            if (permission.Contains('*', StringComparison.Ordinal))
                throw new InvalidOperationException($"{CompanyProvisioningOptions.SectionName}:OwnerPermissions names the wildcard '{permission}'. Wildcards are not allowed.");
            if (!known.ContainsKey(permission))
                throw new InvalidOperationException($"{CompanyProvisioningOptions.SectionName}:OwnerPermissions names '{permission}', which is not a registered permission.");
        }

        return permissions;
    }

    private IReadOnlyDictionary<string, string[]> Validate(Dictionary<string, string[]> configured)
    {
        // Module declarations reach the registry when the host starts, which is after the first-boot seeds. Apply them here too: redeclaring
        // a permission with the same sensitivity is allowed, so the later start-up apply changes nothing.
        foreach (var declaration in declarations)
            declaration.Apply(registry);

        var known = registry.GetAll().ToDictionary(p => p.Permission, StringComparer.Ordinal);
        foreach (var (role, permissions) in configured)
        {
            if (string.IsNullOrWhiteSpace(role) || role.StartsWith("integration:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{CompanyProvisioningOptions.SectionName}:Grants names a role that cannot hold a company baseline: '{role}'.");
            if (permissions.Length == 0)
                throw new InvalidOperationException($"{CompanyProvisioningOptions.SectionName}:Grants:{role} lists no permissions.");

            foreach (var permission in permissions)
            {
                if (permission.Contains('*', StringComparison.Ordinal))
                    throw new InvalidOperationException($"The company baseline for role '{role}' names the wildcard '{permission}'. Wildcards are not allowed.");
                if (!known.TryGetValue(permission, out var definition))
                    throw new InvalidOperationException($"The company baseline for role '{role}' names '{permission}', which is not a registered permission.");
                if (definition.Sensitivity == PermissionSensitivity.Critical)
                    throw new InvalidOperationException($"The company baseline for role '{role}' names '{permission}', which is Critical. A company baseline never grants Critical permissions.");
            }
        }

        return configured;
    }
}
