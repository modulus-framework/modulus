using Modulus.Core.Abstractions;
namespace Modulus.AI.Connector;

using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

/// <summary>The claims of the platform's signed envelope that the connector reads.</summary>
public static class AiEnvelopeClaims
{
    /// <summary>The platform user (also the default user-match claim).</summary>
    public const string Subject = "sub";

    /// <summary>The user's e-mail address, when the platform knows it.</summary>
    public const string Email = "email";

    /// <summary>The platform tenant.</summary>
    public const string TenantId = "tenant_id";

    /// <summary>The platform app instance; must also be the envelope's audience.</summary>
    public const string AppInstanceId = "app_instance_id";

    /// <summary>The platform's correlation id of the question.</summary>
    public const string CorrelationId = "correlation_id";

    /// <summary><c>user</c> for a call on behalf of a user, <c>service</c> for the platform's own calls.</summary>
    public const string TokenUse = "token_use";

    /// <summary>The HTTP method the envelope is bound to.</summary>
    public const string HttpMethod = "htm";

    /// <summary>The contract path and query the envelope is bound to, relative to the connector's base URL.</summary>
    public const string Path = "path";

    /// <summary>Base64url SHA-256 of the raw request body the envelope is bound to.</summary>
    public const string BodyHash = "body_sha256";

    /// <summary>The <c>typ</c> header of an envelope.</summary>
    public const string Type = "aip-envelope+jwt";

    /// <summary>
    /// The agent acting for the user, when the question came through an agent (A9-1): an integration role, <c>integration:{clientId}</c>.
    /// The connector caps the user's access to that agent's rights; any other value is refused.
    /// </summary>
    public const string Agent = "act";

    /// <summary>The prefix every agent role carries (the identity's integration-client roles).</summary>
    public const string AgentRolePrefix = "integration:";
}

/// <summary>API-key hashing for <see cref="ModulusAiConnectorOptions.ApiKeyHashes"/>.</summary>
public static class AiApiKeys
{
    /// <summary>The lower-case hex SHA-256 of <paramref name="apiKey"/> (what the settings store instead of the key).</summary>
    public static string Hash(string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey))).ToLowerInvariant();
    }

    /// <summary>Whether <paramref name="apiKey"/> hashes to one of <paramref name="hashes"/> (constant-time per hash).</summary>
    public static bool Matches(string apiKey, IEnumerable<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        if (string.IsNullOrEmpty(apiKey))
            return false;

        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        var match = false;
        foreach (var hash in hashes)
        {
            byte[] expected;
            try
            {
                expected = Convert.FromHexString(hash);
            }
            catch (FormatException)
            {
                continue;
            }

            match |= CryptographicOperations.FixedTimeEquals(presented, expected);
        }

        return match;
    }
}

/// <summary>A verified envelope.</summary>
internal sealed record AiEnvelope(
    string Id,
    string PlatformTenantId,
    string AppInstanceId,
    IReadOnlyDictionary<string, string> Claims,
    string? CorrelationId,
    DateTimeOffset ExpiresAt);

/// <summary>What the envelope must match: the request it arrived with, and whether that is a user or a service call.</summary>
internal sealed record AiRequestBinding(string Method, string Path, string BodyHash, bool Service);

/// <summary>The outcome of envelope verification: the envelope, or why it was refused (for the audit trail only).</summary>
internal readonly record struct AiEnvelopeResult(AiEnvelope? Envelope, string? Failure)
{
    public static AiEnvelopeResult Fail(string reason) => new(null, reason);
}

