namespace Modulus.Core.Abstractions;

/// <summary>
/// Tells whether a user holds authority of their own, beyond their roles: direct grants, delegations or positions. Code
/// that is trusted with some roles only, such as directory provisioning, must leave such an account's sign-in data alone.
/// </summary>
public interface IDirectAuthorityProbe
{
    /// <summary>Whether <paramref name="userId"/> holds any such authority in the current company.</summary>
    Task<bool> HasDirectAuthorityAsync(Guid userId, CancellationToken ct = default);
}
