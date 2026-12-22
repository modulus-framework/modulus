using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Modulus.Cryptography.Internal;

namespace Modulus.Cryptography;

/// <summary>
/// Seals a small payload (a data key, a token, a short document) so that only the holder of the recipient's private key can open it,
/// with post-quantum protection.
/// <para>
/// The sender makes a fresh ECDH P-384 key and an ML-KEM encapsulation to the recipient's public key. HKDF-SHA-384 mixes both shared
/// secrets into an AES-256-GCM key, which encrypts the payload. The header (suite, ephemeral key, KEM ciphertext) and the caller's
/// associated data are authenticated, so a changed envelope or one opened for the wrong purpose fails.
/// </para>
/// </summary>
public static class HybridEnvelope
{
    private static readonly byte[] Magic = "MQH1"u8.ToArray();
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    /// <summary>Seals <paramref name="plaintext"/> for the holder of the private key that matches <paramref name="recipientPublicKey"/> (base64).</summary>
    /// <param name="recipientPublicKey">The recipient's public key, base64 (<see cref="HybridKeys.Generate(HybridSuite)"/>).</param>
    /// <param name="plaintext">The bytes to seal. Keep them small: an envelope carries about 1.2 KB of key material.</param>
    /// <param name="associatedData">Bound into the envelope but not stored in it: the same value is needed to open it. Use it for the purpose, a key id or a tenant.</param>
    public static byte[] Seal(string recipientPublicKey, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData = default)
        => Seal(recipientPublicKey, plaintext, associatedData, PqBackend.Auto);

    /// <summary>Opens an envelope made by <see cref="Seal(string, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>.</summary>
    /// <exception cref="CryptographicException">The envelope is damaged, was sealed for another key or purpose, or the key is wrong.</exception>
    public static byte[] Open(string recipientPrivateKey, ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> associatedData = default)
        => Open(recipientPrivateKey, envelope, associatedData, PqBackend.Auto);

