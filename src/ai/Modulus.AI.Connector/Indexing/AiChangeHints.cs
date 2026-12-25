namespace Modulus.AI.Connector.Indexing;

using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Modulus.AI.Connector.Contract;
using Modulus.AI.Connector.Data;

/// <summary>
/// Signs change hints as RFC 9421 HTTP messages with <c>hmac-sha256</c>, over method, authority, path, content type and
/// content digest; the key id is the app instance. The platform verifies within a 5-minute window and de-duplicates by
/// the body's event id (SEC-16).
/// </summary>
internal static class AiChangeHintSigner
{
    private const string Prefix = "whsec_";
    private const string ContentType = "application/json";
    private const string Label = "sig1";

    /// <summary>Reads a <c>whsec_</c> + base64 (or plain base64) secret of at least 32 bytes.</summary>
    public static bool TryReadSecret(string? secret, out byte[] key)
    {
        key = [];
        if (string.IsNullOrWhiteSpace(secret))
            return false;
        var encoded = secret.StartsWith(Prefix, StringComparison.Ordinal) ? secret[Prefix.Length..] : secret;
        try
        {
            key = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return false;
        }

        return key.Length >= 32;
    }

    /// <summary>A signed <c>POST</c> of <paramref name="body"/> to <paramref name="uri"/>.</summary>
    public static HttpRequestMessage Request(Uri uri, byte[] key, string keyId, long created, string body)
    {
        var content = Encoding.UTF8.GetBytes(body);
        var digest = $"sha-256=:{Convert.ToBase64String(SHA256.HashData(content))}:";
        var authority = uri.IsDefaultPort ? uri.Host.ToLowerInvariant() : $"{uri.Host.ToLowerInvariant()}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
        var parameters = "(\"@method\" \"@authority\" \"@path\" \"content-type\" \"content-digest\")"
            + $";created={created.ToString(CultureInfo.InvariantCulture)};keyid=\"{keyId}\";alg=\"hmac-sha256\"";
        var signatureBase = string.Join('\n',
            "\"@method\": POST",
            $"\"@authority\": {authority}",
            $"\"@path\": {uri.AbsolutePath}",
            $"\"content-type\": {ContentType}",
            $"\"content-digest\": {digest}",
            $"\"@signature-params\": {parameters}");

        var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(ContentType);
        request.Headers.Add("Content-Digest", digest);
        request.Headers.Add("Signature-Input", $"{Label}={parameters}");
        request.Headers.Add("Signature", $"{Label}=:{Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(signatureBase)))}:");
        return request;
    }
}

/// <summary>
/// Tells the platform when an app instance has new changes (<see cref="AiChangeHintOptions"/>): every
/// <see cref="AiChangeHintOptions.Interval"/> it reads the journal head of each instance's company and, when it moved,
/// posts a signed <see cref="ChangeHint"/> (ids only, never data, AD-27). A hint the platform did not accept is sent again
/// on the next check until it is (at least once while the process lives; a hint lost to a restart only delays indexing until
/// the platform's own schedule calls <c>/changes</c>).
/// </summary>
internal sealed class AiChangeHintService(
    IServiceScopeFactory scopes,
    IHttpClientFactory httpClients,
    IOptions<ModulusAiConnectorOptions> options,
    TimeProvider time,
    ILogger<AiChangeHintService> logger) : BackgroundService
{
    /// <summary>The named HTTP client hints are sent with.</summary>
    public const string HttpClientName = "Modulus.AI.Connector.ChangeHints";

    private readonly Dictionary<string, string> _heads = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsent = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || !settings.Indexing.ChangeHints.Enabled)
            return;

        using var timer = new PeriodicTimer(settings.Indexing.ChangeHints.Interval, time);
        do
        {
            try
            {
                await CheckAsync(settings, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "AI connector: checking for changes to hint failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Reads every instance's journal head and hints the ones that moved since the last check.</summary>
    internal async Task CheckAsync(ModulusAiConnectorOptions settings, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IAiChangeFeed>() is not { } feed)
            return;

        foreach (var instance in settings.Instances)
        {
            var head = await feed.GetHeadAsync(instance.TenantId ?? Guid.Empty, ct);
            var moved = _heads.TryGetValue(instance.AppInstanceId, out var previous) && previous != head;
            _heads[instance.AppInstanceId] = head;
            if (moved || _unsent.Contains(instance.AppInstanceId))
            {
                if (await SendAsync(settings, instance, ct))
                    _unsent.Remove(instance.AppInstanceId);
                else
                    _unsent.Add(instance.AppInstanceId);
            }
        }
    }

    private async Task<bool> SendAsync(ModulusAiConnectorOptions settings, AiAppInstanceOptions instance, CancellationToken ct)
    {
        var appInstanceId = instance.AppInstanceId;
        if (!AiChangeHintSigner.TryReadSecret(instance.WebhookSecret ?? settings.Platform.WebhookSecret, out var key))
            return false; // Refused at startup by the options validator.

        var now = time.GetUtcNow();
        var id = "hint_" + Guid.CreateVersion7(now).ToString("N");
        var body = JsonSerializer.Serialize(new ChangeHint(appInstanceId, id, now), ConnectorJson.Options);
        var uri = new Uri(settings.Platform.BaseUrl!.TrimEnd('/') + settings.Indexing.ChangeHints.Path);

        using var request = AiChangeHintSigner.Request(uri, key, appInstanceId, now.ToUnixTimeSeconds(), body);
        request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", settings.Platform.ApiKey);

        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return true;
            logger.LogWarning("AI connector: the platform answered {Status} to a change hint for {AppInstance}; it is sent again.",
                (int)response.StatusCode, appInstanceId);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "AI connector: a change hint for {AppInstance} could not be sent; it is sent again.", appInstanceId);
        }

        return false;
    }
}
