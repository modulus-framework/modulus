using Microsoft.EntityFrameworkCore;
using Modulus.Authorization.Grants;
using Modulus.Core.Abstractions;

namespace Modulus.Authorization.EntityFrameworkCore;

/// <summary>Direct authority as the authorization store records it. Expired entries count: an account keeps no less care for it.</summary>
internal sealed class EfDirectAuthorityProbe(IDbContextFactory<AuthorizationStoreDbContextBase> factory) : IDirectAuthorityProbe
{
    public async Task<bool> HasDirectAuthorityAsync(Guid userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var holder = userId.ToString();
        return await db.Grants.AnyAsync(g => g.HolderType == GrantHolderType.User && g.Holder == holder && g.Type == PermissionGrantType.Allow, ct)
            || await db.ScopedGrants.AnyAsync(g => g.HolderType == GrantHolderType.User && g.Holder == holder && g.Type == PermissionGrantType.Allow, ct)
            || await db.Delegations.AnyAsync(d => d.ToUserId == userId && !d.Revoked, ct)
            || await db.PositionAssignments.AnyAsync(a => a.UserId == userId, ct);
    }
}
