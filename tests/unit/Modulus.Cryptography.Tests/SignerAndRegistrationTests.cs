using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modulus.Core.Abstractions.DataProtection;
using Xunit;

namespace Modulus.Cryptography.Tests;

[Trait("Category", "Unit")]
public sealed class SignerAndRegistrationTests
{
    private static PostQuantumSigner Signer(PostQuantumKeyPair? keys, string keyId = "k1", SignatureAlgorithm algorithm = SignatureAlgorithm.MLDsa65,
        Dictionary<string, string>? publicKeys = null) =>
        new(Options.Create(new PostQuantumCryptographyOptions
        {
            Signing = { Algorithm = algorithm, KeyId = keyId, PrivateKey = keys?.PrivateKey, PublicKeys = publicKeys ?? [] },
        }));

    [Theory]
    [InlineData(SignatureAlgorithm.MLDsa65, "mldsa65.")]
    [InlineData(SignatureAlgorithm.MLDsa87, "mldsa87.")]
    public void Sign_and_verify(SignatureAlgorithm algorithm, string prefix)
    {
        var signer = Signer(PostQuantumKeys.GenerateSigning(algorithm), algorithm: algorithm);
        var data = "certificate body"u8.ToArray();

        var signature = signer.Sign(data);

        signature.Should().StartWith(prefix + "k1.");
        signer.Verify(data, signature).Should().BeTrue();
        signer.Verify("other body"u8, signature).Should().BeFalse();
    }

    [Fact]
    public void Bad_signatures_are_false_never_an_exception()
    {
        var signer = Signer(PostQuantumKeys.GenerateSigning());
        var good = signer.Sign("x"u8);
        var parts = good.Split('.');

        new[] { "", "garbage", "a.b", "mldsa65.k1.!!!", "mldsa65.unknown." + parts[2], "mldsa99.k1." + parts[2], "mldsa65.k1.AAAA", good + "AA" }
            .Select(s => signer.Verify("x"u8, s)).Should().AllSatisfy(r => r.Should().BeFalse());
    }

    [Fact]
    public void A_signature_from_another_key_is_refused()
    {
        var signer = Signer(PostQuantumKeys.GenerateSigning());
        var impostor = Signer(PostQuantumKeys.GenerateSigning());

        signer.Verify("x"u8, impostor.Sign("x"u8)).Should().BeFalse();
    }

    [Fact]
    public void A_verifier_with_only_public_keys_checks_old_and_new_keys()
    {
        var oldKeys = PostQuantumKeys.GenerateSigning();
        var newKeys = PostQuantumKeys.GenerateSigning();
        var oldSignature = Signer(oldKeys, "2025").Sign("doc"u8);
        var newSignature = Signer(newKeys, "2026").Sign("doc"u8);

        var verifier = Signer(null, publicKeys: new() { ["2025"] = oldKeys.PublicKey, ["2026"] = newKeys.PublicKey });

        verifier.Verify("doc"u8, oldSignature).Should().BeTrue();
        verifier.Verify("doc"u8, newSignature).Should().BeTrue();
        var act = () => verifier.Sign("doc"u8);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void The_signing_public_key_matches_its_private_key()
    {
        var keys = PostQuantumKeys.GenerateSigning();
        PostQuantumKeys.SigningPublicKeyOf(keys.PrivateKey).Should().Be(keys.PublicKey);
    }

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Registration_replaces_the_personal_data_protector_in_either_order()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var config = Config(new()
        {
            ["Cryptography:PostQuantum:RecipientPublicKey"] = keys.PublicKey,
            ["Cryptography:PostQuantum:RecipientPrivateKey"] = keys.PrivateKey,
            ["Cryptography:PostQuantum:AllowInMemoryKeyRing"] = "true",
            ["Cryptography:PostQuantum:CreateKeyRingIfMissing"] = "true",
        });

        var services = new ServiceCollection();
        services.AddSingleton<IPersonalDataProtector, FakeProtector>();
        services.AddModulusPostQuantumCryptography(config);
        using var provider = services.BuildServiceProvider();

        var protector = provider.GetRequiredService<IPersonalDataProtector>();
        protector.Protect("x").Should().StartWith("pq1.");
        provider.GetRequiredService<IDataKeyRing>().KeyIds.Should().HaveCount(1);
    }

    [Fact]
    public void Registration_without_recipient_keys_gives_only_the_signer()
    {
        var keys = PostQuantumKeys.GenerateSigning();
        var services = new ServiceCollection();
        services.AddModulusPostQuantumCryptography(Config(new() { ["Cryptography:PostQuantum:Signing:PrivateKey"] = keys.PrivateKey }));
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IPostQuantumSigner>().Sign("x"u8).Should().StartWith("mldsa65.default.");
        provider.GetService<IPersonalDataProtector>().Should().BeNull();
    }

    [Fact]
    public void Disabled_registers_nothing()
    {
        var services = new ServiceCollection();
        services.AddModulusPostQuantumCryptography(Config(new() { ["Cryptography:PostQuantum:Enabled"] = "false" }));
        services.Should().BeEmpty();
    }

    [Fact]
    public void A_ring_with_no_file_and_no_memory_permission_fails_clearly()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var services = new ServiceCollection();
        services.AddModulusPostQuantumCryptography(Config(new()
        {
            ["Cryptography:PostQuantum:RecipientPublicKey"] = keys.PublicKey,
            ["Cryptography:PostQuantum:RecipientPrivateKey"] = keys.PrivateKey,
        }));
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IPersonalDataProtector>();
        act.Should().Throw<InvalidOperationException>().WithMessage("*KeyRingFile*");
    }

    [Theory]
    [InlineData("RecipientPublicKey")]
    [InlineData("RecipientPrivateKey")]
    [InlineData("KeyRingFile")]
    public void Half_filled_encryption_settings_fail_instead_of_storing_plaintext(string onlySetting)
    {
        var act = () => new ServiceCollection().AddModulusPostQuantumCryptography(
            Config(new() { ["Cryptography:PostQuantum:" + onlySetting] = "value" }));

        act.Should().Throw<InvalidOperationException>().WithMessage("*RecipientPrivateKey*");
    }

    [Fact]
    public void Values_written_by_the_previous_protector_still_read()
    {
        var keys = PostQuantumKeys.GenerateRecipient();
        var services = new ServiceCollection();
        services.AddSingleton<IPersonalDataProtector, FakeProtector>();
        services.AddModulusPostQuantumCryptography(Config(new()
        {
            ["Cryptography:PostQuantum:RecipientPublicKey"] = keys.PublicKey,
            ["Cryptography:PostQuantum:RecipientPrivateKey"] = keys.PrivateKey,
            ["Cryptography:PostQuantum:AllowInMemoryKeyRing"] = "true",
            ["Cryptography:PostQuantum:CreateKeyRingIfMissing"] = "true",
        }));
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IPersonalDataProtector>().Unprotect("written-before").Should().Be("written-before");
    }

    private sealed class FakeProtector : IPersonalDataProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
        public string Hash(string value) => value;
    }
}
