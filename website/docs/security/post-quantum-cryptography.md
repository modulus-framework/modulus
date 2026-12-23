---
sidebar_position: 20
title: Post-quantum cryptography
---

# Post-quantum cryptography

`Modulus.Cryptography` is an opt-in package. It protects data against an attacker who records ciphertext today and breaks it with a quantum
computer later ("harvest now, decrypt later"), and it signs with a scheme a quantum computer cannot forge.

| Need | Algorithm | Standard |
|------|-----------|----------|
| Key exchange | ML-KEM-768 or ML-KEM-1024, **combined with** ECDH P-384 | FIPS 203 |
| Signatures | ML-DSA-65 or ML-DSA-87 | FIPS 204 |
| Data encryption | AES-256-GCM (already safe against quantum attacks) | |

.NET 10 and 11 have ML-KEM and ML-DSA built in, but they need OpenSSL 3.5 or a recent Windows
(`PostQuantumSupport.NativeMLKem`, `NativeMLDsa`). Where they are missing the package uses BouncyCastle (MIT). Both use the standard encodings,
so keys and ciphertext made by one work with the other.

The key exchange is a **hybrid**: the key that encrypts is derived from both the ECDH secret and the ML-KEM secret, so breaking one of them is not enough.

## Set up

```csharp
// Run once, keep the private keys in a vault.
var recipient = PostQuantumKeys.GenerateRecipient();      // PublicKey, PrivateKey
var signing   = PostQuantumKeys.GenerateSigning();        // PublicKey, PrivateKey (seed)
var hashKey   = PostQuantumKeys.GenerateSecret();

// Program.cs
builder.Services.AddModulusPostQuantumCryptography(builder.Configuration);
```

```json
"Cryptography": {
  "PostQuantum": {
    "Purpose": "MyApp.PersonalData",
    "RecipientPublicKey": "…",
    "KeyRingFile": "/var/lib/myapp/data-keys.json",
    "SearchHashKey": "…",
    "Signing": { "KeyId": "2026", "Algorithm": "MLDsa65", "PublicKeys": { "2026": "…" } }
  }
}
```

Secrets (`RecipientPrivateKey`, `Signing:PrivateKey`, `SearchHashKey`) come from the environment, user secrets or a vault, never from a committed file.

## Encrypted columns

Registering the package replaces the default `IPersonalDataProtector`, so a `[ProtectedPersonalData]` property is encrypted with a rotating
AES-256 data key. The data keys sit in the key ring file sealed to the recipient key: a copy of that file is useless without the private key.
`IDataKeyRing.Rotate()` adds a new current key; values written under older keys keep reading.

- Several replicas may create or rotate keys at once: every key is kept (writes are serialized with a `.lock` file). On a network share that does not honour file locks, create and rotate keys from a single job. A custom `IDataKeyRingStore.Add` must be atomic.
- If any of the recipient keys or key ring settings is present but the key pair is incomplete, the application fails at startup rather than storing personal data unencrypted.
- Keep `Purpose` stable. A value encrypted under one purpose does not open under another.
- Coming from Data Protection: keep `AddModulusPersonalDataProtection` and call it **before** `AddModulusPostQuantumCryptography`. Old values are then read by the previous protector, and each row is encrypted the new way when the property is next written (mark it modified to force it). Without that call, old values fail to read.
- `IPersonalDataProtector.Hash` uses `Cryptography:PostQuantum:SearchHashKey`. Set it to the same value as `PersonalDataProtection:SearchHashKey` (at least 32 bytes) and existing hash columns keep matching. With a different key, recompute them, or lookups by hash find nothing.
- A column that holds plaintext needs a one-off encryption pass.

## Signatures

`IPostQuantumSigner.Sign(bytes)` returns text such as `mldsa65.2026.…`; `Verify(bytes, signature)` returns false for anything that does not verify,
including an unknown key id. Put every key you ever signed with in `Signing:PublicKeys` and rotate by giving the new key a new `KeyId`.

Tenant deletion certificates use it: when a signing key is configured each certificate gets an ML-DSA signature beside its HMAC
(`TenantLifecycle:RequirePostQuantumSignature` makes that mandatory). The EF lifecycle store needs a migration for the new column.

## Sealing data to a key

`HybridEnvelope.Seal(publicKey, bytes, associatedData)` and `Open(privateKey, envelope, associatedData)` for small payloads such as keys and tokens
(an envelope adds about 1.2 KB).

## Limits

- Tenant export archives are still encrypted with `TenantLifecycle:ExportEncryptionKey` (AES-256-GCM, safe against quantum attacks). The server decrypts them for download, so wrapping that key with ML-KEM would change nothing while the private key stays on the server.
- Transport (TLS) is the platform's job: use a .NET and OS version that offers hybrid TLS key exchange.
