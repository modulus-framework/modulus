using System.Security.Cryptography;
using FluentAssertions;
using Modulus.Cryptography.Internal;
using Xunit;

namespace Modulus.Cryptography.Tests;

[Trait("Category", "Unit")]
public sealed class PrimitiveTests
{
    [Theory]
    [InlineData(768)]
    [InlineData(1024)]
    public void MLKem_BouncyCastle_round_trips(int level)
    {
        var (publicKey, seed) = Kem.Generate(level, PqBackend.BouncyCastle);
        publicKey.Length.Should().Be(Kem.PublicKeyBytes(level));
        var (ciphertext, secret) = Kem.Encapsulate(level, publicKey, PqBackend.BouncyCastle);
        ciphertext.Length.Should().Be(Kem.CiphertextBytes(level));
        Kem.Decapsulate(level, seed, ciphertext, PqBackend.BouncyCastle).Should().Equal(secret);
        Kem.PublicKeyOf(level, seed, PqBackend.BouncyCastle).Should().Equal(publicKey);
    }

    [Theory]
    [InlineData(768)]
    [InlineData(1024)]
    public void MLKem_native_and_BouncyCastle_read_each_others_output(int level)
    {
        if (!PostQuantumSupport.NativeMLKem)
            return; // This host has no native ML-KEM: the BouncyCastle path above is the one in use.

        var (publicKey, seed) = Kem.Generate(level, PqBackend.Native);
        Kem.PublicKeyOf(level, seed, PqBackend.BouncyCastle).Should().Equal(publicKey);

        var (ciphertext, secret) = Kem.Encapsulate(level, publicKey, PqBackend.BouncyCastle);
        Kem.Decapsulate(level, seed, ciphertext, PqBackend.Native).Should().Equal(secret);

        var (nativeCiphertext, nativeSecret) = Kem.Encapsulate(level, publicKey, PqBackend.Native);
        Kem.Decapsulate(level, seed, nativeCiphertext, PqBackend.BouncyCastle).Should().Equal(nativeSecret);
    }

    [Fact]
    public void MLKem_a_wrong_key_does_not_get_the_secret()
    {
        var (publicKey, _) = Kem.Generate(768, PqBackend.BouncyCastle);
        var (_, otherSeed) = Kem.Generate(768, PqBackend.BouncyCastle);
        var (ciphertext, secret) = Kem.Encapsulate(768, publicKey, PqBackend.BouncyCastle);
        // ML-KEM rejects implicitly: a wrong key yields an unrelated secret, not an error.
        Kem.Decapsulate(768, otherSeed, ciphertext, PqBackend.BouncyCastle).Should().NotEqual(secret);
    }

    [Fact]
    public void MLKem_refuses_keys_of_the_wrong_size()
    {
        var act = () => Kem.Encapsulate(768, new byte[10], PqBackend.BouncyCastle);
        act.Should().Throw<CryptographicException>();
    }

    [Theory]
    [InlineData(65)]
    [InlineData(87)]
    public void MLDsa_BouncyCastle_signs_and_verifies(int level)
    {
        var (publicKey, seed) = Dsa.Generate(level, PqBackend.BouncyCastle);
        publicKey.Length.Should().Be(Dsa.PublicKeyBytes(level));
        var message = "pay 100"u8.ToArray();
        var signature = Dsa.Sign(level, seed, message, PqBackend.BouncyCastle);

        Dsa.Verify(level, publicKey, message, signature, PqBackend.BouncyCastle).Should().BeTrue();
        Dsa.Verify(level, publicKey, "pay 900"u8.ToArray(), signature, PqBackend.BouncyCastle).Should().BeFalse();
        Dsa.PublicKeyOf(level, seed, PqBackend.BouncyCastle).Should().Equal(publicKey);
    }

    [Theory]
    [InlineData(65)]
    [InlineData(87)]
    public void MLDsa_native_and_BouncyCastle_read_each_others_output(int level)
    {
        if (!PostQuantumSupport.NativeMLDsa)
            return;

        var (publicKey, seed) = Dsa.Generate(level, PqBackend.Native);
        Dsa.PublicKeyOf(level, seed, PqBackend.BouncyCastle).Should().Equal(publicKey);
        var message = "document"u8.ToArray();

        var fromBouncy = Dsa.Sign(level, seed, message, PqBackend.BouncyCastle);
        Dsa.Verify(level, publicKey, message, fromBouncy, PqBackend.Native).Should().BeTrue();

        var fromNative = Dsa.Sign(level, seed, message, PqBackend.Native);
        Dsa.Verify(level, publicKey, message, fromNative, PqBackend.BouncyCastle).Should().BeTrue();
    }

    [Fact]
    public void Support_flags_can_be_read()
    {
        // Either answer is valid; the point is that asking never throws.
        _ = PostQuantumSupport.NativeMLKem;
        _ = PostQuantumSupport.NativeMLDsa;
    }
}
