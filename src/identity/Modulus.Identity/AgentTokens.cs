namespace Modulus.Identity;

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

/// <summary>
/// An agent acting for a person holds a token with that person as subject, capped by the <c>act</c> claim (token exchange). Anything
/// that manages the person's account or issues new tokens for them would shed the cap, so it refuses such a token.
/// </summary>
internal static class AgentTokens
{
    public static bool IsAgent(ClaimsPrincipal principal) => principal.HasClaim(c => c.Type == "act");

    /// <summary>
    /// A token that holds less than the person does: an agent's, or a shop-floor PIN sign-in's (only the floor roles). Rebuilding
    /// it from the account, or letting it manage the account, would hand its holder everything.
    /// </summary>
    public static bool IsLimited(ClaimsPrincipal principal)
        => IsAgent(principal) || principal.HasClaim(TokenPrincipalFactory.MethodClaim, TokenPrincipalFactory.PinMethod);
}

/// <summary>Answers 403 to an agent's or a shop-floor token (<see cref="AgentTokens.IsLimited"/>).</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class RefuseAgentTokensAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (AgentTokens.IsLimited(context.HttpContext.User))
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
    }
}
