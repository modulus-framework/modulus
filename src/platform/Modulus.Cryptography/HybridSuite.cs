namespace Modulus.Cryptography;

/// <summary>
/// The key agreement of a hybrid envelope. Every suite runs ECDH on NIST P-384 and ML-KEM together and mixes both secrets, so the
/// data stays safe unless both are broken: a quantum computer defeats P-384, a flaw in a young lattice scheme defeats ML-KEM.
/// </summary>
public enum HybridSuite
{
    /// <summary>ECDH P-384 with ML-KEM-768 (NIST security category 3). The default.</summary>
    P384MLKem768 = 1,

    /// <summary>ECDH P-384 with ML-KEM-1024 (NIST security category 5).</summary>
    P384MLKem1024 = 2,
}