    internal static byte[] Seal(string recipientPublicKey, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData, PqBackend backend)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientPublicKey);
        var (suite, ecdhPublic, kemPublic) = HybridKeys.ReadPublic(Convert.FromBase64String(recipientPublicKey));
        var level = HybridKeys.Level(suite);

        using var recipient = ECDiffieHellman.Create();
        recipient.ImportSubjectPublicKeyInfo(ecdhPublic, out _);
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        var ephemeralPublic = ephemeral.ExportSubjectPublicKeyInfo();
        var ecdhSecret = ephemeral.DeriveRawSecretAgreement(recipient.PublicKey);
        var (kemCiphertext, kemSecret) = Kem.Encapsulate(level, kemPublic, backend);

        var header = Header(suite, ephemeralPublic, kemCiphertext);
        var key = DeriveKey(ecdhSecret, kemSecret, header);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var envelope = new byte[header.Length + NonceBytes + TagBytes + plaintext.Length];
        header.CopyTo(envelope, 0);
        nonce.CopyTo(envelope, header.Length);
        var tag = envelope.AsSpan(header.Length + NonceBytes, TagBytes);
        var cipher = envelope.AsSpan(header.Length + NonceBytes + TagBytes);
        using (var aes = new AesGcm(key, TagBytes))
            aes.Encrypt(nonce, plaintext, cipher, tag, Aad(header, associatedData));

        CryptographicOperations.ZeroMemory(key);
        CryptographicOperations.ZeroMemory(ecdhSecret);
        CryptographicOperations.ZeroMemory(kemSecret);
        return envelope;
    }

    internal static byte[] Open(string recipientPrivateKey, ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> associatedData, PqBackend backend)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientPrivateKey);
        var (suite, ecdhPrivate, kemSeed) = HybridKeys.ReadPrivate(Convert.FromBase64String(recipientPrivateKey));
        var level = HybridKeys.Level(suite);
        var (headerLength, ephemeralPublic, kemCiphertext) = ParseHeader(envelope, suite, level);
        if (envelope.Length < headerLength + NonceBytes + TagBytes)
            throw new CryptographicException("The envelope is truncated.");

        var header = envelope[..headerLength].ToArray();
        byte[] ecdhSecret;
        byte[] kemSecret;
        try
        {
            using var own = ECDiffieHellman.Create();
            own.ImportPkcs8PrivateKey(ecdhPrivate, out _);
            using var sender = ECDiffieHellman.Create();
            sender.ImportSubjectPublicKeyInfo(ephemeralPublic, out _);
            ecdhSecret = own.DeriveRawSecretAgreement(sender.PublicKey);
            kemSecret = Kem.Decapsulate(level, kemSeed, kemCiphertext, backend);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException or NotSupportedException)
        {
            throw new CryptographicException("The envelope could not be opened with this key.", e);
        }

        var key = DeriveKey(ecdhSecret, kemSecret, header);
        var nonce = envelope.Slice(headerLength, NonceBytes);
        var tag = envelope.Slice(headerLength + NonceBytes, TagBytes);
        var cipher = envelope[(headerLength + NonceBytes + TagBytes)..];
        var plaintext = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, cipher, tag, plaintext, Aad(header, associatedData));
            return plaintext;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new CryptographicException("The envelope failed authentication: it is damaged, or it was sealed for another key or purpose.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(ecdhSecret);
            CryptographicOperations.ZeroMemory(kemSecret);
        }
    }

    private static byte[] Header(HybridSuite suite, byte[] ephemeralPublic, byte[] kemCiphertext)
    {
        var header = new byte[Magic.Length + 1 + 2 + ephemeralPublic.Length + 2 + kemCiphertext.Length];
        var span = header.AsSpan();
        Magic.CopyTo(span);
        span[Magic.Length] = (byte)suite;
        var at = Magic.Length + 1;
        BinaryPrimitives.WriteUInt16BigEndian(span[at..], (ushort)ephemeralPublic.Length);
        ephemeralPublic.CopyTo(span[(at + 2)..]);
        at += 2 + ephemeralPublic.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span[at..], (ushort)kemCiphertext.Length);
        kemCiphertext.CopyTo(span[(at + 2)..]);
        return header;
    }

    private static (int Length, byte[] Ephemeral, byte[] KemCiphertext) ParseHeader(ReadOnlySpan<byte> envelope, HybridSuite expected, int level)
    {
        if (envelope.Length < Magic.Length + 1 + 4 || !envelope[..Magic.Length].SequenceEqual(Magic))
            throw new CryptographicException("The data is not a hybrid envelope.");
        if ((HybridSuite)envelope[Magic.Length] != expected)
            throw new CryptographicException("The envelope was sealed with another key type.");
        var at = Magic.Length + 1;
        var ephemeralLength = BinaryPrimitives.ReadUInt16BigEndian(envelope[at..]);
        at += 2;
        if (envelope.Length < at + ephemeralLength + 2)
            throw new CryptographicException("The envelope is truncated.");
        var ephemeral = envelope.Slice(at, ephemeralLength).ToArray();
        at += ephemeralLength;
        var kemLength = BinaryPrimitives.ReadUInt16BigEndian(envelope[at..]);
        at += 2;
        if (kemLength != Kem.CiphertextBytes(level) || envelope.Length < at + kemLength)
            throw new CryptographicException("The envelope is damaged.");
        return (at + kemLength, ephemeral, envelope.Slice(at, kemLength).ToArray());
    }

    private static byte[] DeriveKey(byte[] ecdhSecret, byte[] kemSecret, byte[] header)
    {
        var material = new byte[ecdhSecret.Length + kemSecret.Length];
        ecdhSecret.CopyTo(material, 0);
        kemSecret.CopyTo(material, ecdhSecret.Length);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA384, material, 32, salt: SHA384.HashData(header), info: "modulus.hybrid-envelope.v1"u8.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(material);
        }
    }

    private static byte[] Aad(byte[] header, ReadOnlySpan<byte> associatedData)
    {
        var aad = new byte[header.Length + 4 + associatedData.Length];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(header.Length), (uint)associatedData.Length);
        associatedData.CopyTo(aad.AsSpan(header.Length + 4));
        return aad;
    }

    /// <summary>Seals text. The text is UTF-8 encoded.</summary>
    public static byte[] Seal(string recipientPublicKey, string plaintext, string? purpose = null)
        => Seal(recipientPublicKey, Encoding.UTF8.GetBytes(plaintext), purpose is null ? default : Encoding.UTF8.GetBytes(purpose));

    /// <summary>Opens an envelope sealed from text.</summary>
    public static string OpenText(string recipientPrivateKey, ReadOnlySpan<byte> envelope, string? purpose = null)
        => Encoding.UTF8.GetString(Open(recipientPrivateKey, envelope, purpose is null ? default : Encoding.UTF8.GetBytes(purpose)));
}
