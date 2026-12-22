using System.Security.Cryptography;
using FluentAssertions;
using Modulus.Cryptography.Internal;
using Xunit;

namespace Modulus.Cryptography.Tests;

[Trait("Category", "Unit")]
public sealed class HybridEnvelopeTests
{
    [Theory]
    [InlineData(HybridSuite.P384MLKem768)]
    [InlineData(HybridSuite.P384MLKem1024)]
    public void Seal_and_open_round_trip(HybridSuite suite)
    {
        var keys = PostQuantumKeys.GenerateRecipient(suite);
        var data = RandomNumberGenerator.GetBytes(48);

        var envelope = HybridEnvelope.Seal(keys.PublicKey, data, "purpose"u8);

        envelope.AsSpan().IndexOf(data).Should().Be(-1); // the plaintext is not in the clear
        HybridEnvelope.Open(keys.PrivateKey, envelope, "purpose"u8).Should().Equal(data);
    }

    [Fact]
    public void Text_overloads_round_trip()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var envelope = HybridEnvelope.Seal(keys.PublicKey, "héllo wörld", "p");
        HybridEnvelope.OpenText(keys.PrivateKey, envelope, "p").Should().Be("héllo wörld");
    }

    [Fact]
    public void Two_seals_of_the_same_data_differ()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var data = new byte[32];
        HybridEnvelope.Seal(keys.PublicKey, data).Should().NotEqual(HybridEnvelope.Seal(keys.PublicKey, data));
    }

    [Fact]
    public void Another_recipient_cannot_open()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var other = PostQuantumKeys.GenerateRecipient();
        var envelope = HybridEnvelope.Seal(keys.PublicKey, new byte[32]);

        var act = () => HybridEnvelope.Open(other.PrivateKey, envelope);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void A_different_purpose_cannot_open()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var envelope = HybridEnvelope.Seal(keys.PublicKey, new byte[32], "a"u8);

        var act = () => HybridEnvelope.Open(keys.PrivateKey, envelope, "b"u8);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Any_changed_byte_is_refused()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var envelope = HybridEnvelope.Seal(keys.PublicKey, RandomNumberGenerator.GetBytes(32));

        // The magic, the suite, the ephemeral key, the KEM ciphertext, the nonce, the tag and the ciphertext.
        foreach (var at in new[] { 1, 4, 20, 120, 400, envelope.Length - 40, envelope.Length - 20, envelope.Length - 1 })
        {
            var copy = (byte[])envelope.Clone();
            copy[at] ^= 0x01;
            var act = () => HybridEnvelope.Open(keys.PrivateKey, copy);
            act.Should().Throw<CryptographicException>($"byte {at} was changed");
        }
    }

    [Fact]
    public void A_truncated_envelope_is_refused()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var envelope = HybridEnvelope.Seal(keys.PublicKey, new byte[32]);

        foreach (var length in new[] { 0, 3, 10, envelope.Length / 2, envelope.Length - 1 })
        {
            var act = () => HybridEnvelope.Open(keys.PrivateKey, envelope.AsSpan(0, length));
            act.Should().Throw<CryptographicException>($"cut to {length} bytes");
        }
    }

    [Fact]
    public void A_key_of_the_other_suite_is_refused()
    {
        var small = PostQuantumKeys.GenerateRecipient(HybridSuite.P384MLKem768);
        var large = PostQuantumKeys.GenerateRecipient(HybridSuite.P384MLKem1024);
        var envelope = HybridEnvelope.Seal(small.PublicKey, new byte[32]);

        var act = () => HybridEnvelope.Open(large.PrivateKey, envelope);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void A_private_key_is_not_accepted_as_a_public_key()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var act = () => HybridEnvelope.Seal(keys.PrivateKey, new byte[32]);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void The_public_key_can_be_derived_from_the_private_key()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        HybridKeys.PublicKeyOf(keys.PrivateKey).Should().Be(keys.PublicKey);
    }

    [Fact]
    public void Envelopes_made_by_BouncyCastle_open_natively_and_back()
    {
        if (!PostQuantumSupport.NativeMLKem)
            return;

        var keys = HybridKeys.Generate(HybridSuite.P384MLKem768, PqBackend.Native);
        var data = RandomNumberGenerator.GetBytes(40);

        var fromBouncy = HybridEnvelope.Seal(keys.PublicKey, data, default, PqBackend.BouncyCastle);
        HybridEnvelope.Open(keys.PrivateKey, fromBouncy, default, PqBackend.Native).Should().Equal(data);

        var fromNative = HybridEnvelope.Seal(keys.PublicKey, data, default, PqBackend.Native);
        HybridEnvelope.Open(keys.PrivateKey, fromNative, default, PqBackend.BouncyCastle).Should().Equal(data);
    }

    [Fact]
    public void BouncyCastle_alone_works_end_to_end()
    {
        var keys = HybridKeys.Generate(HybridSuite.P384MLKem768, PqBackend.BouncyCastle);
        var data = RandomNumberGenerator.GetBytes(40);
        var envelope = HybridEnvelope.Seal(keys.PublicKey, data, default, PqBackend.BouncyCastle);
        HybridEnvelope.Open(keys.PrivateKey, envelope, default, PqBackend.BouncyCastle).Should().Equal(data);
    }
}
