using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Identity.Auth0;
using Modulus.Identity.Authentik;
using Modulus.Identity.AzureAd;
using Modulus.Identity.Casdoor;
using Modulus.Identity.Duende;
using Modulus.Identity.Keycloak;
using Modulus.Identity.Okta;

namespace Modulus.Identity.ExternalProviders;

/// <summary>The token server whose access tokens an API host validates with <see cref="ExternalProviderBearerExtensions.AddExternalProviderBearer"/>.</summary>
public enum ExternalBearerProvider
{
    /// <summary>Keycloak (<c>Identity:ExternalProviders:Keycloak</c>: <c>Authority</c> + <c>Realm</c>).</summary>
    Keycloak,

    /// <summary>Auth0 (<c>Identity:ExternalProviders:Auth0</c>).</summary>
    Auth0,

    /// <summary>Okta (<c>Identity:ExternalProviders:Okta</c>: <c>Authority</c> + <c>AuthorizationServerId</c>).</summary>
    Okta,

    /// <summary>Microsoft Entra ID (<c>Identity:ExternalProviders:AzureAd</c>: <c>Instance</c> + <c>TenantId</c>).</summary>
    AzureAd,

    /// <summary>Duende IdentityServer (<c>Identity:ExternalProviders:Duende</c>).</summary>
    Duende,

    /// <summary>Authentik (<c>Identity:ExternalProviders:Authentik</c>).</summary>
    Authentik,

    /// <summary>Casdoor (<c>Identity:ExternalProviders:Casdoor</c>).</summary>
    Casdoor,

    /// <summary>
    /// Another Modulus host's token server (<c>Identity:ExternalProviders:Modulus</c>): a service of a microservice layout trusting
    /// the API host that signs its users in. That host must issue unencrypted access tokens (<c>Identity:EncryptAccessTokens=false</c>)
    /// and pin <c>Identity:Issuer</c> to the address set here as <c>Authority</c>.
    /// </summary>
    Modulus,
}

/// <summary>Settings of <see cref="ExternalBearerProvider.Modulus"/>: the issuing Modulus host.</summary>
public sealed class ModulusIssuerOptions
{
    /// <summary>The issuer address of the Modulus host that signs users in (its <c>Identity:Issuer</c>).</summary>
    public string Authority { get; set; } = "";

    /// <summary>Expected <c>aud</c> of the access tokens; null skips the audience check.</summary>
    public string? Audience { get; set; }
}

/// <summary>
/// Bearer-token validation for an API host whose users sign in at another token server (an external identity provider, or another
/// Modulus host). The provider adapters (<c>AddKeycloak</c>, <c>AddAuth0</c>, ...) register a browser sign-in (OpenID Connect) handler,
/// which cannot authenticate an API call: on its own it is also the default scheme and its own sign-in scheme, so every request recursed
/// until the process died. This registers JWT bearer validation against the provider's discovery document instead (signature, issuer,
/// lifetime, and audience when configured) as the default scheme, and turns the provider's role claims into <c>role</c> claims.
/// </summary>
public static class ExternalProviderBearerExtensions
{
    /// <summary>The scheme name (<see cref="JwtBearerDefaults.AuthenticationScheme"/>).</summary>
    public const string Scheme = JwtBearerDefaults.AuthenticationScheme;

