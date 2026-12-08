using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Modulus.Identity.ExternalProviders;
using Xunit;

namespace Modulus.Identity.Tests;

/// <summary>
/// An API host whose users sign in elsewhere validates bearer tokens. Before <see cref="ExternalProviderBearerExtensions"/>, such hosts had
/// only the provider's OpenID Connect handler, which recursed into itself on every request until the process died (stack overflow).
/// </summary>
[Trait("Category", "Unit")]
public sealed class ExternalProviderBearerTests
{
    private const string Issuer = "https://id.example.test/";

    private static IConfiguration Settings(params (string Key, string Value)[] values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Theory]
    [InlineData(ExternalBearerProvider.Keycloak, "https://kc.example.test/realms/shop")]
    [InlineData(ExternalBearerProvider.Okta, "https://dev.okta.test/oauth2/default")]
    [InlineData(ExternalBearerProvider.AzureAd, "https://login.microsoftonline.com/tenant-1/v2.0")]
    [InlineData(ExternalBearerProvider.Auth0, "https://shop.auth0.test/")]
    [InlineData(ExternalBearerProvider.Modulus, "http://localhost:5180/")]
    public void The_issuer_comes_from_the_providers_own_settings(ExternalBearerProvider provider, string expected)
    {
        var settings = Settings(
            ("Identity:ExternalProviders:Keycloak:Authority", "https://kc.example.test"),
            ("Identity:ExternalProviders:Keycloak:Realm", "shop"),
            ("Identity:ExternalProviders:Okta:Authority", "https://dev.okta.test"),
            ("Identity:ExternalProviders:AzureAd:TenantId", "tenant-1"),
            ("Identity:ExternalProviders:AzureAd:ClientId", "api-client"),
            ("Identity:ExternalProviders:Auth0:Authority", "https://shop.auth0.test/"),
            ("Identity:ExternalProviders:Modulus:Authority", "http://localhost:5180/"));

        var (authority, audience) = ExternalProviderBearerExtensions.Resolve(settings, provider);

        authority.Should().Be(expected);
        if (provider == ExternalBearerProvider.AzureAd)
            audience.Should().Be("api-client", "Entra ID access tokens for the API carry its client id as the audience");
    }

    [Fact]
    public void A_provider_without_an_address_fails_at_startup()
        => FluentActions.Invoking(() => ExternalProviderBearerExtensions.Resolve(Settings(), ExternalBearerProvider.Keycloak))
            .Should().Throw<InvalidOperationException>().WithMessage("*Identity:ExternalProviders:Keycloak*Authority*");

    [Fact]
    public void Roles_under_other_names_become_role_claims_once()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim("realm_access", """{"roles":["Admin","Clerk"]}"""),
            new Claim("groups", """["Clerk","Buyer"]"""),
            new Claim("https://shop.example/roles", "Auditor"),
            new Claim("role", "Admin"),
        ]);

        ExternalProviderBearerExtensions.NormalizeRoles(identity);

        identity.FindAll("role").Select(c => c.Value).Should().BeEquivalentTo(["Admin", "Clerk", "Buyer", "Auditor"]);
    }

    [Fact]
    public async Task A_host_validates_bearer_tokens_and_answers_401_without_one()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "k1" };
        await using var host = await StartHostAsync(key);
        var client = host.GetTestClient();

        // No token: a challenge, not a crash (the old OpenID Connect-only registration recursed here).
        (await client.GetAsync(new Uri("/me", UriKind.Relative))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var signed = new HttpRequestMessage(HttpMethod.Get, new Uri("/me", UriKind.Relative));
        signed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, Issuer, """{"roles":["Admin"]}"""));
        var response = await client.SendAsync(signed);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("user-1|Admin");

        using var foreign = new HttpRequestMessage(HttpMethod.Get, new Uri("/me", UriKind.Relative));
        foreign.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, "https://someone-else.test/", null));
        (await client.SendAsync(foreign)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a token from another issuer is refused");
    }

    [Fact]
    public async Task The_token_server_endpoints_are_not_served_by_a_host_that_only_validates_tokens()
    {
        using var rsa = RSA.Create(2048);
        await using var host = await StartHostAsync(new RsaSecurityKey(rsa) { KeyId = "k1" });

        var response = await host.GetTestClient().PostAsync(new Uri("/connect/token", UriKind.Relative), new FormUrlEncodedContent([]));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<WebApplication> StartHostAsync(SecurityKey key)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:ExternalProviders:Modulus:Authority"] = Issuer,
        });
        builder.Services.AddControllers().AddApplicationPart(typeof(ModulusTokenController).Assembly);
        builder.Services.AddAuthentication().AddExternalProviderBearer(builder.Configuration, ExternalBearerProvider.Modulus);
        builder.Services.AddAuthorization();
        // Offline: the signing key and issuer the discovery document would supply.
        builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
        {
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            configuration.SigningKeys.Add(key);
            o.Configuration = configuration;
            o.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        });

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/me", (ClaimsPrincipal user) => $"{user.FindFirst("sub")?.Value}|{string.Join(',', user.FindAll("role").Select(c => c.Value))}")
            .RequireAuthorization();
        await app.StartAsync();
        return app;
    }

    private static string Token(SecurityKey key, string issuer, string? realmAccess)
    {
        var claims = new Dictionary<string, object> { ["sub"] = "user-1" };
        if (realmAccess is not null)
            claims["realm_access"] = System.Text.Json.JsonDocument.Parse(realmAccess).RootElement.Clone();
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        });
    }
}
