using System.Security.Cryptography;

namespace Modulus.Cryptography;

/// <summary>
/// Tells which post-quantum implementation this host uses. .NET provides ML-KEM and ML-DSA when the operating system does
/// (OpenSSL 3.5 or newer on Linux, a recent Windows); everywhere else Modulus uses BouncyCastle. Keys, ciphertexts and
/// signatures are the standard FIPS 203 / FIPS 204 encodings, so both implementations read each other's output.
/// </summary>
public static class PostQuantumSupport
{
    /// <summary>True when the operating system provides ML-KEM to .NET.</summary>
    public static bool NativeMLKem => MLKem.IsSupported;

    /// <summary>True when the operating system provides ML-DSA to .NET.</summary>
    public static bool NativeMLDsa => MLDsa.IsSupported;
}
