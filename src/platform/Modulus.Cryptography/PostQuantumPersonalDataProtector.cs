using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Modulus.Core.Abstractions.DataProtection;

namespace Modulus.Cryptography;

/// <summary>
/// Encrypts personal-data values (<c>[ProtectedPersonalData]</c>) with AES-256-GCM under a rotating data key. The data keys are kept
/// sealed to a post-quantum hybrid recipient key (ECDH P-384 and ML-KEM), so a copy of the key store taken today cannot be opened by a
/// quantum computer later. A value reads <c>pq1.{keyId}.{nonce, tag, ciphertext}</c> and fails to open if the key id, the purpose or a single
/// byte changed.
/// </summary>
internal sealed class PostQuantumPersonalDataProtector : IPersonalDataProtector
{
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const string Prefix = "pq1.";

    private readonly DataKeyRing _ring;
    private readonly string _purpose;
    private readonly byte[]? _hashKey;
    private readonly IPersonalDataProtector? _previous;

    public PostQuantumPersonalDataProtector(IDataKeyRing ring, IOptions<PostQuantumCryptographyOptions> options, IPersonalDataProtector? previous = null)
    {
        _previous = previous;
        _ring = ring as DataKeyRing ?? throw new InvalidOperationException("The post-quantum protector needs the framework's data key ring.");
        var settings = options.Value;
        _purpose = settings.Purpose;
        if (!string.IsNullOrWhiteSpace(settings.SearchHashKey))
        {
            _hashKey = Convert.FromBase64String(settings.SearchHashKey);
            if (_hashKey.Length < 32)
                throw new InvalidOperationException("Cryptography:PostQuantum:SearchHashKey must decode to at least 32 bytes.");
        }
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var keyId = _ring.CurrentKeyId;
        var key = _ring.Get(keyId);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var packed = new byte[NonceBytes + TagBytes + data.Length];
        RandomNumberGenerator.Fill(packed.AsSpan(0, NonceBytes));
        using (var aes = new AesGcm(key, TagBytes))
            aes.Encrypt(packed.AsSpan(0, NonceBytes), data, packed.AsSpan(NonceBytes + TagBytes), packed.AsSpan(NonceBytes, TagBytes), Aad(keyId));
        CryptographicOperations.ZeroMemory(data);
        return Prefix + keyId + "." + WebEncoders.Base64UrlEncode(packed);
    }

    public string Unprotect(string ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        if (!ciphertext.StartsWith(Prefix, StringComparison.Ordinal))
            return _previous is not null ? _previous.Unprotect(ciphertext) : throw new CryptographicException("The value is not post-quantum protected data.");
        var rest = ciphertext.AsSpan(Prefix.Length);
        var dot = rest.IndexOf('.');
        if (dot <= 0)
            throw new CryptographicException("The protected value is damaged.");
        var keyId = rest[..dot].ToString();
        byte[] packed;
        try
        {
            packed = WebEncoders.Base64UrlDecode(rest[(dot + 1)..].ToString());
        }
        catch (FormatException e)
        {
            throw new CryptographicException("The protected value is damaged.", e);
        }
        if (packed.Length < NonceBytes + TagBytes)
            throw new CryptographicException("The protected value is damaged.");

        var key = _ring.Get(keyId);
        var plain = new byte[packed.Length - NonceBytes - TagBytes];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(packed.AsSpan(0, NonceBytes), packed.AsSpan(NonceBytes + TagBytes), packed.AsSpan(NonceBytes, TagBytes), plain, Aad(keyId));
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            throw new CryptographicException("The protected value failed authentication: it is damaged, or it belongs to another purpose.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public string Hash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (_hashKey is null)
            throw new InvalidOperationException("Cryptography:PostQuantum:SearchHashKey is not set: values cannot be hashed for search.");
        return Convert.ToBase64String(HMACSHA256.HashData(_hashKey, Encoding.UTF8.GetBytes(value)));
    }

    private byte[] Aad(string keyId) => Encoding.UTF8.GetBytes("modulus.personal-data.v1|" + _purpose + "|" + keyId);
}
