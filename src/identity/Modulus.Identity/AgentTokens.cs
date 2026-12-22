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
}

/// <summary>Answers 403 to an agent's token.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class RefuseAgentTokensAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (AgentTokens.IsAgent(context.HttpContext.User))
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
    }
}