    /// <summary>
    /// Validates access tokens issued by <paramref name="provider"/> (settings under <c>Identity:ExternalProviders:{provider}</c>)
    /// and makes the bearer scheme the host's default. The token server's own endpoints (<c>/connect/*</c>) are removed from this host,
    /// which has no token server. Call it on <c>AddAuthentication()</c> in place of the provider's sign-in adapter.
    /// </summary>
    public static AuthenticationBuilder AddExternalProviderBearer(
        this AuthenticationBuilder builder,
        IConfiguration configuration,
        ExternalBearerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        var (authority, audience) = Resolve(configuration, provider);

        builder.Services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultScheme = Scheme;
            o.DefaultAuthenticateScheme = Scheme;
            o.DefaultChallengeScheme = Scheme;
            o.DefaultForbidScheme = Scheme;
        });
        builder.AddJwtBearer(Scheme, o =>
        {
            o.Authority = authority;
            o.MapInboundClaims = false;
            o.RequireHttpsMetadata = !IsLoopback(authority);
            o.TokenValidationParameters.NameClaimType = "name";
            o.TokenValidationParameters.RoleClaimType = "role";
            o.TokenValidationParameters.ValidateAudience = !string.IsNullOrWhiteSpace(audience);
            if (!string.IsNullOrWhiteSpace(audience))
                o.TokenValidationParameters.ValidAudience = audience;
            o.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    if (context.Principal?.Identity is ClaimsIdentity identity)
                        NormalizeRoles(identity);
                    return Task.CompletedTask;
                },
            };
        });

        // This host validates someone else's tokens; the token server's controllers would answer here without a server behind them.
        builder.Services.AddMvcCore().ConfigureApplicationPartManager(manager =>
            manager.FeatureProviders.Add(new TokenServerControllerRemover()));
        return builder;
    }

    /// <summary>The issuer address and expected audience for <paramref name="provider"/>, from its settings section.</summary>
    internal static (string Authority, string? Audience) Resolve(IConfiguration configuration, ExternalBearerProvider provider)
    {
        var section = configuration.GetSection($"Identity:ExternalProviders:{provider}");
        string? authority;
        string? audience;
        switch (provider)
        {
            case ExternalBearerProvider.Keycloak:
                var keycloak = Bind<KeycloakOptions>(section);
                authority = string.IsNullOrWhiteSpace(keycloak.Authority) ? null : keycloak.FullAuthority;
                audience = section["Audience"];
                break;
            case ExternalBearerProvider.Auth0:
                var auth0 = Bind<Auth0Options>(section);
                (authority, audience) = (auth0.Authority, auth0.Audience);
                break;
            case ExternalBearerProvider.Okta:
                var okta = Bind<OktaOptions>(section);
                authority = string.IsNullOrWhiteSpace(okta.Authority) ? null : OktaExtensions.AuthorizationServerRoot(okta);
                audience = okta.Audience;
                break;
            case ExternalBearerProvider.AzureAd:
                var entra = Bind<AzureAdOptions>(section);
                authority = string.IsNullOrWhiteSpace(entra.TenantId) ? null : entra.Authority;
                audience = entra.Audience ?? entra.ClientId;
                break;
            case ExternalBearerProvider.Duende:
                var duende = Bind<DuendeOptions>(section);
                (authority, audience) = (duende.Authority, duende.Audience);
                break;
            case ExternalBearerProvider.Authentik:
                var authentik = Bind<AuthentikOptions>(section);
                (authority, audience) = (authentik.Authority, authentik.Audience);
                break;
            case ExternalBearerProvider.Casdoor:
                var casdoor = Bind<CasdoorOptions>(section);
                (authority, audience) = (casdoor.Authority, casdoor.Audience);
                break;
            case ExternalBearerProvider.Modulus:
                var issuer = Bind<ModulusIssuerOptions>(section);
                (authority, audience) = (issuer.Authority, issuer.Audience);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider), provider, null);
        }

        if (string.IsNullOrWhiteSpace(authority) || !Uri.TryCreate(authority, UriKind.Absolute, out _))
            throw new InvalidOperationException(
                $"Identity:ExternalProviders:{provider} needs the token server's address (Authority{(provider == ExternalBearerProvider.AzureAd ? " via Instance and TenantId" : "")}) to validate bearer tokens.");
        return (authority, string.IsNullOrWhiteSpace(audience) ? null : audience);
    }

    /// <summary>
    /// Adds a <c>role</c> claim for each role the token carries under another name: <c>roles</c> (Entra ID, Casdoor), <c>groups</c>
    /// (Okta, Authentik), Keycloak's <c>realm_access.roles</c>, and Auth0's namespaced <c>.../roles</c>. JSON arrays are split.
    /// </summary>
    internal static void NormalizeRoles(ClaimsIdentity identity)
    {
        var existing = new HashSet<string>(identity.FindAll("role").Select(c => c.Value), StringComparer.Ordinal);
        var found = new List<string>();
        foreach (var claim in identity.Claims.ToList())
        {
            if (claim.Type is "roles" or "groups" || claim.Type.EndsWith("/roles", StringComparison.Ordinal))
                found.AddRange(Values(claim.Value));
            else if (claim.Type == "realm_access")
                found.AddRange(KeycloakRealmRoles(claim.Value));
        }

        foreach (var role in found)
            if (existing.Add(role))
                identity.AddClaim(new Claim("role", role));
    }

    private static IEnumerable<string> Values(string value)
    {
        if (!value.StartsWith('['))
            return [value];
        try
        {
            using var doc = JsonDocument.Parse(value);
            return doc.RootElement.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .ToList();
        }
        catch (JsonException)
        {
            return [value];
        }
    }

    private static List<string> KeycloakRealmRoles(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
                ? roles.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static T Bind<T>(IConfigurationSection section) where T : new()
    {
        var options = new T();
        section.Bind(options);
        return options;
    }

    private static bool IsLoopback(string authority)
        => Uri.TryCreate(authority, UriKind.Absolute, out var uri) && uri.IsLoopback;

    /// <summary>Drops the token server's controllers (token, authorize) from a host that only validates tokens.</summary>
    private sealed class TokenServerControllerRemover : IApplicationFeatureProvider<ControllerFeature>
    {
        private static readonly TypeInfo[] TokenServerControllers =
        [
            typeof(ModulusTokenController).GetTypeInfo(),
            typeof(ModulusAuthorizeController).GetTypeInfo(),
        ];

        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            foreach (var controller in TokenServerControllers)
                feature.Controllers.Remove(controller);
        }
    }
}
