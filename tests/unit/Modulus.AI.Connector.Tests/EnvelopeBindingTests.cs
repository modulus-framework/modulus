namespace Modulus.AI.Connector.Tests;

using System.Buffers.Text;
using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

/// <summary>Wire contract v1: what an envelope must look like and which request it is good for.</summary>
[Trait("Category", "Unit")]
public sealed class EnvelopeBindingTests
{
    private const string Search = "/capabilities/Test.Catalog.Product.Search:execute";

    private static string? Reason(Modulus.Core.Abstractions.SecurityAuditEvent e)
        => e.Details is not null && e.Details.TryGetValue("reason", out var reason) ? reason : null;

    [Theory]
    [InlineData("htm", "PUT")]
    [InlineData("path", "/resources:get")]
    [InlineData("path", "/capabilities/Test.Catalog.Product.Search%3Aexecute")]
    [InlineData("body_sha256", "47DEQpj8HBSa-_TImW-5JCeuQeRkm5NMpJWZG3hSuFU")]
    public async Task An_envelope_bound_to_another_request_is_denied(string claim, string value)
    {
        await using var host = await ConnectorTestHost.StartAsync();

        var response = await host.PostAsync(Search, "{}", host.Envelope(tweak: d => d.Claims[claim] = value));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Audit.Events.Should().Contain(e => Reason(e) == "envelope is bound to another request");
    }

    [Fact]
    public async Task The_query_string_is_part_of_the_bound_path()
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var envelope = host.ServiceEnvelope(tweak: d => d.Claims[AiEnvelopeClaims.Path] = "/health");

        var response = await host.Client.SendAsync(host.Request(HttpMethod.Get, "/health?x=1", envelope));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_service_envelope_cannot_make_a_user_call_nor_a_user_envelope_a_platform_call()
    {
        await using var host = await ConnectorTestHost.StartAsync();

        var search = await host.PostAsync(Search, "{}", host.ServiceEnvelope());
        var manifest = await host.Client.SendAsync(host.Request(HttpMethod.Get, "/manifest", host.Envelope()));
        var bare = await host.Client.SendAsync(host.Request(HttpMethod.Get, "/manifest", string.Empty));

        search.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        manifest.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        bare.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_envelope_of_another_token_type_is_denied()
    {
        await using var host = await ConnectorTestHost.StartAsync();

        var response = await host.PostAsync(Search, "{}", host.Envelope(tweak: d => d.TokenType = "JWT"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("""{"alg":"ES256","typ":"aip-envelope+jwt","jwk":{}}""", "envelope header carries jwk")]
    [InlineData("""{"alg":"ES256","typ":"aip-envelope+jwt","jku":"https://evil.test/jwks"}""", "envelope header carries jku")]
    [InlineData("""{"alg":"ES256","typ":"aip-envelope+jwt","crit":["x"],"x":1}""", "envelope header carries crit")]
    [InlineData("""{"alg":"HS256","typ":"aip-envelope+jwt"}""", "envelope algorithm is not allowed")]
    [InlineData("""{"alg":"RS256","typ":"aip-envelope+jwt"}""", "envelope algorithm is not allowed")]
    [InlineData("""{"alg":"none","alg":"ES256","typ":"aip-envelope+jwt"}""", "envelope is not a strictly encoded token")]
    public async Task A_dangerous_header_is_refused_before_the_signature_is_looked_at(string header, string reason)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var parts = host.Envelope().Split('.');
        var forged = $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header))}.{parts[1]}.{parts[2]}";

        var response = await host.PostAsync(Search, "{}", forged);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Audit.Events.Should().Contain(e => Reason(e) == reason);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData(null)]
    public async Task A_signature_is_checked_only_with_the_key_the_header_names(string? kid)
    {
        await using var host = await ConnectorTestHost.StartAsync();
        var envelope = host.Envelope(tweak: d => ((ECDsaSecurityKey)d.SigningCredentials.Key).KeyId = kid);

        var response = await host.PostAsync(Search, "{}", envelope);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_padded_token_is_refused()
    {
        await using var host = await ConnectorTestHost.StartAsync();

        var response = await host.PostAsync(Search, "{}", host.Envelope() + "=");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Audit.Events.Should().Contain(e => Reason(e) == "envelope is not a strictly encoded token");
    }

    [Fact]
    public async Task An_instance_accepts_only_its_configured_algorithm()
    {
        if (!System.Security.Cryptography.MLDsa.IsSupported)
            return; // The host refuses to start with ML-DSA where it is unavailable.

        await using var host = await ConnectorTestHost.StartAsync(s => s["Ai:Connector:Instances:0:SigningAlgorithm"] = "ML-DSA-65");

        var response = await host.PostAsync(Search, "{}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Audit.Events.Should().Contain(e => Reason(e) == "envelope algorithm is not the one configured for the app instance");
    }

    [Theory]
    [InlineData("Ai:Connector:Platform:SigningAlgorithm", "RS256", "SigningAlgorithm")]
    [InlineData("Ai:Connector:Instances:0:SigningAlgorithm", "none", "SigningAlgorithm")]
    [InlineData("Ai:Connector:Platform:KeyRefreshInterval", "01:00:00", "KeyRefreshInterval")]
    public async Task Weak_settings_stop_the_host(string setting, string value, string named)
    {
        var start = () => ConnectorTestHost.StartAsync(s => s[setting] = value);

        await start.Should().ThrowAsync<OptionsValidationException>().WithMessage($"*{named}*");
    }
}
