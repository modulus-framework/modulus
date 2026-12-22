using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Cryptography;
using Xunit;

namespace Modulus.Tenancy.Lifecycle.Tests;

[Trait("Category", "Unit")]
public sealed class PostQuantumCertificateTests
{
    private static readonly Guid Company = Harness.Company;

    private static Harness WithSigner(PostQuantumKeyPair? keys, bool require = false) => new(
        overrides: new Dictionary<string, string?> { ["TenantLifecycle:RequirePostQuantumSignature"] = require ? "true" : "false" },
        extra: services => services.AddModulusPostQuantumCryptography(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cryptography:PostQuantum:Signing:PrivateKey"] = keys?.PrivateKey,
                ["Cryptography:PostQuantum:Signing:KeyId"] = "2026",
                ["Cryptography:PostQuantum:Signing:PublicKeys:2026"] = keys?.PublicKey,
            }).Build()));

    private static async Task<LifecycleOperation> OffboardAsync(Harness harness)
    {
        harness.Seed();
        var provider = harness.Provider();
        var operation = await provider.RequestOffboardingAsync(Company, "operator", exportFirst: false);
        await provider.RunOperationAsync(operation.Id);
        return operation;
    }

    [Fact]
    public async Task A_certificate_carries_an_ML_DSA_signature_when_a_signing_key_is_configured()
    {
        using var harness = WithSigner(PostQuantumKeys.GenerateSigning());
        var operation = await OffboardAsync(harness);

        operation.CertificatePostQuantumSignature.Should().StartWith("mldsa65.2026.");
        (await harness.Provider().VerifyCertificateAsync(operation.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Without_a_signing_key_the_certificate_is_signed_as_before()
    {
        using var harness = new Harness();
        var operation = await OffboardAsync(harness);

        operation.CertificatePostQuantumSignature.Should().BeNull();
        (await harness.Provider().VerifyCertificateAsync(operation.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task A_changed_payload_fails_even_with_the_post_quantum_signature()
    {
        using var harness = WithSigner(PostQuantumKeys.GenerateSigning());
        var operation = await OffboardAsync(harness);

        operation.CertificatePayload += " ";

        (await harness.Provider().VerifyCertificateAsync(operation.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task A_replaced_post_quantum_signature_fails()
    {
        var keys = PostQuantumKeys.GenerateSigning();
        using var harness = WithSigner(keys);
        var operation = await OffboardAsync(harness);

        // A valid signature of other text, made with the same key, must not pass for this payload.
        var other = harness.Services.GetRequiredService<IPostQuantumSigner>().Sign("other"u8);
        operation.CertificatePostQuantumSignature = other;

        (await harness.Provider().VerifyCertificateAsync(operation.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Requiring_the_signature_refuses_to_sign_without_a_key()
    {
        using var harness = WithSigner(null, require: true);
        harness.Seed();
        var provider = harness.Provider();
        var operation = await provider.RequestOffboardingAsync(Company, "operator", exportFirst: false);

        (await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RunOperationAsync(operation.Id))).Message.Should().Contain("RequirePostQuantumSignature");
    }

    [Fact]
    public async Task Requiring_the_signature_rejects_a_certificate_that_has_none()
    {
        using var harness = new Harness(overrides: new Dictionary<string, string?> { ["TenantLifecycle:RequirePostQuantumSignature"] = "true" },
            extra: services => services.AddModulusPostQuantumCryptography(
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Cryptography:PostQuantum:Signing:PrivateKey"] = PostQuantumKeys.GenerateSigning().PrivateKey,
                }).Build()));
        var operation = await OffboardAsync(harness);
        operation.CertificatePostQuantumSignature.Should().NotBeNull();

        operation.CertificatePostQuantumSignature = null;

        (await harness.Provider().VerifyCertificateAsync(operation.Id)).Should().BeFalse();
    }
}
