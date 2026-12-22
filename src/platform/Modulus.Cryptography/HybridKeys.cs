using System.Buffers.Binary;
using System.Security.Cryptography;
using Modulus.Cryptography.Internal;

namespace Modulus.Cryptography;

/// <summary>A recipient's public and private key for <see cref="HybridEnvelope"/>, as base64 text. The private key is a secret.</summary>
/// <param name="PublicKey">The key a sender needs. Safe to share and to keep in configuration.</param>
/// <param name="PrivateKey">The key that opens envelopes. Keep it in a vault or the environment, never in a repository.</param>
public sealed record PostQuantumKeyPair(string PublicKey, string PrivateKey);

/// <summary>Creates and reads hybrid recipient keys.</summary>
public static class HybridKeys
{
    private const byte Version = 1;

    /// <summary>Creates a recipient key pair.</summary>
    public static PostQuantumKeyPair Generate(HybridSuite suite = HybridSuite.P384MLKem768) => Generate(suite, PqBackend.Auto);

    /// <summary>Derives the public key from a private key.</summary>
    public static string PublicKeyOf(string privateKey)
    {
        var (suite, ecdh, seed) = ReadPrivate(Convert.FromBase64String(privateKey));
        using var key = ECDiffieHellman.Create();
        key.ImportPkcs8PrivateKey(ecdh, out _);
        return Convert.ToBase64String(WritePublic(suite, key.ExportSubjectPublicKeyInfo(), Kem.PublicKeyOf(Level(suite), seed)));
    }

    internal static PostQuantumKeyPair Generate(HybridSuite suite, PqBackend backend)
    {
        Level(suite);
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        var (kemPublic, kemSeed) = Kem.Generate(Level(suite), backend);
        var publicKey = WritePublic(suite, ecdh.ExportSubjectPublicKeyInfo(), kemPublic);
        var privateKey = WritePrivate(suite, ecdh.ExportPkcs8PrivateKey(), kemSeed);
        return new PostQuantumKeyPair(Convert.ToBase64String(publicKey), Convert.ToBase64String(privateKey));
    }

    internal static int Level(HybridSuite suite) => suite switch
    {
        HybridSuite.P384MLKem768 => 768,
        HybridSuite.P384MLKem1024 => 1024,
        _ => throw new CryptographicException($"Unknown hybrid suite {(int)suite}."),
    };

    internal static (HybridSuite Suite, byte[] Ecdh, byte[] KemPublic) ReadPublic(byte[] bytes)
    {
        try
        {
            var reader = new Reader(bytes);
            var suite = reader.Header((byte)'P');
            var ecdh = reader.Block();
            var kem = reader.Rest();
            if (kem.Length != Kem.PublicKeyBytes(Level(suite)))
                throw new CryptographicException("The hybrid public key has the wrong length.");
            return (suite, ecdh, kem);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException)
        {
            throw new CryptographicException("The hybrid public key is not valid.", e);
        }
    }

    internal static (HybridSuite Suite, byte[] Ecdh, byte[] KemSeed) ReadPrivate(byte[] bytes)
    {
        try
        {
            var reader = new Reader(bytes);
            var suite = reader.Header((byte)'S');
            var ecdh = reader.Block();
            var seed = reader.Rest();
            if (seed.Length != Kem.SeedBytes)
                throw new CryptographicException("The hybrid private key has the wrong length.");
            return (suite, ecdh, seed);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException)
        {
            throw new CryptographicException("The hybrid private key is not valid.", e);
        }
    }

    private static byte[] WritePublic(HybridSuite suite, byte[] ecdh, byte[] kem) => Write((byte)'P', suite, ecdh, kem);

    private static byte[] WritePrivate(HybridSuite suite, byte[] ecdh, byte[] seed) => Write((byte)'S', suite, ecdh, seed);

    private static byte[] Write(byte kind, HybridSuite suite, byte[] ecdh, byte[] rest)
    {
        // kind, version, suite, a two-byte length of the ECDH block (a few hundred bytes), the block, then the ML-KEM part.
        var bytes = new byte[5 + ecdh.Length + rest.Length];
        bytes[0] = kind;
        bytes[1] = Version;
        bytes[2] = (byte)suite;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(3), (ushort)ecdh.Length);
        ecdh.CopyTo(bytes, 5);
        rest.CopyTo(bytes, 5 + ecdh.Length);
        return bytes;
    }

    private sealed class Reader(byte[] bytes)
    {
        private int _position;

        public HybridSuite Header(byte kind)
        {
            if (bytes.Length < 5 || bytes[0] != kind || bytes[1] != Version)
                throw new CryptographicException("The hybrid key has an unknown format.");
            _position = 2;
            var suite = (HybridSuite)bytes[_position++];
            _ = Level(suite);
            return suite;
        }

        public byte[] Block()
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(_position));
            _position += 2;
            var block = bytes.AsSpan(_position, length).ToArray();
            _position += length;
            return block;
        }

        public byte[] Rest() => bytes.AsSpan(_position).ToArray();
    }
}