/// <summary>
/// The platform's published envelope signing keys: an inline JWKS (<see cref="AiPlatformOptions.SigningKeys"/>) and/or
/// a JWKS URL fetched and kept for <see cref="AiPlatformOptions.KeyRefreshInterval"/>. An unknown key id forces a
/// fetch, at most once a minute, so a rotated key is picked up without a restart.
/// </summary>
internal sealed class AiPlatformKeyProvider(
    IHttpClientFactory httpClients,
    IOptions<ModulusAiConnectorOptions> options,
    TimeProvider clock,
    ILogger<AiPlatformKeyProvider> logger)
{
    public const string HttpClientName = "Modulus.AI.Connector.Keys";

    private static readonly TimeSpan MinForcedRefresh = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<SecurityKey>? _inline;
    private IReadOnlyList<SecurityKey> _remote = [];
    private DateTimeOffset _fetchedAt = DateTimeOffset.MinValue;

    public async ValueTask<IReadOnlyList<SecurityKey>> GetKeysAsync(bool forceRefresh, CancellationToken ct)
    {
        var platform = options.Value.Platform;
        _inline ??= string.IsNullOrWhiteSpace(platform.SigningKeys)
            ? []
            : new JsonWebKeySet(platform.SigningKeys).GetSigningKeys().ToList();

        if (string.IsNullOrWhiteSpace(platform.JwksUrl))
            return _inline;

        var now = clock.GetUtcNow();
        var stale = now - _fetchedAt > platform.KeyRefreshInterval;
        var forced = forceRefresh && now - _fetchedAt > MinForcedRefresh;
        if (stale || forced)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (clock.GetUtcNow() - _fetchedAt > (forced ? MinForcedRefresh : platform.KeyRefreshInterval))
                {
                    try
                    {
                        var client = httpClients.CreateClient(HttpClientName);
                        var json = await client.GetStringAsync(new Uri(platform.JwksUrl), ct).ConfigureAwait(false);
                        _remote = new JsonWebKeySet(json).GetSigningKeys().ToList();
                        _fetchedAt = clock.GetUtcNow();
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException)
                    {
                        // Keep the keys until they age out; verification fails closed if none match.
                        logger.LogWarning(ex, "Fetching the AI platform's signing keys from {JwksUrl} failed.", platform.JwksUrl);
                    }
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        // Keys older than the cache limit are not used, so a key the platform withdrew does not outlive an outage.
        return clock.GetUtcNow() - _fetchedAt > platform.KeyRefreshInterval ? _inline : [.. _inline, .. _remote];
    }
}

/// <summary>Envelope ids already accepted, kept until they expire, so a captured envelope cannot be replayed.</summary>
/// <remarks>
/// Per process, plus a cluster-wide check when an <see cref="IDistributedLock"/> is registered (Redis): the first node to
/// see an id takes a lease on it that is never released, so it stays taken until the envelope has expired and a replay on
/// another replica is refused. Without one, a replay could reach another node within the envelope's lifetime (~60 s).
/// </remarks>
internal sealed class AiEnvelopeReplayCache(TimeProvider clock, IDistributedLock? shared = null)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private int _adds;

    /// <summary>Records <paramref name="id"/>; false when it was already seen.</summary>
    public async ValueTask<bool> TryRecordAsync(string id, DateTimeOffset expiresAt, CancellationToken ct = default)
    {
        if (!TryRecordLocal(id, expiresAt))
            return false;
        if (shared is null)
            return true;

        // Held until it lapses: the lease is deliberately not disposed.
        var lifetime = expiresAt - clock.GetUtcNow();
        if (lifetime < TimeSpan.FromSeconds(1))
            lifetime = TimeSpan.FromSeconds(1);
        return await shared.TryAcquireAsync("modulus:ai:envelope:" + id, lifetime, ct).ConfigureAwait(false) is not null;
    }

    private bool TryRecordLocal(string id, DateTimeOffset expiresAt)
    {
        if (Interlocked.Increment(ref _adds) % 256 == 0)
        {
            var now = clock.GetUtcNow();
            foreach (var (key, expiry) in _seen)
            {
                if (expiry < now)
                    _seen.TryRemove(key, out _);
            }
        }

        return _seen.TryAdd(id, expiresAt);
    }
}

