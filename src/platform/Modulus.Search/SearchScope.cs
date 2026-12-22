namespace Modulus.Search;

using System.Text.RegularExpressions;
using Modulus.Core.Abstractions;

/// <summary>
/// Which company's documents a call may reach. A tenant's documents carry the tenant in a reserved field and in their id;
/// host documents carry neither, so an application without tenants stores and reads exactly what it wrote.
/// </summary>
internal readonly partial record struct SearchScope(bool Isolated, string? Tenant)
{
    public static SearchScope For(ICurrentTenant? current, SearchOptions options)
    {
        if (current is null || !options.IsolateTenants)
            return new SearchScope(false, null);
        return new SearchScope(true, current.IsHost ? null : current.TenantId?.ToString("N")
            ?? throw new InvalidOperationException("A tenant is in scope but has no id: search cannot be scoped."));
    }

    /// <summary>The id the server stores.</summary>
    public string Id(string id)
    {
        if (Tenant is not null)
            return Tenant + ":" + id;
        // Otherwise a host id could name, and overwrite, a tenant's document.
        if (Isolated && TenantId().IsMatch(id))
            throw new ArgumentException("A document id must not start with 32 hexadecimal digits and a colon.", nameof(id));
        return id;
    }

    /// <summary>The id the caller wrote.</summary>
    public string Original(string stored) => Tenant is not null && stored.StartsWith(Tenant + ":", StringComparison.Ordinal) ? stored[(Tenant.Length + 1)..] : stored;

    [GeneratedRegex("^[0-9a-f]{32}:", RegexOptions.CultureInvariant)]
    private static partial Regex TenantId();
}
