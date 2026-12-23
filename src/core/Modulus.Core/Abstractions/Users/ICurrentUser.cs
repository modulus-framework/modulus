namespace Modulus.Core.Abstractions;

/// <summary>
/// Abstraction over the current request principal.
/// Implemented by the Identity package (ClaimsPrincipalCurrentUser);
/// the framework registers a NullCurrentUser when no Identity module is present.
/// </summary>
public interface ICurrentUser
{
    Guid? UserId { get; }

    /// <summary>
    /// The role of the AI agent acting for this user, whose grants cap the user's; null when the person acts directly. Anything that
    /// keeps a per-user result (a cache) must keep it apart by this too.
    /// </summary>
    string? AgentRole => null;

    string? UserName { get; }
    string? Email { get; }
    bool IsAuthenticated { get; }
    bool IsInRole(string role);
    bool HasPermission(string permission);
    IReadOnlyList<string> Permissions { get; }
}