/// <summary>
/// Verifies the platform-signed envelope (AD-25, FR-27, SEC-29, SEC-43): a strictly encoded token with no key of its
/// own, the algorithm configured for the app instance, a signature from the published keys, issuer, audience = the app
/// instance, lifetime (with the configured skew and a cap on <c>exp - iat</c>), the binding to this request (method,
/// path, body and user or service use) and a unique id that was not seen before.
/// </summary>
internal sealed class AiEnvelopeValidator(
    AiPlatformKeyProvider keys,
    AiEnvelopeReplayCache replays,
    IOptions<ModulusAiConnectorOptions> options)
{
    /// <summary>The algorithms an app instance may be configured with. The envelope never chooses among them.</summary>
    internal static readonly string[] Algorithms = [SecurityAlgorithms.EcdsaSha256, "ML-DSA-65"];

    // A key or key location inside the token, and extensions this connector does not understand.
    private static readonly string[] ForbiddenHeaders = ["jwk", "jku", "x5u", "x5c", "crit"];

    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    public async Task<AiEnvelopeResult> ValidateAsync(string token, AiRequestBinding request, CancellationToken ct)
    {
        var connector = options.Value;
        if (string.IsNullOrWhiteSpace(connector.Platform.Issuer))
            return AiEnvelopeResult.Fail("no platform issuer configured");

        if (ReadHeader(token) is not { } header)
            return AiEnvelopeResult.Fail("envelope is not a strictly encoded token");
        if (header.ForbiddenMember is { } member)
            return AiEnvelopeResult.Fail($"envelope header carries {member}");
        if (!Algorithms.Contains(header.Algorithm, StringComparer.Ordinal))
            return AiEnvelopeResult.Fail("envelope algorithm is not allowed");

        var result = await ValidateWithKeysAsync(token, connector, forceRefresh: false, ct).ConfigureAwait(false);
        if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
            result = await ValidateWithKeysAsync(token, connector, forceRefresh: true, ct).ConfigureAwait(false);
        if (!result.IsValid)
            return AiEnvelopeResult.Fail($"envelope rejected: {result.Exception?.GetType().Name ?? "invalid"}");

        var jwt = (JsonWebToken)result.SecurityToken;
        string? Claim(string type) => jwt.TryGetClaim(type, out var c) ? c.Value : null;

        if (string.IsNullOrWhiteSpace(jwt.Id))
            return AiEnvelopeResult.Fail("envelope has no jti");
        if (jwt.IssuedAt == DateTime.MinValue)
            return AiEnvelopeResult.Fail("envelope has no iat");
        if (jwt.ValidTo - jwt.IssuedAt > connector.Platform.MaxEnvelopeLifetime)
            return AiEnvelopeResult.Fail("envelope lifetime too long");

        var tenant = Claim(AiEnvelopeClaims.TenantId);
        var instance = Claim(AiEnvelopeClaims.AppInstanceId);
        if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(instance))
            return AiEnvelopeResult.Fail("envelope names no tenant or app instance");
        if (!jwt.Audiences.Contains(instance, StringComparer.Ordinal))
            return AiEnvelopeResult.Fail("envelope audience is not its app instance");

        var configured = connector.Instances.FirstOrDefault(i => string.Equals(i.AppInstanceId, instance, StringComparison.Ordinal));
        if (header.Algorithm != (configured?.SigningAlgorithm ?? connector.Platform.SigningAlgorithm))
            return AiEnvelopeResult.Fail("envelope algorithm is not the one configured for the app instance");
        if (jwt.IssuedAt > DateTime.UtcNow + connector.Platform.ClockSkew)
            return AiEnvelopeResult.Fail("envelope issued in the future");
        if (string.IsNullOrWhiteSpace(Claim(AiEnvelopeClaims.CorrelationId)))
            return AiEnvelopeResult.Fail("envelope has no correlation id");
        if (Claim(AiEnvelopeClaims.TokenUse) != (request.Service ? "service" : "user"))
            return AiEnvelopeResult.Fail("envelope is not for this kind of call");
        if (request.Service && jwt.TryGetClaim(AiEnvelopeClaims.Subject, out _))
            return AiEnvelopeResult.Fail("service envelope names a user");
        if (Claim(AiEnvelopeClaims.HttpMethod) != request.Method
            || Claim(AiEnvelopeClaims.Path) != request.Path
            || Claim(AiEnvelopeClaims.BodyHash) != request.BodyHash)
            return AiEnvelopeResult.Fail("envelope is bound to another request");

        var expiresAt = new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero);
        if (!await replays.TryRecordAsync(jwt.Id, expiresAt + connector.Platform.ClockSkew, ct).ConfigureAwait(false))
            return AiEnvelopeResult.Fail("envelope replayed");

        var claims = jwt.Claims
            .GroupBy(c => c.Type, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        return new AiEnvelopeResult(
            new AiEnvelope(jwt.Id, tenant, instance, claims, Claim(AiEnvelopeClaims.CorrelationId), expiresAt),
            null);
    }

    private async Task<TokenValidationResult> ValidateWithKeysAsync(
        string token, ModulusAiConnectorOptions connector, bool forceRefresh, CancellationToken ct)
    {
        var signingKeys = await keys.GetKeysAsync(forceRefresh, ct).ConfigureAwait(false);
        return await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = connector.Platform.Issuer,
            ValidAudiences = connector.Instances.Select(i => i.AppInstanceId).ToList(),
            IssuerSigningKeys = signingKeys,
            ValidAlgorithms = Algorithms,
            ValidTypes = [AiEnvelopeClaims.Type],
            // Only the key the header names: an unknown kid is refused, not tried against every published key.
            TryAllIssuerSigningKeys = false,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = connector.Platform.ClockSkew,
        }).ConfigureAwait(false);
    }

    private sealed record Header(string Algorithm, string? ForbiddenMember);

    // The token library accepts padding and repeated members; a signed message must have one reading only.
    private static Header? ReadHeader(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3 || parts.Any(p => !IsBase64Url(p)))
            return null;

        try
        {
            using var header = Parse(parts[0]);
            using var payload = Parse(parts[1]);
            if (header.RootElement.ValueKind != JsonValueKind.Object || payload.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var forbidden = ForbiddenHeaders.FirstOrDefault(name => header.RootElement.TryGetProperty(name, out _));
            var algorithm = header.RootElement.TryGetProperty("alg", out var alg) && alg.ValueKind == JsonValueKind.String
                ? alg.GetString()!
                : string.Empty;
            return new Header(algorithm, forbidden);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return null;
        }

        static JsonDocument Parse(string part)
            => JsonDocument.Parse(Base64Url.DecodeFromChars(part), new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    // No padding, no foreign characters, no spare bits in the last character.
    private static bool IsBase64Url(string part)
        => part.Length > 0 && Base64Url.IsValid(part) && Base64Url.EncodeToString(Base64Url.DecodeFromChars(part)) == part;
}
