using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modulus.Core.Abstractions.DataProtection;

namespace Modulus.Cryptography;

/// <summary>Registers the post-quantum features.</summary>
public static class PostQuantumServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IPostQuantumSigner"/> (ML-DSA), the data key ring (<see cref="IDataKeyRing"/>) and replaces the
    /// <see cref="IPersonalDataProtector"/> with one that encrypts under data keys sealed to a post-quantum recipient key. Settings come
    /// from <c>Cryptography:PostQuantum</c>. With <c>Enabled: false</c> nothing is registered.
    /// </summary>
    public static IServiceCollection AddModulusPostQuantumCryptography(this IServiceCollection services, IConfiguration configuration)
        => services.AddModulusPostQuantumCryptography(configuration, null);

    /// <summary>Same as <see cref="AddModulusPostQuantumCryptography(IServiceCollection, IConfiguration)"/>, with code settings applied after the configuration.</summary>
    public static IServiceCollection AddModulusPostQuantumCryptography(
        this IServiceCollection services, IConfiguration configuration, Action<PostQuantumCryptographyOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(PostQuantumCryptographyOptions.SectionName);
        var snapshot = new PostQuantumCryptographyOptions();
        section.Bind(snapshot);
        configure?.Invoke(snapshot);
        if (!snapshot.Enabled)
            return services;

        var builder = services.AddOptions<PostQuantumCryptographyOptions>().Bind(section);
        if (configure is not null)
            builder.Configure(configure);
        builder.Validate(o => !string.IsNullOrWhiteSpace(o.Purpose), "Cryptography:PostQuantum:Purpose is required.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IPostQuantumSigner, PostQuantumSigner>();

        var hasRecipient = !string.IsNullOrWhiteSpace(snapshot.RecipientPublicKey) && !string.IsNullOrWhiteSpace(snapshot.RecipientPrivateKey);
        if (!hasRecipient)
            return services;

        services.TryAddSingleton<IDataKeyRingStore>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<PostQuantumCryptographyOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(options.KeyRingFile))
                return new FileDataKeyRingStore(options.KeyRingFile);
            if (options.AllowInMemoryKeyRing)
                return new InMemoryDataKeyRingStore();
            throw new InvalidOperationException(
                "Cryptography:PostQuantum:KeyRingFile is not set. Name a file for the sealed data keys, or set AllowInMemoryKeyRing for a test.");
        });
        services.TryAddSingleton<IDataKeyRing>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<PostQuantumCryptographyOptions>>().Value;
            var environment = sp.GetService<IHostEnvironment>();
            var create = options.CreateKeyRingIfMissing || (environment?.IsDevelopment() ?? false);
            return new DataKeyRing(sp.GetRequiredService<IDataKeyRingStore>(), options.RecipientPublicKey!, options.RecipientPrivateKey!, create,
                sp.GetRequiredService<TimeProvider>());
        });
        services.Replace(ServiceDescriptor.Singleton<IPersonalDataProtector, PostQuantumPersonalDataProtector>());
        return services;
    }
}
