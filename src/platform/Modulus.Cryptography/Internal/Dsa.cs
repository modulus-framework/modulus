using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Modulus.Cryptography.Internal;

/// <summary>ML-DSA (FIPS 204), pure mode with an empty context. Private keys are the 32-byte seed.</summary>
internal static class Dsa
{
    public const int SeedBytes = 32;

    public static int PublicKeyBytes(int level) => level == 87 ? 2592 : 1952;

    public static (byte[] PublicKey, byte[] Seed) Generate(int level, PqBackend backend = PqBackend.Auto)
    {
        if (Use(backend))
        {
            using var key = MLDsa.GenerateKey(Algorithm(level));
            return (key.ExportMLDsaPublicKey(), key.ExportMLDsaPrivateSeed());
        }

        var generator = new MLDsaKeyPairGenerator();
        generator.Init(new MLDsaKeyGenerationParameters(new SecureRandom(), Parameters(level)));
        var pair = generator.GenerateKeyPair();
        var privateKey = (MLDsaPrivateKeyParameters)pair.Private;
        return (privateKey.GetPublicKeyEncoded(), privateKey.GetSeed());
    }

    public static byte[] PublicKeyOf(int level, byte[] seed, PqBackend backend = PqBackend.Auto)
    {
        RequireLength(seed, SeedBytes, "ML-DSA private key");
        if (Use(backend))
        {
            using var key = MLDsa.ImportMLDsaPrivateSeed(Algorithm(level), seed);
            return key.ExportMLDsaPublicKey();
        }

        return MLDsaPrivateKeyParameters.FromSeed(Parameters(level), seed).GetPublicKeyEncoded();
    }

    public static byte[] Sign(int level, byte[] seed, byte[] message, PqBackend backend = PqBackend.Auto)
    {
        RequireLength(seed, SeedBytes, "ML-DSA private key");
        if (Use(backend))
        {
            using var key = MLDsa.ImportMLDsaPrivateSeed(Algorithm(level), seed);
            return key.SignData(message);
        }

        var signer = new MLDsaSigner(Parameters(level), deterministic: false);
        signer.Init(true, new ParametersWithRandom(MLDsaPrivateKeyParameters.FromSeed(Parameters(level), seed), new SecureRandom()));
        signer.BlockUpdate(message, 0, message.Length);
        return signer.GenerateSignature();
    }

    public static bool Verify(int level, byte[] publicKey, byte[] message, byte[] signature, PqBackend backend = PqBackend.Auto)
    {
        RequireLength(publicKey, PublicKeyBytes(level), "ML-DSA public key");
        if (Use(backend))
        {
            using var key = MLDsa.ImportMLDsaPublicKey(Algorithm(level), publicKey);
            return key.VerifyData(message, signature);
        }

        var signer = new MLDsaSigner(Parameters(level), deterministic: false);
        signer.Init(false, MLDsaPublicKeyParameters.FromEncoding(Parameters(level), publicKey));
        signer.BlockUpdate(message, 0, message.Length);
        return signer.VerifySignature(signature);
    }

    private static bool Use(PqBackend backend) => backend switch
    {
        PqBackend.Native => MLDsa.IsSupported
            ? true
            : throw new PlatformNotSupportedException("This operating system has no ML-DSA support for .NET."),
        PqBackend.BouncyCastle => false,
        _ => MLDsa.IsSupported,
    };

    private static MLDsaAlgorithm Algorithm(int level) => level == 87 ? MLDsaAlgorithm.MLDsa87 : MLDsaAlgorithm.MLDsa65;

    private static MLDsaParameters Parameters(int level) => level == 87 ? MLDsaParameters.ml_dsa_87 : MLDsaParameters.ml_dsa_65;

    private static void RequireLength(byte[] value, int length, string what)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length != length)
            throw new CryptographicException($"The {what} must be {length} bytes, but is {value.Length}.");
    }
}
