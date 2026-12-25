using Microsoft.EntityFrameworkCore;
using Modulus.Authorization.Features;

namespace Modulus.Authorization.EntityFrameworkCore;

/// <summary>
/// EF Core-backed <see cref="IFeatureEntitlementStore"/>: plans, tenant→plan
/// assignments, and per-tenant overrides as durable rows, so a billing event
/// (upgrade, add-on purchase, suspension) survives a restart and takes effect
/// on the next gate evaluation. Empty ⇒ no entitlements (fail-closed once the
/// feature gate is enabled).
/// </summary>
public sealed class EfFeatureEntitlementStore(
    IDbContextFactory<AuthorizationStoreDbContextBase> factory)
    : IFeatureEntitlementStore
{
    /// <inheritdoc />
    public IReadOnlySet<string> PlanFeatures(string plan)
    {
        using var db = factory.CreateDbContext();
        var normalized = plan.ToUpperInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // translated to SQL UPPER(); string.Equals with a comparison does not translate
        return db.PlanFeatures.AsNoTracking()
            .Where(p => p.Plan.ToUpper() == normalized)
#pragma warning restore CA1304, CA1311, CA1862
            .Select(p => p.Feature)
            .AsEnumerable()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public string? AssignedPlan(Guid tenantId)
    {
        using var db = factory.CreateDbContext();
        return db.TenantPlans.AsNoTracking()
            .Where(t => t.TenantId == tenantId)
            .Select(t => t.Plan)
            .FirstOrDefault();
    }

    /// <inheritdoc />
    public bool? Override(Guid tenantId, string feature)
        => Overrides(tenantId).TryGetValue(feature, out var enabled) ? enabled : null;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, bool> Overrides(Guid tenantId)
    {
        using var db = factory.CreateDbContext();

        // Feature names are case-insensitive, but the database key may not be: rows that differ only in case are one
        // override, and "off" wins so a block can never be shadowed.
        return db.FeatureOverrides.AsNoTracking()
            .Where(o => o.TenantId == tenantId)
            .AsEnumerable()
            .GroupBy(o => o.Feature, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.All(o => o.Enabled), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Defines (or redefines) a plan as exactly the given feature bundle —
    /// existing plan rows are replaced, so removing a feature from a plan is a
    /// supported billing operation.
    /// </summary>
    public async Task DefinePlanAsync(
        string plan, IEnumerable<string> features, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plan);
        ArgumentNullException.ThrowIfNull(features);

        await using var db = await factory.CreateDbContextAsync(ct);
        var wanted = features.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var feature in wanted)
            ArgumentException.ThrowIfNullOrWhiteSpace(feature);

        var normalized = plan.ToUpperInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // translated to SQL UPPER()
        var existing = await db.PlanFeatures.Where(p => p.Plan.ToUpper() == normalized).ToListAsync(ct);
#pragma warning restore CA1304, CA1311, CA1862

        // One SaveChanges, so a reader never sees the plan empty and a failure leaves it as it was.
        var kept = existing.Where(row => row.Plan == plan && wanted.Remove(row.Feature)).ToHashSet();
        db.PlanFeatures.RemoveRange(existing.Where(row => !kept.Contains(row)));
        foreach (var feature in wanted)
            db.PlanFeatures.Add(new PlanFeatureRow { Plan = plan, Feature = feature });

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Assigns (or reassigns) a tenant to a plan.</summary>
    public async Task AssignPlanAsync(Guid tenantId, string plan, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plan);

        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await db.TenantPlans.FindAsync([tenantId], ct);
        if (existing is null)
            db.TenantPlans.Add(new TenantPlanRow { TenantId = tenantId, Plan = plan });
        else
            existing.Plan = plan;

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Force-enables a feature for a tenant regardless of plan (add-on).</summary>
    public Task EnableAsync(Guid tenantId, string feature, CancellationToken ct = default)
        => SetOverrideAsync(tenantId, feature, enabled: true, ct);

    /// <summary>Force-disables a feature for a tenant regardless of plan (block).</summary>
    public Task DisableAsync(Guid tenantId, string feature, CancellationToken ct = default)
        => SetOverrideAsync(tenantId, feature, enabled: false, ct);

    /// <summary>Removes a per-tenant override so the plan decides again.</summary>
    public async Task ClearOverrideAsync(Guid tenantId, string feature, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        db.FeatureOverrides.RemoveRange(await OverrideRowsAsync(db, tenantId, feature, ct));
        await db.SaveChangesAsync(ct);
    }

    private static async Task<List<FeatureOverrideRow>> OverrideRowsAsync(
        AuthorizationStoreDbContextBase db, Guid tenantId, string feature, CancellationToken ct)
    {
        var rows = await db.FeatureOverrides.Where(o => o.TenantId == tenantId).ToListAsync(ct);
        return rows.Where(o => string.Equals(o.Feature, feature, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private async Task SetOverrideAsync(
        Guid tenantId, string feature, bool enabled, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);

        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await OverrideRowsAsync(db, tenantId, feature, ct);
        if (existing.Count == 0)
            db.FeatureOverrides.Add(new FeatureOverrideRow
            {
                TenantId = tenantId,
                Feature = feature,
                Enabled = enabled,
            });
        else
            existing.ForEach(row => row.Enabled = enabled);

        await db.SaveChangesAsync(ct);
    }
}
