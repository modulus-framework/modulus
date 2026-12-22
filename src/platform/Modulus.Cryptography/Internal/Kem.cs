using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Modulus.Cryptography.Internal;

/// <summary>ML-KEM (FIPS 203). Public keys are encapsulation keys, private keys are the 64-byte seed.</summary>
internal static class Kem
{
    public const int SeedBytes = 64;
    public const int SecretBytes = 32;

    public static int PublicKeyBytes(int level) => level == 1024 ? 1568 : 1184;

    public static int CiphertextBytes(int level) => level == 1024 ? 1568 : 1088;

    public static (byte[] PublicKey, byte[] Seed) Generate(int level, PqBackend backend = PqBackend.Auto)
    {
        if (Use(backend))
        {
            using var key = MLKem.GenerateKey(Algorithm(level));
            return (key.ExportEncapsulationKey(), key.ExportPrivateSeed());
        }

        var generator = new MLKemKeyPairGenerator();
        generator.Init(new MLKemKeyGenerationParameters(new SecureRandom(), Parameters(level)));
        var pair = generator.GenerateKeyPair();
        return (((MLKemPublicKeyParameters)pair.Public).GetEncoded(), ((MLKemPrivateKeyParameters)pair.Private).GetSeed());
    }

    public static byte[] PublicKeyOf(int level, byte[] seed, PqBackend backend = PqBackend.Auto)
    {
        RequireLength(seed, SeedBytes, "ML-KEM private key");
        if (Use(backend))
        {
            using var key = MLKem.ImportPrivateSeed(Algorithm(level), seed);
            return key.ExportEncapsulationKey();
        }

        return MLKemPrivateKeyParameters.FromSeed(Parameters(level), seed).GetPublicKeyEncoded();
    }

    public static (byte[] Ciphertext, byte[] Secret) Encapsulate(int level, byte[] publicKey, PqBackend backend = PqBackend.Auto)
    {
        RequireLength(publicKey, PublicKeyBytes(level), "ML-KEM public key");
        if (Use(backend))
        {
            using var key = MLKem.ImportEncapsulationKey(Algorithm(level), publicKey);
            key.Encapsulate(out var ciphertext, out var secret);
            return (ciphertext, secret);
        }

        var encapsulator = new MLKemEncapsulator(Parameters(level));
        encapsulator.Init(MLKemPublicKeyParameters.FromEncoding(Parameters(level), publicKey));
        var ct = new byte[encapsulator.EncapsulationLength];
        var shared = new byte[encapsulator.SecretLength];
        encapsulator.Encapsulate(ct, shared);
        return (ct, shared);
    }

    public static byte[] Decapsulate(int level, byte[] seed, byte[] ciphertext, PqBackend backend = PqBackend.Auto)
    {
        RequireLength(seed, SeedBytes, "ML-KEM private key");
        RequireLength(ciphertext, CiphertextBytes(level), "ML-KEM ciphertext");
        if (Use(backend))
        {
            using var key = MLKem.ImportPrivateSeed(Algorithm(level), seed);
            return key.Decapsulate(ciphertext);
        }

        var decapsulator = new MLKemDecapsulator(Parameters(level));
        decapsulator.Init(MLKemPrivateKeyParameters.FromSeed(Parameters(level), seed));
        var shared = new byte[decapsulator.SecretLength];
        decapsulator.Decapsulate(ciphertext, shared);
        return shared;
    }

    private static bool Use(PqBackend backend) => backend switch
    {
        PqBackend.Native => MLKem.IsSupported
            ? true
            : throw new PlatformNotSupportedException("This operating system has no ML-KEM support for .NET."),
        PqBackend.BouncyCastle => false,
        _ => MLKem.IsSupported,
    };

    private static MLKemAlgorithm Algorithm(int level) => level == 1024 ? MLKemAlgorithm.MLKem1024 : MLKemAlgorithm.MLKem768;

    private static MLKemParameters Parameters(int level) => level == 1024 ? MLKemParameters.ml_kem_1024 : MLKemParameters.ml_kem_768;

    private static void RequireLength(byte[] value, int length, string what)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length != length)
            throw new CryptographicException($"The {what} must be {length} bytes, but is {value.Length}.");
    }
}
