using System.Security.Cryptography;
using Modulus.Cryptography.Internal;

namespace Modulus.Cryptography;

/// <summary>Makes the keys the post-quantum features need. Run it once, put the private parts in a vault, the public parts in configuration.</summary>
public static class PostQuantumKeys
{
    /// <summary>A recipient key pair for the data key ring and for <see cref="HybridEnvelope"/>.</summary>
    public static PostQuantumKeyPair GenerateRecipient(HybridSuite suite = HybridSuite.P384MLKem768) => HybridKeys.Generate(suite);

    /// <summary>An ML-DSA signing key pair. The private key is the 32-byte seed.</summary>
    public static PostQuantumKeyPair GenerateSigning(SignatureAlgorithm algorithm = SignatureAlgorithm.MLDsa65)
    {
        var (publicKey, seed) = Dsa.Generate((int)algorithm);
        return new PostQuantumKeyPair(Convert.ToBase64String(publicKey), Convert.ToBase64String(seed));
    }

    /// <summary>The public key that belongs to a signing private key.</summary>
    public static string SigningPublicKeyOf(string privateKey, SignatureAlgorithm algorithm = SignatureAlgorithm.MLDsa65)
        => Convert.ToBase64String(Dsa.PublicKeyOf((int)algorithm, Convert.FromBase64String(privateKey)));

    /// <summary>A random 32-byte secret, base64: for <c>SearchHashKey</c> and any other symmetric key.</summary>
    public static string GenerateSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
