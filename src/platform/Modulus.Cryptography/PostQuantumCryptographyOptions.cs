using System.ComponentModel.DataAnnotations;

namespace Modulus.Cryptography;

/// <summary>Settings for <c>AddModulusPostQuantumCryptography</c>, section <c>Cryptography:PostQuantum</c>.</summary>
public sealed class PostQuantumCryptographyOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Cryptography:PostQuantum";

    /// <summary>Turns the post-quantum features on. When false nothing is registered.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Binds encrypted values to this application. Keep it stable: a value encrypted under one purpose does not open under another.</summary>
    [Required]
    public string Purpose { get; set; } = "Modulus.PersonalData";

    /// <summary>The recipient public key that data keys are sealed to (<see cref="PostQuantumKeys.GenerateRecipient"/>). Not a secret.</summary>
    public string? RecipientPublicKey { get; set; }

    /// <summary>The recipient private key that opens the data keys. A secret: a vault or the environment, never a committed file.</summary>
    public string? RecipientPrivateKey { get; set; }

    /// <summary>The file that holds the sealed data keys. Put it on storage that survives a restart and is shared by all replicas.</summary>
    public string? KeyRingFile { get; set; }

    /// <summary>Lets the application create the first data key when the ring is empty. Fine for one instance and for development; with several replicas create the ring once (<see cref="IDataKeyRing.Rotate"/>) from a single job.</summary>
    public bool CreateKeyRingIfMissing { get; set; }

    /// <summary>Allows a key ring that lives only in memory. Values encrypted with it are lost when the process ends: tests and tools only.</summary>
    public bool AllowInMemoryKeyRing { get; set; }

    /// <summary>A 32-byte or longer base64 secret that keys <c>IPersonalDataProtector.Hash</c>, the deterministic hash used to search encrypted columns.</summary>
    public string? SearchHashKey { get; set; }

    /// <summary>ML-DSA signing.</summary>
    public PostQuantumSigningOptions Signing { get; set; } = new();
}

/// <summary>ML-DSA signing settings, section <c>Cryptography:PostQuantum:Signing</c>.</summary>
public sealed class PostQuantumSigningOptions
{
    /// <summary>The ML-DSA parameter set. Default <see cref="SignatureAlgorithm.MLDsa65"/>.</summary>
    public SignatureAlgorithm Algorithm { get; set; } = SignatureAlgorithm.MLDsa65;

    /// <summary>The name of the signing key, written into each signature. Give a rotated key a new name.</summary>
    public string KeyId { get; set; } = "default";

    /// <summary>The signing private key (the base64 seed). A secret. Leave it out on a service that only verifies.</summary>
    public string? PrivateKey { get; set; }

    /// <summary>Public keys that verify signatures, by key id: this key's, and those of keys that were rotated out.</summary>
    public Dictionary<string, string> PublicKeys { get; set; } = new(StringComparer.Ordinal);
}
