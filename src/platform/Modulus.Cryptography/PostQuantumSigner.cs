using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Modulus.Cryptography.Internal;

namespace Modulus.Cryptography;

/// <summary>The ML-DSA parameter set that signs.</summary>
public enum SignatureAlgorithm
{
    /// <summary>ML-DSA-65 (NIST security category 3). The default. Signatures are 3,309 bytes.</summary>
    MLDsa65 = 65,

    /// <summary>ML-DSA-87 (NIST security category 5). Signatures are 4,627 bytes.</summary>
    MLDsa87 = 87,
}

/// <summary>Signs and verifies with ML-DSA (FIPS 204), a signature that a quantum computer cannot forge.</summary>
public interface IPostQuantumSigner
{
    /// <summary>The name of the key that signs, written into each signature so a rotated key can still verify old ones.</summary>
    string KeyId { get; }

    /// <summary>True when a private key is configured, so <see cref="Sign"/> works. A service that only verifies has none.</summary>
    bool CanSign { get; }

    /// <summary>Signs <paramref name="data"/>. The signature is text: <c>mldsa65.{keyId}.{base64url}</c>.</summary>
    string Sign(ReadOnlySpan<byte> data);

    /// <summary>Checks a signature against <paramref name="data"/> with the public key named in it. False for anything that does not verify, including an unknown key.</summary>
    bool Verify(ReadOnlySpan<byte> data, string signature);
}

internal sealed class PostQuantumSigner : IPostQuantumSigner
{
    // Binds every signature to this use, so a signature made for another purpose cannot be replayed here.
    private static readonly byte[] Domain = "modulus.signature.v1\0"u8.ToArray();

    private readonly byte[]? _seed;
    private readonly SignatureAlgorithm _algorithm;
    private readonly Dictionary<string, byte[]> _publicKeys = new(StringComparer.Ordinal);

    public PostQuantumSigner(IOptions<PostQuantumCryptographyOptions> options)
    {
        var settings = options.Value.Signing;
        _algorithm = settings.Algorithm;
        KeyId = settings.KeyId;
        if (!string.IsNullOrWhiteSpace(settings.PrivateKey))
        {
            _seed = Convert.FromBase64String(settings.PrivateKey);
            _publicKeys[KeyId] = Dsa.PublicKeyOf(Level(_algorithm), _seed);
        }
        foreach (var (id, key) in settings.PublicKeys.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
            _publicKeys[id] = Convert.FromBase64String(key);
    }

    public string KeyId { get; }

    public bool CanSign => _seed is not null;

    public string Sign(ReadOnlySpan<byte> data)
    {
        if (_seed is null)
            throw new InvalidOperationException("Cryptography:PostQuantum:Signing:PrivateKey is not set: nothing can be signed.");
        var signature = Dsa.Sign(Level(_algorithm), _seed, Message(data));
        return Name(_algorithm) + "." + KeyId + "." + WebEncoders.Base64UrlEncode(signature);
    }

    public bool Verify(ReadOnlySpan<byte> data, string signature)
    {
        if (string.IsNullOrEmpty(signature))
            return false;
        var parts = signature.Split('.');
        if (parts.Length != 3)
            return false;
        var algorithm = parts[0] switch
        {
            "mldsa65" => SignatureAlgorithm.MLDsa65,
            "mldsa87" => SignatureAlgorithm.MLDsa87,
            _ => (SignatureAlgorithm?)null,
        };
        if (algorithm is null || !_publicKeys.TryGetValue(parts[1], out var publicKey))
            return false;
        try
        {
            return Dsa.Verify(Level(algorithm.Value), publicKey, Message(data), WebEncoders.Base64UrlDecode(parts[2]));
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static byte[] Message(ReadOnlySpan<byte> data)
    {
        var message = new byte[Domain.Length + data.Length];
        Domain.CopyTo(message, 0);
        data.CopyTo(message.AsSpan(Domain.Length));
        return message;
    }

    private static int Level(SignatureAlgorithm algorithm) => (int)algorithm;

    private static string Name(SignatureAlgorithm algorithm) => algorithm == SignatureAlgorithm.MLDsa87 ? "mldsa87" : "mldsa65";
}
